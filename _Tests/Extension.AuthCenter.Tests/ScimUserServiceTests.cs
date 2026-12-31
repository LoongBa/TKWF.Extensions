using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.SecurityLog;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// WP-D 测试共享设施（生产路径 AddConstructibleService + 真实 DomainUser/BindScope）
// ─────────────────────────────────────────────────────────────────────────────

internal sealed class WpdFakeSecurityLogSink : ISecurityLogSink
{
    public List<SecurityLogEntry> Entries { get; } = [];

    public Task SaveAsync(SecurityLogEntry entry, CancellationToken ct = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

internal sealed class WpdFakePermissionChecker : IPermissionChecker
{
    public HashSet<string> Granted { get; } = new(StringComparer.Ordinal);

    public bool DefaultGrant { get; set; }

    public bool Throw { get; set; }

    public Task<bool> IsGrantedAsync(string permissionName)
    {
        if (Throw) throw new InvalidOperationException("permission checker failure");
        return Task.FromResult(DefaultGrant || Granted.Contains(permissionName));
    }

    public Task<Dictionary<string, bool>> IsGrantedAsync(params string[] permissionNames)
    {
        if (Throw) throw new InvalidOperationException("permission checker failure");
        return Task.FromResult(permissionNames.ToDictionary(n => n, n => DefaultGrant || Granted.Contains(n), StringComparer.Ordinal));
    }
}

/// <summary>测试用 Availability 标记（非守卫投影；仅 withAuditWriter=true 时注册）。</summary>
internal sealed class WpdBusinessAuditWriterAvailability : IBusinessAuditWriterAvailability
{
}

internal sealed class WpdFakeBusinessAuditWriter : IBusinessAuditWriter
{
    public List<BusinessAuditEntry> Entries { get; } = [];

    public bool Throw { get; set; }

    /// <summary>仅指定第 N 次 SaveStrictAsync 抛错（用于 pre/post 审计两阶段语义测试；0 = 不启用）。</summary>
    public int FailOnCallNumber { get; set; }

    private int _strictCalls;

    public Task SaveAsync(BusinessAuditEntry entry, CancellationToken ct = default)
    {
        if (Throw) throw new InvalidOperationException("business audit write failure");
        Entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task SaveBatchAsync(IReadOnlyList<BusinessAuditEntry> entries, CancellationToken ct = default)
    {
        if (Throw) throw new InvalidOperationException("business audit write failure");
        Entries.AddRange(entries);
        return Task.CompletedTask;
    }

    public Task SaveStrictAsync(BusinessAuditEntry entry, CancellationToken ct = default)
    {
        _strictCalls++;
        if (Throw || (FailOnCallNumber > 0 && _strictCalls == FailOnCallNumber))
            throw new InvalidOperationException("business audit write failure");
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

internal sealed class WpdFakeAccountCredentialService(IDomainUser user, ICredentialProtector protector) : IAccountCredentialService
{
    public List<RestorePasswordHashRequest> RestoreRequests { get; } = [];

    public Task<CredentialWriteResult> SetPasswordAsync(SetPasswordRequest request, CancellationToken ct = default)
        => Task.FromResult(new CredentialWriteResult(false, "NOT_SUPPORTED"));

    public Task<CredentialWriteResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default)
        => Task.FromResult(new CredentialWriteResult(false, "NOT_SUPPORTED"));

    public async Task<CredentialWriteResult> RestorePasswordHashAsync(RestorePasswordHashRequest request, CancellationToken ct = default)
    {
        RestoreRequests.Add(request);
        if (request.Source is not (AuthFactorSources.Migration or AuthFactorSources.Provisioning))
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.InvalidSource);
        if (!IsValidAssembledHash(request.AssembledHash))
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.PasswordHashFormatInvalid);

        var blob = protector.Protect(Encoding.UTF8.GetBytes(request.AssembledHash));
        var factors = user.Use<IAuthFactorService>();
        var list = await factors.ListByUIdAsync(request.Uid, ct);
        var existing = list.FirstOrDefault(f => f.FactorType == (int)AuthFactorTypes.Password);
        if (existing is null)
        {
            await factors.BindAsync(request.Uid, AuthFactorTypes.Password, request.Uid, blob,
                request.MustChangePassword, request.Source, ct);
            if (request.MustChangePassword)
                await user.Use<IAuthAccountService>().IncrementTokenVersionAsync(request.Uid, ct);
        }
        else
        {
            var entityDs = user.Use<AuthFactorEntityDataService>();
            var entity = await entityDs.EntityGetAsync(f => f.Id == existing.Id, ct)
                ?? throw new InvalidOperationException("password factor missing");
            entity.SecretHash = blob;
            entity.MustChange = request.MustChangePassword;
            entity.SecretUpdatedAt = DateTime.UtcNow;
            entity.UpdateTime = DateTime.UtcNow;
            await entityDs.EntityUpdateAsync(entity, ct);
            if (request.MustChangePassword)
                await user.Use<IAuthAccountService>().IncrementTokenVersionAsync(request.Uid, ct);
        }

        await user.Use<PasswordHistoryEntityDataService>().CreateAsync(new PasswordHistoryEntity
        {
            UId = request.Uid,
            ClientHash = request.AssembledHash,
            CreateTime = DateTime.UtcNow,
        }, ct);
        return new CredentialWriteResult(true, null);
    }

    private static bool IsValidAssembledHash(string? assembled)
    {
        if (string.IsNullOrWhiteSpace(assembled)) return false;
        var parts = assembled.Split('.', 3);
        if (parts.Length != 3) return false;
        if (!int.TryParse(parts[0], out var iterations) || iterations < 100_000 || iterations > 5_000_000) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[1]);
            if (salt.Length is not (16 or 32)) return false;
            var hash = Convert.FromBase64String(parts[2]);
            return hash.Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

internal sealed class WpdTestHost : IDisposable
{
    public required IFreeSql Fsql { get; init; }
    public required ServiceProvider Provider { get; init; }
    public required DomainUser<TestUserInfo> User { get; init; }
    public required AuthCenterOptions AuthOptions { get; init; }
    public required WpdFakeSecurityLogSink SecurityLog { get; init; }
    public required WpdFakePermissionChecker Permissions { get; init; }
    public WpdFakeBusinessAuditWriter? Audit { get; init; }
    public required WpdFakeAccountCredentialService Credential { get; init; }
    public required IRateLimitCheck RateLimit { get; init; }

    public static WpdTestHost Create(
        Action<AuthCenterOptions>? configure = null,
        bool withAuditWriter = true,
        bool withTransactionManager = true,
        string actorUid = "admin-1",
        Action<IServiceCollection>? register = null)
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<OAuthClientEntity>();
        fsql.CodeFirst.SyncStructure<OAuthAuthorizationCodeEntity>();
        fsql.CodeFirst.SyncStructure<OAuthRefreshTokenEntity>();
        fsql.CodeFirst.SyncStructure<OAuthSessionEntity>();

        var authOptions = new AuthCenterOptions { Issuer = "https://auth.example.com/auth" };
        configure?.Invoke(authOptions);
        var domainOptions = new DomainOptions();
        var securityLog = new WpdFakeSecurityLogSink();
        var permissions = new WpdFakePermissionChecker();
        var audit = withAuditWriter ? new WpdFakeBusinessAuditWriter() : null;
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo(actorUid, "wp-d") };
        var protector = new FakeCredentialProtector();
        var credential = new WpdFakeAccountCredentialService(user, protector);
        var rateLimit = new MemoryRateLimitCheck();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        AuthenticationTestHost.RegisterEntityDacs(services);
        services.AddSingleton(typeof(IEntityDAC<OAuthClientEntity>), typeof(FreeSqlEntityDAC<OAuthClientEntity>));
        services.AddSingleton(typeof(IEntityDAC<OAuthAuthorizationCodeEntity>), typeof(FreeSqlEntityDAC<OAuthAuthorizationCodeEntity>));
        services.AddSingleton(typeof(IEntityDAC<OAuthRefreshTokenEntity>), typeof(FreeSqlEntityDAC<OAuthRefreshTokenEntity>));
        services.AddSingleton(typeof(IEntityDAC<OAuthSessionEntity>), typeof(FreeSqlEntityDAC<OAuthSessionEntity>));
        services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(authOptions));
        services.AddSingleton<IOptions<DomainOptions>>(Options.Create(domainOptions));
        services.AddSingleton<IOptions<SecurityLoggingOptions>>(Options.Create(new SecurityLoggingOptions { Enabled = false }));
        services.AddSingleton<IOptions<AuthCenterEndpointOptions>>(Options.Create(new AuthCenterEndpointOptions()));
        services.AddSingleton<ICredentialProtector>(protector);
        services.AddSingleton<ISigningKeyRing>(_ => TestSigningKeyRing.CreateDev());
        services.AddSingleton<ITokenBlacklistCache>(_ => new MemoryTokenBlacklistCache(new MemoryCache(new MemoryCacheOptions())));
        services.AddSingleton<IRateLimitCheck>(rateLimit);
        services.AddSingleton<ISecurityLogSink>(securityLog);
        services.AddSingleton<IPermissionChecker>(permissions);
        services.AddSingleton<IAccountCredentialService>(credential);
        if (audit is not null)
        {
            services.AddSingleton<IBusinessAuditWriter>(audit);
            // v0.11.0：IBusinessAuditWriter : IDomainService 守卫工厂——可用性经非守卫投影 marker 判定
            services.AddSingleton<IBusinessAuditWriterAvailability, WpdBusinessAuditWriterAvailability>();
        }
        if (withTransactionManager)
        {
            services.AddSingleton<ITransactionManager>(sp => new FreeSqlTransactionManager(
                sp.GetRequiredService<UnitOfWorkManager>(),
                sp.GetRequiredService<DomainScopeConcurrencyGuard>()));
        }

        services.AddConstructibleService<IAuthAccountService, AuthAccountService>();
        services.AddConstructibleService<IAuthAccountQueryService, AuthAccountQueryService>();
        services.AddConstructibleService<IAuthFactorService, AuthFactorService>();
        services.AddConstructibleService<IAccountProvisioningService, AccountProvisioningService>();
        services.AddConstructibleService<IFreezeService, FreezeService>();
        services.AddConstructibleService<IFreezeStateProvider, FreezeStateProvider>();
        services.AddConstructibleService<ITokenService, TokenService>();
        services.AddConstructibleService<IAuthCenterOAuthClientRegistry, OAuthClientRegistryAdapter>();
        services.AddConstructibleService<IAuthCenterOAuthSessionStore, OAuthSessionStoreAdapter>();
        services.AddConstructibleService<IAuthCenterOAuthRefreshTokenStore, OAuthRefreshTokenStoreAdapter>();
        services.AddConstructibleService<IAuthCenterOAuthTokenStateInspector, OAuthTokenStateAdapter>();
        services.AddConstructibleService<IAuthCenterScimProtocolService, AuthCenterScimProtocolService>();
        services.AddConstructibleService<IScimUserService, ScimUserService>();
        services.AddConstructibleService<IAccountMigrationService, AccountMigrationService>();
        register?.Invoke(services);

        var provider = services.BuildServiceProvider();
        DomainUser<TestUserInfo>.BindScope(provider);
        AuthenticationTestHost.MarkAuthenticated(user);

        return new WpdTestHost
        {
            Fsql = fsql,
            Provider = provider,
            User = user,
            AuthOptions = authOptions,
            SecurityLog = securityLog,
            Permissions = permissions,
            Audit = audit,
            Credential = credential,
            RateLimit = rateLimit,
        };
    }

