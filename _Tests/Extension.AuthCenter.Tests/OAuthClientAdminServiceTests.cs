using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.OAuthServer;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>v0.28.0 §4.1 OAuthClientAdminService 单测（权限 fail-closed、创建/轮换一次性 secret、public/audiences 校验、审计 best-effort）。</summary>
public class OAuthClientAdminServiceTests
{
    private static (OAuthClientAdminService Service, StubDomainUser Stub, CapturingSecurityLogSink Sink) CreateService(
        bool? granted = true, bool withChecker = true)
    {
        var sink = new CapturingSecurityLogSink();
        var (_, stub) = OAuthTestSupport.CreateHost((services, _) =>
        {
            services.AddSingleton<ISecurityLogSink>(sink);
            if (withChecker)
                services.AddSingleton<IPermissionChecker>(new FakePermissionChecker(granted ?? true));
        });
        var service = new OAuthClientAdminService(stub, NullLogger<OAuthClientAdminService>.Instance);
        return (service, stub, sink);
    }

    private static CreateOAuthClientRequest ConfidentialRequest(string clientId = "c1") => new(
        ClientId: clientId,
        ClientType: 1,
        AuthMethods: ["client_secret_basic"],
        RedirectUris: ["https://app.example.com/cb"],
        PostLogoutRedirectUris: ["https://app.example.com/logout"],
        GrantTypes: ["authorization_code", "refresh_token"],
        Scopes: ["openid", "profile"],
        Audiences: []);

    private static CreateOAuthClientRequest PublicRequest(string clientId = "pub1") => new(
        ClientId: clientId,
        ClientType: 2,
        AuthMethods: ["none"],
        RedirectUris: ["https://spa.example.com/cb"],
        GrantTypes: ["authorization_code"],
        Scopes: ["openid"]);

    [Fact]
    public async Task PermissionMissing_FailClosed_EveryMethod()
    {
        var (service, _, _) = CreateService(withChecker: false);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(DomainException.ErrorCodes.Forbidden,
            (await Assert.ThrowsAsync<DomainException>(() => service.ListAsync(ct))).ErrorCode);
        Assert.Equal(DomainException.ErrorCodes.Forbidden,
            (await Assert.ThrowsAsync<DomainException>(() => service.GetAsync("c1", ct))).ErrorCode);
        Assert.Equal(DomainException.ErrorCodes.Forbidden,
            (await Assert.ThrowsAsync<DomainException>(() => service.CreateAsync(ConfidentialRequest(), ct))).ErrorCode);
        Assert.Equal(DomainException.ErrorCodes.Forbidden,
            (await Assert.ThrowsAsync<DomainException>(() => service.UpdateAsync(new UpdateOAuthClientRequest("c1", 1), ct))).ErrorCode);
        Assert.Equal(DomainException.ErrorCodes.Forbidden,
            (await Assert.ThrowsAsync<DomainException>(() => service.DeleteAsync("c1", ct))).ErrorCode);
        Assert.Equal(DomainException.ErrorCodes.Forbidden,
            (await Assert.ThrowsAsync<DomainException>(() => service.RotateSecretAsync("c1", ct))).ErrorCode);
    }

    [Fact]
    public async Task PermissionDenied_FailClosed()
    {
        var (service, _, _) = CreateService(granted: false);
        var ex = await Assert.ThrowsAsync<DomainException>(() => service.ListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, ex.ErrorCode);
    }

    [Fact]
    public async Task Create_Confidential_GeneratesOneTimeSecret_StoresHashOnly_AndAudits()
    {
        var (service, stub, sink) = CreateService();
        var ct = TestContext.Current.CancellationToken;

        var result = await service.CreateAsync(ConfidentialRequest(), ct);

        Assert.NotNull(result.Secret);
        Assert.Equal("c1", result.Client.ClientId);
        Assert.Equal(1, result.Client.ClientType);
        Assert.Equal(new[] { "client_secret_basic" }, result.Client.AuthMethods);
        Assert.Equal(new[] { "https://app.example.com/cb" }, result.Client.RedirectUris);
        Assert.Equal(new[] { "openid", "profile" }, result.Client.Scopes);

        var entity = await stub.Use<OAuthClientEntityDataService>()
            .EntityGetAsync(c => c.ClientId == "c1", ct);
        Assert.NotNull(entity);
        Assert.Equal(1, entity!.ClientType);
        Assert.NotNull(entity.SecretHash);
        Assert.StartsWith("sha256:", entity.SecretHash);
        Assert.NotEqual(result.Secret, entity.SecretHash);
        Assert.True(OAuthClientSecretHasher.Verify(result.Secret!, entity.SecretHash!));
        Assert.Equal("[\"client_secret_basic\"]", entity.AuthMethods);
        Assert.Equal("[\"https://app.example.com/cb\"]", entity.RedirectUris);
        Assert.Equal("[\"openid\",\"profile\"]", entity.Scopes);

        // 安全投影无 SecretHash 属性；审计记录 ClientRegistered 且不含明文 secret
        Assert.Null(typeof(OAuthClientDto).GetProperty("SecretHash"));
        Assert.Contains(sink.Entries, e => e.EventType == SecurityLogEventTypes.ClientRegistered && e.UserName == "c1");
        Assert.All(sink.Entries, e => Assert.DoesNotContain(result.Secret!, e.Detail ?? ""));
    }

