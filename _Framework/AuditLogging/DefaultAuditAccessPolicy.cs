using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuditLogging
{
    /// <summary>
    /// 默认审计访问策略（fail-closed）。
    /// <para>判定顺序（V0.10.0 Permissions 集成）：</para>
    /// <list type="number">
    /// <item><c>QueryOwn</c>：已认证或系统帧放行，否则拒绝（本域读取由查询门面校验调用方租户绑定）；</item>
    /// <item>敏感操作（<c>QueryAll/Detail/Export/Delete/Purge</c>）：非认证且非系统帧拒绝 → 系统帧按
    ///       <see cref="AuditAccessPolicyOptions.AllowWithoutPermissions"/> 放行/拒绝（**先判系统帧，不解析 checker**——
    ///       防系统帧无用户身份时解析抛异常）→ 已认证用户解析可选 <see cref="Permissions.Abstractions.IPermissionChecker"/>：</item>
    /// </list>
    /// <para>「双角色」说明：<see cref="AuditAccessPolicyOptions.AllowWithoutPermissions"/> 同时是
    /// ① Permissions 未启用（checker=null）时敏感操作放行开关 ② 系统帧（无用户身份、无法查权限）放行开关；默认 false。</para>
    /// <para>消费方可 <c>services.Replace</c> 替换为自定义实现。</para>
    /// </summary>
    internal sealed class DefaultAuditAccessPolicy : DomainServiceBase, IAuditAccessPolicy
    {
        private readonly bool _allowWithoutPermissions;

        public DefaultAuditAccessPolicy(IDomainUser user, IOptions<AuditAccessPolicyOptions> options) : base(user)
        {
            _allowWithoutPermissions = options?.Value.AllowWithoutPermissions ?? false;
        }

        public async Task<AuditAccessDecision> EvaluateAsync(AuditAccessRequest request, CancellationToken ct = default)
        {
            if (request is null)
            {
                return AuditAccessDecision.Deny("request 为空");
            }

            if (request.Operation == AuditOperation.QueryOwn)
            {
                return request.IsAuthenticated || request.IsSystemActor
                    ? AuditAccessDecision.Allow()
                    : AuditAccessDecision.Deny("未认证（QueryOwn 需已认证或系统帧，fail-closed）");
            }

            if (!request.IsAuthenticated && !request.IsSystemActor)
                return AuditAccessDecision.Deny("未认证（敏感操作需已认证或系统帧，fail-closed）");

            // 系统帧：无用户权限身份，仅显式 AllowWithoutPermissions 放行（先于 checker 解析）
            if (request.IsSystemActor)
            {
                return _allowWithoutPermissions
                    ? AuditAccessDecision.Allow()
                    : AuditAccessDecision.Deny("系统帧未显式允许（AllowWithoutPermissions=false，fail-closed）");
            }

            if (!TryPermissionFor(request.Operation, out var permissionName))
                return AuditAccessDecision.Deny($"未知审计操作：{request.Operation}（fail-closed）");

            try
            {
                var checker = User.GetOptionalService<TKWF.Ext.Permissions.Abstractions.IPermissionChecker>();
                if (checker is null)
                {
                    return _allowWithoutPermissions
                        ? AuditAccessDecision.Allow()
                        : AuditAccessDecision.Deny($"审计权限未启用且未显式允许（fail-closed；需启用 Permissions 并授予 {permissionName}）");
                }

                var granted = await checker.IsGrantedAsync(permissionName);
                return granted
                    ? AuditAccessDecision.Allow()
                    : AuditAccessDecision.Deny($"未获得权限 {permissionName}（Permissions 判定拒绝，fail-closed）");
            }
            catch (DomainException)
            {
                throw;
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException)
            {
                return AuditAccessDecision.Deny($"权限判定异常（{ex.GetType().Name}，fail-closed）");
            }
        }

        private static bool TryPermissionFor(AuditOperation operation, out string permissionName)
        {
            switch (operation)
            {
                case AuditOperation.QueryAll: permissionName = AuditPermissionNames.QueryAll; return true;
                case AuditOperation.Detail: permissionName = AuditPermissionNames.Detail; return true;
                case AuditOperation.Export: permissionName = AuditPermissionNames.Export; return true;
                case AuditOperation.Delete: permissionName = AuditPermissionNames.Delete; return true;
                case AuditOperation.Purge: permissionName = AuditPermissionNames.Purge; return true;
                default: permissionName = string.Empty; return false;
            }
        }
    }
}
