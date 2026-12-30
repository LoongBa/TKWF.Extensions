using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// T5（2026-10-09 三层边界）+ B3b：外部 IdP 桥接消费门面 <see cref="ExternalIdpLoginService"/> 测试——
/// 桥接认证（<see cref="IExternalIdpAuthenticator"/> 契约）→ 映射（<see cref="IExternalIdentityService"/>）→
/// 建号/复用（<see cref="IAuthAccountService"/>/<see cref="IAuthAccountQueryService"/>）→ 签 token1
/// （authType=<c>federated</c> + <c>channel_type</c>）。
/// <para>B3b：成功返回 <see cref="TokenResponse"/>（断言 AccessToken/FakeExternalTokenService.LastRequest）；
/// 失败抛 <see cref="DomainException"/>（400，ErrorCode = 语义码如 EXTERNAL_AUTH_FAILED/EXTERNAL_CHANNEL_ID_REQUIRED）。</para>
/// <para>分层逻辑单测：StubDomainUser 直构门面（经基类 User 取上下文）+ Fake 依赖注册进桩 ServiceProvider
/// （<c>Use&lt;接口&gt;()</c> GetRequiredService 解析）；fail-hard 用例不注册 <see cref="IExternalIdpAuthenticator"/>
/// → <c>Use&lt;T&gt;()</c> 抛 <see cref="InvalidOperationException"/>（Federation 未装配守卫语义）。</para>
/// </summary>
public class ExternalIdpLoginServiceTests
{
    private const string ChannelType = "wechat_oauth";
    private const string ChannelId = "fake-mp";

