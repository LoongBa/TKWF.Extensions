using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Permissions.Abstractions;

namespace TKWF.Ext.WeChatChannels;

/// <summary>
/// 公众号渠道配置门面契约（WeChatChannels 通道底座——2026-11-05 自 WeChatOperations 拆分下沉）。
/// <para><b>两源并存</b>（DB 权威 + Options 降级——设计文档 §3.3.4）：本门面为 DB 权威读写面；
/// 出站凭证解析经 <c>DbWeChatCredentialResolver</c>（两源并存 ①）。</para>
/// <para><b>凭证安全（Oracle P1）</b>：<see cref="SaveChannelAsync"/> 入参经 <see cref="SaveChannelRequest"/> wire DTO——
/// 三凭证字段（AppSecret/Token/EncodingAESKey）为<b>明文</b>经 body 传输（防 query string URL 泄漏）；
/// 门面经 keyed <see cref="TKW.Framework.Domain.KeyManagement.ISymmetricKeyProvider"/> AES-GCM 加密落库
/// （<c>AppSecretCipher/TokenCipher/EncodingAESKeyCipher</c>）；DTO 投影 (<see cref="WeChatChannelConfigDto"/>)
/// <b>不含凭证</b>——密文不回显，解密仅出站瞬时（DbWeChatCredentialResolver）。</para>
/// <para>REST 端点（<b>非 Web 扩展形态</b>——2026-11-05 BLOCKER 修复：主包不引 AspNetCore →
/// 消费方 SG2 按 ADR47 能力清单生成控制器（对齐 Identity `/identity/user-roles` / Notifications
/// `/notifications/inbox` 先例——RestRoute 含模块段，URL = RestBasePath + RestRoute 全段））：</para>
/// <list type="bullet">
/// <item><c>GET /api/wechat-channels/channels</c> → <see cref="ListChannelsAsync"/>（List 前缀推导 GET）</item>
/// <item><c>POST /api/wechat-channels/channels</c> → <see cref="SaveChannelAsync"/>（Create 前缀推导 POST；单复杂参数 SaveChannelRequest [FromBody]）</item>
/// </list>
/// <para>消费方：<c>User.Use&lt;IChannelConfigService&gt;()</c>（AddConstructibleService 守卫工厂，帧内解析）。</para>
/// </summary>
public interface IChannelConfigService : IDomainService
{
    /// <summary>按 AppId 查询公众号配置（DTO 投影不含凭证密文；未命中 → null）。
    /// <para>REST：<c>GET /api/wechat-channels/channels/by-app/{appId}</c>（通道治理面详情单查——by-app 段避免与
    /// <c>/{channelId}</c> 路由撞形）。</para></summary>
    [RequirePermission("WeChatChannels.Query")]
    [ApiExpose(RestRoute = "/wechat-channels/channels/by-app/{appId}", RestMethod = "GET", ExposeGraphQL = false)]
    Task<WeChatChannelConfigDto?> GetAsync(string appId, CancellationToken ct = default);

    /// <summary>按 ChannelId 查询公众号配置（DTO 投影不含凭证密文；未命中 → null）。
    /// <para>2026-11-05 Oracle O2 新增——运营侧按 channelId 解析配置（如 MenuService 发布链）的契约入口，替代跨扩展直引 DataService。</para>
    /// <para>REST：<c>GET /api/wechat-channels/channels/{channelId}</c>（通道治理面详情单查）。</para></summary>
    [RequirePermission("WeChatChannels.Query")]
    [ApiExpose(RestRoute = "/wechat-channels/channels/{channelId}", RestMethod = "GET", ExposeGraphQL = false)]
    Task<WeChatChannelConfigDto?> GetByChannelIdAsync(string channelId, CancellationToken ct = default);

    /// <summary>通道引用影响报告（聚合全部已注册 <see cref="IChannelUsageGuard"/>，删除门禁与预检同源；<paramref name="id"/> 不存在 → null）。
    /// <para><b>守卫异常语义（C-07）</b>：任一守卫读取异常直接传播（不吞、不降级、不重试）——调用方按“检查失败=操作失败”处理。</para>
    /// <para>REST：<c>GET /api/wechat-channels/channels/{id}/usage</c>（权限 <c>WeChatChannels.Query</c>；<c>ExposeGraphQL=false</c>）。</para></summary>
    [RequirePermission("WeChatChannels.Query")]
    [ApiExpose(RestRoute = "/wechat-channels/channels/{id}/usage", RestMethod = "GET", ExposeGraphQL = false)]
    Task<ChannelUsageReport?> GetUsageAsync(long id, CancellationToken ct = default);

