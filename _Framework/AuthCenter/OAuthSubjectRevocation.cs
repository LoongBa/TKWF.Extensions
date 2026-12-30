using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 标准协议面「按 subject 撤销」联动单源（v0.28.0 §4.6——账号停用/冻结/删除、登出全量/管理撤销共用）。
/// <para>撤销语义（P1-1 定稿）：删除该 subject 全部标准会话（<see cref="ISessionStore.DeleteBySubjectAsync"/>）+
/// 吊销全部未吊销标准 refresh 记录（<see cref="IAuthCenterOAuthRefreshTokenStore.RevokeBySubjectAsync(string, string?, RefreshTokenRevokedReason, CancellationToken)"/>，
/// 落库 <c>RevokedReason</c> = <see cref="RefreshTokenRevokedReason"/> 名称：账号停用/冻结/删除 → <c>SubjectDisabled</c>；
/// 登出全量/管理撤销 → <c>SessionTerminated</c>）。</para>
/// <para><b>best-effort 边界</b>：2a 新表在生产可由 DBA 延迟创建（标准面默认关闭时 DDL 可选），或宿主未注册 OAuth 能力组；
/// 因此存储缺失直接跳过，写入异常仅记 Warning 不破坏既有私有面撤销/冻结/删除主流程（与 SecurityLog 审计 best-effort 同取舍）。
/// 一旦 OAuth 表存在且正常，联动失败属 DB 故障，主流程通常也会在同库操作上失败。</para>
/// </summary>
internal static class OAuthSubjectRevocation
{
    /// <summary>
    /// 联动撤销指定 subject 的标准会话与 refresh 族（best-effort；<paramref name="reason"/> 决定 refresh 撤销原因）。
    /// </summary>
    public static async Task RevokeAsync(
        IDomainUser user,
        string subject,
        RefreshTokenRevokedReason reason,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (string.IsNullOrWhiteSpace(subject))
            return;

        // 生产装配路径：OAuth 存储组合接口经 AddConstructibleService 守卫工厂注册，必须经 User.Use<T>() 解析
        // （GetOptionalService 不设 CurrentAopUser → 守卫工厂必抛 DomainGuardException 被吞，联动静默失效——P0-A）。
        try
        {
            IAuthCenterOAuthSessionStore sessions;
            try
            {
                sessions = user.Use<IAuthCenterOAuthSessionStore>();
            }
            catch (DomainGuardException)
            {
                // 未装配 OAuth 能力组（未启用/未注册）→ 无标准面数据可撤销，跳过
                logger?.LogDebug("标准协议面撤销联动跳过——OAuth 会话存储未装配（Subject={Subject}）", subject);
                return;
            }

            await sessions.DeleteBySubjectAsync(subject, ct).ConfigureAwait(false);

            IAuthCenterOAuthRefreshTokenStore refreshTokens;
            try
            {
                refreshTokens = user.Use<IAuthCenterOAuthRefreshTokenStore>();
            }
            catch (DomainGuardException)
            {
                logger?.LogDebug("标准协议面撤销联动跳过 refresh——OAuth refresh 存储未装配（Subject={Subject}）", subject);
                return;
            }

            await refreshTokens.RevokeBySubjectAsync(subject, clientId: null, reason, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex,
                "标准协议面撤销联动失败——best-effort 跳过（Subject={Subject}, Reason={Reason}）",
                subject, reason);
        }
    }
}