    private static (ExternalIdpLoginService Service, FakeExternalIdpAuthenticator Auth, FakeExternalIdentityService Map,
        FakeAuthAccountService AccountSvc, FakeAuthAccountQueryService AccountQuery, FakeExternalTokenService Token)
        CreateService(
            Action<IServiceCollection, StubDomainUser>? register = null,
            AuthCenterOptions? options = null,
            TKW.Framework.Utility.RateLimitChecks.IRateLimitCheck? rateLimit = null,
            Microsoft.AspNetCore.Http.IHttpContextAccessor? httpContextAccessor = null)
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var auth = new FakeExternalIdpAuthenticator();
        var map = new FakeExternalIdentityService();
        var accountSvc = new FakeAuthAccountService();
        var accountQuery = new FakeAuthAccountQueryService(accountSvc.CreatedAccounts);   // P2-3 审核收敛：共享建号台账
        var token = new FakeExternalTokenService();

        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
        {
            services.AddSingleton<IExternalIdpAuthenticator>(auth);
            services.AddSingleton<IExternalIdentityService>(map);
            services.AddSingleton<IAuthAccountService>(accountSvc);
            services.AddSingleton<IAuthAccountQueryService>(accountQuery);
            services.AddSingleton<ITokenService>(token);
            // V0.10.0（P2-2 共享编排）：ExternalIdpLoginService 仅做桥接认证 + 构建 identity → 委托 orchestrator；
            // 编排行为（建号/映射/复用/签发断言）由真实 FederatedLoginOrchestrator 承接（内部 Use<T>() 懒加载上方 Fake）
            services.AddSingleton<IFederatedLoginOrchestrator>(
                new FederatedLoginOrchestrator(user, NullLogger<FederatedLoginOrchestrator>.Instance, Options.Create(new AuthCenterOptions())));
            AuthenticationTestHost.AddAuthRelationSupport(services, user);
            register?.Invoke(services, user);
        });

        var service = new ExternalIdpLoginService(
            stub,
            Options.Create(options ?? new AuthCenterOptions()),
            rateLimit ?? new TKW.Framework.Utility.RateLimitChecks.MemoryRateLimitCheck(),
            httpContextAccessor,
            NullLogger<ExternalIdpLoginService>.Instance);
        return (service, auth, map, accountSvc, accountQuery, token);
    }

    [Fact]
    public async Task Login_SameIpExceedsLimit_Returns429BeforeAuth_OtherIpUnaffected()
    {
        var options = new AuthCenterOptions();
        options.LoginProtection.OAuthPerMinutePerIp = 2;
        var accessor = new Microsoft.AspNetCore.Http.HttpContextAccessor
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext()
        };
        accessor.HttpContext!.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("203.0.113.7");

        var (service, auth, _, _, _, _) = CreateService(
            options: options,
            rateLimit: new TKW.Framework.Utility.RateLimitChecks.MemoryRateLimitCheck(),
            httpContextAccessor: accessor);
        auth.Result = new ExternalIdpAuthResult(false, null, "CHANNEL_NOT_FOUND", 0);

        // 前 2 次进入认证冒原有 DomainException
        for (var i = 0; i < 2; i++)
        {
            var ex = await Assert.ThrowsAsync<DomainException>(() =>
                service.LoginAsync(ChannelType, Params(), ct: TestContext.Current.CancellationToken));
            Assert.Equal("CHANNEL_NOT_FOUND", ex.ErrorCode);
        }

        // 第 3 次同 IP → 前置点检查 429（在认证之前；认证器不得被调用；ErrorCode 明确）
        var limited = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.LoginAsync(ChannelType, Params(), ct: TestContext.Current.CancellationToken));
        Assert.Equal("RATE_LIMITED", limited.ErrorCode);
        Assert.InRange(limited.RetryAfterSeconds, 1, 60);
        Assert.Equal("ext:login:203.0.113.7", limited.Scope);
        Assert.Equal(2, auth.Calls);

        // 换 IP 不受同桶影响
        accessor.HttpContext!.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("203.0.113.8");
        var other = await Assert.ThrowsAsync<DomainException>(() =>
            service.LoginAsync(ChannelType, Params(), ct: TestContext.Current.CancellationToken));
        Assert.Equal("CHANNEL_NOT_FOUND", other.ErrorCode);
        Assert.Equal(3, auth.Calls);
    }

    private static Dictionary<string, string?> Params()
        => new() { ["channel_id"] = ChannelId, ["code"] = "wx-code-1" };

    /// <summary>(a) 成功路径：Fake 桥接认证成功（openid123/AuthLevel=2）→ 无映射 → 建号 + LinkAsync → 回读 →
    /// 签发 token1（authType=federated + channel_type 透传）。</summary>
    [Fact]
    public async Task Login_Success_CreatesAccount_IssuesFederatedToken()
    {
        var (service, _, map, accountSvc, accountQuery, token) = CreateService();
        // P2-3 审核收敛：建号路径回读 UId == 建号 UId（真实 created 实体——Fake 联动 CreatedAccounts 台账，
        // 不再恒返预设 Account 掩盖"回读 UId 与建号 UId"等价关系）
        accountQuery.Account = new AuthAccountEntity
        {
            UId = "u-external-1",
            IsEnabled = true,
            TokenVersion = 0
        };

        var result = await service.LoginAsync(ChannelType, Params(), ct: TestContext.Current.CancellationToken);

        Assert.NotNull(result.AccessToken);            // B3b：TokenResponse 形态
        Assert.Equal(AuthTypes.Federated, token.LastRequest!.AuthType);
        Assert.Equal(ChannelType, token.LastRequest.ChannelType);
        Assert.Equal(accountSvc.CreatedUid, token.LastRequest.UserId);   // P2-1 收敛：签发 UserId == 回读实体 UId
    }

    /// <summary>(a-2) 桥接认证失败 → DomainException 400（ErrorCode=FailReason，不建号不签发）。</summary>
    [Fact]
    public async Task Login_AuthFailure_ReturnsFailReason()
    {
        var (service, auth, _, accountSvc, _, token) = CreateService();
        auth.Result = new ExternalIdpAuthResult(false, null, "CHANNEL_NOT_FOUND", 0);

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.LoginAsync(ChannelType, Params(), ct: TestContext.Current.CancellationToken));

        Assert.Equal("CHANNEL_NOT_FOUND", ex.ErrorCode);
        Assert.False(accountSvc.CreateCalled);
        Assert.Null(token.LastRequest);
    }

    /// <summary>(a-3) 认证成功但外部用户标识缺失 → EXTERNAL_USER_ID_MISSING（DomainException 400）。</summary>
    [Fact]
    public async Task Login_AuthSuccessButNoExternalUserId_ReturnsMissing()
    {
        var (service, auth, _, accountSvc, _, _) = CreateService();
        auth.Result = new ExternalIdpAuthResult(true, null, null, 2);

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.LoginAsync(ChannelType, Params(), ct: TestContext.Current.CancellationToken));

        Assert.Equal("EXTERNAL_USER_ID_MISSING", ex.ErrorCode);
        Assert.False(accountSvc.CreateCalled);
    }

    /// <summary>(b) fail-hard：Federation 未装配（IExternalIdpAuthenticator 未注册）→ User.Use 抛守卫（InvalidOperationException）。
    /// 门面内不 catch 不降级——异常向表现层传播（端点映射 503 EXTERNAL_IDP_NOT_CONFIGURED）。</summary>
    [Fact]
    public async Task Login_FederationNotAssembled_ThrowsGuard()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        // ⚠️ 不注册 IExternalIdpAuthenticator——模拟 Federation 未装配（桥接契约无实现）
        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, _) =>
        {
            var accountSvc = new FakeAuthAccountService();
            services.AddSingleton<IExternalIdentityService>(new FakeExternalIdentityService());
            services.AddSingleton<IAuthAccountService>(accountSvc);
            services.AddSingleton<IAuthAccountQueryService>(new FakeAuthAccountQueryService(accountSvc.CreatedAccounts));
            services.AddSingleton<ITokenService>(new FakeExternalTokenService());
        });
        var service = new ExternalIdpLoginService(
            stub,
            Options.Create(new AuthCenterOptions()),
            new TKW.Framework.Utility.RateLimitChecks.MemoryRateLimitCheck(),
            null,
            NullLogger<ExternalIdpLoginService>.Instance);

        // 桩层不模拟守卫工厂——未注册接口抛标准 DI 解析异常（真实生产守卫工厂预检抛 DomainGuardException，
        // 见 AuthenticationProductionPathTests 真实未装配路径）；断言传播不静默降级（fail-hard）
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.LoginAsync(ChannelType, Params(), ct: TestContext.Current.CancellationToken));
        Assert.Contains("IExternalIdpAuthenticator", ex.Message);   // GetRequiredService 缺实现守卫
    }

    /// <summary>(c-1) 已映射账号复用：映射命中 → 不建号不 Link → 直接回读签发。</summary>
    [Fact]
    public async Task Login_MappedAccount_Reuses_NoCreate()
    {
        var (service, _, map, accountSvc, accountQuery, token) = CreateService();
        map.Mapping = new ExternalIdentityDto("u-mapped-1", ChannelId, "openid123", DateTime.UtcNow);
        accountQuery.Account = new AuthAccountEntity
        {
            UId = "u-mapped-1",
            IsEnabled = true,
            TokenVersion = 0
        };

        var result = await service.LoginAsync(ChannelType, Params(), ct: TestContext.Current.CancellationToken);

        Assert.NotNull(result.AccessToken);            // B3b：TokenResponse 形态
        Assert.False(accountSvc.CreateCalled);   // 复用不建号
        Assert.Equal(0, map.LinkCalls);          // 复用不 Link
        Assert.Equal(AuthTypes.Federated, token.LastRequest!.AuthType);
        Assert.Equal(ChannelType, token.LastRequest.ChannelType);
    }

    /// <summary>(c-2) 无映射建号：LinkAsync 收建号 uid + channelId + externalUserId。</summary>
    [Fact]
    public async Task Login_NoMapping_CreatesAccount_AndLinks()
    {
        var (service, _, map, accountSvc, accountQuery, _) = CreateService();
        accountQuery.Account = new AuthAccountEntity
        {
            UId = "u-created-1",
            IsEnabled = true,
            TokenVersion = 0
        };

        var result = await service.LoginAsync(ChannelType, Params(), ct: TestContext.Current.CancellationToken);

        Assert.NotNull(result.AccessToken);            // B3b：TokenResponse 形态
        Assert.True(accountSvc.CreateCalled);
        Assert.Equal(1, map.LinkCalls);
        Assert.Equal(accountSvc.CreatedUid, map.LastLinkedUid);      // 建号 uid 进 Link
        Assert.Equal(ChannelId, map.LastLinkedChannelId);
        Assert.Equal("openid123", map.LastLinkedExternalUserId);
    }

    /// <summary>(d) 参数透传：parameters 原样进桥接（不裁剪/不重写——平台协议字段归平台库通道解析）。</summary>
    [Fact]
    public async Task Login_ParametersPassThroughToBridge()
    {
        var (service, auth, _, accountSvc, accountQuery, _) = CreateService();
        accountQuery.Account = new AuthAccountEntity { UId = "u-p-1", IsEnabled = true };

        var parameters = new Dictionary<string, string?>
        {
            ["channel_id"] = ChannelId,
            ["code"] = "wx-code-9",
            ["state"] = "csrf-token-abc",
            ["scope"] = "snsapi_userinfo",
        };
        await service.LoginAsync("wechat_oauth", parameters, ct: TestContext.Current.CancellationToken);

        Assert.Equal("wechat_oauth", auth.LastChannelType);
        Assert.NotNull(auth.LastParameters);
        Assert.Equal(parameters.Count, auth.LastParameters!.Count);
        foreach (var (key, value) in parameters)
            Assert.True(auth.LastParameters.TryGetValue(key, out var got) && got == value,
                $"参数 {key} 未原样透传（期望 {value}，实际 {got}）");
    }

    /// <summary>(e) 缺 channel_id → EXTERNAL_CHANNEL_ID_REQUIRED（DomainException 400，映射键必需，fail-closed）。</summary>
    [Fact]
    public async Task Login_MissingChannelId_ReturnsRequired()
    {
        var (service, _, _, accountSvc, _, _) = CreateService();

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.LoginAsync(ChannelType, new Dictionary<string, string?> { ["code"] = "wx-code-2" }, ct: TestContext.Current.CancellationToken));

        Assert.Equal("EXTERNAL_CHANNEL_ID_REQUIRED", ex.ErrorCode);
        Assert.False(accountSvc.CreateCalled);
    }

    // ── 测试桩（Fake 门面——仅测试项目，不注册进生产） ──

    /// <summary>Fake 桥接（IExternalIdpAuthenticator）——Invoked/LastChannelType/LastParameters 捕获 + 可配置 Result。</summary>
    internal sealed class FakeExternalIdpAuthenticator : IExternalIdpAuthenticator
    {
        public bool Invoked { get; private set; }
        public int Calls { get; private set; }
        public string? LastChannelType { get; private set; }
        public IReadOnlyDictionary<string, string?>? LastParameters { get; private set; }

        public ExternalIdpAuthResult Result { get; set; } = new(true, "openid123", null, 2);

        public Task<ExternalIdpAuthResult> AuthenticateAsync(string channelType, IReadOnlyDictionary<string, string?> parameters, CancellationToken ct = default)
        {
            Invoked = true;
            Calls++;
            LastChannelType = channelType;
            LastParameters = parameters;
            return Task.FromResult(Result);
        }
    }

    /// <summary>Fake SSO 渠道映射——可配置 Mapping（命中复用）/ Link 捕获。</summary>
    internal sealed class FakeExternalIdentityService : IExternalIdentityService
    {
        public ExternalIdentityDto? Mapping { get; set; }
        public int LinkCalls { get; private set; }
        public string? LastLinkedUid { get; private set; }
        public string? LastLinkedChannelId { get; private set; }
        public string? LastLinkedExternalUserId { get; private set; }

        public Task<ExternalIdentityDto?> GetByExternalIdAsync(string channelId, string externalUserId, CancellationToken ct = default)
            => Task.FromResult(Mapping);

        public Task<ExternalIdentityDto> LinkAsync(string uid, string channelId, string externalUserId,
            string? operatorName = null, CancellationToken ct = default)
        {
            LinkCalls++;
            LastLinkedUid = uid;
            LastLinkedChannelId = channelId;
            LastLinkedExternalUserId = externalUserId;
            Mapping = new ExternalIdentityDto(uid, channelId, externalUserId, DateTime.UtcNow);
            return Task.FromResult(Mapping);
        }

        public Task UnlinkAsync(string uid, string channelId, string externalUserId,
            string? operatorName = null, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<ExternalIdentityDto>> GetByAccountAsync(string uid, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ExternalIdentityDto>>(Array.Empty<ExternalIdentityDto>());
    }

    /// <summary>Fake 账号写门面——CreateAsync 捕获（建号断言）+ 建号台账（P2-3 审核收敛：GetByUIdAsync 回读联动
    /// CreatedAccounts 字典——暴露"回读 UId == 建号 UId"等价关系，消除恒返 Account 掩盖 UId 错配）。</summary>
    internal sealed class FakeAuthAccountService : IAuthAccountService
    {
        public bool CreateCalled { get; private set; }
        public string? CreatedUid { get; private set; }

        /// <summary>建号台账（CreateAsync 落库联动——FakeAuthAccountQueryService 回读共享字典）。</summary>
        public Dictionary<string, AuthAccountEntity> CreatedAccounts { get; } = new();

        public Task<AuthAccountEntity?> GetByUIdAsync(string uid, CancellationToken ct = default)
            => Task.FromResult(CreatedAccounts.TryGetValue(uid, out var entity) ? entity : null);
        public Task CreateAsync(AuthAccountEntity account, CancellationToken ct = default)
        {
            CreateCalled = true;
            CreatedUid = account.UId;
            CreatedAccounts[account.UId] = account;
            return Task.CompletedTask;
        }
        public Task UpdateAsync(AuthAccountEntity account, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> IncrementTokenVersionAsync(string uid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SetPasswordAsync(string uid, string newClientHash, string salt, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SetPasswordAsync(string uid, string newClientHash, string salt, bool mustChange, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SetPasswordAsync(string uid, string newClientHash, string salt, bool mustChange, AuthFactorSources source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ChangePasswordAsync(string uid, string oldClientHash, string oldSalt, string newClientHash, string newSalt, CancellationToken ct = default) => throw new NotSupportedException();
        public Task FreezeAsync(string uid, DateTime? freezeEnd, string operatorName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UnfreezeAsync(string uid, string operatorName, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>Fake 账号查询门面——P2-3 审核收敛：建号回读（uid ∈ CreatedAccounts）优先返回真实 created 实体
    /// （暴露"回读 UId == 建号 UId"等价关系）；否则返回可配置 <see cref="Account"/>（映射复用回读断言）。
    /// 消除恒返 Account 掩盖 UId 错配的保真缺陷。</summary>
    internal sealed class FakeAuthAccountQueryService : IAuthAccountQueryService
    {
        private readonly Dictionary<string, AuthAccountEntity> _createdAccounts;

        public FakeAuthAccountQueryService(Dictionary<string, AuthAccountEntity> createdAccounts)
        {
            _createdAccounts = createdAccounts;
        }

        public AuthAccountEntity? Account { get; set; }

        public Task<AuthAccountEntity?> GetByUIdAsync(string uid, CancellationToken ct = default)
        {
            // 建号回读优先（真实 created 实体——生产路径语义）；映射复用回读（Account 预设）
            if (_createdAccounts.TryGetValue(uid, out var created)) return Task.FromResult<AuthAccountEntity?>(created);
            return Task.FromResult(Account);
        }
        public Task<AuthAccountEntity?> GetByPhoneAsync(string phone, CancellationToken ct = default) => Task.FromResult<AuthAccountEntity?>(null);
        public Task<UserProfileEntity?> GetProfileByUIdAsync(string uid, CancellationToken ct = default) => Task.FromResult<UserProfileEntity?>(null);
        public Task<bool> IsWechatBoundAsync(string uid, CancellationToken ct = default) => Task.FromResult(false);
    }

    /// <summary>Fake 令牌服务——IssueTokenAsync 捕获请求（authType/channel_type 断言）。</summary>
    internal sealed class FakeExternalTokenService : ITokenService
    {
        public TokenIssueRequest? LastRequest { get; private set; }

        public Task<TokenIssueResult> IssueTokenAsync(TokenIssueRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.FromResult(new TokenIssueResult("at-ext", "rt-ext", 7200));
        }
        public Task<TokenValidationResult> ValidateTokenAsync(string accessToken, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TokenResponse> RefreshTokenAsync(RefreshRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RevokeTokenAsync(string jti, string reason, string? userId = null, DateTime? tokenExpiresAt = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<VerifyResponse> GetCurrentTokenInfoAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task RevokeCurrentSessionAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> RevokeAllForUserAsync(string userId, string reason = "security", CancellationToken ct = default) => throw new NotSupportedException();
    }
}