    public void Dispose()
    {
        DomainUser<TestUserInfo>.UnBindScope();
        Provider.Dispose();
        Fsql.Dispose();
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// SCIM 领域/端点语义测试（v0.27.0 WP-D §6.1）
// ─────────────────────────────────────────────────────────────────────────────

public class ScimUserServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string ClientId = "scim-client";
    private const string Secret = "s3cret-value";
    private static string Token => $"{ClientId}:{Secret}";

    private static WpdTestHost CreateHost(Action<ScimOptions>? configureScim = null, bool withAuditWriter = true)
        => WpdTestHost.Create(o =>
        {
            o.Scim.AllowedClientIds = [ClientId];
            configureScim?.Invoke(o.Scim);
        }, withAuditWriter: withAuditWriter);

    private static async Task SeedClientAsync(
        WpdTestHost host, string clientId = ClientId, string secret = Secret,
        string[]? scopes = null, int clientType = 1, bool isEnabled = true, string? secretHashOverride = null)
    {
        await host.User.Use<OAuthClientEntityDataService>().EntityCreateAsync(new OAuthClientEntity
        {
            ClientId = clientId,
            ClientType = clientType,
            SecretHash = clientType == 1 ? (secretHashOverride ?? OAuthClientSecretHasher.Hash(secret)) : null,
            AuthMethods = clientType == 1 ? "[\"client_secret_post\"]" : "[\"none\"]",
            RedirectUris = "[]",
            PostLogoutRedirectUris = "[]",
            GrantTypes = "[]",
            Scopes = JsonSerializer.Serialize(scopes ?? ["scim"]),
            Audiences = "[]",
            RequirePkce = true,
            Trusted = false,
            IsEnabled = isEnabled,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, Ct);
    }

    [Fact]
    public async Task Create_Get_List_Filter_Pagination_MapsUserAndWhitelistsProjection()
    {
        using var host = CreateHost(s => { s.MaxPageSize = 2; s.DefaultPageSize = 1; });
        await SeedClientAsync(host);
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();

        const string body = """
        {"schemas":["urn:ietf:params:scim:schemas:core:2.0:User"],"userName":"alice@contoso.onmicrosoft.com","active":true,"externalId":"ext-1","name":{"displayName":"Alice"},"emails":[{"type":"work","value":"alice@example.com"}],"phoneNumbers":[{"primary":true,"value":"138-0000-1001"}]}
        """;
        var created = await protocol.CreateUserAsync(Token, body, "203.0.113.7", Ct);

        Assert.Equal(201, created.StatusCode);
        Assert.NotNull(created.Headers);
        Assert.Contains("/scim/v2/Users/", created.Headers!["Location"]);
        using (var doc = JsonDocument.Parse(created.Body!))
        {
            var root = doc.RootElement;
            Assert.Equal("alice@contoso.onmicrosoft.com", root.GetProperty("id").GetString());
            Assert.Equal("alice@contoso.onmicrosoft.com", root.GetProperty("userName").GetString());
            Assert.Equal("ext-1", root.GetProperty("externalId").GetString());
            Assert.True(root.GetProperty("active").GetBoolean());
            Assert.Equal("Alice", root.GetProperty("name").GetProperty("displayName").GetString());
            Assert.Equal("alice@example.com", root.GetProperty("emails")[0].GetProperty("value").GetString());
            Assert.Equal("13800001001", root.GetProperty("phoneNumbers")[0].GetProperty("value").GetString());
            Assert.Equal("User", root.GetProperty("meta").GetProperty("resourceType").GetString());
        }
        Assert.DoesNotContain("secretHash", created.Body!);
        Assert.DoesNotContain("tokenVersion", created.Body!);

        var account = await host.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("alice@contoso.onmicrosoft.com", Ct);
        Assert.NotNull(account);
        var profile = await host.User.Use<UserProfileEntityDataService>().GetByUIdAsync(account!.UId, Ct);
        Assert.Equal("Alice", profile!.Nickname);
        Assert.Equal("alice@example.com", profile.Email);
        Assert.Equal("ext-1", profile.ScimExternalId);
        Assert.Contains(host.SecurityLog.Entries, e => e.EventType == SecurityLogEventTypes.Provision && e.UserName == account.UId);
        Assert.Contains(host.Audit!.Entries, e => e.ActionType == AuditActionType.Created && e.Summary == "scim-provision");

        var got = await protocol.GetUserAsync(Token, "alice@contoso.onmicrosoft.com", "203.0.113.7", Ct);
        Assert.Equal(200, got.StatusCode);
        Assert.Contains("alice@example.com", got.Body!);

        var byUser = await protocol.ListUsersAsync(Token, "userName eq \"alice@contoso.onmicrosoft.com\"", "1", "10", "203.0.113.7", Ct);
        Assert.Equal(200, byUser.StatusCode);
        using (var d = JsonDocument.Parse(byUser.Body!))
        {
            Assert.Equal(1, d.RootElement.GetProperty("totalResults").GetInt32());
            Assert.Equal(1, d.RootElement.GetProperty("itemsPerPage").GetInt32());
        }

        var byExternal = await protocol.ListUsersAsync(Token, "externalId eq \"ext-1\"", null, null, "203.0.113.7", Ct);
        using (var d = JsonDocument.Parse(byExternal.Body!))
            Assert.Equal(1, d.RootElement.GetProperty("totalResults").GetInt32());

        var badFilter = await protocol.ListUsersAsync(Token, "userName co \"a\"", null, null, "203.0.113.7", Ct);
        Assert.Equal(400, badFilter.StatusCode);
        Assert.Contains("invalidFilter", badFilter.Body!);

        var badStart = await protocol.ListUsersAsync(Token, null, "0", null, "203.0.113.7", Ct);
        Assert.Equal(400, badStart.StatusCode);
        Assert.Contains("invalidValue", badStart.Body!);

        var badCount = await protocol.ListUsersAsync(Token, null, null, "-1", "203.0.113.7", Ct);
        Assert.Equal(400, badCount.StatusCode);

        var zero = await protocol.ListUsersAsync(Token, null, "1", "0", "203.0.113.7", Ct);
        using (var d = JsonDocument.Parse(zero.Body!))
        {
            Assert.Equal(0, d.RootElement.GetProperty("itemsPerPage").GetInt32());
            Assert.Equal(1, d.RootElement.GetProperty("totalResults").GetInt32());
        }
    }

    [Fact]
    public async Task Patch_ActiveFalse_RevokesAllSessionsAndRefresh_DeleteIsSoftDisable()
    {
        using var host = CreateHost();
        await SeedClientAsync(host);
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();

        var created = await protocol.CreateUserAsync(Token,
            """{"userName":"u-lifecycle","name":{"displayName":"Lifecycle"},"phoneNumbers":[{"primary":true,"value":"13800002001"}]}""",
            "203.0.113.7", Ct);
        Assert.Equal(201, created.StatusCode);

        var uid = "u-lifecycle";
        var before = await host.User.Use<AuthAccountEntityDataService>().GetByUIdAsync(uid, Ct);
        Assert.NotNull(before);
        var tokenVersionBefore = before!.TokenVersion;

        await host.User.Use<IAuthCenterOAuthSessionStore>().SaveAsync(
            new OidcSession("sid-1", uid, DateTimeOffset.UtcNow, ["pwd"], "urn:tk:acr:password", DateTimeOffset.UtcNow), Ct);
        await host.User.Use<IAuthCenterOAuthRefreshTokenStore>().StoreAsync(
            new RefreshTokenRecord("hash-std-1", "fam-1", ClientId, uid, "openid", "sid-1",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), null, null, null, null, null), Ct);
        await host.User.Use<AuthRefreshTokenEntityDataService>().CreateAsync(new AuthRefreshTokenEntity
        {
            Jti = "jti-priv-1",
            UserId = uid,
            AuthType = "password",
            TokenHash = "hash-priv-1",
            TokenVersion = 0,
            ExpiresAt = DateTime.UtcNow.AddDays(1),
        }, Ct);

        const string patchOff = """
        {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"replace","path":"active","value":false}]}
        """;
        var off = await protocol.PatchUserAsync(Token, uid, patchOff, "203.0.113.7", Ct);
        Assert.Equal(200, off.StatusCode);
        using (var d = JsonDocument.Parse(off.Body!))
            Assert.False(d.RootElement.GetProperty("active").GetBoolean());

        var account = await host.User.Use<AuthAccountEntityDataService>().GetByUIdAsync(uid, Ct);
        Assert.False(account!.IsEnabled);
        Assert.True(account.TokenVersion > tokenVersionBefore);
        Assert.Null(await host.User.Use<OAuthSessionEntityDataService>().GetBySessionIdAsync("sid-1", Ct));
        var stdRefresh = await host.User.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("hash-std-1", Ct);
        Assert.NotNull(stdRefresh);
        Assert.Equal("SubjectDisabled", stdRefresh!.RevokedReason);
        var privRefresh = await host.User.Use<AuthRefreshTokenEntityDataService>().GetByTokenHashAsync("hash-priv-1", Ct);
        Assert.True(privRefresh!.IsRevoked);
        Assert.NotNull(await host.User.Use<AuthTokenBlacklistEntityDataService>().GetByJtiAsync("jti-priv-1", Ct));
        Assert.Contains(host.SecurityLog.Entries, e => e.EventType == SecurityLogEventTypes.Deprovision && e.UserName == uid);
        Assert.Equal(1, host.Audit!.Entries.Count(e => e.Summary == "scim-deprovision"));

        // 幂等重复停用：外部状态不变（原因不覆盖、无新审计）
        var offAgain = await protocol.PatchUserAsync(Token, uid, patchOff, "203.0.113.7", Ct);
        Assert.Equal(200, offAgain.StatusCode);
        stdRefresh = await host.User.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("hash-std-1", Ct);
        Assert.Equal("SubjectDisabled", stdRefresh!.RevokedReason);
        Assert.Equal(1, host.SecurityLog.Entries.Count(e => e.EventType == SecurityLogEventTypes.Deprovision));

        // active:true 仅回置登录开关，不恢复会话
        const string patchOn = """
        {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"replace","path":"active","value":true}]}
        """;
        var on = await protocol.PatchUserAsync(Token, uid, patchOn, "203.0.113.7", Ct);
        Assert.Equal(200, on.StatusCode);
        Assert.Null(await host.User.Use<OAuthSessionEntityDataService>().GetBySessionIdAsync("sid-1", Ct));

        // DELETE = 停用 204 不物理删；重复 DELETE 幂等 204
        var deleted = await protocol.DeleteUserAsync(Token, uid, "203.0.113.7", Ct);
        Assert.Equal(204, deleted.StatusCode);
        Assert.True((await host.User.Use<AuthAccountEntityDataService>().GetByUIdAsync(uid, Ct))!.IsEnabled == false);
        var deletedAgain = await protocol.DeleteUserAsync(Token, uid, "203.0.113.7", Ct);
        Assert.Equal(204, deletedAgain.StatusCode);
        Assert.NotNull(await host.User.Use<AuthAccountEntityDataService>().GetByUIdAsync(uid, Ct));
    }

    [Fact]
    public async Task Patch_ActiveFalse_WithConflictingPhone_IsAtomic_DisableNotApplied()
    {
        // P2-7 补测：同一 PATCH 内 active:false + phoneNumbers 指向他号已占用号码 → 整体拒绝（409 uniqueness），
        // 目标账号仍启用、因素/令牌/审计零副作用（实现：手机冲突在 PrecheckProfileAndPhoneAsync 预检先于 ApplyMutation → 停用从未落库）。
        using var host = CreateHost();
        await SeedClientAsync(host);
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();

        Assert.Equal(201, (await protocol.CreateUserAsync(Token,
            """{"userName":"u-patch-atomic","name":{"displayName":"Atomic"},"phoneNumbers":[{"primary":true,"value":"13800005001"}]}""",
            "203.0.113.7", Ct)).StatusCode);
        Assert.Equal(201, (await protocol.CreateUserAsync(Token,
            """{"userName":"u-patch-other","name":{"displayName":"Other"},"phoneNumbers":[{"primary":true,"value":"13800005002"}]}""",
            "203.0.113.7", Ct)).StatusCode);

        var uid = "u-patch-atomic";
        var before = await host.User.Use<AuthAccountEntityDataService>().GetByUIdAsync(uid, Ct);
        Assert.NotNull(before);
        var tokenVersionBefore = before!.TokenVersion;

        // 预备活跃令牌：若 active:false 先落库并联动撤销，会话/refresh 会被破坏
        await host.User.Use<IAuthCenterOAuthSessionStore>().SaveAsync(
            new OidcSession("sid-atomic-1", uid, DateTimeOffset.UtcNow, ["pwd"], "urn:tk:acr:password", DateTimeOffset.UtcNow), Ct);
        await host.User.Use<IAuthCenterOAuthRefreshTokenStore>().StoreAsync(
            new RefreshTokenRecord("hash-atomic-std-1", "fam-atomic-1", ClientId, uid, "openid", "sid-atomic-1",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), null, null, null, null, null), Ct);

        const string patch = """
        {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"replace","path":"active","value":false},{"op":"replace","path":"phoneNumbers","value":[{"primary":true,"value":"13800005002"}]}]}
        """;
        var result = await protocol.PatchUserAsync(Token, uid, patch, "203.0.113.7", Ct);

        Assert.Equal(409, result.StatusCode);
        Assert.Contains("uniqueness", result.Body!);
        Assert.Contains("phone number already bound", result.Body!);

        var after = await host.User.Use<AuthAccountEntityDataService>().GetByUIdAsync(uid, Ct);
        Assert.True(after!.IsEnabled);
        Assert.Equal(tokenVersionBefore, after.TokenVersion);
        Assert.Equal("13800005001", await host.User.Use<IAuthFactorService>().GetPrimaryPhoneAsync(uid, Ct));
        Assert.Equal(uid, (await host.User.Use<IAuthFactorService>().GetByPhoneAsync("13800005001", Ct))!.UId);
        Assert.Equal("u-patch-other", (await host.User.Use<IAuthFactorService>().GetByPhoneAsync("13800005002", Ct))!.UId);

        // 停用联动零副作用：无 Deprovision 审计、会话仍在、标准 refresh 未吊销
        Assert.DoesNotContain(host.SecurityLog.Entries, e => e.EventType == SecurityLogEventTypes.Deprovision);
        Assert.DoesNotContain(host.Audit!.Entries, e => e.Summary == "scim-deprovision");
        Assert.NotNull(await host.User.Use<OAuthSessionEntityDataService>().GetBySessionIdAsync("sid-atomic-1", Ct));
        var stdRefresh = await host.User.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("hash-atomic-std-1", Ct);
        Assert.NotNull(stdRefresh);
        Assert.Null(stdRefresh!.RevokedAt);
        Assert.Null(stdRefresh!.RevokedReason);
    }

