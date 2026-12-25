# TKWF.Ext.BlobStoring.Abstractions 契约抽象

**状态**: 契约抽象（ADR50 L2 依赖倒置） | **框架**: .NET 10 | **依赖**: 零框架引用（纯 BCL）

## 定位

BlobStoring 扩展的公共契约——**实现项目与 FileManagement 等消费方共用**，替代"扩展直接引用另一扩展实现项目"（ADR50 L2 门控 TKWF0022 Error）。

## 内容

| 类型 | 说明 |
|------|------|
| `IBlobStorageService` | Blob 存储抽象（UploadAsync / DownloadAsync / DeleteAsync / ExistsAsync） |
| `BlobInfo` | Blob 元数据信息模型（Name / Path / ContentType / Size） |
| `BlobStoringOptions` | 配置选项（仅 `RootPath`，绑定 `TKWF:BlobStoring` 节；启用通道 = 白名单 + `registry.Enable`） |

## 版本说明

- **v0.2.0（破坏性）**：删除零消费配置属性 `BlobStoringOptions.IsEnabled`（启用统一由消费方 `[TKWFEnabledExtension]` 白名单 + `registry.Enable("BlobStoring")` 决定）；`TKWF:BlobStoring:IsEnabled` 残留配置键不再绑定（`BindConfiguration` 忽略、不抛错）。详见 `docs/适配通知/v0.4.0-BlobStoring-遗留项收口-适配通知.md`。
- v0.1.1：既有契约（`IBlobStorageService`/`BlobInfo`/`BlobStoringOptions`）。

## 兼容性与当前公开面

- **命名空间保持 `TKWF.Ext.BlobStoring`**（v0.1.x 抽取迁移时的历史零破坏约定——既有消费方 `using TKWF.Ext.BlobStoring;` 不变，对齐 Account.Abstractions 迁移先例）；当时（v0.1.x）`IBlobStorageService`/`BlobInfo`/`BlobStoringOptions` 签名与 BlobStoring V0.1.0 一致，仅程序集从 `TKWF.Ext.BlobStoring` 迁至 `TKWF.Ext.BlobStoring.Abstractions`。
- **当前 v0.2.0（破坏性变更已生效）**：删除 `BlobStoringOptions.IsEnabled`（v0.1.1 及以前公开；零消费死配置）；当前公开面 = `IBlobStorageService` / `BlobInfo` / `BlobStoringOptions`（仅 `RootPath`）。内部测试期不提供兼容垫片/别名；详见 `docs/适配通知/v0.4.0-BlobStoring-遗留项收口-适配通知.md`。
- 当前版本 `BlobStoring` v0.4.0 对应的公开元数据入口为 `TKWF.Ext.BlobStoring.BlobRecordEntityDataService`（主包 `public`，经 `User.Use<BlobRecordEntityDataService>()` 直组），不属本契约包内容。

## 引用关系

```
BlobStoring（实现）──ProjectReference──▶ BlobStoring.Abstractions（契约）
FileManagement（消费方）──ProjectReference──▶ BlobStoring.Abstractions（契约）
```
