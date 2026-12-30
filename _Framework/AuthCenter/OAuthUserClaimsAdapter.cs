using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 组合接口（v0.28.0 §4.0 定式）：框架 <see cref="IOidcUserClaimsProvider"/> + <see cref="IDomainService"/>
/// → 可经 <c>User.Use&lt;IAuthCenterOAuthUserClaimsProvider&gt;()</c> 解析。
/// </summary>
internal interface IAuthCenterOAuthUserClaimsProvider : IOidcUserClaimsProvider, IDomainService
{
}

/// <summary>
/// OIDC 用户 claims 适配器（v0.28.0 §4.2）——标准协议面 <c>sub = UId</c>（无前缀，与旧私有面 <c>user:{UId}</c> 隔离）。
/// <para>scope → claims：内置默认（<c>profile</c> → name/picture/birthdate/gender；<c>email</c> → email/email_verified）
/// 与领域配置 <see cref="OAuthProtocolOptions.ScopeClaims"/> 合并（配置覆盖同名 scope）；只映射固定白名单 claim 名
/// （敏感字段 <c>SecretHash</c>/<c>TokenVersion</c>/<c>UId</c> 内部键/因素原文/冻结/Metadata/DeviceInfo 绝不输出）。</para>
/// <para>保留名防御过滤：不返回 <see cref="OidcClaimNames.All"/> 中任何 key（标准 claims 由内核组装）；账号不存在/禁用 → 空字典。</para>
/// </summary>
[DiContractIgnore]
internal sealed class OAuthUserClaimsAdapter : DomainServiceBase, IAuthCenterOAuthUserClaimsProvider
{
    private static readonly string[] DefaultProfileClaims = ["name", "picture", "birthdate", "gender"];
    private static readonly string[] DefaultEmailClaims = ["email", "email_verified"];

    private static readonly HashSet<string> WhitelistClaimNames = new(StringComparer.Ordinal)
    {
        "name", "picture", "birthdate", "gender", "email", "email_verified"
    };

    private readonly IOptions<AuthCenterOptions> _options;

    private AuthAccountEntityDataService? _accounts;
    private AuthAccountEntityDataService Accounts => _accounts ??= User.Use<AuthAccountEntityDataService>();
    private UserProfileEntityDataService? _profiles;
    private UserProfileEntityDataService Profiles => _profiles ??= User.Use<UserProfileEntityDataService>();
    private AuthFactorEntityDataService? _factors;
    private AuthFactorEntityDataService Factors => _factors ??= User.Use<AuthFactorEntityDataService>();

    public OAuthUserClaimsAdapter(IDomainUser user, IOptions<AuthCenterOptions> options) : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, object?>> GetIdTokenClaimsAsync(
        string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default)
        => BuildClaimsAsync(subject, grantedScopes, ct);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, object?>> GetUserInfoClaimsAsync(
        string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default)
        => BuildClaimsAsync(subject, grantedScopes, ct);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> GetScopeClaimMapping()
        => BuildScopeClaimMapping(_options.Value.OAuth);

    private async Task<IReadOnlyDictionary<string, object?>> BuildClaimsAsync(
        string subject, IReadOnlyCollection<string>? grantedScopes, CancellationToken ct)
    {
        var empty = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(subject))
            return empty;

        var account = await Accounts.GetByUIdAsync(subject, ct);
        if (account is null || !account.IsEnabled)
            return empty;

        var scopeSet = new HashSet<string>(StringComparer.Ordinal) { "openid" };
        if (grantedScopes is not null)
        {
            foreach (var scope in grantedScopes)
            {
                if (!string.IsNullOrWhiteSpace(scope))
                    scopeSet.Add(scope.Trim());
            }
        }

        var mapping = BuildScopeClaimMapping(_options.Value.OAuth);
        var requestedClaims = new List<string>();
        var seenClaims = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in mapping)
        {
            if (!scopeSet.Contains(pair.Key))
                continue;
            foreach (var claimName in pair.Value)
            {
                if (seenClaims.Add(claimName))
                    requestedClaims.Add(claimName);
            }
        }

        if (requestedClaims.Count == 0)
            return empty;

        var needsProfile = requestedClaims.Any(c => c is "name" or "picture" or "birthdate" or "gender" or "email");
        var needsEmailVerified = requestedClaims.Contains("email_verified", StringComparer.Ordinal);
        var profile = needsProfile ? await Profiles.GetByUIdAsync(subject, ct) : null;
        var emailVerified = false;
        if (needsEmailVerified)
        {
            var verifiedEmailFactor = await Factors.EntityGetAsync(
                f => f.UId == subject
                     && f.FactorType == (int)AuthFactorTypes.Email
                     && f.State == 0
                     && f.VerifiedAt != null,
                ct);
            emailVerified = verifiedEmailFactor is not null;
        }

        var claims = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var claimName in requestedClaims)
        {
            // 保留名防御过滤（标准 claims 由内核组装；provider 不得返回保留名）
            if (OidcClaimNames.All.Contains(claimName))
                continue;

            switch (claimName)
            {
                case "name":
                    if (!string.IsNullOrEmpty(profile?.Nickname))
                        claims["name"] = profile!.Nickname;
                    break;
                case "picture":
                    if (!string.IsNullOrEmpty(profile?.Avatar))
                        claims["picture"] = profile!.Avatar;
                    break;
                case "birthdate":
                    if (profile?.Birthday is { } birthday)
                        claims["birthdate"] = birthday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    break;
                case "gender":
                    if (!string.IsNullOrEmpty(profile?.Gender))
                        claims["gender"] = profile!.Gender;
                    break;
                case "email":
                    if (!string.IsNullOrEmpty(profile?.Email))
                        claims["email"] = profile!.Email;
                    break;
                case "email_verified":
                    claims["email_verified"] = emailVerified;
                    break;
            }
        }

        return claims;
    }

    private static IReadOnlyDictionary<string, IReadOnlyCollection<string>> BuildScopeClaimMapping(OAuthProtocolOptions? oauth)
    {
        var merged = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal)
        {
            ["profile"] = NormalizeClaims(DefaultProfileClaims),
            ["email"] = NormalizeClaims(DefaultEmailClaims)
        };

        if (oauth?.ScopeClaims is not null)
        {
            foreach (var pair in oauth.ScopeClaims)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    continue;
                merged[pair.Key.Trim()] = NormalizeClaims(pair.Value);
            }
        }

        return merged;
    }

    private static IReadOnlyCollection<string> NormalizeClaims(IEnumerable<string>? claims)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (claims is null)
            return list;
        foreach (var claim in claims)
        {
            if (string.IsNullOrWhiteSpace(claim))
                continue;
            var trimmed = claim.Trim();
            // 仅固定白名单 claim 名；未知/敏感名/保留名一律不映射
            if (!WhitelistClaimNames.Contains(trimmed) || OidcClaimNames.All.Contains(trimmed))
                continue;
            if (seen.Add(trimmed))
                list.Add(trimmed);
        }
        return list;
    }
}
