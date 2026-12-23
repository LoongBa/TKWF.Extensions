using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.Exceptions;
using TKWF.Ext.Permissions.Abstractions;
using Xunit;

namespace TKWF.Ext.AuditLogging.Tests;

public class AuditAccessPolicyTests
{
    private static DefaultAuditAccessPolicy CreatePolicy(bool allowWithoutPermissions)
        => new(new StubDomainUser(), Options.Create(new AuditAccessPolicyOptions { AllowWithoutPermissions = allowWithoutPermissions }));

    private static DefaultAuditAccessPolicy CreatePolicyWithChecker(bool allowWithoutPermissions, bool granted, bool isAuthenticated = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPermissionChecker>(new FakePermissionChecker(granted));
        var sp = services.BuildServiceProvider();
        var user = new StubDomainUser("u-1", null, isAuthenticated) { ServiceProvider = sp };
        return new DefaultAuditAccessPolicy(user, Options.Create(new AuditAccessPolicyOptions { AllowWithoutPermissions = allowWithoutPermissions }));
    }

    [Fact]
    public async Task QueryOwn_Authenticated_Allowed()
    {
        var decision = await CreatePolicy(false)
            .EvaluateAsync(new AuditAccessRequest(AuditOperation.QueryOwn, IsAuthenticated: true), CancellationToken.None);

        Assert.True(decision.Allowed);
    }

    [Fact]
    public async Task QueryOwn_Anonymous_Denied()
    {
        var decision = await CreatePolicy(true)
            .EvaluateAsync(new AuditAccessRequest(AuditOperation.QueryOwn, IsAuthenticated: false), CancellationToken.None);

        Assert.False(decision.Allowed);
    }

    [Fact]
    public async Task QueryOwn_Authenticated_EvenWhenPermissionsDeny_StaysAuthLevel()
    {
        var decision = await CreatePolicyWithChecker(false, granted: false, isAuthenticated: true)
            .EvaluateAsync(new AuditAccessRequest(AuditOperation.QueryOwn, IsAuthenticated: true), CancellationToken.None);

        Assert.True(decision.Allowed);
    }

    [Theory]
    [InlineData(AuditOperation.QueryAll)]
    [InlineData(AuditOperation.Detail)]
    [InlineData(AuditOperation.Export)]
    [InlineData(AuditOperation.Delete)]
    [InlineData(AuditOperation.Purge)]
    public async Task Sensitive_DefaultDenied_FailClosed(AuditOperation operation)
    {
        var decision = await CreatePolicy(false)
            .EvaluateAsync(new AuditAccessRequest(operation), CancellationToken.None);

        Assert.False(decision.Allowed);
    }

    [Theory]
    [InlineData(AuditOperation.QueryAll, AuditPermissionNames.QueryAll)]
    [InlineData(AuditOperation.Detail, AuditPermissionNames.Detail)]
    [InlineData(AuditOperation.Export, AuditPermissionNames.Export)]
    [InlineData(AuditOperation.Delete, AuditPermissionNames.Delete)]
    [InlineData(AuditOperation.Purge, AuditPermissionNames.Purge)]
    public async Task Sensitive_CheckerGranted_Allowed(AuditOperation operation, string expectedPermission)
    {
        var decision = await CreatePolicyWithChecker(false, granted: true)
            .EvaluateAsync(new AuditAccessRequest(operation, IsAuthenticated: true), CancellationToken.None);

        Assert.True(decision.Allowed, expectedPermission);
    }

    [Theory]
    [InlineData(AuditOperation.QueryAll, AuditPermissionNames.QueryAll)]
    [InlineData(AuditOperation.Detail, AuditPermissionNames.Detail)]
    [InlineData(AuditOperation.Export, AuditPermissionNames.Export)]
    [InlineData(AuditOperation.Delete, AuditPermissionNames.Delete)]
    [InlineData(AuditOperation.Purge, AuditPermissionNames.Purge)]
    public async Task Sensitive_CheckerDenied_DeniedEvenIfAllowFlagTrue(AuditOperation operation, string expectedPermission)
    {
        var decision = await CreatePolicyWithChecker(true, granted: false)
            .EvaluateAsync(new AuditAccessRequest(operation, IsAuthenticated: true), CancellationToken.None);

        Assert.False(decision.Allowed);
        Assert.Contains(expectedPermission, decision.Reason);
    }

