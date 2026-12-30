using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TKW.Framework.Utility.OAuthServer;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>v0.28.0 §4.2 OAuthUserClaimsAdapter 单测（sub=UId、scope 裁剪、默认+配置合并、保留名/敏感字段零泄漏、禁用/不存在空字典）。</summary>
public class OAuthUserClaimsAdapterTests
{
    private static async Task<StubDomainUser> SeedAsync(
        string uid = "u-claims-1",
        bool accountEnabled = true,
        bool withProfile = true,
        bool verifiedEmailFactor = false)
    {
        var (_, stub) = OAuthTestSupport.CreateHost();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(
            new AuthAccountEntity { UId = uid, IsEnabled = accountEnabled },
            TestContext.Current.CancellationToken);

        if (withProfile)
        {
            await stub.Use<UserProfileEntityDataService>().CreateOrUpdateAsync(new UserProfileEntity
            {
                UId = uid,
                Nickname = "Alice",
                Avatar = "https://cdn.example.com/a.png",
                Birthday = new DateTime(1990, 5, 20),
                Gender = "female",
                Email = "alice@example.com",
            }, TestContext.Current.CancellationToken);
        }

        if (verifiedEmailFactor)
        {
            await stub.Use<AuthFactorEntityDataService>().EntityCreateAsync(new AuthFactorEntity
            {
                UId = uid,
                FactorType = (int)AuthFactorTypes.Email,
                Identifier = "alice@example.com",
                State = 0,
                VerifiedAt = DateTime.UtcNow,
            }, TestContext.Current.CancellationToken);
        }

        return stub;
    }

    [Fact]
    public async Task GetUserInfoClaims_ProfileAndEmail_MapsDefaultClaims_SubIsUId()
    {
        var stub = await SeedAsync();
        var adapter = new OAuthUserClaimsAdapter(stub, Options.Create(new AuthCenterOptions()));

        var claims = await adapter.GetUserInfoClaimsAsync("u-claims-1", ["openid", "profile", "email"], TestContext.Current.CancellationToken);

        Assert.Equal("Alice", claims["name"]);
        Assert.Equal("https://cdn.example.com/a.png", claims["picture"]);
        Assert.Equal("1990-05-20", claims["birthdate"]);
        Assert.Equal("female", claims["gender"]);
        Assert.Equal("alice@example.com", claims["email"]);
        Assert.Equal(false, claims["email_verified"]);
        // 保留名 sub 由内核组装，provider 不返回（框架返回即 reserved_claim_override fail-loud）
        Assert.False(claims.ContainsKey("sub"));
        Assert.All(claims.Keys, k => Assert.DoesNotContain(k, OidcClaimNames.All));
    }

    [Fact]
    public async Task GetUserInfoClaims_VerifiedEmailFactor_SetsEmailVerifiedTrue()
    {
        var stub = await SeedAsync(verifiedEmailFactor: true);
        var adapter = new OAuthUserClaimsAdapter(stub, Options.Create(new AuthCenterOptions()));

        var claims = await adapter.GetUserInfoClaimsAsync("u-claims-1", ["email"], TestContext.Current.CancellationToken);

        Assert.Equal(true, claims["email_verified"]);
        Assert.Equal("alice@example.com", claims["email"]);
    }

    [Fact]
    public async Task GetIdTokenClaims_SameSourceAndScopePruning()
    {
        var stub = await SeedAsync();
        var adapter = new OAuthUserClaimsAdapter(stub, Options.Create(new AuthCenterOptions()));

        var onlyProfile = await adapter.GetIdTokenClaimsAsync("u-claims-1", ["openid", "profile"], TestContext.Current.CancellationToken);
        Assert.Equal("Alice", onlyProfile["name"]);
        Assert.False(onlyProfile.ContainsKey("email"));
        Assert.False(onlyProfile.ContainsKey("email_verified"));

        var emailOnly = await adapter.GetIdTokenClaimsAsync("u-claims-1", ["email"], TestContext.Current.CancellationToken);
        Assert.True(emailOnly.ContainsKey("email_verified"));
        Assert.False(emailOnly.ContainsKey("name"));
    }

    [Fact]
    public async Task GetScopeClaimMapping_MergesDefaultsWithConfigOverride_AndFiltersNonWhitelist()
    {
        var stub = await SeedAsync();
        var options = new AuthCenterOptions();
        options.OAuth.ScopeClaims = new Dictionary<string, string[]>
        {
            ["profile"] = ["name"],
            ["custom"] = ["email", "name", "sub", "SecretHash", "Metadata"],
        };
        var adapter = new OAuthUserClaimsAdapter(stub, Options.Create(options));

        var mapping = adapter.GetScopeClaimMapping();

        Assert.Equal(new[] { "name" }, mapping["profile"]);
        Assert.Equal(new[] { "email", "email_verified" }, mapping["email"]);
        Assert.Equal(new[] { "email", "name" }, mapping["custom"]);

        var claims = await adapter.GetUserInfoClaimsAsync("u-claims-1", ["custom"], TestContext.Current.CancellationToken);
        Assert.Equal("Alice", claims["name"]);
        Assert.Equal("alice@example.com", claims["email"]);
        Assert.DoesNotContain("sub", claims.Keys);
        Assert.DoesNotContain("SecretHash", claims.Keys);
        Assert.DoesNotContain("Metadata", claims.Keys);

        var json = JsonSerializer.Serialize(claims);
        Assert.DoesNotContain("SecretHash", json);
        Assert.DoesNotContain("TokenVersion", json);
        Assert.DoesNotContain("Metadata", json);
    }

    [Fact]
    public async Task GetUserInfoClaims_MissingOrDisabledAccount_ReturnsEmpty()
    {
        var options = Options.Create(new AuthCenterOptions());

        var (_, missingStub) = OAuthTestSupport.CreateHost();
        var missing = await new OAuthUserClaimsAdapter(missingStub, options)
            .GetUserInfoClaimsAsync("u-missing", ["openid", "profile", "email"], TestContext.Current.CancellationToken);
        Assert.Empty(missing);

        var disabledStub = await SeedAsync(uid: "u-disabled", accountEnabled: false);
        var disabled = await new OAuthUserClaimsAdapter(disabledStub, options)
            .GetUserInfoClaimsAsync("u-disabled", ["openid", "profile", "email"], TestContext.Current.CancellationToken);
        Assert.Empty(disabled);
    }

    [Fact]
    public async Task GetUserInfoClaims_NullBirthdayAndNoProfile_OmitsBirthdateClaim()
    {
        var stub = await SeedAsync();
        var profile = await stub.Use<UserProfileEntityDataService>().GetByUIdAsync("u-claims-1", TestContext.Current.CancellationToken);
        profile!.Birthday = null;
        await stub.Use<UserProfileEntityDataService>().EntityUpdateAsync(profile, TestContext.Current.CancellationToken);

        var adapter = new OAuthUserClaimsAdapter(stub, Options.Create(new AuthCenterOptions()));
        var claims = await adapter.GetUserInfoClaimsAsync("u-claims-1", ["profile"], TestContext.Current.CancellationToken);
        Assert.False(claims.ContainsKey("birthdate"));
        Assert.Equal("Alice", claims["name"]);
    }
}
