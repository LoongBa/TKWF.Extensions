# TKWF.Ext.AuditLogging.Web 审计业务读面 Web 端点

**状态**: 附属 Web 包（opt-in） | **版本**: v0.1.0（已发布 tag `AuditLogging.Web/v0.1.0`） | **框架**: .NET 10 | **依赖**: 扩展间仅依赖 `TKWF.Ext.AuditLogging.Abstractions`（框架侧依赖 `TKWF.Domain.Web` / `TKWF.CodeGeneration`）

## 定位

业务审计的**只读 REST 暴露面**：把领域侧 `IBusinessAuditQueryService` 的查询能力映射为受控 HTTP 端点。
默认不装配、不启用——消费方须显式引用、白名单声明与 Web 装配，端点才会出现。

- 本包**不含**实体、DataService、持久化与 SG1 数据底座；数据访问全部委托领域门面。
- 扩展间只引契约包 `AuditLogging.Abstractions`；实现包 `TKWF.Ext.AuditLogging` 由消费方另行引用（提供门面实现与 DI 注册）。
- 与主包 `AuditLogging`（写入/存储/分析/管理面）独立版本、独立 tag。

## 消费方接线

1. 引用 `TKWF.Ext.AuditLogging.Web`，并同时引用 `TKWF.Ext.AuditLogging` 实现包（否则查询门面无实现）。
2. 领域初始化器两处声明（白名单 + 运行期启用，缺一不可）：

```csharp
[TKWFEnabledExtension(typeof(AuditLoggingExtensionInitializer<>))]
[TKWFEnabledExtension(typeof(AuditLoggingWebExtensionInitializer<>))]
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo>
{
    protected override void ConfigureExtensions(ITkExtensionRegistry registry, IServiceCollection services)
    {
        registry.Enable("AuditLogging");
        registry.Enable("AuditLogging.Web");
    }
}
```

3. Web 装配（默认不装配）：`UseWebExtensions(e => e.Add<AuditLoggingWebExtension>())`。

> 发现 ≠ 启用：SG1 只发现 `[TKWFExtension]` 初始化器；只写白名单不 `Enable` = 服务未注册，只 `Enable` 不装配 = 端点未映射。

## 暴露面

`AuditLoggingWebExtension.DeclareEndpoints` 经 `MapGenerated<IBusinessAuditWebApiService>()` 挂载 `BusinessAuditWebApiService`（`[GenerateController]`）的全部 `[ApiExpose]` 端点，均要求授权：

| 方法 | 路由 | 返回 | 说明 |
|------|------|------|------|
| POST | `/business-audit/query` | `BusinessAuditPagedResult` | 条件分页列表（安全 DTO，不含 Before/After） |
| GET | `/business-audit/{id}` | `BusinessAuditListItemDto?` | 单条安全详情 |
| GET | `/business-audit/{id}/detail` | `BusinessAuditDetailDto?` | 受控详情（含载荷，需 `AuditOperation.Detail` 放行） |

完整路径 = `TKWF:Api:RestBasePath`（缺省 `/api`）+ 模块前缀 + 上表路由；端点别名 `business-audit`。
实现经 `User.Use<IBusinessAuditWebApiService>()` 解析，内部委托 `User.Use<IBusinessAuditQueryService>()`。

## 边界

- **只读**：无写入/更新/删除/导出/清理端点；三个方法全部委托领域查询门面。
- **无持久化**：零实体、零表、零 DataService；不参与 UoW，不持有 ORM。
- **无配置**：本包不定义 Options、不绑定配置节；暴露面路径由框架公共配置决定。
- **无领域决策**：访问策略、租户隔离、脱敏与 fail-closed 门控均在领域门面/契约层；Web 层只做端点映射，不镜像领域开关（P13 配置分层）。
- **可选择性暴露**：不装配本包即无业务审计 REST 面，不影响主包 `AuditLogging` 的管理面端点。

## 相关文档

- 主包技术规范：`_Framework/AuditLogging/README.md`
- 契约包说明：`_Framework/AuditLogging.Abstractions/README.md`
- 使用指南：`docs/AuditLogging/审计日志扩展-使用指南.md`