    [Fact]
    public async Task Sensitive_AllowWithoutPermissions_Allowed()
    {
        var decision = await CreatePolicy(true)
            .EvaluateAsync(new AuditAccessRequest(AuditOperation.Export, IsAuthenticated: true), CancellationToken.None);

        Assert.True(decision.Allowed);
    }

    [Fact]
    public async Task Sensitive_AllowWithoutPermissions_Anonymous_Denied()
    {
        var decision = await CreatePolicy(true)
            .EvaluateAsync(new AuditAccessRequest(AuditOperation.Export), CancellationToken.None);

        Assert.False(decision.Allowed);
    }

    [Fact]
    public async Task Sensitive_AllowWithoutPermissions_SystemActor_Allowed()
    {
        var decision = await CreatePolicy(true)
            .EvaluateAsync(new AuditAccessRequest(AuditOperation.Export, IsSystemActor: true), CancellationToken.None);

        Assert.True(decision.Allowed);
    }

    [Fact]
    public async Task Sensitive_SystemActor_WithCheckerPresent_DefaultDenied()
    {
        var decision = await CreatePolicyWithChecker(false, granted: true, isAuthenticated: false)
            .EvaluateAsync(new AuditAccessRequest(AuditOperation.Export, IsSystemActor: true), CancellationToken.None);

        Assert.False(decision.Allowed);
    }

    [Fact]
    public async Task Sensitive_Authenticated_NoChecker_AllowFlagFalse_Denied()
    {
        var decision = await CreatePolicy(false)
            .EvaluateAsync(new AuditAccessRequest(AuditOperation.Export, IsAuthenticated: true), CancellationToken.None);

        Assert.False(decision.Allowed);
        Assert.Contains(AuditPermissionNames.Export, decision.Reason);
    }

    [Fact]
    public async Task Sensitive_CheckerThrows_NonDomain_DeniedFailClosed()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPermissionChecker>(new ThrowingPermissionChecker());
        var sp = services.BuildServiceProvider();
        var user = new StubDomainUser("u-1", null, isAuthenticated: true) { ServiceProvider = sp };
        var policy = new DefaultAuditAccessPolicy(user, Options.Create(new AuditAccessPolicyOptions { AllowWithoutPermissions = false }));

        var decision = await policy.EvaluateAsync(
            new AuditAccessRequest(AuditOperation.Export, IsAuthenticated: true), CancellationToken.None);

        Assert.False(decision.Allowed);
        Assert.Contains("InvalidOperationException", decision.Reason);
    }

    [Fact]
    public async Task Sensitive_UnmappedOperation_Denied()
    {
        var decision = await CreatePolicy(true)
            .EvaluateAsync(new AuditAccessRequest((AuditOperation)999, IsAuthenticated: true), CancellationToken.None);

        Assert.False(decision.Allowed);
    }

    [Fact]
    public async Task NullRequest_Denied()
    {
        var decision = await CreatePolicy(true).EvaluateAsync(null!, CancellationToken.None);

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void PermissionDefinitionContributor_DeclaresFivePermissions_NoDeadQueryKey()
    {
        var ctx = new PermissionDefinitionContext();
        new AuditLoggingPermissionDefinitionContributor().Define(ctx);

        var names = ctx.Definitions.Select(d => d.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[]
        {
            AuditPermissionNames.Delete,
            AuditPermissionNames.Detail,
            AuditPermissionNames.Export,
            AuditPermissionNames.Purge,
            AuditPermissionNames.QueryAll,
        }.OrderBy(n => n), names);
        Assert.DoesNotContain("AuditLogging.Query", typeof(AuditPermissionNames).GetFields().Select(f => f.Name));
    }

    private sealed class ThrowingPermissionChecker : IPermissionChecker
    {
        public Task<bool> IsGrantedAsync(string permissionName) => throw new InvalidOperationException("checker boom");
        public Task<Dictionary<string, bool>> IsGrantedAsync(params string[] permissionNames) => throw new InvalidOperationException("checker boom");
    }

    private sealed class FakePermissionChecker : IPermissionChecker
    {
        private readonly bool _granted;
        public FakePermissionChecker(bool granted) => _granted = granted;
        public Task<bool> IsGrantedAsync(string permissionName) => Task.FromResult(_granted);
        public Task<Dictionary<string, bool>> IsGrantedAsync(params string[] permissionNames)
            => Task.FromResult(permissionNames.ToDictionary(n => n, _ => _granted));
    }
}
