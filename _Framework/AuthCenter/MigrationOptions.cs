namespace TKWF.Ext.AuthCenter;

/// <summary>账号迁移领域配置（v0.27.0 WP-D §5.2——领域节 <c>TKWF:AuthCenter:Migration</c>，
/// 挂 <see cref="AuthCenterOptions.Migration"/>）。
/// <para>P13 领域决策：领域能力门/包加密口令/包体上限/限流阈值全部由领域持有，进程内直调同样受此门约束；
/// Web 层仅暴露面开关 <see cref="AuthCenterEndpointOptions.MigrationEndpointsEnabled"/>（与领域门双重，默认 false）。</para>
/// <para>配置校验（启动 fail-fast，不新增诊断码）：<see cref="KdfIterations"/> 小于 100000；
/// <see cref="MaxBundleBytes"/> 小于 1；<see cref="ExportPerHourPerActor"/>/<see cref="ImportPerHourPerActor"/> 小于 1；
/// <c>Enabled=true</c> 或 <c>MigrationEndpointsEnabled=true</c> 且 <see cref="BundlePassphrase"/> 空白 → 抛 ArgumentException。
/// 迁移启用且 <c>IBusinessAuditWriter</c> 缺失 → 启动诊断 AC-DIAG-009 Error（fail-fast）。</para></summary>
public class MigrationOptions
{
    /// <summary>领域能力门（默认 false）；false 时迁移门面进程内直调亦拒绝（即使 HTTP 端点已暴露或进程内直调）。</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>上下行迁移包体上限（字节，默认 16777216 = 16 MB；导入流式计数超限中止、导出边写边计数超限中止）。</summary>
    public int MaxBundleBytes { get; set; } = 16777216;

    /// <summary>迁移包加密口令（默认空串；PBKDF2-SHA256 派生 → AES-256-GCM）。启用迁移时不得为空（配置校验 fail-fast）；
    /// 建议由 Secret Store/env 注入；<b>不落日志/审计/包</b>。</summary>
    public string BundlePassphrase { get; set; } = "";

    /// <summary>PBKDF2-SHA256 迭代次数（默认 600000；下限 100000，配置校验 fail-fast）。</summary>
    public int KdfIterations { get; set; } = 600000;

    /// <summary>导出限流（每小时每操作者，默认 5；桶 <c>migration:export:{actorUid}</c>，1 小时窗）。</summary>
    public int ExportPerHourPerActor { get; set; } = 5;

    /// <summary>导入限流（每小时每操作者，默认 5；桶 <c>migration:import:{actorUid}</c>，1 小时窗）。</summary>
    public int ImportPerHourPerActor { get; set; } = 5;
}
