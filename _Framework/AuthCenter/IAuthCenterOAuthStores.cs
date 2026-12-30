using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter;

// ──────────────────────────────────────────────────────────────────────────
// v0.28.0 标准协议面存储 SPI 组合接口（方案 §4.0 定式）：
// 框架 SPI（IAuthorizationCodeStore/IRefreshTokenStore/ISessionStore/ITokenStateInspector）是纯 BCL 接口、
// 不继承 IDomainService → 不可直接 User.Use<T>() / AddConstructibleService。故定义 internal 组合接口
// IXxx : {框架SPI}, IDomainService；实现类 XxxAdapter : DomainServiceBase 经 AddConstructibleService 注册
// （T2 AuthCenterCapabilityGroups 接线），数据访问一律 User.Use<OAuthXxxEntityDataService>() 懒加载（DI004 零豁免）。
// ──────────────────────────────────────────────────────────────────────────

/// <summary>标准协议面授权码存储组合接口（<see cref="IAuthorizationCodeStore"/> + <see cref="IDomainService"/>）。
/// 实现：<see cref="OAuthAuthorizationCodeStoreAdapter"/>（方案 §4.3）。</summary>
internal interface IAuthCenterOAuthAuthorizationCodeStore : IAuthorizationCodeStore, IDomainService
{
}

/// <summary>标准协议面 refresh token 存储组合接口（<see cref="IRefreshTokenStore"/> + <see cref="IDomainService"/>）。
/// <para>附加带原因重载：领域联动（账号停用/冻结 → <c>SubjectDisabled</c>；登出全量/管理撤销 → <c>SessionTerminated</c>）
/// 唯一调用入口（方案 §4.4 P1-1 定稿）；框架 SPI 无 reason 参数的 <c>RevokeBySubjectAsync</c> 由适配器映射为
/// <c>SessionTerminated</c>。实现：<see cref="OAuthRefreshTokenStoreAdapter"/>。</para></summary>
internal interface IAuthCenterOAuthRefreshTokenStore : IRefreshTokenStore, IDomainService
{
    /// <summary>按 subject（<paramref name="clientId"/> 非空时限定该客户端）吊销全部未吊销 refresh 记录
    /// （落库 <c>RevokedReason</c> = <paramref name="reason"/> 枚举名；幂等）。</summary>
    Task RevokeBySubjectAsync(string subject, string? clientId, RefreshTokenRevokedReason reason, CancellationToken ct = default);

    /// <summary>按会话标识吊销（条件更新 <c>SessionId == sessionId &amp;&amp; RevokedAt == null</c>；落库
    /// <c>RevokedReason</c> = <paramref name="reason"/> 枚举名；幂等）——供 <c>/end_session</c> 会话终止显式吊销
    /// 该 <c>sid</c> 的 refresh 记录（v0.29.0 2b §3.5）。</summary>
    Task RevokeBySessionAsync(string sessionId, RefreshTokenRevokedReason reason, CancellationToken ct = default);
}

/// <summary>标准协议面 OIDC 会话存储组合接口（<see cref="ISessionStore"/> + <see cref="IDomainService"/>）。
/// 实现：<see cref="OAuthSessionStoreAdapter"/>（方案 §4.5，含空闲 TTL 滑动过期）。</summary>
internal interface IAuthCenterOAuthSessionStore : ISessionStore, IDomainService
{
}

/// <summary>标准协议面 Token 状态检查 / 撤销组合接口（<see cref="ITokenStateInspector"/> + <see cref="IDomainService"/>）。
/// 实现：<see cref="OAuthTokenStateAdapter"/>（方案 §4.6）。</summary>
internal interface IAuthCenterOAuthTokenStateInspector : ITokenStateInspector, IDomainService
{
}

/// <summary>
/// 标准协议面存储适配器共享映射/解析助手（单一事实源——UTC 时间转换、Amr JSON 数组、唯一约束冲突识别）。
/// <para>时间列全部 UTC <see cref="DateTime"/> 存储（对齐既有实体）；适配器层 <see cref="DateTimeOffset"/>↔<see cref="DateTime"/>。
/// Amr 为 JSON 字符串数组的无界内容列：空存 <c>[]</c>；反序列化失败 fail-loud <see cref="InvalidOperationException"/>（不当空数组吞）。</para>
/// </summary>
internal static class OAuthStoreMapping
{
    /// <summary><see cref="DateTimeOffset"/> → UTC <see cref="DateTime"/>（落库形态）。</summary>
    public static DateTime ToUtc(DateTimeOffset value) => value.UtcDateTime;

    /// <summary><see cref="DateTimeOffset"/>? → UTC <see cref="DateTime"/>?（落库形态）。</summary>
    public static DateTime? ToUtcOrNull(DateTimeOffset? value) => value?.UtcDateTime;

    /// <summary>数据库读出 <see cref="DateTime"/> → UTC <see cref="DateTimeOffset"/>（<c>Kind=Unspecified</c> 视为 UTC）。</summary>
    public static DateTimeOffset FromUtc(DateTime value)
        => new(value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        });

    /// <summary>数据库读出 <see cref="DateTime"/>? → UTC <see cref="DateTimeOffset"/>?。</summary>
    public static DateTimeOffset? FromUtcOrNull(DateTime? value) => value is null ? null : FromUtc(value.Value);

    /// <summary>Amr 集合 → JSON 字符串数组（空/null 存 <c>[]</c>；固定 <c>string[]</c> 序列化，显式无反射多态）。</summary>
    public static string SerializeAmr(IReadOnlyCollection<string>? amr)
        => JsonSerializer.Serialize(amr is null || amr.Count == 0 ? Array.Empty<string>() : amr.ToArray());

    /// <summary>Amr JSON 字符串数组 → 集合（null/空白列 → 空集合；非法 JSON 或非数组 → fail-loud <see cref="InvalidOperationException"/>）。</summary>
    public static IReadOnlyCollection<string> DeserializeAmr(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<string>();
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(json);
            if (values is null)
                throw new InvalidOperationException($"Amr 列 JSON 不是字符串数组（null）：{json}");
            return values;
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Amr 列 JSON 反序列化失败（期望字符串数组）：{json}", ex);
        }
    }

    /// <summary>识别唯一索引/唯一约束冲突（SQLite / PostgreSQL / MySQL 文案，沿内侧 <c>InnerException</c> 链查找）——
    /// 对齐 <c>AccountProvisioningService.IsUniqueConstraintViolation</c> 判据。</summary>
    public static bool IsUniqueConstraintViolation(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            var message = current.Message;
            if (message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)) return true;
            if (message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase)) return true;
            if (message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
