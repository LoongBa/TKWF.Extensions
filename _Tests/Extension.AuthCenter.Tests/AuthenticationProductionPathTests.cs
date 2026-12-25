using System;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.SmsCode;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// Authentication 生产路径集成测试（V4.10.53 领域自治根治，ADR90，正确路线）——经<b>真实 DI</b>
/// （Initializer ConfigureServices + FreeSql SQLite 基础设施 + AddLogging）+ <c>DomainUser&lt;TestUserInfo&gt;.BindScope(provider)</c>
/// + <c>User.Use&lt;接口&gt;()</c>（AOP 路径：设 CurrentAopUser → GetRequiredService → AddConstructibleService 守卫工厂 →
/// 经 ActivatorUtilities 直建实现）→ 断言令牌全链读写落库。
/// <para>对齐 Settings V0.3.0 / Account V0.5.0 / Identity V0.5.0 测试宿主范式。DataService 不手动注册——
/// 生产经 SG 消费方聚合自动注册；测试经 <c>Use&lt;具体类&gt;()</c> NoAop 路径直建（IEntityDAC 从 DI 解析，红线合规）。</para>
/// </summary>
public class AuthenticationProductionPathTests
{
    private static IFreeSql CreateInMemoryFreeSql()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        // v0.19.0 Phase 2c：AuthCenter 短信委托 SmsCode 引擎——测试库同步 SmsCode 实体表（生产经 SG1 消费方聚合）
        fsql.CodeFirst.SyncStructure<TKWF.Ext.SmsCode.SmsCodeRecordEntity>();
        return fsql;
    }

    /// <summary>
    /// 构建消费方生产形态 DI：Initializer ConfigureServices + Options 值（RSA 密钥）+ FreeSql 基础设施。
    /// <paramref name="configure"/> 在 Options/基础设施之后执行（消费方 OnRegisterDomainServices 扩展点）。
    /// </summary>
    private static ServiceProvider CreateProvider(IFreeSql fsql, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        // v0.19.0 Phase 2c（Oracle 条件 7）：AuthCenter 短信委托 SmsCode 唯一引擎——测试宿主启用 SmsCode 扩展
        new SmsCodeExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        services.Configure<SmsCodeOptions>(o =>
        {
            // 测试场景无 CAPTCHA 门禁（登录场景默认 RequiresCaptcha=true）
            o.Scenes[SmsScenes.Login].RequiresCaptcha = false;
            o.Scenes[SmsScenes.Reset].RequiresCaptcha = false;
        });

        // Options 值绑定（消费方 DomainHost 等价——TKWF:AuthCenter 节绑定 RSA 密钥 + Issuer）
        var opts = AuthenticationTestHost.CreateOptions();
        services.Configure<AuthCenterOptions>(o =>
        {
            o.Issuer = opts.Issuer;
            o.SigningKeyPath = opts.SigningKeyPath;
            o.PublicKeyPath = opts.PublicKeyPath;
            o.CurrentKid = opts.CurrentKid;
            o.SigningKeys = opts.SigningKeys;
            o.RedirectUriWhitelist = opts.RedirectUriWhitelist;
            o.LoginProtection = opts.LoginProtection;
        });

        // FreeSql 基础设施（消费方 DomainHost 等价注册）
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        AuthenticationTestHost.RegisterEntityDacs(services);
        // v0.19.0 Phase 2c：SmsCode 实体 DAC（SmsCodeRecordEntity）——真实引擎生产路径测试
        var smsDacType = typeof(IEntityDAC<>).MakeGenericType(typeof(TKWF.Ext.SmsCode.SmsCodeRecordEntity));
        var smsImplType = typeof(FreeSqlEntityDAC<>).MakeGenericType(typeof(TKWF.Ext.SmsCode.SmsCodeRecordEntity));
        services.AddSingleton(smsDacType, smsImplType);

        // 凭据保护器（消费方主框架注入 AesGcmCredentialProtector；测试宿主用 base64 Fake——PasswordAuthenticationProvider ctor 依赖）
        services.AddSingleton<ICredentialProtector, FakeCredentialProtector>();

        configure?.Invoke(services);

        return services.BuildServiceProvider();
    }

    /// <summary>V0.3.0 契约包门面提取的正向证据：域帧内 User.Use&lt;I*Contract&gt;() 经守卫工厂解析到真实实现
    ///（消费方仅引用 AuthCenter.Abstractions 即可调用契约基接口——本迭代的核心目标）。</summary>
    [Fact]
    public void Use_ContractFacades_ThroughGuardFactory_ResolvesImplementations()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-contract", "契约测试") };

        Assert.NotNull(user.Use<IPasswordLoginServiceContract>());
        Assert.NotNull(user.Use<IExternalTicketLoginServiceContract>());
        Assert.IsAssignableFrom<IPasswordLoginServiceContract>(user.Use<IPasswordLoginService>());
        Assert.IsAssignableFrom<IExternalTicketLoginServiceContract>(user.Use<IExternalTicketLoginService>());
    }

    /// <summary>生产路径：User.Use&lt;ITokenService&gt;()——AOP 路径（守卫工厂 → 直建 TokenService）→ 签发/验签/撤销全链落库。</summary>
    [Fact]
    public async Task Use_ITokenService_ThroughGuardFactory_IssueValidateRevoke()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };

        var tokenService = user.Use<ITokenService>();

        // 种子账号经 NoAop 直建 DataService（IEntityDAC 从 DI 解析，红线合规）
        var account = new AuthAccountEntity { UId = "u-1001", TokenVersion = 0 };
        await user.Use<AuthAccountEntityDataService>().CreateAsync(account, CancellationToken.None);

        var issued = await tokenService.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), CancellationToken.None);
        var validation = await tokenService.ValidateTokenAsync(issued.AccessToken, CancellationToken.None);
        Assert.Equal(account.UId, validation.UserId);
        Assert.Equal(AuthTypes.Sms, validation.AuthType);

        await tokenService.RevokeTokenAsync(validation.Jti, "logout", ct: CancellationToken.None);
        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => tokenService.ValidateTokenAsync(issued.AccessToken, CancellationToken.None));
        Assert.Equal("TOKEN_REVOKED", ex.Message);

        // 落库断言（DataService NoAop 直建路径——IEntityDAC 从 DI 解析）
        var refreshDs = user.Use<AuthRefreshTokenEntityDataService>();
        var row = await refreshDs.GetByTokenHashAsync(TokenService.Sha256Hex(issued.RefreshToken), CancellationToken.None);
        Assert.NotNull(row);
        Assert.Equal(account.UId, row!.UserId);
    }

    /// <summary>生产路径内部链：OAuthTicketService（守卫工厂）→ Use&lt;ITokenService&gt;()（AOP 守卫工厂链）→ 票据换令牌。</summary>
    [Fact]
    public async Task Use_IOAuthTicketService_ThroughGuardFactory_ExchangeIssuesTokens()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };

        var account = new AuthAccountEntity { UId = "u-1001", TokenVersion = 0 };
        await user.Use<AuthAccountEntityDataService>().CreateAsync(account, CancellationToken.None);

        var ticketService = user.Use<IOAuthTicketService>();
        var ticket = await ticketService.IssueAsync(new OAuthTicketIssueRequest("app-1", "https://app.example.com/callback", AuthTypes.Sms, State: "s1"), CancellationToken.None);

        // 绑定用户（签发方绑定后回填）
        var ticketDs = user.Use<OAuthTicketEntityDataService>();
        var entity = await ticketDs.GetByTicketAsync(ticket, CancellationToken.None);
        entity!.UserId = account.UId;
        await ticketDs.UpdateAsync(entity, CancellationToken.None);

        var result = await ticketService.ExchangeAsync(new TicketExchangeRequest(ticket, null, "app-1", "s1"), CancellationToken.None);
        Assert.NotNull(result.AccessToken);
        Assert.NotNull(result.RefreshToken);
    }

    /// <summary>AddConstructibleService 守卫——非 User.Use&lt;T&gt;() 调用链内解析接口必抛（DI004 运行期兜底）。</summary>
    [Fact]
    public void GuardFactory_OutsideUseScope_Throws()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);

        var ex = Assert.Throws<DomainGuardException>(() => sp.GetRequiredService<ITokenService>());
        Assert.Contains("领域架构守卫", ex.Message);
        Assert.Contains("ITokenService", ex.Message);
    }

    /// <summary>实现类 throw-factory——禁止直接 DI 解析（门面必须经 User.Use&lt;接口&gt;()）。</summary>
    [Fact]
    public void Implementations_NotDirectlyResolvable()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);

        Assert.Throws<DomainGuardException>(() => sp.GetRequiredService<TokenService>());
        Assert.Throws<DomainGuardException>(() => sp.GetRequiredService<OAuthTicketService>());
        Assert.Throws<DomainGuardException>(() => sp.GetRequiredService<AuthAccountQueryService>());
    }

    // ═══════════════════════════════════════════════════════
    // V4.10.55（ADR92/T3 闭环）：登录编排门面生产路径——EduPlatform 3 端点修复验收核心
    // 控制器改 User.Use<ISmsLoginService>().LoginAsync(...)（不再 [FromServices] IEnumerable<IAuthenticationProvider>）
    // ═══════════════════════════════════════════════════════

    /// <summary>SMS 登录门面：验证码校验 → 无账号建账号 → 返回 ProviderAuthenticateResult（帧内 Provider 集合枚举）。</summary>
    [Fact]
    public async Task Use_ISmsLoginService_InFrame_SmsLoginCreatesAccount()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql, services =>
        {
            // 消费方实现 SmsCode ISmsSender（生产路径——SmsCode 引擎经此渠道发送；Fake 捕获验证码）
            services.AddSingleton<TKWF.Ext.SmsCode.ISmsSender, CapturingSmsSender>();
        });
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };

        // 发码（AuthCenter 门面 → 委托 SmsCode 唯一引擎）→ 从 CapturingSmsSender 提取验证码
        var sms = user.Use<ISmsVerificationService>();
        await sms.SendCodeAsync(new SendSmsCodeRequest("13800138000", SmsScenes.Login), CancellationToken.None);
        var code = CapturingSmsSender.ExtractCode(
            sp.GetRequiredService<TKWF.Ext.SmsCode.ISmsSender>() as CapturingSmsSender);

        // V4.10.55 新门面：User.Use<ISmsLoginService>()（AOP 帧内→守卫工厂→ctor 注入 IEnumerable<IAuthenticationProvider>
        // 集合版守卫工厂经 CurrentAopUser 供给 SmsAuthenticationProvider）
        var login = user.Use<ISmsLoginService>();
        var result = await login.LoginAsync(new SmsLoginRequest("13800138000", code), CancellationToken.None);

        Assert.NotNull(result.RefreshToken);   // B3b：TokenResponse 形态

        // 建账号落库（TokenResponse 无 UserId——按手机号查账号等价断言）
        var account = await user.Use<IAuthAccountQueryService>().GetByPhoneAsync("13800138000", CancellationToken.None);
        Assert.NotNull(account);
        Assert.Equal("13800138000", await user.Use<IAuthFactorService>().GetPrimaryPhoneAsync(account!.UId, CancellationToken.None));
    }

    /// <summary>SMS 登录门面：验证码错误 → DomainException 400（未发码 → SMS_CODE_NOT_FOUND；B3b 转类型化异常）。</summary>
    [Fact]
    public async Task Use_ISmsLoginService_InFrame_WrongCode_Fails()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql, services =>
        {
            // SmsCode ISmsSender 须可解析（生产路径发送渠道）
            services.AddSingleton<TKWF.Ext.SmsCode.ISmsSender, CapturingSmsSender>();
        });
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };

        var login = user.Use<ISmsLoginService>();
        var ex = await Assert.ThrowsAsync<TKW.Framework.Domain.Exceptions.DomainException>(
            () => login.LoginAsync(new SmsLoginRequest("13800138000", "000000"), CancellationToken.None));

        // 本用例未先发码——SmsRecord 无记录 → 校验失败语义码 SMS_CODE_NOT_FOUND（与成功用例对称）;
        Assert.Equal("SMS_CODE_NOT_FOUND", ex.ErrorCode);
    }

    /// <summary>D-001 条件 1 安全回归：SmsVerificationService 频控抛 RateLimitedException（: DomainException）——
    /// SmsAuthenticationProvider 须在 catch (DomainException) 之前原样传播 → SmsLoginService 门面抛出的仍是
    /// RateLimitedException（429 + RATE_LIMITED + 真实剩余秒 + Scope），不得被归为 Provider FailReason 转 400。</summary>
    [Fact]
    public async Task Use_ISmsLoginService_RateLimited_PropagatesRateLimitedException()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql, services =>
        {
            services.AddSingleton<TKWF.Ext.SmsCode.ISmsSender, CapturingSmsSender>();
            // 校验频控收紧到 1 次/15min：第 1 次错码消耗额度（业务失败），第 2 次触发 SmsCode 校验频控
            services.Configure<SmsCodeOptions>(o => o.VerifyAttemptsPerWindow = 1);
        });
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-sms-rl", "频控") };

        await user.Use<ISmsVerificationService>().SendCodeAsync(
            new SendSmsCodeRequest("13800138000", SmsScenes.Login), CancellationToken.None);

        var login = user.Use<ISmsLoginService>();

        // 第 1 次错误码：非频控业务失败——仍转 DomainException（400 SMS_CODE_MISMATCH），不被本改动波及
        var mismatch = await Assert.ThrowsAsync<DomainException>(
            () => login.LoginAsync(new SmsLoginRequest("13800138000", "000000"), CancellationToken.None));
        Assert.Equal("SMS_CODE_MISMATCH", mismatch.ErrorCode);

        // 第 2 次：SmsCode 校验频控触发 → RateLimitedException 原样穿透 Provider / 门面
        var ex = await Assert.ThrowsAsync<RateLimitedException>(
            () => login.LoginAsync(new SmsLoginRequest("13800138000", "000000"), CancellationToken.None));
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.InRange(ex.RetryAfterSeconds, 1, 900);   // 校验频控窗口 15min
        Assert.Equal("sms:13800138000:login", ex.Scope);
    }

    /// <summary>v0.19.0 Phase 2c（Oracle 条件 5）：scope 一致性集成测试——消费方自定义端点经 ISmsCodeService 发码
    /// （真实 SmsCode 引擎）→ AuthCenter 登录编排门面校验（同 DI scope resolver 的 merchant:{mid}）跨路径命中成功。</summary>
    [Fact]
    public async Task SmsCode_ConsumerSend_AuthCenterLoginVerify_SharesEngineAndScope()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql, services =>
        {
            services.AddSingleton<TKWF.Ext.SmsCode.ISmsSender, CapturingSmsSender>();
            services.AddScoped<ISmsCodeScopeResolver>(_ => new FixedSmsCodeScopeResolver("merchant:1001"));
        });
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-scope", "scope") };

        // 消费方自定义端点路径：直接经 SmsCode 引擎发码
        await user.Use<ISmsCodeService>().SendCodeAsync(
            SmsScenes.Login, "13900001111", "13900001111", null, CancellationToken.None);
        var code = CapturingSmsSender.ExtractCode(
            sp.GetRequiredService<TKWF.Ext.SmsCode.ISmsSender>() as CapturingSmsSender);

        // AuthCenter 登录编排门面校验（经委托 SmsVerificationService → 同一 SmsCode 引擎 + 同一 Scoped scope resolver）
        var result = await user.Use<ISmsLoginService>().LoginAsync(
            new SmsLoginRequest("13900001111", code), CancellationToken.None);
        Assert.NotNull(result.RefreshToken);
    }

    /// <summary>⚠️ 禁止形态守卫：控制器 [FromServices] IEnumerable&lt;IAuthenticationProvider&gt; 帧外枚举抛集合守卫
    /// （表现层必须经登录编排门面消费——EduPlatform 原 3 端点 500 根因的防护）。</summary>
    [Fact]
    public void ProviderCollection_OutsideUseScope_ThrowsGuard()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);

        var ex = Assert.Throws<DomainGuardException>(
            () => sp.GetServices<IAuthenticationProvider>().ToList());
        Assert.Contains("集合元素", ex.Message);
    }

    /// <summary>真实未装配 503 闭环（E3 补充——不经 Fake）：TrustCenter 未装配（<c>ISealedTicketService</c> 未注册）
    /// → <c>User.Use&lt;IExternalTicketRedeemService&gt;()</c> AOP 帧内 → 门面内 <c>Use&lt;ISealedTicketService&lt;…&gt;&gt;()</c>
    /// 守卫工厂未注册预检抛 <see cref="DomainGuardException"/>（v4.10.118 类型化）→ catch → 503（TICKET_SERVICE_NOT_CONFIGURED）。</summary>
    [Fact]
    public async Task Use_IExternalTicketRedeemService_TicketServiceNotAssembled_Throws503()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql, services =>
        {
            // 门面 ctor 经守卫工厂解析 IHttpContextAccessor（无 Web 宿主——Fake IP 维度；非本用例关注面）
            services.AddSingleton<Microsoft.AspNetCore.Http.IHttpContextAccessor>(
                new ExternalTicketLoginServiceTests.FakeHttpContextAccessor("10.0.0.1"));
        });
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };

        var redeem = user.Use<IExternalTicketRedeemService>();

        var ex = await Assert.ThrowsAsync<ServiceNotConfiguredException>(() =>
            redeem.RedeemAsync(new ExternalTicketRedeemRequest("ticket-32B-base64url-abcdefghijklmnop"), CancellationToken.None));

        Assert.Equal("TICKET_SERVICE_NOT_CONFIGURED", ex.ErrorCode);
    }
}

