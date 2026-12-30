using System.Collections.Generic;

namespace TKWF.Ext.AuthCenter;

/// <summary>SCIM 2.0 服务端子集领域配置（v0.27.0 WP-D §5.2——领域节 <c>TKWF:AuthCenter:Scim</c>，
/// 挂 <see cref="AuthCenterOptions.Scim"/>）。
/// <para>P13 领域决策：允许列表/scope/分页/限流/请求体上限等安全决策全部由领域持有；
/// Web 层仅暴露面开关 <see cref="AuthCenterEndpointOptions.ScimEndpointsEnabled"/>（不存在「放宽 SCIM 鉴权/关闭限流」的开关）。</para>
/// <para>配置校验（启动 fail-fast，不新增诊断码）：<see cref="RequiredScope"/> 空白；
/// <see cref="DefaultPageSize"/>/<see cref="MaxPageSize"/>/<see cref="RequestsPerMinutePerClient"/>/
/// <see cref="WritesPerMinutePerClient"/>/<see cref="AuthAttemptsPerMinutePerIp"/>/<see cref="MaxRequestBodyBytes"/>/
/// <see cref="MaxPatchOperations"/> 小于 1；或 <see cref="DefaultPageSize"/> 大于 <see cref="MaxPageSize"/>。
/// <see cref="AllowedClientIds"/> 为空且 <c>ScimEndpointsEnabled=true</c> 时启动诊断 AC-DIAG-007 Error（fail-fast）。</para></summary>
public class ScimOptions
{
    /// <summary>允许使用 SCIM 面的 OAuth 客户端 id 列表（<b>默认空 = 拒绝所有</b>，fail-closed）。
    /// 静态 Secret Token 校验通过后仍须 <c>client_id</c> 在本列表内，否则 403。</summary>
    public List<string> AllowedClientIds { get; set; } = [];

    /// <summary>客户端 <c>Scopes</c> 必须含的 scope（默认 <c>"scim"</c>，集合成员比对大小写不敏感；空白启动 fail-fast）。</summary>
    public string RequiredScope { get; set; } = "scim";

    /// <summary><c>GET /Users</c> 缺省 <c>count</c>（分页大小，默认 20）。</summary>
    public int DefaultPageSize { get; set; } = 20;

    /// <summary><c>count</c> 上限（默认 100；超出按本值截断并在 <c>itemsPerPage</c> 反映）。</summary>
    public int MaxPageSize { get; set; } = 100;

    /// <summary>全部 SCIM 请求限流阈值（每分钟每 client，默认 600；桶 <c>scim:req:{clientId}</c>）。</summary>
    public int RequestsPerMinutePerClient { get; set; } = 600;

    /// <summary>SCIM 写操作限流阈值（每分钟每 client，默认 120；桶 <c>scim:mutate:{clientId}</c>）。</summary>
    public int WritesPerMinutePerClient { get; set; } = 120;

    /// <summary>SCIM 认证失败限流阈值（每分钟每 IP，默认 600；桶 <c>scim:auth:{ip}</c>，防枚举/爆破）。</summary>
    public int AuthAttemptsPerMinutePerIp { get; set; } = 600;

    /// <summary>SCIM 请求体上限（字节，默认 65536 = 64 KB；超限 413）。</summary>
    public int MaxRequestBodyBytes { get; set; } = 65536;

    /// <summary>PATCH <c>Operations</c> 条数上限（默认 50；超出 <c>400 tooMany</c>）。</summary>
    public int MaxPatchOperations { get; set; } = 50;
}
