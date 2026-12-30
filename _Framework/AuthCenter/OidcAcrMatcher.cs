using System;
using System.Collections.Generic;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// <c>acr_values</c> 满足判定单一实现（v0.29.0 2b T0 冻结签名；WP-C <c>verify</c>（<c>stepUpRequired</c>）/ <c>complete</c>
/// 与 2b <c>/authorize</c> SSO 路径共用，不双源）。
/// <para>规则（OIDC：任一命中即满足）：<c>acrValues</c> 空白 → 满足；<c>acr ∈ acrValues</c>（Ordinal）→ 满足；
/// <c>acrValues</c> 含 <c>urn:tk:acr:mfa</c> 且 <c>amr</c> 含 <c>mfa</c>（Ordinal）→ 满足；其余不满足
/// （空 <c>acr</c>/<c>amr</c> 不满足）。<c>acrValues</c> 按空白切分（空格分隔，去空项）。</para>
/// </summary>
internal static class OidcAcrMatcher
{
    /// <summary>多因素 ACR 目标值（<see cref="AuthCenterAcrValues.Mfa"/> 同值）。</summary>
    internal const string MfaAcr = AuthCenterAcrValues.Mfa;

    /// <summary>多因素 AMR 标记值。</summary>
    internal const string MfaAmr = "mfa";

    /// <summary>判定当前会话 <paramref name="acr"/>/<paramref name="amr"/> 是否满足 <paramref name="acrValues"/> 要求。</summary>
    /// <param name="acr">会话 ACR（可空）。</param>
    /// <param name="amr">会话 AMR 集合（可空）。</param>
    /// <param name="acrValues">空格分隔的 ACR 值集合（空/空白 = 满足）。</param>
    public static bool IsSatisfied(string? acr, IReadOnlyCollection<string>? amr, string? acrValues)
    {
        if (string.IsNullOrWhiteSpace(acrValues))
            return true;

        var tokens = acrValues.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            return true;

        var normalizedAcr = string.IsNullOrWhiteSpace(acr) ? null : acr.Trim();
        var requiresMfa = false;
        foreach (var token in tokens)
        {
            if (normalizedAcr is not null && string.Equals(token, normalizedAcr, StringComparison.Ordinal))
                return true;
            if (string.Equals(token, MfaAcr, StringComparison.Ordinal))
                requiresMfa = true;
        }

        if (!requiresMfa || amr is null)
            return false;

        foreach (var value in amr)
        {
            if (string.Equals(value, MfaAmr, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
