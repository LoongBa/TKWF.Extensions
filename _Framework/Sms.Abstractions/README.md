# TKWF.Sms.Abstractions — 短信投递契约抽象

**状态**: 平台契约包（非扩展） | **版本**: V0.1.0（已发布 tag `Sms.Abstractions/v0.1.0`，2026-12-25） | **依赖**: 零（纯 BCL）

---

## 一、定位

冻结「投递一条短信」的提供方无关形状，供 `TKWF.Sms.TencentCloud` / `TKWF.Sms.Aliyun` 等纯协议库实现。

> **v0.19.0 Phase 2c 注记**：`TKWF.Sms.*` 三库为**纯协议库（无扩展自动接线）**——AuthCenter 已删除自有短信引擎/内建 Provider 组合，短信统一归 `TKWF.Ext.SmsCode` 引擎；消费方可自行组合 `ISmsTransport` 实现 `TKWF.Ext.SmsCode.ISmsSender`（`SmsCode.Abstractions`）。

| 类型 | 职责 |
|---|---|
| `ISmsTransport` | 投递传输（签名 + 报文 + 错误解析）；`Provider` 标识提供方 |
| `SmsDispatchRequest` | 投递请求：`PhoneNumber`（E.164）+ `TemplateKey`（场景键）+ `Parameters`（canonical 模板变量）+ `FallbackText`（仅日志） |
| `SmsDispatchReceipt` | 受理回执：`Provider` / `MessageId` / `RequestId` |
| `SmsConfigurationException` | 配置缺失/非法（调用方应映射 503） |
| `SmsDeliveryException` | 厂商失败/超时/限流（调用方应映射 502；带厂商码与请求号） |
| `SmsProviderKind` | `None` / `TencentCloud` / `Aliyun` |
| `SmsDispatchKeys` | canonical 变量键：`code` / `minutes` |
| `SmsPhoneNumbers.ToE164` | 手机号归一化（裸 11 位 / `+86` / `0086` / `86` 前缀 / 分隔符） |

## 二、设计约束

- **国内短信三件套**：签名 + 已审核模板 + 模板变量——因此契约携带 `TemplateKey` 与命名字典，而非「正文文本」；`FallbackText` 永不作为正文发送。
- **零框架引用**：不依赖 TKWF 任何包、不持有 DI 生命周期、不持久化（平台库判据，见 ADR）。
- **异常二义**：配置问题（503）与上游故障（502）必须可区分，故拆两个异常类型。
- **不重试**：短信非幂等，重复发送产生费用；重试策略归调用方（当前 AuthCenter 不重试）。

## 三、边界

| 不做 | 归属 |
|---|---|
| DI 注册 / 配置绑定 | 消费方（AuthCenter 组合根） |
| 频控 / 验证码生成 / 落库 | AuthCenter `SmsVerificationService`（领域层） |
| 发送状态回执轮询 | 未实现（非本次需求） |
| 国际短信语义验证 | 未实现（`Endpoint` 可配但未验证区域参数） |