/// <summary>Phase 2c scope 一致性测试用固定作用域解析器（模拟 DMP merchant:{mid}）。</summary>
internal sealed class FixedSmsCodeScopeResolver(string prefix) : TKWF.Ext.SmsCode.ISmsCodeScopeResolver
{
    public string? GetScopePrefix() => prefix;
}

/// <summary>捕获型 SmsCode ISmsSender——记录短信内容（v0.19.0 Phase 2c：SmsMessage 带 Code/Scene/ExpiresInMinutes 模板变量）。</summary>
internal sealed class CapturingSmsSender : TKWF.Ext.SmsCode.ISmsSender
{
    private readonly object _gate = new();
    private readonly List<TKWF.Ext.SmsCode.SmsMessage> _messages = new();

    public Task SendAsync(TKWF.Ext.SmsCode.SmsMessage message, System.Threading.CancellationToken ct = default)
    {
        lock (_gate) _messages.Add(message);
        return Task.CompletedTask;
    }

    /// <summary>从捕获短信提取 6 位验证码（v0.2.0 SmsMessage.Code 模板变量优先；回退正则解析 Content）。</summary>
    public static string ExtractCode(CapturingSmsSender? sender)
    {
        if (sender == null) throw new InvalidOperationException("ISmsSender 未注册为 CapturingSmsSender");
        var last = sender._messages.LastOrDefault()
            ?? throw new InvalidOperationException("CapturingSmsSender 未捕获到短信（SendCodeAsync 未执行或经 dev mock 路径）");
        if (!string.IsNullOrEmpty(last.Code)) return last.Code;
        var match = System.Text.RegularExpressions.Regex.Match(last.Content, @"(\d{6})");
        return match.Success ? match.Groups[1].Value : throw new InvalidOperationException($"短信内容无 6 位验证码: {last.Content}");
    }
}
