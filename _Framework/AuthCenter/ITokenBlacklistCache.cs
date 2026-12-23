using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 令牌黑名单读路径前置缓存抽象（V0.21.0——可替换端口：默认单机内存 <see cref="MemoryTokenBlacklistCache"/>，
/// 消费方可 <c>services.Replace</c> 注册 Redis 等分布式实现；DB 黑名单表始终是唯一真相源）。
/// <para>语义：仅缓存「DB 中已存在的撤销命中」（TTL 取 min(条目自然过期时间, 45s)），不缓存未命中（防撤销后
/// 其他实例长时间漏判）；多实例默认各自 45s 窗口（与既有实现一致，未劣化）；不在本仓交付 Redis 适配器
/// （外部依赖不可本地验证，明确边界——见指南/ADR）。</para>
/// </summary>
public interface ITokenBlacklistCache
{
    /// <summary>是否命中黑名单缓存（未命中需回查 DB）。</summary>
    Task<bool> ContainsAsync(string jti, CancellationToken ct = default);

    /// <summary>写入黑名单命中缓存（TTL = min(expiresAtUtc - now, 45s)；已过期不入缓存）。</summary>
    Task SetAsync(string jti, DateTime expiresAtUtc, CancellationToken ct = default);
}

/// <summary>
/// 默认单机内存黑名单缓存（V0.21.0——<see cref="IMemoryCache"/>；TTL 上限 45s + token 自然过期上限）。
/// <para>仅作验签热路径前置过滤（降低每请求 1 次 DB 查询）；进程重启/多实例不共享属可接受优化失效
/// （DB 校验兜底）。分布式场景由消费方替换 <see cref="ITokenBlacklistCache"/> 实现。</para>
/// </summary>
internal sealed class MemoryTokenBlacklistCache : ITokenBlacklistCache
{
    internal static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(45);
    private readonly IMemoryCache _cache;

    public MemoryTokenBlacklistCache(IMemoryCache cache)
        => _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    public Task<bool> ContainsAsync(string jti, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jti))
            throw new ArgumentException("jti 不能为空", nameof(jti));
        return Task.FromResult(_cache.TryGetValue(Key(jti), out _));
    }

    public Task SetAsync(string jti, DateTime expiresAtUtc, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jti))
            throw new ArgumentException("jti 不能为空", nameof(jti));
        var now = DateTime.UtcNow;
        if (expiresAtUtc <= now)
            return Task.CompletedTask;
        var ttl = expiresAtUtc - now;
        if (ttl > CacheDuration) ttl = CacheDuration;
        _cache.Set(Key(jti), true, ttl);
        return Task.CompletedTask;
    }

    private static string Key(string jti) => "auth:blacklist:" + jti;
}
