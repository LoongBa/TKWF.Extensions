using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception.Filters;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 令牌服务契约——签发/验证/刷新/撤销（业界成熟重写：持久化密钥 + 黑名单落库 + Refresh rotation + TokenVersion 闭环）。
/// <para>方案 §5.4——摒弃 DMP 三缺陷：内存 Lazy&lt;RSA&gt; 密钥 / 内存 ConcurrentDictionary 黑名单 / 直注入 IEntityDAC。</para>
/// <para>V0.3.1（A' 裁定）：继承 <see cref="IDomainService"/> 空标记——领域服务体系准入（<c>Use&lt;T&gt;() where T : IDomainService</c>
/// 泛型约束 + SystemActor 调用链；启动预检经 <c>scope.System.Use&lt;ITokenService&gt;()</c> 解析，自治铁律零妥协）。</para>
/// </summary>
public interface ITokenService : IDomainService
{
    /// <summary>签发 access + refresh 令牌对（RSA RS256 + kid + jti + exp/iat）。</summary>
    /// <remarks>匿名面声明：登录签发为无会话入口（EduPlatform 转达 E1）。<c>ExposeRest=false</c>：签发为认证流程内部入口，不生成端点。</remarks>
    [AllowAnonymousFlag]
    Task<TokenIssueResult> IssueTokenAsync(TokenIssueRequest request, CancellationToken ct = default);

    /// <summary>验证 access token——验签（alg 强制 RS256 + FixedTimeEquals）+ kid 白名单 + exp/iat + iss + 黑名单 → 载荷。
    /// <c>ExposeRest=false</c>：验签为身份适配层内部入口（中间件/UserHelper 消费），不生成端点。</summary>
    Task<TokenValidationResult> ValidateTokenAsync(string accessToken, CancellationToken ct = default);

    /// <summary>刷新令牌 rotation——SHA256 查旧 → TokenVersion 校验 → 置 revoked → 签发新对；重用已撤销 → 全撤销 + Warning。
    /// 失败抛 <see cref="TKW.Framework.Domain.Exceptions.DomainException"/>（400，消息 = 原语义码如 REFRESH_NOT_FOUND/REFRESH_EXPIRED/ACCOUNT_FROZEN）。
    /// <paramref name="request"/>：<c>{"refresh_token":"..."}</c>（body 绑定——单一 snake_case 契约键）。</summary>
    /// <remarks>匿名面声明：Refresh 自携带凭据（EduPlatform 转达 E1）。</remarks>
    [AllowAnonymousFlag]
    Task<TokenResponse> RefreshTokenAsync(RefreshRequest request, CancellationToken ct = default);

    /// <summary>撤销 access token——按 jti 落黑名单（ExpiresAt = 该 token 自然过期时间）。
    /// <para>AC-11（B 档）：可选 <paramref name="userId"/>——logout 链路带用户上下文传入（黑名单行落真实归属者，
    /// 审计留痕受益）；默认 null 保持既有调用零改动（黑名单行 UserId 空串）。</para>
    /// <para>AC-08 评审 P1-3（V0.13.1）黑名单 TTL 适配：可选 <paramref name="tokenExpiresAt"/>——调用方持验签结果时传
    /// token 的 <c>exp</c>（logout 链路 ambient 已带，<see cref="RevokeCurrentSessionAsync"/> 透传）→ 黑名单行
    /// <c>ExpiresAt</c> 覆盖 token 全生命（含 7d 长时态）；缺省（纯 jti 撤销、无载荷）按签发语义保守回退
    /// <c>LongLivedTokenExpirationDays</c>（多留不早删无副作用——黑名单行 jti 唯一只增）。</para>
    /// <c>ExposeRest=false</c>：撤销为内部能力（/logout 经 <see cref="RevokeCurrentSessionAsync"/> 生成端点按 ambient 撤销）。</summary>
    /// <remarks>匿名面声明：登出按 jti 自携带凭据自校验（EduPlatform 转达 E1）。</remarks>
    [AllowAnonymousFlag]
    Task RevokeTokenAsync(string jti, string reason, string? userId = null, DateTime? tokenExpiresAt = null, CancellationToken ct = default);

    /// <summary>
    /// 按 UserId 批量撤销全部有效令牌（V0.21.0——安全事件/管理端「强制下线」）：
    /// ① 该用户全部未撤销 refresh 标记撤销（<c>RevokeAllByUserIdAsync</c>）；
    /// ② 对活跃 refresh 行的 jti（= 对应 access token 的 jti，签发时同源落库）逐条幂等写黑名单
    ///    （ExpiresAt = now + LongLivedTokenExpirationDays 保守覆盖长时态 access；已存在/已过期/已撤销跳过）；
    /// ③ TokenVersion++（并发/后续 refresh 失配）。
    /// <para>返回本次新写入黑名单条数（幂等：二次调用 0；不存在 uid 返回 0 不抛）。黑名单行只增（自然过期回收走清理任务）。</para>
    /// <para>非端点方法（内部/管理端能力；REST 管理端点经为 <c>POST /admin/accounts/{uid}/revoke-tokens</c>）。</para>
    /// </summary>
    Task<int> RevokeAllForUserAsync(string userId, string reason = "security", CancellationToken ct = default);

    /// <summary>
    /// 当前请求 Bearer 验签产物（Oracle5 2026-10-24 ambient 方案 A——/verify 内省数据源）。
    /// 经框架 <see cref="TKW.Framework.Domain.Web.Authentication.ITokenVerificationContext"/> 读中间件写入的
    /// 当前令牌 jti/userId/authType/exp；请求非 Bearer 认证时 null → 抛
    /// <see cref="System.Security.Authentication.AuthenticationException"/>（401 AUTH_REQUIRED）。
    /// </summary>
    [AllowAnonymousFlag]
    Task<VerifyResponse> GetCurrentTokenInfoAsync(CancellationToken ct = default);

    /// <summary>
    /// 撤销当前请求的 Bearer 令牌（Oracle5 2026-10-24 ambient 方案 A——/logout 撤销数据源）。
    /// jti 取自 ambient（不经请求体——Web 层零编排），reason 固定 "logout"；ambient null（非 Bearer 认证）→
    /// 抛 <see cref="System.Security.Authentication.AuthenticationException"/>（401 AUTH_REQUIRED）。
    /// </summary>
    [AllowAnonymousFlag]
    Task RevokeCurrentSessionAsync(CancellationToken ct = default);
}
