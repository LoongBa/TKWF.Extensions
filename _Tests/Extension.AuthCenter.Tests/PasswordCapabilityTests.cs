using System;
using System.Linq;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// V0.9.0（B.9-B.11 + ADR-密码策略与口令协议 决策 1）密码能力用例——SecurePassword 协议（clientHash 语义，服务端零明文）：
/// PasswordAuthenticationProvider（解保护 + 组装解析 + FixedTimeEquals 比对）/ SetPasswordAsync（clientHash 只存不算，
/// AES-GCM 加密落库）/ ChangePasswordAsync（零明文验旧）/ 找回三通道 / 账号冻结（SecurityLog 直写降级）/
/// 密码策略（历史防重用）/ 频控（IRateLimitCheck 锁定 + AuthLoginAttempt COUNT 审计分支）/ UserProfile 档案读写。
/// <para>宿主：StubDomainUser 直构门面（走生产 NoAop 路径——DataService 经 User.Use&lt;具体类&gt;() 直建，
/// IEntityDAC 从 DI 解析）；ICredentialProtector/IRateLimitCheck 为基础设施 ctor 注入——测试直构显式传。</para>
/// <para>⚠️ 盐语义（SecurePassword 协议）：clientHash = hex(PBKDF2(password, salt, 600000, 32bytes))——
/// 测试内先生成 salt，用<b>同盐</b>算 clientHash 存库 + 提交验证（等价服务端 GetSaltAsync 下发路径）；
/// 冻结/解冻后登录验证必须复用存储盐，否则 PASSWORD_MISMATCH 掩盖 ACCOUNT_FROZEN/恢复断言。</para>
/// </summary>
public class PasswordCapabilityTests
{
    // ── 测试宿主辅助（SecurePassword 客户端语义） ──────────────────────

    private static ICredentialProtector CreateProtector() => new FakeCredentialProtector();
    private static IRateLimitCheck CreateRateLimit() => new MemoryRateLimitCheck();

