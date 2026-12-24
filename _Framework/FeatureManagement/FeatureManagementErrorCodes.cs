namespace TKWF.Ext.FeatureManagement;

/// <summary>
/// 功能管理结构化错误码（v0.5.0）——随 <see cref="FeatureManagementException"/> 抛出，经框架错误边界透传
/// REST <c>extensions.errorCode</c> / GraphQL <c>error.code</c>。
/// </summary>
public static class FeatureManagementErrorCodes
{
    /// <summary>写入的 Provider 不在 Feature 定义 <see cref="FeatureDefinition.AllowedProviders"/> 允许列表内。</summary>
    public const string ProviderNotAllowed = "FEATURE_PROVIDER_NOT_ALLOWED";

    /// <summary>写入的 Provider 未在当前注册的 Provider 链中（死值/拼写错误）。</summary>
    public const string ProviderUnknown = "FEATURE_PROVIDER_UNKNOWN";
}