    [Fact]
    public async Task Patch_UnsupportedPaths_AreAtomic_AndTooMany_AndMutability()
    {
        using var host = CreateHost(s => s.MaxPatchOperations = 2);
        await SeedClientAsync(host);
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();
        await protocol.CreateUserAsync(Token,
            """{"userName":"u-patch","name":{"displayName":"Before"},"emails":[{"type":"work","value":"before@example.com"}]}""",
            "203.0.113.7", Ct);

        // 第二个 op 非法 → 整体回滚零写入
        const string mixed = """
        {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"replace","path":"name.displayName","value":"After"},{"op":"replace","path":"name.familyName","value":"X"}]}
        """;
        var failed = await protocol.PatchUserAsync(Token, "u-patch", mixed, "203.0.113.7", Ct);
        Assert.Equal(400, failed.StatusCode);
        Assert.Contains("invalidPath", failed.Body!);
        var profile = await host.User.Use<UserProfileEntityDataService>().GetByUIdAsync("u-patch", Ct);
        Assert.Equal("Before", profile!.Nickname);

        // Operations > MaxPatchOperations → tooMany
        const string tooMany = """
        {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"replace","path":"externalId","value":"e1"},{"op":"replace","path":"externalId","value":"e2"},{"op":"replace","path":"externalId","value":"e3"}]}
        """;
        var many = await protocol.PatchUserAsync(Token, "u-patch", tooMany, "203.0.113.7", Ct);
        Assert.Equal(400, many.StatusCode);
        Assert.Contains("tooMany", many.Body!);

        // immutable id/userName/meta → mutability；remove active → invalidPath；password → invalidValue
        const string immutable = """
        {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"replace","path":"userName","value":"renamed"}]}
        """;
        var imm = await protocol.PatchUserAsync(Token, "u-patch", immutable, "203.0.113.7", Ct);
        Assert.Equal(400, imm.StatusCode);
        Assert.Contains("mutability", imm.Body!);

        const string removeActive = """
        {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"remove","path":"active"}]}
        """;
        var rem = await protocol.PatchUserAsync(Token, "u-patch", removeActive, "203.0.113.7", Ct);
        Assert.Equal(400, rem.StatusCode);
        Assert.Contains("invalidPath", rem.Body!);

        const string password = """
        {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"replace","path":"password","value":"x"}]}
        """;
        var pwd = await protocol.PatchUserAsync(Token, "u-patch", password, "203.0.113.7", Ct);
        Assert.Equal(400, pwd.StatusCode);
        Assert.Contains("invalidValue", pwd.Body!);
    }