    /// <summary>模拟客户端 PBKDF2（600000 迭代——DomainOptions.Auth.Pbkdf2Iterations 单一来源）→ clientHash hex。</summary>
    private static string ClientHash(string password, byte[] salt)
        => Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32));

    /// <summary>模拟客户端随机盐（32 bytes）→ salt hex。</summary>
    private static string NewSalt()
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>直构"受保护的组装格式"blob（不经 SetPasswordAsync——TokenVersion 不 bump，供验旧/组装解析测试直接种子）。
    /// 组装 <c>{iterations}.{b64salt}.{b64hash}</c> → FakeProtector.Protect（base64 往返——协议格式 + Unprotect 解析路径全覆盖）。</summary>
    private static string AssembleProtectedClientHash(string clientHashHex, string saltHex, int iterations = 600_000)
    {
        var assembled = $"{iterations}.{Convert.ToBase64String(Convert.FromHexString(saltHex))}.{Convert.ToBase64String(Convert.FromHexString(clientHashHex))}";
        return new FakeCredentialProtector().Protect(System.Text.Encoding.UTF8.GetBytes(assembled));
    }

    /// <summary>直构 AuthAccountService（SecurePassword 协议依赖：Domain/AuthCenter Options + ICredentialProtector）。</summary>
    private static AuthAccountService CreateAuthAccountService(StubDomainUser stub)
        => new(stub,
            Options.Create(new DomainOptions()),                          // DomainOptions.Auth.Pbkdf2Iterations=600000
            Options.Create(AuthenticationTestHost.CreateOptions()),       // AuthCenterOptions（PasswordPolicy/LoginProtection）
            CreateProtector());

    /// <summary>种子账号 + Sms 因子（V0.11.0 T7：手机号迁 AuthFactor，账号不再落 Phone 列）。</summary>
    private static async Task<AuthAccountEntity> SeedAccountAsync(StubDomainUser stub, string uid, string phone)
    {
        var account = new AuthAccountEntity { UId = uid };
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account);
        await stub.Use<IAuthFactorService>().BindAsync(uid, AuthFactorTypes.Sms, phone);
        return account;
    }

    /// <summary>直种受保护密码 blob（V0.11.0 T5：SecretHash 落 Password 因子行——不经 SetPasswordAsync，TokenVersion 不动）。</summary>
    private static Task SeedPasswordFactorAsync(StubDomainUser stub, string uid, string password, string storeSalt)
        => stub.Use<AuthFactorEntityDataService>().EntityCreateAsync(new AuthFactorEntity
        {
            UId = uid,
            FactorType = (int)AuthFactorTypes.Password,
            Identifier = uid,
            SecretHash = AssembleProtectedClientHash(ClientHash(password, Convert.FromHexString(storeSalt)), storeSalt),
        });

    private static Task<AuthFactorEntity?> GetPasswordFactorAsync(StubDomainUser stub, string uid)
        => stub.Use<AuthFactorEntityDataService>().EntityGetAsync(
            f => f.UId == uid && f.FactorType == (int)AuthFactorTypes.Password);

    /// <summary>种子账号（经生产路径 SetPasswordAsync 落 SecurePassword blob——clientHash 只存不算）。</summary>
    /// <returns>账号 + 存储盐（测试须用同盐算 clientHash 提交验证——SecurePassword 协议等价 GetSaltAsync 下发）。</returns>
    private static async Task<(AuthAccountEntity Account, string StoreSalt)> SeedAccountWithPasswordAsync(
        StubDomainUser stub, string uid, string password, string phone)
    {
        var account = await SeedAccountAsync(stub, uid, phone);

        var write = CreateAuthAccountService(stub);
        var storeSalt = NewSalt();
        await write.SetPasswordAsync(uid, ClientHash(password, Convert.FromHexString(storeSalt)), storeSalt);
        return (account, storeSalt);
    }

    // ── PasswordAuthenticationProvider（SecurePassword 验证） ───────────

    [Fact]
    public async Task PasswordProvider_ValidCredentials_Authenticates()
    {
        var stub = CreateStub(out _);
        var storeSalt = NewSalt();
        await SeedAccountAsync(stub, "u-pp-1", "13800000001");
        var write = CreateAuthAccountService(stub);
        // 同盐：先算 clientHash 存库（SecurePassword 只存不算）——测试内先生成盐，用同盐算 clientHash 存 + 验证
        await write.SetPasswordAsync("u-pp-1", ClientHash("Secret123!", Convert.FromHexString(storeSalt)), storeSalt, ct: TestContext.Current.CancellationToken);

        var provider = new PasswordAuthenticationProvider(stub, CreateProtector(), NullLogger<PasswordAuthenticationProvider>.Instance);
        var result = await provider.AuthenticateAsync(new ProviderAuthenticateContext(
            Identifier: "13800000001", ClientHash: ClientHash("Secret123!", Convert.FromHexString(storeSalt)), Salt: storeSalt), ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal("u-pp-1", result.UserId);
        Assert.Equal(AuthLevel.Phone, result.AuthLevel);
    }

    [Fact]
    public async Task PasswordProvider_WrongPassword_Fails()
    {
        var stub = CreateStub(out _);
        await SeedAccountWithPasswordAsync(stub, "u-pp-2", "Secret123!", "13800000002");
        var provider = new PasswordAuthenticationProvider(stub, CreateProtector(), NullLogger<PasswordAuthenticationProvider>.Instance);

        var salt = NewSalt();   // 错密码 + 不同盐 → clientHash 段必然不匹配
        var result = await provider.AuthenticateAsync(new ProviderAuthenticateContext(
            Identifier: "13800000002", ClientHash: ClientHash("wrong", Convert.FromHexString(salt)), Salt: salt), ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("PASSWORD_MISMATCH", result.FailReason);
    }

    [Fact]
    public async Task PasswordProvider_NoPasswordSet_FailsClosed()
    {
        var stub = CreateStub(out _);
        await SeedAccountAsync(stub, "u-pp-3", "13800000003");
        var provider = new PasswordAuthenticationProvider(stub, CreateProtector(), NullLogger<PasswordAuthenticationProvider>.Instance);

        var salt = NewSalt();
        var result = await provider.AuthenticateAsync(new ProviderAuthenticateContext(
            Identifier: "u-pp-3", ClientHash: ClientHash("anything", Convert.FromHexString(salt)), Salt: salt), ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("PASSWORD_NOT_SET", result.FailReason);
    }

    [Fact]
    public async Task PasswordLoginService_EnabledAuthTypes_FiltersProvider()
    {
        // EnabledAuthTypes 不含 password → 门面返回 PASSWORD_PROVIDER_NOT_ENABLED（P1-1/P2-6 fail-closed）
        var stub = CreateStub(out _);
        var options = AuthenticationTestHost.CreateOptions();
        options.EnabledAuthTypes = ["sms", "federated"];   // 显式不含 password（T5：federated 替代 wechat）
        var service = new PasswordLoginService(
            stub,
            [new PasswordAuthenticationProvider(stub, CreateProtector(), NullLogger<PasswordAuthenticationProvider>.Instance)],
            Options.Create(options),
            CreateRateLimit(),
            NullLogger<PasswordLoginService>.Instance);

        var salt = NewSalt();
        // B3b：门面抛 DomainException（PASSWORD_PROVIDER_NOT_ENABLED——EnabledAuthTypes fail-closed）
        var ex = await Assert.ThrowsAsync<TKW.Framework.Domain.Exceptions.DomainException>(() =>
            service.LoginAsync(new PasswordLoginRequest("u-anything", ClientHash("x", Convert.FromHexString(salt)), salt), ct: TestContext.Current.CancellationToken));

        Assert.Equal("PASSWORD_PROVIDER_NOT_ENABLED", ex.ErrorCode);
    }

    // ── SetPasswordAsync / ChangePasswordAsync（SecurePassword clientHash 语义） ────────

    [Fact]
    public async Task SetPassword_HashStored_AndTokenVersionIncremented()
    {
        var stub = CreateStub(out _);
        await SeedAccountAsync(stub, "u-sp-1", "13800000101");
        var write = CreateAuthAccountService(stub);

        var salt = NewSalt();
        var affected = await write.SetPasswordAsync("u-sp-1", ClientHash("NewSecret456!", Convert.FromHexString(salt)), salt, ct: TestContext.Current.CancellationToken);

        Assert.Equal(1, affected);
        var reloaded = await stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-sp-1", ct: TestContext.Current.CancellationToken);
        Assert.NotNull(reloaded);
        var factor = await GetPasswordFactorAsync(stub, "u-sp-1");
        Assert.False(string.IsNullOrEmpty(factor!.SecretHash));   // protected blob（AES-GCM 密文——非明文可读）
        Assert.NotEqual("NewSecret456!", factor.SecretHash);       // 服务端零明文——存的是加密组装格式
        Assert.NotEqual(ClientHash("NewSecret456!", Convert.FromHexString(salt)), factor.SecretHash); // 亦非 clientHash 明文
        Assert.Equal(1, reloaded!.TokenVersion);                        // TokenVersion++（旧 refresh 失效）
    }

    [Fact]
    public async Task ChangePassword_WrongOldPassword_Throws()
    {
        var stub = CreateStub(out _);
        var storeSalt = NewSalt();
        // 直种组装格式 blob（不经 SetPasswordAsync——TokenVersion 保持 0，隔离验旧失败"不改写"断言）
        await SeedAccountAsync(stub, "u-sp-2", "13800000102");
        await SeedPasswordFactorAsync(stub, "u-sp-2", "OldSecret123!", storeSalt);
        var write = CreateAuthAccountService(stub);

        var wrongOldSalt = NewSalt();
        var newSalt = NewSalt();
        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => write.ChangePasswordAsync(
            "u-sp-2",
            ClientHash("wrong-old", Convert.FromHexString(wrongOldSalt)), wrongOldSalt,
            ClientHash("NewSecret456!", Convert.FromHexString(newSalt)), newSalt, ct: TestContext.Current.CancellationToken));
        Assert.Equal("PASSWORD_MISMATCH", ex.Message);
        var reloaded = await stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-sp-2", ct: TestContext.Current.CancellationToken);
        Assert.Equal(0, reloaded!.TokenVersion);   // 验旧失败不改写（直种 0 + 失败 0）
    }

    [Fact]
    public async Task ChangePassword_CorrectOld_PasswordUpdated_TokenVersionIncremented()
    {
        var stub = CreateStub(out _);
        var storeSalt = NewSalt();
        // 直种组装格式 blob（不经 SetPasswordAsync——TokenVersion 保持 0；改密成功后 0→1 精确断言，与验旧失败用例同源）
        await SeedAccountAsync(stub, "u-sp-3", "13800000103");
        await SeedPasswordFactorAsync(stub, "u-sp-3", "OldSecret123!", storeSalt);
        var write = CreateAuthAccountService(stub);

        var newSalt = NewSalt();
        await write.ChangePasswordAsync("u-sp-3",
            ClientHash("OldSecret123!", Convert.FromHexString(storeSalt)), storeSalt,
            ClientHash("NewSecret456!", Convert.FromHexString(newSalt)), newSalt, ct: TestContext.Current.CancellationToken);

        var reloaded = await stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-sp-3", ct: TestContext.Current.CancellationToken);
        Assert.Equal(1, reloaded!.TokenVersion);   // 直种 0 → 改密成功 TokenVersion++ = 1

        // 新密码可登录（SecurePassword 验证经 Unprotect 比对——新 clientHash 匹配）
        var provider = new PasswordAuthenticationProvider(stub, CreateProtector(), NullLogger<PasswordAuthenticationProvider>.Instance);
        var login = await provider.AuthenticateAsync(new ProviderAuthenticateContext(
            Identifier: "13800000103", ClientHash: ClientHash("NewSecret456!", Convert.FromHexString(newSalt)), Salt: newSalt), ct: TestContext.Current.CancellationToken);
        Assert.True(login.Success);
    }

    // ── 密码策略：历史防重用（⑥ 决策 5） ──────────────────────────────

    [Fact]
    public async Task SetPassword_HistoryReuseRejected()
    {
        var stub = CreateStub(out _);
        await SeedAccountAsync(stub, "u-pol-1", "13800000601");
        var write = CreateAuthAccountService(stub);

        var salt1 = NewSalt();
        await write.SetPasswordAsync("u-pol-1", ClientHash("FirstPass1!", Convert.FromHexString(salt1)), salt1, ct: TestContext.Current.CancellationToken);
        var salt2 = NewSalt();
        await write.SetPasswordAsync("u-pol-1", ClientHash("SecondPass2!", Convert.FromHexString(salt2)), salt2, ct: TestContext.Current.CancellationToken);

        // 历史防重用（EnforcePolicy=true 默认；HistoryRetentionCount=3 默认）：复用第 1 代密码 → PASSWORD_REUSE_REJECTED
        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => write.SetPasswordAsync(
            "u-pol-1", ClientHash("FirstPass1!", Convert.FromHexString(salt1)), salt1, ct: TestContext.Current.CancellationToken));
        Assert.Equal("PASSWORD_REUSE_REJECTED", ex.Message);
    }

    // AC-16（B 档）：TrimHistory 偏移删除——超 HistoryRetentionCount 代后旧代按偏移裁剪（原 100 代硬编码上限截断缺陷）

    [Fact]
    public async Task SetPassword_TrimHistory_KeepsRecentGenerations()
    {
        var options = AuthenticationTestHost.CreateOptions();
        options.PasswordPolicy.HistoryRetentionCount = 2;   // 只保留最近 2 代
        var stub = CreateStub(out _, authOptions: options);
        await SeedAccountAsync(stub, "u-pol-trim", "13800000602");
        var write = new AuthAccountService(stub,
            Options.Create(new DomainOptions()), Options.Create(options), CreateProtector());

        // 连续 4 次设密 → 历史 4 代 → Trim 保留最近 2 代，删除旧 2 代（偏移删除）
        var salts = Enumerable.Range(0, 4).Select(_ => NewSalt()).ToArray();
        for (var i = 0; i < 4; i++)
        {
            await write.SetPasswordAsync("u-pol-trim",
                ClientHash($"Gen{i}Pass{i}!", Convert.FromHexString(salts[i])), salts[i],
                ct: TestContext.Current.CancellationToken);
        }

        // 组装格式 {iterations}.{b64salt}.{b64hash}——按 hash 段（末段）判定代归属
        static string HashSegment(string password, string salt)
            => Convert.ToBase64String(Convert.FromHexString(ClientHash(password, Convert.FromHexString(salt))));
        var history = await stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-pol-trim", 10, ct: TestContext.Current.CancellationToken);
        Assert.Equal(2, history.Count);   // 只增表 + 门面裁剪：恰保留最近 2 代
        Assert.DoesNotContain(history, h => h.ClientHash.EndsWith("." + HashSegment("Gen0Pass0!", salts[0]), StringComparison.Ordinal));
        Assert.DoesNotContain(history, h => h.ClientHash.EndsWith("." + HashSegment("Gen1Pass1!", salts[1]), StringComparison.Ordinal));
        Assert.Contains(history, h => h.ClientHash.EndsWith("." + HashSegment("Gen2Pass2!", salts[2]), StringComparison.Ordinal));
        Assert.Contains(history, h => h.ClientHash.EndsWith("." + HashSegment("Gen3Pass3!", salts[3]), StringComparison.Ordinal));
    }

    // ── 账号冻结（④ 决策 3/6/7） ──────────────────────────────────────

    [Fact]
    public async Task Freeze_BlocksLogin_ThenUnfreeze_Restores()
    {
        var stub = CreateStub(out _);
        var (_, storeSalt) = await SeedAccountWithPasswordAsync(stub, "u-frz-1", "Secret123!", "13800000701");

        // 冻结（永久——无到期）
        await stub.Use<IFreezeService>().FreezeAsync("u-frz-1", "manual", null, null, ct: TestContext.Current.CancellationToken);
        Assert.True(await stub.Use<IFreezeStateProvider>().IsFrozenAsync("u-frz-1", ct: TestContext.Current.CancellationToken));

        // 冻结拦截新签发（Provider 认证路径——ACCOUNT_FROZEN 先于 hash 比对；用存储盐算 clientHash 保证语义真实）
        var provider = new PasswordAuthenticationProvider(stub, CreateProtector(), NullLogger<PasswordAuthenticationProvider>.Instance);
        var blocked = await provider.AuthenticateAsync(new ProviderAuthenticateContext(
            Identifier: "13800000701", ClientHash: ClientHash("Secret123!", Convert.FromHexString(storeSalt)), Salt: storeSalt), ct: TestContext.Current.CancellationToken);
        Assert.False(blocked.Success);
        Assert.Equal("ACCOUNT_FROZEN", blocked.FailReason);

        // 解冻 → 恢复（同盐验证——正密码可登录）
        await stub.Use<IFreezeService>().ReleaseAllFreezesAsync("u-frz-1", "admin-op", ct: TestContext.Current.CancellationToken);
        Assert.False(await stub.Use<IFreezeStateProvider>().IsFrozenAsync("u-frz-1", ct: TestContext.Current.CancellationToken));
        var restored = await provider.AuthenticateAsync(new ProviderAuthenticateContext(
            Identifier: "13800000701", ClientHash: ClientHash("Secret123!", Convert.FromHexString(storeSalt)), Salt: storeSalt), ct: TestContext.Current.CancellationToken);
        Assert.True(restored.Success);
    }

    [Fact]
    public async Task Freeze_WithFreezeEnd_AutoExpires()
    {
        var stub = CreateStub(out _);
        var (_, storeSalt) = await SeedAccountWithPasswordAsync(stub, "u-frz-2", "Secret123!", "13800000702");

        // 冻结 + 已过期到期时间 → 活跃判定立即 false（到期自动失效）
        // ⚠️ 用 -30h 而非 -1min：SQLite 内存库 DateTime 按本地时区存取（FreeSql SQLite 无时区列），
        //    UTC 值落库/回读会整体偏移 ±14h 内——-30h 余量保证任何时区下回读仍为过去（到期判定稳）。
        await stub.Use<IFreezeService>().FreezeAsync("u-frz-2", "manual", DateTime.UtcNow.AddHours(-30), null, ct: TestContext.Current.CancellationToken);
        Assert.False(await stub.Use<IFreezeStateProvider>().IsFrozenAsync("u-frz-2", ct: TestContext.Current.CancellationToken));

        // 到期后放行（用存储盐——正密码可登录）
        var provider = new PasswordAuthenticationProvider(stub, CreateProtector(), NullLogger<PasswordAuthenticationProvider>.Instance);
        var ok = await provider.AuthenticateAsync(new ProviderAuthenticateContext(
            Identifier: "13800000702", ClientHash: ClientHash("Secret123!", Convert.FromHexString(storeSalt)), Salt: storeSalt), ct: TestContext.Current.CancellationToken);
        Assert.True(ok.Success);
    }

    // ── 频控：IRateLimitCheck 锁定（②③ 决策 2/3） ─────────────────────

    [Fact]
    public async Task PasswordLoginService_RateLimited_AfterThreshold()
    {
        var stub = CreateStub(out _);
        var options = AuthenticationTestHost.CreateOptions();
        var service = new PasswordLoginService(
            stub,
            [new PasswordAuthenticationProvider(stub, CreateProtector(), NullLogger<PasswordAuthenticationProvider>.Instance)],
            Options.Create(options),
            CreateRateLimit(),
            NullLogger<PasswordLoginService>.Instance);

        // AC-05（B 档）：pwd:login 点检查固定 5 次/10min 对齐文档（镜像 PasswordResetService；Options 阈值不再生效）——
        // 前 5 次错密码消耗额度（Provider 失败 → DomainException，非频控失败），第 6 次 → TryAcquire 失败 → RateLimitedException
        var salt = NewSalt();
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<TKW.Framework.Domain.Exceptions.DomainException>(() =>
                service.LoginAsync(new PasswordLoginRequest("u-fl-1", ClientHash("wrong", Convert.FromHexString(salt)), salt), ct: TestContext.Current.CancellationToken));
        }

        // 第 6 次 → RATE_LIMITED + 真实剩余秒（锁定=限流，ADR 决策 2/3）
        var ex = await Assert.ThrowsAsync<TKW.Framework.Domain.Exceptions.RateLimitedException>(() =>
            service.LoginAsync(new PasswordLoginRequest("u-fl-1", ClientHash("wrong", Convert.FromHexString(salt)), salt), ct: TestContext.Current.CancellationToken));
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.InRange(ex.RetryAfterSeconds, 1, 600);   // pwd:login 窗口 10min
        Assert.Equal("pwd:login:u-fl-1", ex.Scope);
    }

    // ── AuthLoginAttempt Password 频控分支（B.9/ADR15 COUNT 模式，审计面） ────

    [Fact]
    public async Task IsRateLimited_PasswordSubject_CountsInWindow()
    {
        var stub = CreateStub(out _);
        var options = AuthenticationTestHost.CreateOptions();
        options.LoginProtection.PasswordPerMinutePerSubject = 3;
        var service = new AuthLoginAttemptService(stub, Options.Create(options), NullLogger<AuthLoginAttemptService>.Instance);
        var ds = stub.Use<AuthLoginAttemptEntityDataService>();

        // 前 2 次不触发（< 阈值 3）
        for (var i = 0; i < 2; i++)
        {
            await ds.CreateAsync(new AuthLoginAttemptEntity
            {
                UserIdentity = "u-fl-1",
                AuthType = AuthTypes.Password,
                IsSuccess = false,
                AttemptTime = DateTime.UtcNow,
            }, ct: TestContext.Current.CancellationToken);
        }
        Assert.False(await service.IsRateLimitedAsync("u-fl-1", AuthTypes.Password, ct: TestContext.Current.CancellationToken));

        // 第 3 次 ≥ 阈值 3 → 限流
        await ds.CreateAsync(new AuthLoginAttemptEntity
        {
            UserIdentity = "u-fl-1",
            AuthType = AuthTypes.Password,
            IsSuccess = false,
            AttemptTime = DateTime.UtcNow,
        }, ct: TestContext.Current.CancellationToken);
        Assert.True(await service.IsRateLimitedAsync("u-fl-1", AuthTypes.Password, ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task IsRateLimited_PasswordIp_SecondDimension()
    {
        // P0-NEW-2：双维度——单账号 60s 阈值内，同 IP 多账号 60min 命中 PasswordPerHourPerIp 也限流
        var stub = CreateStub(out _);
        var options = AuthenticationTestHost.CreateOptions();
        options.LoginProtection.PasswordPerMinutePerSubject = 100;   // 单账号维度放宽——隔离验证 IP 维度
        options.LoginProtection.PasswordPerHourPerIp = 2;
        var service = new AuthLoginAttemptService(stub, Options.Create(options), NullLogger<AuthLoginAttemptService>.Instance);
        var ds = stub.Use<AuthLoginAttemptEntityDataService>();

        // 同一 IP 1 条记录（模拟分布式爆破起始）——< 阈值 2 → 不限流
        await ds.CreateAsync(new AuthLoginAttemptEntity { UserIdentity = "u-a", IpAddress = "1.2.3.4", AuthType = AuthTypes.Password, IsSuccess = false, AttemptTime = DateTime.UtcNow }, ct: TestContext.Current.CancellationToken);
        Assert.False(await service.IsRateLimitedAsync("u-c", "1.2.3.4", AuthTypes.Password, ct: TestContext.Current.CancellationToken));

        // 第 2 条同 IP → IP 维度 ≥ 2 → 限流（即使单账号维度未命中——u-c 自身无记录）
        await ds.CreateAsync(new AuthLoginAttemptEntity { UserIdentity = "u-b", IpAddress = "1.2.3.4", AuthType = AuthTypes.Password, IsSuccess = false, AttemptTime = DateTime.UtcNow }, ct: TestContext.Current.CancellationToken);
        Assert.True(await service.IsRateLimitedAsync("u-c", "1.2.3.4", AuthTypes.Password, ct: TestContext.Current.CancellationToken));

        // IP 为 null → 退化单维度（不按 IP 限流——u-c 单账号 60s 内 0 条 → false）
        Assert.False(await service.IsRateLimitedAsync("u-c", null, AuthTypes.Password, ct: TestContext.Current.CancellationToken));
    }

    // ── 找回：SMS 统一完成（P1-NEW-1——clientHash 语义） ───────────────

    /// <summary>P1-NEW-1：SMS 找回统一完成——验证码校验通过 → 设新密码（SecurePassword clientHash）+ TokenVersion++。</summary>
    [Fact]
    public async Task CompleteResetSms_ValidCode_SetsNewPassword()
    {
        var stub = CreateStub(out _, register: (services, user) =>
        {
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
            services.AddSingleton<IAuthAccountService>(CreateAuthAccountService(user));
            services.AddSingleton<ISmsVerificationService>(new FakeSmsVerificationService(verifyResult: true));
        });
        await SeedAccountAsync(stub, "u-sms-reset", "13800000501");
        var service = new PasswordResetService(stub, stub.ServiceProvider!, CreateRateLimit(), Options.Create(new AuthCenterOptions()), NullLogger<PasswordResetService>.Instance);

        var newSalt = NewSalt();
        await service.CompleteResetSmsAsync("u-sms-reset", "13800000501", "123456",
            ClientHash("NewSecret456!", Convert.FromHexString(newSalt)), newSalt, ct: TestContext.Current.CancellationToken);

        var reloaded = await stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-sms-reset", ct: TestContext.Current.CancellationToken);
        var factor = await GetPasswordFactorAsync(stub, "u-sms-reset");
        Assert.False(string.IsNullOrEmpty(factor!.SecretHash));   // protected blob 落库（Password 因子行）
        Assert.Equal(1, reloaded!.TokenVersion);                       // TokenVersion++
    }

    /// <summary>P1-NEW-1：SMS 找回完成——验证码校验失败 → 抛 SMS_CODE_MISMATCH，不改写。</summary>
    [Fact]
    public async Task CompleteResetSms_InvalidCode_Throws_NoWrite()
    {
        var stub = CreateStub(out _, register: (services, user) =>
        {
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
            services.AddSingleton<IAuthAccountService>(CreateAuthAccountService(user));
            services.AddSingleton<ISmsVerificationService>(new FakeSmsVerificationService(verifyResult: false));
        });
        await SeedAccountAsync(stub, "u-sms-reset2", "13800000502");
        var service = new PasswordResetService(stub, stub.ServiceProvider!, CreateRateLimit(), Options.Create(new AuthCenterOptions()), NullLogger<PasswordResetService>.Instance);

        var newSalt = NewSalt();
        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => service.CompleteResetSmsAsync(
            "u-sms-reset2", "13800000502", "000000",
            ClientHash("NewSecret456!", Convert.FromHexString(newSalt)), newSalt, ct: TestContext.Current.CancellationToken));
        Assert.Equal("SMS_CODE_MISMATCH", ex.Message);
        var reloaded = await stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-sms-reset2", ct: TestContext.Current.CancellationToken);
        Assert.Null(await GetPasswordFactorAsync(stub, "u-sms-reset2"));   // 未改写
        Assert.Equal(0, reloaded!.TokenVersion);
    }

    /// <summary>P0-NEW-1 安全回归哨兵：重置码生成须加密安全路径（RandomNumberGenerator——弃 new Random 可预测种子）。</summary>
    [Fact]
    public void GenerateResetCode_IsCryptographicallyRandom()
    {
        var method = typeof(PasswordResetService).GetMethod("GenerateResetCode", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);

        // 100 个 8 位码——全唯一 + 数字格式（熵面哨兵：弱 RNG 亦大概率唯一，但标识生成器运行；源码审计保证 GetInt32 路径）
        var codes = Enumerable.Range(0, 100).Select(_ => (string)method!.Invoke(null, null)!).ToList();
        Assert.All(codes, c => Assert.Matches(@"^\d{8}$", c));
        Assert.Equal(100, codes.Distinct().Count());
    }

    // ── Email 找回（B.10/B.11 可空依赖降级） ───────────────────────────

    [Fact]
    public async Task EmailReset_NoEmailSender_ReturnsNotConfigured()
    {
        var stub = CreateStub(out _);
        await SeedAccountAsync(stub, "u-res-1", "13800000401");
        var service = new PasswordResetService(stub, stub.ServiceProvider!, CreateRateLimit(), Options.Create(new AuthCenterOptions()), NullLogger<PasswordResetService>.Instance);

        var result = await service.InitiateEmailResetAsync("u-res-1", ct: TestContext.Current.CancellationToken);

        Assert.Equal("EMAIL_SENDER_NOT_CONFIGURED", result);
    }

    [Fact]
    public async Task EmailReset_NoEmailBound_ReturnsNotBound()
    {
        // 密码找回门面依赖 IAuthAccountQueryService（接口——经 stub 注册，C1 懒加载解析）
        var stub = CreateStub(out _, register: (services, user) =>
        {
            services.AddSingleton<TKWF.Ext.Emailing.IEmailSender>(new FakeEmailSender());
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
        });
        await SeedAccountAsync(stub, "u-res-2", "13800000402");
        // 无 UserProfile（未绑定邮箱）
        var service = new PasswordResetService(stub, stub.ServiceProvider!, CreateRateLimit(), Options.Create(new AuthCenterOptions()), NullLogger<PasswordResetService>.Instance);

        var result = await service.InitiateEmailResetAsync("u-res-2", ct: TestContext.Current.CancellationToken);

        Assert.Equal("EMAIL_NOT_BOUND", result);
    }

    // ── v0.9.1 Email 找回 6 项裁定（①模板 Options ③TTL 配置化 ④冻结互斥 ⑤独立频控） ──────────────────

    /// <summary>v0.9.1 裁定①③：Email 模板 + TTL 走 PasswordPolicyOptions——Subject/Body 占位符替换 + 有效期配置化落库。</summary>
    [Fact]
    public async Task EmailReset_CustomTemplateAndTtl_FromOptions()
    {
        var stub = CreateStub(out _, register: (services, user) =>
        {
            services.AddSingleton<TKWF.Ext.Emailing.IEmailSender>(new FakeEmailSender());
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
        });
        await SeedAccountAsync(stub, "u-res-tpl", "13800000403");
        await stub.Use<UserProfileEntityDataService>().CreateOrUpdateAsync(new UserProfileEntity { UId = "u-res-tpl", Email = "tpl@test.dev" }, ct: TestContext.Current.CancellationToken);

        var options = new AuthCenterOptions();
        options.PasswordPolicy.ResetCodeValidityMinutes = 15;                    // ③ TTL 配置化
        options.PasswordPolicy.ResetEmailSubjectTemplate = "验证码 {code}";      // ① 模板 Options
        options.PasswordPolicy.ResetEmailBodyTemplate = "码：{code}，{expiresInMinutes} 分钟内有效";
        var service = new PasswordResetService(stub, stub.ServiceProvider!, CreateRateLimit(), Options.Create(options), NullLogger<PasswordResetService>.Instance);

        var result = await service.InitiateEmailResetAsync("u-res-tpl", ct: TestContext.Current.CancellationToken);

        Assert.Equal("EMAIL_RESET_CODE_SENT", result);
        var msg = FakeEmailSender.LastMessage!;
        Assert.NotNull(msg);
        Assert.Equal("tpl@test.dev", msg.To);
        var code = System.Text.RegularExpressions.Regex.Match(msg.Body!, @"(\d{8})").Groups[1].Value;
        Assert.Contains(code, msg.Subject);                       // ① Subject 模板 {code} 替换
        Assert.Contains(code, msg.Body);                          // ① Body 模板 {code} 替换
        Assert.Contains("15 分钟内有效", msg.Body);               // ③ 占位符 {expiresInMinutes} 替换 = Options TTL
        // ③ 落库 ExpireAt 按配置 TTL（15min）——用同表 CreateTime 抵消 SQLite DateTime 本地化 +8h 偏移
        //（ExpireAt 与 CreateTime 同为 UtcNow 落库、同偏移；差值 = 精确 TTL）
        var record = await stub.Use<PasswordResetCodeEntityDataService>().GetLastUnconsumedAsync("u-res-tpl", "email", ct: TestContext.Current.CancellationToken);
        Assert.NotNull(record);
        var ttl = record!.ExpireAt - record.CreateTime;
        Assert.True(ttl > TimeSpan.FromMinutes(14) && ttl <= TimeSpan.FromMinutes(16),
            $"ExpireAt 应按配置 TTL=15min 落库（相对 CreateTime），实际差值 {ttl.TotalMinutes:F1} min");
    }

    /// <summary>v0.9.1 裁定④：冻结账号禁止自助找回（InitiateEmailResetAsync 抛 ACCOUNT_FROZEN——fail-closed）。</summary>
    [Fact]
    public async Task EmailReset_FrozenAccount_ThrowsFrozen()
    {
        var stub = CreateStub(out _, register: (services, user) =>
        {
            services.AddSingleton<TKWF.Ext.Emailing.IEmailSender>(new FakeEmailSender());
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
        });
        await SeedAccountAsync(stub, "u-res-frz", "13800000404");
        await stub.Use<IFreezeService>().FreezeAsync("u-res-frz", "manual", null, null, ct: TestContext.Current.CancellationToken);   // 永久冻结
        var service = new PasswordResetService(stub, stub.ServiceProvider!, CreateRateLimit(), Options.Create(new AuthCenterOptions()), NullLogger<PasswordResetService>.Instance);

        var ex = await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(
            () => service.InitiateEmailResetAsync("u-res-frz", ct: TestContext.Current.CancellationToken));
        Assert.Equal("ACCOUNT_FROZEN", ex.Message);
    }

    /// <summary>v0.9.1 裁定④：冻结账号禁止完成找回（CompleteResetWithCodeAsync 抛 ACCOUNT_FROZEN）。</summary>
    [Fact]
    public async Task CompleteReset_FrozenAccount_ThrowsFrozen()
    {
        var stub = CreateStub(out _, register: (services, user) =>
        {
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
            services.AddSingleton<IAuthAccountService>(CreateAuthAccountService(user));
        });
        await SeedAccountAsync(stub, "u-res-frz2", "13800000405");
        await stub.Use<IFreezeService>().FreezeAsync("u-res-frz2", "manual", DateTime.UtcNow.AddHours(1), null, ct: TestContext.Current.CancellationToken);   // 临时冻结
        var service = new PasswordResetService(stub, stub.ServiceProvider!, CreateRateLimit(), Options.Create(new AuthCenterOptions()), NullLogger<PasswordResetService>.Instance);

        var newSalt = NewSalt();
        var ex = await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(
            () => service.CompleteResetWithCodeAsync("u-res-frz2", "12345678", ClientHash("NewSecret456!", Convert.FromHexString(newSalt)), newSalt, ct: TestContext.Current.CancellationToken));
        Assert.Equal("ACCOUNT_FROZEN", ex.Message);
    }

    /// <summary>v0.9.1 裁定⑤：Email 发起独立频控（pwd:reset-email:{uid} 重发间隔窗口——60s 内二次发起阻断）。</summary>
    [Fact]
    public async Task EmailReset_ResendWindow_ThrowsRateLimited()
    {
        var stub = CreateStub(out _, register: (services, user) =>
        {
            services.AddSingleton<TKWF.Ext.Emailing.IEmailSender>(new FakeEmailSender());
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
        });
        await SeedAccountAsync(stub, "u-res-rl", "13800000406");
        await stub.Use<UserProfileEntityDataService>().CreateOrUpdateAsync(new UserProfileEntity { UId = "u-res-rl", Email = "rl@test.dev" }, ct: TestContext.Current.CancellationToken);

        var service = new PasswordResetService(stub, stub.ServiceProvider!, CreateRateLimit(), Options.Create(new AuthCenterOptions()), NullLogger<PasswordResetService>.Instance);

        var first = await service.InitiateEmailResetAsync("u-res-rl", ct: TestContext.Current.CancellationToken);
        Assert.Equal("EMAIL_RESET_CODE_SENT", first);

        // 60s 重发间隔窗口内二次发起 → RateLimitedException（D-001 口径：429 RATE_LIMITED + 真实剩余秒，
        // Scope = 三桶中失败键 pwd:reset-email:{uid}——不干扰 pwd:reset:{id} 统一频控）
        var ex = await Assert.ThrowsAsync<TKW.Framework.Domain.Exceptions.RateLimitedException>(
            () => service.InitiateEmailResetAsync("u-res-rl", ct: TestContext.Current.CancellationToken));
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal("pwd:reset-email:u-res-rl", ex.Scope);
        // 仅已满（阻断）桶计入：首轮发送后 hour/day 各仅 1 次（5/20 上限 = 未满）→ 只计已满的 resend 桶（60s 窗口）。
        // 上界 60 证伪旧「三桶 GetRetryAfter 全取最大」行为（未满 day 桶亦非零 → 旧行为会返回 ≈86400）。
        Assert.InRange(ex.RetryAfterSeconds, 1, 60);
    }

    /// <summary>H-1 回归：hour 桶已满、day 桶未满（但桶内有 1 次历史计数）→ 只计已满桶，
    /// 不把未满 day 桶的 GetRetryAfter（≈86400s）计为阻断等待。</summary>
    [Fact]
    public async Task EmailReset_HourBucketFull_DayBucketNotFull_CountsOnlyFullBuckets()
    {
        var stub = CreateStub(out _, register: (services, user) =>
        {
            services.AddSingleton<TKWF.Ext.Emailing.IEmailSender>(new FakeEmailSender());
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
        });
        await SeedAccountAsync(stub, "u-res-full", "13800000407");
        await stub.Use<UserProfileEntityDataService>().CreateOrUpdateAsync(new UserProfileEntity { UId = "u-res-full", Email = "full@test.dev" }, ct: TestContext.Current.CancellationToken);

        // 直填频控状态（确定性构造）：hour 桶打满 5/5（阻断）+ day 桶仅 1/20（未满但有历史计数——
        // 旧实现「三桶 GetRetryAfter 取最大」会误把 day 桶 ≈86400s 计入）。
        var rateLimit = new MemoryRateLimitCheck();
        for (var i = 0; i < 5; i++)
            Assert.True(rateLimit.TryAcquire("pwd:reset-email-hour:u-res-full", 5, TimeSpan.FromHours(1), out _));
        Assert.True(rateLimit.TryAcquire("pwd:reset-email-day:u-res-full", 20, TimeSpan.FromHours(24), out _));

        var service = new PasswordResetService(stub, stub.ServiceProvider!, rateLimit, Options.Create(new AuthCenterOptions()), NullLogger<PasswordResetService>.Instance);

        var ex = await Assert.ThrowsAsync<TKW.Framework.Domain.Exceptions.RateLimitedException>(
            () => service.InitiateEmailResetAsync("u-res-full", ct: TestContext.Current.CancellationToken));
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal("pwd:reset-email-hour:u-res-full", ex.Scope);           // Scope = 触发失败的桶
        Assert.InRange(ex.RetryAfterSeconds, 1, 3600);                      // 上界 3600 证伪未满 day 桶 ≈86400 被计入
    }

    /// <summary>D-001 #9：SMS 找回发起统一频控 pwd:reset:{identifier}（5 次/10min）——
    /// 第 6 次抛 RateLimitedException（429 RATE_LIMITED + 真实剩余秒 + Scope=频控 key）。</summary>
    [Fact]
    public async Task SmsReset_SixthInitiate_ThrowsRateLimited()
    {
        var stub = CreateStub(out _, register: (services, user) =>
        {
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
            services.AddSingleton<ISmsVerificationService>(new FakeSmsVerificationService(verifyResult: true));
        });
        await SeedAccountAsync(stub, "u-sms-rl", "13800000601");
        var service = new PasswordResetService(stub, stub.ServiceProvider!, CreateRateLimit(), Options.Create(new AuthCenterOptions()), NullLogger<PasswordResetService>.Instance);

        for (var i = 0; i < 5; i++)
        {
            var sent = await service.InitiateSmsResetAsync("u-sms-rl", ct: TestContext.Current.CancellationToken);
            Assert.Equal("SMS_RESET_CODE_SENT", sent);
        }

        var ex = await Assert.ThrowsAsync<TKW.Framework.Domain.Exceptions.RateLimitedException>(
            () => service.InitiateSmsResetAsync("u-sms-rl", ct: TestContext.Current.CancellationToken));
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal("pwd:reset:u-sms-rl", ex.Scope);
        Assert.InRange(ex.RetryAfterSeconds, 1, 600);   // pwd:reset 窗口 10min
    }

    // ── UserProfile 档案读写（T3） ────────────────────────────────────

    [Fact]
    public async Task UserProfile_CreateOrUpdate_UpsertByIdentity()
    {
        var stub = CreateStub(out _);
        await SeedAccountAsync(stub, "u-up-1", "13800000301");
        var ds = stub.Use<UserProfileEntityDataService>();

        // 首次创建
        var created = await ds.CreateOrUpdateAsync(new UserProfileEntity { UId = "u-up-1", Nickname = "初名" }, ct: TestContext.Current.CancellationToken);
        Assert.Equal("初名", created.Nickname);

        // 二次 upsert（更新）
        await ds.CreateOrUpdateAsync(new UserProfileEntity { UId = "u-up-1", Nickname = "改名", Email = "a@b.c" }, ct: TestContext.Current.CancellationToken);
        var reloaded = await ds.GetByUIdAsync("u-up-1", ct: TestContext.Current.CancellationToken);
        Assert.Equal("改名", reloaded!.Nickname);
        Assert.Equal("a@b.c", reloaded.Email);
    }

    // ── 测试桩 ───────────────────────────────────────────────────────

    private static StubDomainUser CreateStub(
        out IFreeSql fsql,
        Action<IServiceCollection, StubDomainUser>? register = null,
        AuthCenterOptions? authOptions = null)
    {
        fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var effectiveAuthOptions = authOptions ?? AuthenticationTestHost.CreateOptions();
        return AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
        {
            services.AddSingleton<IAuthFactorService>(new AuthFactorService(
                user, Options.Create(new SecurityLoggingOptions()), NullLogger<AuthFactorService>.Instance));
            services.AddSingleton<IFreezeService>(new FreezeService(user, Options.Create(new SecurityLoggingOptions()), NullLogger<FreezeService>.Instance));
            services.AddSingleton<IFreezeStateProvider>(new FreezeStateProvider(user));
            services.AddSingleton<IAuthAccountService>(new AuthAccountService(
                user,
                Options.Create(new DomainOptions()),
                Options.Create(effectiveAuthOptions),
                CreateProtector()));
            // v0.26.0 WP-C：B-014 过渡写路径（SetPasswordAsync/ChangePasswordAsync）委托 ICredentialWriteCore
            services.AddSingleton<IAccountCredentialService>(sp => new AccountCredentialService(
                user,
                Options.Create(new DomainOptions()),
                Options.Create(effectiveAuthOptions),
                CreateProtector(),
                sp,
                NullLogger<AccountCredentialService>.Instance));
            services.AddSingleton<ICredentialWriteCore>(sp => (ICredentialWriteCore)sp.GetRequiredService<IAccountCredentialService>());
            register?.Invoke(services, user);
        });
    }

    private sealed class FakeEmailSender : TKWF.Ext.Emailing.IEmailSender
    {
        /// <summary>最后发送的消息（v0.9.1 模板/TTL 断言用——单测试线程内捕获）。</summary>
        public static TKWF.Ext.Emailing.EmailMessage? LastMessage { get; private set; }

        public Task SendAsync(TKWF.Ext.Emailing.EmailMessage message, System.Threading.CancellationToken ct = default)
        {
            LastMessage = message;
            return Task.CompletedTask;
        }
    }

    /// <summary>Fake ISmsVerificationService（P1-NEW-1 测试桩——verify 结果可配置；SendCode 直成功）。</summary>
    private sealed class FakeSmsVerificationService : ISmsVerificationService
    {
        private readonly bool _verifyResult;
        public FakeSmsVerificationService(bool verifyResult) => _verifyResult = verifyResult;

        public Task SendCodeAsync(SendSmsCodeRequest request, System.Threading.CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<SmsVerifyResponse> VerifyCodeAsync(SmsVerifyRequest request, System.Threading.CancellationToken ct = default)
            => Task.FromResult(new SmsVerifyResponse(_verifyResult));
    }
}