    /// <summary>通道连通性测试（真实出站校验当前生效凭证；不返回/记录任何凭证与 access_token）。
    /// <para>REST：<c>POST /api/wechat-channels/channels/{id}/connectivity-test</c>（权限 <c>WeChatChannels.Manage</c>；<c>ExposeGraphQL=false</c>）。</para>
    /// <para>实现约定：对停用通道允许测试（诊断行为不改变启停）；<paramref name="id"/> 不存在抛 <c>DomainException</c>
    /// （ErrorCode=<see cref="WeChatChannelErrorCodes.ChannelNotFound"/>）；平台库微信客户端未装配抛 <c>DomainException</c>
    /// （ErrorCode=<see cref="WeChatChannelErrorCodes.WeChatClientNotConfigured"/>）。</para></summary>
    [RequirePermission("WeChatChannels.Manage")]
    [ApiExpose(RestRoute = "/wechat-channels/channels/{id}/connectivity-test", RestMethod = "POST", ExposeGraphQL = false)]
    Task<WeChatChannelConnectivityResult> TestConnectivityAsync(long id, CancellationToken ct = default);

    /// <summary>全部公众号配置列表（DTO 投影不含凭证密文）。<para>REST：<c>GET /api/wechat-channels/channels</c>。</para></summary>
    [RequirePermission("WeChatChannels.Query")]
    [ApiExpose(RestRoute = "/wechat-channels/channels", RestMethod = "GET")]
    Task<IReadOnlyList<WeChatChannelConfigDto>> ListChannelsAsync(CancellationToken ct = default);

    /// <summary>保存公众号配置——新（Id=0）创建 / 已有更新；<paramref name="request"/> 承载凭证明文
    /// （AppSecret/Token/EncodingAESKey 为<b>明文</b>，null = 保持库中既有密文不变；<b>非 null 空白字符串拒绝</b>
    /// <c>CHANNEL_CREDENTIAL_INVALID</c>；非空 = 加密覆盖/轮换；不支持清空）——门面加密落库。
    /// <para><b>V0.3.0 校验/错误码</b>：ChannelId/AppId 为不变键（更新修改 → <c>CHANNEL_ID_IMMUTABLE</c>/<c>CHANNEL_APPID_IMMUTABLE</c>）；
    /// ChannelId/AppId/Alias 冲突 → <c>DomainException</c>（ErrorCode=<c>CHANNEL_ID_IN_USE</c>/<c>CHANNEL_APPID_IN_USE</c>/<c>CHANNEL_ALIAS_IN_USE</c>）；
    /// Alias 为对外路由别名（创建时一次性设定、不可变/不可清空；管理/运营面不按 Alias 寻址，按 ChannelId/Id）；
    /// 目标不存在（更新）→ <c>CHANNEL_NOT_FOUND</c>；非法 Alias → <c>CHANNEL_ALIAS_INVALID</c>；改既有非空 Alias → <c>CHANNEL_ALIAS_IMMUTABLE</c>。
    /// 写路径同事务可选写业务审计（失败回滚）。</para>
    /// <para>REST：<c>POST /api/wechat-channels/channels</c>（单复杂参数 SaveChannelRequest → [FromBody] 防 URL 凭证泄漏）。</para></summary>
    [RequirePermission("WeChatChannels.Manage")]
    [ApiExpose(RestRoute = "/wechat-channels/channels", RestMethod = "POST")]
    Task<long> SaveChannelAsync(SaveChannelRequest request, CancellationToken ct = default);

    /// <summary>删除公众号配置（物理删——配置删除后出站凭证经 Options 降级解析）。
    /// <para>REST：<c>DELETE /api/wechat-channels/channels/{id}</c>（通道治理面删除——权限键 WeChatChannels.Manage）。</para>
    /// <para><b>在用门禁（服务端权威）</b>：实现聚合全部 <see cref="IChannelUsageGuard"/>（与 <see cref="GetUsageAsync"/> 同源），
    /// 任一报告引用即抛 <c>DomainException</c>（ErrorCode=<c>CHANNEL_IN_USE</c>）拒绝删除；<c>Reason</c> 面向终端用户；
    /// 日志类/菜单版本放行。消费方可在停用/删除/改凭证前调用 <see cref="GetUsageAsync"/> 展示结构化影响预检
    /// （服务端删除门禁仍为最终权威；覆盖范围 = 已注册守卫实现之和）。</para></summary>
    [RequirePermission("WeChatChannels.Manage")]
    [ApiExpose(RestRoute = "/wechat-channels/channels/{id}", RestMethod = "DELETE", ExposeGraphQL = false)]
    Task<bool> DeleteChannelAsync(long id, CancellationToken ct = default);
}