    [Fact]
    public async Task Replace_LastFactorGuard_AndClearsOmittedOptionalFields()
    {
        using var host = CreateHost();
        await SeedClientAsync(host);
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();
        await protocol.CreateUserAsync(Token,
            """{"userName":"u-put","externalId":"ext-put","name":{"displayName":"Put"},"emails":[{"type":"work","value":"put@example.com"}],"phoneNumbers":[{"primary":true,"value":"13800003001"}]}""",
            "203.0.113.7", Ct);

        // 唯一因素是手机 → PUT 省略 phoneNumbers 清空被最后因素守卫拒绝（零写入）
        const string clearPhone = """{"userName":"u-put","active":true}""";
        var refused = await protocol.ReplaceUserAsync(Token, "u-put", clearPhone, "203.0.113.7", Ct);
        Assert.Equal(400, refused.StatusCode);
        Assert.Contains("invalidValue", refused.Body!);
        Assert.Equal("13800003001", await host.User.Use<IAuthFactorService>().GetPrimaryPhoneAsync("u-put", Ct));
        Assert.Equal("Put", (await host.User.Use<UserProfileEntityDataService>().GetByUIdAsync("u-put", Ct))!.Nickname);

        // 绑定密码因素后再清空成功
        await host.User.Use<IAuthFactorService>().BindAsync("u-put", AuthFactorTypes.Password, "u-put", "blob", false,
            AuthFactorSources.Provisioning, Ct);
        var cleared = await protocol.ReplaceUserAsync(Token, "u-put", clearPhone, "203.0.113.7", Ct);
        Assert.Equal(200, cleared.StatusCode);
        var profile = await host.User.Use<UserProfileEntityDataService>().GetByUIdAsync("u-put", Ct);
        Assert.Null(profile!.Nickname);
        Assert.Null(profile.Email);
        Assert.Null(profile.ScimExternalId);
        Assert.Null(await host.User.Use<IAuthFactorService>().GetPrimaryPhoneAsync("u-put", Ct));

        // userName / id 不同 → mutability；password / givenName → invalidValue
        Assert.Contains("mutability", (await protocol.ReplaceUserAsync(Token, "u-put",
            """{"userName":"other","active":true}""", "203.0.113.7", Ct)).Body!);
        Assert.Contains("mutability", (await protocol.ReplaceUserAsync(Token, "u-put",
            """{"id":"other","userName":"u-put"}""", "203.0.113.7", Ct)).Body!);
        Assert.Contains("invalidValue", (await protocol.ReplaceUserAsync(Token, "u-put",
            """{"userName":"u-put","password":"Passw0rd!"}""", "203.0.113.7", Ct)).Body!);
        Assert.Contains("invalidValue", (await protocol.ReplaceUserAsync(Token, "u-put",
            """{"userName":"u-put","name":{"givenName":"A"}}""", "203.0.113.7", Ct)).Body!);
    }

