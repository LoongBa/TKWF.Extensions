using TKW.Framework.Domain;

namespace TKWF.Ext.Federation;

/// <summary>
/// 连接层通道注册表/端点节配置（<c>TKWF:Federation:ChannelRegistry</c> 节）。
/// <para><b>TrustCenter 剥离（2026-10-09）</b>：原 <c>FederationOptions</c> 迁 TrustCenter 改
/// <c>TrustCenterOptions</c>（信任内核专用）——Federation 连接层保留本类承载 keyed
/// <c>ISymmetricKeyProvider</c>（键 <see cref="TKW.Framework.Domain.KeyManagement.SymmetricKeyProviderKeys.Federation"/>，
/// 供 <c>SsoSubAppBridge</c> state 票据 HMAC / 开发与生产密钥门控）与通道注册表缓存 TTL（<c>CompositeChannelRegistry</c>）。</para>
/// <para><b>E9 断代移除（2026-12-25 用户裁定）</b>：原 DB 通道注册表实体/密钥用途已整批删除；
/// 微信通道 DB 权威唯一归 WeChatChannels。本类属性保留因其消费者为上述非 E9 能力，不可随删。</para>
/// </summary>
[Options("TKWF:Federation:ChannelRegistry")]
public class FederationChannelRegistryOptions
{
    /// <summary>keyed <c>ISymmetricKeyProvider</c>（Federation 域）密钥派生文件路径（<c>SsoSubAppBridge</c> state 票据 HMAC 等；对齐 TrustCenter SecretEncryptionKeyPath）。</summary>
    public string? SecretEncryptionKeyPath { get; set; }

    /// <summary>生产标记（true = keyed provider 缺密钥 fail-fast；也用于 <c>LoginEntryService</c> dev URL 日志门控——生产零输出）。</summary>
    public bool IsProduction { get; set; }

    /// <summary>
    /// 通道配置内存缓存 TTL 秒数（<c>CompositeChannelRegistry</c> 三机制之一「TTL 兜底」——默认 120，建议区间 60–300）。
    /// <para>缓存内容 = 解密后明文 <see cref="ChannelConfig"/>（进程内信任边界，不落盘不进日志）；
    /// 键 = <c>ch:{ChannelId}</c> + <c>ch:all</c> + <c>ch:default</c>（方案 §8.2）。
    /// 显式失效（<c>InvalidateAsync</c>）/ 事件失效（<c>ChannelConfigChanged</c>）/ TTL 过期三机制并存，
    /// TTL 为兜底——静态源零装配场景配置进程生命周期恒定，TTL 仅兜底 DB 源变更未发布事件的情形。</para>
    /// </summary>
    public int CacheTtlSeconds { get; set; } = 120;
}
