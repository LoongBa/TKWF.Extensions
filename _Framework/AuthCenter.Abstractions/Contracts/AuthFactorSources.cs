namespace TKWF.Ext.AuthCenter;

/// <summary>因素事件来源（<c>AuthFactorEventEntity.Source</c> 列语义——v0.26.0 WP-C §4.3 迁入契约包，同命名空间源兼容；
/// <c>Migration = 5</c> 加法扩展供 WP-D 账号迁移导入使用）。</summary>
public enum AuthFactorSources
{
    /// <summary>手动（默认——控制台/API 显式操作）。</summary>
    Manual = 1,

    /// <summary>业务（业务事件驱动）。</summary>
    Business = 2,

    /// <summary>策略（风控/策略自动触发）。</summary>
    Policy = 3,

    /// <summary>建号/供应（Provisioning 自动绑定）。</summary>
    Provisioning = 4,

    /// <summary>迁移（WP-D 账号迁移导入恢复）。</summary>
    Migration = 5,
}