    [Fact]
    public async Task Create_ConflictsAndValidation_MapToUniquenessAndInvalidValue()
    {
        using var host = CreateHost();
        await SeedClientAsync(host);
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();

        Assert.Equal(201, (await protocol.CreateUserAsync(Token,
            """{"userName":"u-dup","externalId":"ext-dup","phoneNumbers":[{"primary":true,"value":"13800004001"}]}""",
            "203.0.113.7", Ct)).StatusCode);

        var dupUser = await protocol.CreateUserAsync(Token,
            """{"userName":"u-dup"}""", "203.0.113.7", Ct);
        Assert.Equal(409, dupUser.StatusCode);
        Assert.Contains("uniqueness", dupUser.Body!);

        var dupExt = await protocol.CreateUserAsync(Token,
            """{"userName":"u-other-1","externalId":"ext-dup"}""", "203.0.113.7", Ct);
        Assert.Equal(409, dupExt.StatusCode);

        var dupPhone = await protocol.CreateUserAsync(Token,
            """{"userName":"u-other-2","phoneNumbers":[{"primary":true,"value":"138 0000 4001"}]}""", "203.0.113.7", Ct);
        Assert.Equal(409, dupPhone.StatusCode);

        foreach (var bad in new[] { "", "a/b", "a:b", new string('x', 129) })
        {
            var result = await protocol.CreateUserAsync(Token,
                JsonSerializer.Serialize(new Dictionary<string, object?> { ["userName"] = bad }), "203.0.113.7", Ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Contains("invalidValue", result.Body!);
        }

        var pwd = await protocol.CreateUserAsync(Token,
            """{"userName":"u-pwd","password":"Passw0rd!"}""", "203.0.113.7", Ct);
        Assert.Equal(400, pwd.StatusCode);
        Assert.Contains("invalidValue", pwd.Body!);

        var given = await protocol.CreateUserAsync(Token,
            """{"userName":"u-given","name":{"givenName":"A","familyName":"B"}}""", "203.0.113.7", Ct);
        Assert.Equal(400, given.StatusCode);
        Assert.Contains("invalidValue", given.Body!);
    }

    [Fact]
    public async Task Authorization_FirstLine_403_WithClientAuthFailedAudit_NoTokenLeak()
    {
        using var host = WpdTestHost.Create(o => o.Scim.AllowedClientIds = []);
        await SeedClientAsync(host);
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();

        var denied = await protocol.CreateUserAsync(Token,
            """{"userName":"u-denied"}""", "203.0.113.7", Ct);
        Assert.Equal(403, denied.StatusCode);
        Assert.Contains("SCIM_CLIENT_NOT_ALLOWED", denied.Body!);
        Assert.Null(await host.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-denied", Ct));

        var entry = host.SecurityLog.Entries.Single(e => e.EventType == SecurityLogEventTypes.ClientAuthFailed);
        Assert.Equal(SecurityLogEventTypes.CategoryAuthorization, entry.EventCategory);
        Assert.Equal(ClientId, entry.UserName);
        Assert.Equal(SecurityLogEventTypes.ResultFailed, entry.Result);
        Assert.Contains("surface=scim", entry.Detail!);
        Assert.Contains("reason=client_not_allowed", entry.Detail!);
        Assert.DoesNotContain(Secret, entry.Detail!);
        Assert.DoesNotContain(Token, entry.Detail!);

        using var host2 = WpdTestHost.Create(o => o.Scim.AllowedClientIds = [ClientId]);
        await SeedClientAsync(host2, scopes: ["openid"]);
        var protocol2 = host2.User.Use<IAuthCenterScimProtocolService>();
        var insufficient = await protocol2.GetServiceProviderConfigAsync(Token, "203.0.113.7", Ct);
        Assert.Equal(403, insufficient.StatusCode);
        Assert.Contains("SCIM_SCOPE_INSUFFICIENT", insufficient.Body!);
        var audit = host2.SecurityLog.Entries.Single(e => e.EventType == SecurityLogEventTypes.ClientAuthFailed);
        Assert.Contains("reason=scope_insufficient", audit.Detail!);
    }

    [Fact]
    public async Task StaticEndpoints_DeclareOnlySupportedSubset()
    {
        using var host = CreateHost(s => s.MaxPageSize = 77);
        await SeedClientAsync(host);
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();

        var spc = await protocol.GetServiceProviderConfigAsync(Token, "203.0.113.7", Ct);
        Assert.Equal(200, spc.StatusCode);
        using (var doc = JsonDocument.Parse(spc.Body!))
        {
            var root = doc.RootElement;
            Assert.True(root.GetProperty("patch").GetProperty("supported").GetBoolean());
            Assert.True(root.GetProperty("filter").GetProperty("supported").GetBoolean());
            Assert.Equal(77, root.GetProperty("filter").GetProperty("maxResults").GetInt32());
            Assert.False(root.GetProperty("bulk").GetProperty("supported").GetBoolean());
            Assert.False(root.GetProperty("sort").GetProperty("supported").GetBoolean());
            Assert.False(root.GetProperty("etag").GetProperty("supported").GetBoolean());
            Assert.False(root.GetProperty("changePassword").GetProperty("supported").GetBoolean());
            Assert.Equal("oauthbearer", root.GetProperty("authenticationSchemes")[0].GetProperty("type").GetString());
        }

        var resourceTypes = await protocol.GetResourceTypesAsync(Token, "203.0.113.7", Ct);
        Assert.Equal(200, resourceTypes.StatusCode);
        Assert.Contains("\"id\":\"User\"", resourceTypes.Body!);

        var schemas = await protocol.GetSchemasAsync(Token, "203.0.113.7", Ct);
        Assert.Equal(200, schemas.StatusCode);
        Assert.Contains("urn:ietf:params:scim:schemas:core:2.0:User", schemas.Body!);
    }

    [Fact]
    public async Task HttpBinding_EnforcesContentType_413_AndWritesScimResponse()
    {
        using var host = CreateHost(s => s.MaxRequestBodyBytes = 64);
        await SeedClientAsync(host);

        // 415: 非 scim+json/json 的写 Content-Type
        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        ctx.Items["DomainUser"] = host.User;
        ctx.Request.Method = "POST";
        ctx.Request.Path = "/auth/scim/v2/Users";
        ctx.Request.ContentType = "text/plain";
        ctx.Request.Headers.Authorization = $"Bearer {Token}";
        ctx.Request.Body = new System.IO.MemoryStream(Encoding.UTF8.GetBytes("{}"));
        await AuthCenterScimHttpBinding.HandleCreateUserAsync(ctx);
        Assert.Equal(415, ctx.Response.StatusCode);
        Assert.NotNull(ctx.Response.ContentType);
        Assert.StartsWith("application/scim+json", ctx.Response.ContentType);

        // 413: 请求体超 MaxRequestBodyBytes
        var ctx2 = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        ctx2.Items["DomainUser"] = host.User;
        ctx2.Request.Method = "POST";
        ctx2.Request.Path = "/auth/scim/v2/Users";
        ctx2.Request.ContentType = "application/scim+json";
        ctx2.Request.Headers.Authorization = $"Bearer {Token}";
        ctx2.Request.Body = new System.IO.MemoryStream(Encoding.UTF8.GetBytes(new string('x', 200)));
        await AuthCenterScimHttpBinding.HandleCreateUserAsync(ctx2);
        Assert.Equal(413, ctx2.Response.StatusCode);

        // 正常 GET ServiceProviderConfig 响应：scim+json + no-store
        var ctx3 = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        ctx3.Items["DomainUser"] = host.User;
        ctx3.Request.Method = "GET";
        ctx3.Request.Headers.Authorization = $"Bearer {Token}";
        ctx3.Response.Body = new System.IO.MemoryStream();
        await AuthCenterScimHttpBinding.HandleServiceProviderConfigAsync(ctx3);
        Assert.Equal(200, ctx3.Response.StatusCode);
        Assert.Equal("application/scim+json; charset=utf-8", ctx3.Response.ContentType);
        Assert.Equal("no-store", ctx3.Response.Headers["Cache-Control"].ToString());
    }
}