    [Fact]
    public async Task Create_Public_HasNoSecret_AndMustUseNoneAuthMethod()
    {
        var (service, stub, _) = CreateService();
        var ct = TestContext.Current.CancellationToken;

        var result = await service.CreateAsync(PublicRequest(), ct);

        Assert.Null(result.Secret);
        Assert.Equal(2, result.Client.ClientType);
        Assert.Equal(new[] { "none" }, result.Client.AuthMethods);
        var entity = await stub.Use<OAuthClientEntityDataService>().EntityGetAsync(c => c.ClientId == "pub1", ct);
        Assert.Null(entity!.SecretHash);
        Assert.Equal("[\"none\"]", entity.AuthMethods);
    }

    [Fact]
    public async Task Create_ValidationRules_FailLoud()
    {
        var (service, _, _) = CreateService();
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(ConfidentialRequest(" "), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(ConfidentialRequest(new string('x', 65)), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(ConfidentialRequest() with { ClientType = 3 }, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(ConfidentialRequest() with { AuthMethods = ["none"] }, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(ConfidentialRequest() with { AuthMethods = ["client_secret_post", "unknown"] }, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(PublicRequest() with { AuthMethods = ["client_secret_post"] }, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(PublicRequest() with { AuthMethods = ["none", "client_secret_basic"] }, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(
            ConfidentialRequest() with { GrantTypes = ["client_credentials"], Audiences = [] }, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(
            ConfidentialRequest() with { GrantTypes = ["password"] }, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(
            ConfidentialRequest() with { RedirectUris = ["not-a-uri"] }, ct));

        // client_credentials 配置 Audiences 可通过
        var cc = await service.CreateAsync(
            ConfidentialRequest("cc1") with { GrantTypes = ["client_credentials"], Audiences = ["api-1", "api-2"] }, ct);
        Assert.Equal(new[] { "api-1", "api-2" }, cc.Client.Audiences);
        Assert.NotNull(cc.Secret);

        // 重复 ClientId
        var dup = await Assert.ThrowsAsync<DomainException>(() => service.CreateAsync(ConfidentialRequest("cc1"), ct));
        Assert.Equal("OAUTH_CLIENT_ALREADY_EXISTS", dup.ErrorCode);
    }

    [Fact]
    public async Task Update_ReplacesMutableFields_RejectsTypeChange_AndAudits()
    {
        var (service, stub, sink) = CreateService();
        var ct = TestContext.Current.CancellationToken;
        await service.CreateAsync(ConfidentialRequest("c1"), ct);

        var updated = await service.UpdateAsync(new UpdateOAuthClientRequest(
            ClientId: "c1",
            ClientType: 1,
            AuthMethods: ["client_secret_post"],
            RedirectUris: ["https://new.example.com/cb"],
            PostLogoutRedirectUris: [],
            GrantTypes: ["refresh_token"],
            Scopes: ["openid", "email"],
            Audiences: ["api-x"],
            RequirePkce: false,
            Trusted: true,
            IsEnabled: false), ct);

        Assert.NotNull(updated);
        Assert.Equal(new[] { "client_secret_post" }, updated!.AuthMethods);
        Assert.Equal(new[] { "https://new.example.com/cb" }, updated.RedirectUris);
        Assert.Equal(new[] { "openid", "email" }, updated.Scopes);
        Assert.False(updated.RequirePkce);
        Assert.True(updated.Trusted);
        Assert.False(updated.IsEnabled);
        Assert.Contains(sink.Entries, e => e.EventType == SecurityLogEventTypes.ClientUpdated && e.UserName == "c1");

        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(new UpdateOAuthClientRequest(
            "c1", 2, ["none"], [], [], ["authorization_code"], ["openid"], []), ct));

        Assert.Null(await service.UpdateAsync(new UpdateOAuthClientRequest("missing", 1, ["client_secret_post"]), ct));
    }

    [Fact]
    public async Task Delete_RemovesRow_ReturnsFalseWhenMissing_AndAudits()
    {
        var (service, stub, sink) = CreateService();
        var ct = TestContext.Current.CancellationToken;
        await service.CreateAsync(ConfidentialRequest("c-del"), ct);

        Assert.True(await service.DeleteAsync("c-del", ct));
        Assert.Null(await stub.Use<OAuthClientEntityDataService>().EntityGetAsync(c => c.ClientId == "c-del", ct));
        Assert.False(await service.DeleteAsync("c-del", ct));
        Assert.Contains(sink.Entries, e => e.EventType == SecurityLogEventTypes.ClientDeleted && e.UserName == "c-del");
    }

    [Fact]
    public async Task RotateSecret_ReplacesSecret_OldInvalidNewWorks_AndAudits()
    {
        var (service, stub, sink) = CreateService();
        var ct = TestContext.Current.CancellationToken;
        var created = await service.CreateAsync(ConfidentialRequest("c-rot"), ct);
        var oldSecret = created.Secret!;

        var rotated = await service.RotateSecretAsync("c-rot", ct);

        Assert.NotNull(rotated);
        Assert.Equal("c-rot", rotated!.ClientId);
        Assert.NotEqual(oldSecret, rotated.Secret);
        var entity = await stub.Use<OAuthClientEntityDataService>().EntityGetAsync(c => c.ClientId == "c-rot", ct);
        Assert.True(OAuthClientSecretHasher.Verify(rotated.Secret, entity!.SecretHash!));
        Assert.False(OAuthClientSecretHasher.Verify(oldSecret, entity.SecretHash!));
        Assert.Contains(sink.Entries, e => e.EventType == SecurityLogEventTypes.ClientSecretRotated && e.UserName == "c-rot");
        Assert.All(sink.Entries, e => Assert.DoesNotContain(rotated.Secret, e.Detail ?? ""));

        Assert.Null(await service.RotateSecretAsync("missing", ct));

        await service.CreateAsync(PublicRequest("c-pub"), ct);
        await Assert.ThrowsAsync<ArgumentException>(() => service.RotateSecretAsync("c-pub", ct));
    }

    [Fact]
    public void PermissionKeyAndEndpointSlice_AreRegisteredAndGuarded()
    {
        Assert.Equal("AuthCenter.Clients.Manage", AuthCenterPermissionNames.ClientsManage);

        var ctx = new PermissionDefinitionContext();
        new AuthCenterPermissionDefinitionContributor().Define(ctx);
        Assert.Contains(ctx.Definitions, d => d.Name == AuthCenterPermissionNames.ClientsManage && d.Group == "AuthCenter");

        var methods = typeof(IOAuthClientsEndpoint).GetMethods(BindingFlags.Public | BindingFlags.Instance);
        Assert.Equal(6, methods.Length);
        foreach (var method in methods)
        {
            var perms = method.GetCustomAttributes<RequirePermissionAttribute>().SelectMany(a => a.Permissions).ToArray();
            Assert.Equal(new[] { AuthCenterPermissionNames.ClientsManage }, perms);
            var expose = method.GetCustomAttribute<ApiExposeAttribute>();
            Assert.NotNull(expose);
            Assert.True(expose!.ExposeRest);
            Assert.False(expose.ExposeGraphQL);
            Assert.NotNull(expose.RestRoute);
        }

        var adapter = typeof(OAuthClientsEndpointAdapter);
        Assert.True(adapter.IsPublic && adapter.IsSealed);
        Assert.True(typeof(DomainServiceBase).IsAssignableFrom(adapter));
        Assert.NotNull(adapter.GetCustomAttribute<GenerateControllerAttribute>());
    }

    private sealed class FakePermissionChecker(bool granted) : IPermissionChecker
    {
        public Task<bool> IsGrantedAsync(string permissionName) => Task.FromResult(granted);
        public Task<Dictionary<string, bool>> IsGrantedAsync(params string[] permissionNames)
            => Task.FromResult(permissionNames.ToDictionary(n => n, _ => granted));
    }

    internal sealed class CapturingSecurityLogSink : ISecurityLogSink
    {
        public List<SecurityLogEntry> Entries { get; } = [];

        public Task SaveAsync(SecurityLogEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
