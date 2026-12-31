using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuditLogging
{
    /// <summary>
    /// 业务事实审计写入器（领域服务门面实现——<c>IBusinessAuditWriter : IDomainService</c>，v0.11.0 领域自治整改）。
    /// <para>域帧 <c>User.Use&lt;IBusinessAuditWriter&gt;()</c>；系统帧 <c>BeginSystemScopeAsync</c> + <c>System.Use&lt;IBusinessAuditWriter&gt;()</c>。
    /// DataService 经基类 <c>User.Use&lt;BusinessAuditEntityDataService&gt;()</c> 懒加载（禁直接 DI 解析——DataService throw-factory 守卫）。</para>
    /// <para>写失败：诊断计数 + 同步失败回调（恒触发、异常隔离）+ 按 <see cref="AuditFailurePolicyOptions.FailOpen"/> 决定吞/抛（缺省 fail-closed）。
    /// Actor 显式优先；为空时经可选 <see cref="IAuditActorProvider"/> 派生（V0.10.0）；仍为空 → fail-closed 抛
    /// <see cref="ArgumentNullException"/>。</para>
    /// </summary>
    [DiContractIgnore]
    internal sealed class BusinessAuditWriter : DomainServiceBase, IBusinessAuditWriter
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private readonly ILogger<BusinessAuditWriter> _logger;
        private readonly IAuditMaskingPolicy _masking;
        private readonly IAuditFailureHook _failureHook;
        private readonly AuditDiagnostics _diagnostics;
        private readonly bool _failOpen;

        private BusinessAuditEntityDataService? _dataService;

        private BusinessAuditEntityDataService DataService
            => _dataService ??= User.Use<BusinessAuditEntityDataService>();

        public BusinessAuditWriter(
            IDomainUser user,
            ILogger<BusinessAuditWriter> logger,
            IAuditMaskingPolicy masking,
            IAuditFailureHook failureHook,
            AuditDiagnostics diagnostics,
            IOptions<AuditFailurePolicyOptions> failurePolicy)
            : base(user)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _masking = masking ?? throw new ArgumentNullException(nameof(masking));
            _failureHook = failureHook ?? throw new ArgumentNullException(nameof(failureHook));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _failOpen = failurePolicy?.Value.FailOpen ?? false;
        }

        public async Task SaveAsync(BusinessAuditEntry entry, CancellationToken ct = default)
        {
            if (entry is null) return;
            entry = ResolveActorOrThrow(entry);
            ValidateTenant(entry);

            try
            {
                var entity = Map(entry);
                await DataService.EntityCreateAsync(entity, ct);
            }
            catch (Exception ex)
            {
                _diagnostics.IncrementWriteFailures();
                RaiseFailure(entry, ex);

                _logger.LogWarning(ex,
                    "业务审计写入失败 Target={TargetType}/{TargetId} Action={Action}（facet=Business）",
                    entry.Target.TargetType, entry.Target.TargetId, entry.ActionType);

                if (!_failOpen)
                {
                    throw;
                }
            }
        }

        public async Task SaveBatchAsync(IReadOnlyList<BusinessAuditEntry> entries, CancellationToken ct = default)
        {
            if (entries is null || entries.Count == 0) return;

            foreach (var entry in entries)
            {
                await SaveAsync(entry, ct);
            }
        }

        /// <summary>严格写入——写失败必定抛出（不受 FailOpen 影响；特权删除留痕用）。</summary>
        public async Task SaveStrictAsync(BusinessAuditEntry entry, CancellationToken ct = default)
        {
            if (entry is null) throw new ArgumentNullException(nameof(entry));
            entry = ResolveActorOrThrow(entry);
            ValidateTenant(entry);

            try
            {
                var entity = Map(entry);
                await DataService.EntityCreateAsync(entity, ct);
            }
            catch (Exception ex)
            {
                _diagnostics.IncrementWriteFailures();
                RaiseFailure(entry, ex);
                _logger.LogWarning(ex,
                    "业务审计严格写入失败 Target={TargetType}/{TargetId}（facet=Business，strict）",
                    entry.Target.TargetType, entry.Target.TargetId);
                throw;
            }
        }

        /// <summary>
        /// Actor 解析（V0.10.0 接线）：显式 Actor 优先（不调用 provider）；为空时经可选
        /// <see cref="IAuditActorProvider"/> 派生（默认 <see cref="NullAuditActorProvider"/> 返回 null）；
        /// 仍为空 → fail-closed 抛出（可操作提示）。Target 必填。
        /// </summary>
        private BusinessAuditEntry ResolveActorOrThrow(BusinessAuditEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry.Target, "审计 Target 必填");
            if (entry.Actor is not null)
                return entry;

            var provider = User.GetOptionalService<IAuditActorProvider>();
            var resolved = provider?.ResolveActor();
            if (resolved is null)
                throw new ArgumentNullException(nameof(entry.Actor),
                    "审计 Actor 必填（为空会导致审计静默丢失）——请显式传入 Actor 或注册 IAuditActorProvider 派生");

            return entry with { Actor = resolved };
        }

        private void ValidateTenant(BusinessAuditEntry entry)
        {
            try
            {
                _ = ParseTenantId(entry.TenantId);
            }
            catch (Exception ex)
            {
                _diagnostics.IncrementWriteFailures();
                RaiseFailure(entry, ex);
                throw;
            }
        }

        private void RaiseFailure(BusinessAuditEntry entry, Exception ex)
        {
            var failure = new AuditPersistFailure(
                AuditFacet.Business,
                DateTimeOffset.UtcNow,
                ServiceName: null,
                MethodName: null,
                entry.CorrelationId,
                ex.GetType().Name);

            try
            {
                _failureHook.OnPersistFailed(failure);
            }
            catch (Exception hookEx)
            {
                _logger.LogWarning(hookEx, "审计失败回调异常（已隔离，不影响审计写入/业务调用）");
            }
        }

        private BusinessAuditEntity Map(BusinessAuditEntry entry)
        {
            return new BusinessAuditEntity
            {
                TenantId = ParseTenantId(entry.TenantId),
                ActorType = entry.Actor.Type.ToString(),
                ActorId = entry.Actor.Id,
                ActorName = _masking.MaskText(entry.Actor.DisplayName),
                TargetType = entry.Target.TargetType,
                TargetId = entry.Target.TargetId,
                ActionType = entry.ActionType,
                Summary = _masking.MaskText(entry.Summary),
                BeforeJson = SerializeMasked(entry.Before),
                AfterJson = SerializeMasked(entry.After),
                AttributesJson = SerializeMasked(entry.Attributes),
                CorrelationId = entry.CorrelationId,
                ExecutionTime = entry.ExecutionTime.UtcDateTime,
                CreateTime = DateTimeOffset.UtcNow,
            };
        }

        private string? SerializeMasked(object? value)
        {
            if (value is null) return null;

            var masked = _masking.Mask(value);
            return masked is null ? null : JsonSerializer.Serialize(masked, JsonOptions);
        }

        private static long? ParseTenantId(string? tenantId)
        {
            if (string.IsNullOrWhiteSpace(tenantId)) return null;
            if (!long.TryParse(tenantId, out var parsed))
            {
                throw new ArgumentException($"TenantId 必须为数字，收到 '{tenantId}'（fail-closed，防数据丢失/跨租户越权）");
            }
            return parsed;
        }
    }
}
