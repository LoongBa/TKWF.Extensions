using System;
using System.Collections.Generic;
using TKW.Framework.Domain.Exceptions;

namespace TKWF.Ext.FeatureManagement;

/// <summary>
/// 功能管理业务异常（v0.5.0）——写侧 Provider 校验失败的结构化错误（错误码见 <see cref="FeatureManagementErrorCodes"/>）。
/// <para>继承 <see cref="DomainException"/>：REST 边界默认 400 + <c>extensions.errorCode</c>、GraphQL <c>error.code</c> 透传，
/// 不落 500/INTERNAL_ERROR（对齐 tkwf-service §4.7 请求级业务失败约定）。</para>
/// </summary>
public sealed class FeatureManagementException : DomainException
{
    public FeatureManagementException(string message, string errorCode) : base(message, errorCode)
    {
    }

    /// <summary>写入的 Provider 不在定义 <see cref="FeatureDefinition.AllowedProviders"/> 内。</summary>
    public static FeatureManagementException ProviderNotAllowed(
        string name, string providerName, IReadOnlyList<string> allowedProviders)
        => new(
            $"{FeatureManagementErrorCodes.ProviderNotAllowed}: Feature \"{name}\" 的 Provider \"{providerName}\" 未被允许（AllowedProviders: {string.Join(", ", allowedProviders)}）",
            FeatureManagementErrorCodes.ProviderNotAllowed);

    /// <summary>写入的 Provider 未注册（不在当前 Provider 链中）。</summary>
    public static FeatureManagementException ProviderUnknown(
        string name, string providerName, IEnumerable<string> registeredProviders)
        => new(
            $"{FeatureManagementErrorCodes.ProviderUnknown}: Feature \"{name}\" 的 Provider \"{providerName}\" 未注册（已注册: {string.Join(", ", registeredProviders)}）",
            FeatureManagementErrorCodes.ProviderUnknown);
}
