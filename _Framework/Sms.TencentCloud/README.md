# TKWF.Sms.TencentCloud — 腾讯云短信提供方

**状态**: 平台网关库（非扩展，**纯协议库——无扩展自动接线**；v0.19.0 Phase 2c 起 AuthCenter 不再内建组合，消费方可自建 `TKWF.Ext.SmsCode.ISmsSender` 复用） | **版本**: V0.1.0（已发布 tag `Sms.TencentCloud/v0.1.0`，2026-12-25） | **依赖**: `TKWF.Sms.Abstractions` + BCL（零第三方 SDK）

---

## 一、能力

`TencentCloudSmsTransport : ISmsTransport`——腾讯云 [SendSms](https://cloud.tencent.com/document/api/382/55981)（`2021-01-11`）+ [TC3-HMAC-SHA256](https://cloud.tencent.com/document/api/1124/51865) 请求签名，`POST https://sms.tencentcloudapi.com`（JSON body）。

- 模板：`TemplateId` 缺省 + `Templates[TemplateKey]` 场景覆盖。
- 变量：`ParameterOrder`（`TemplateParamSet` 有序）；缺变量 → `SmsConfigurationException`。
- 手机号：`SmsPhoneNumbers.ToE164`（腾讯要求 `+86` E.164）。
- 超时：默认 10s（`TimeoutSeconds`），超时 → `SmsDeliveryException("timeout")`。
- 不重试、不缓存、无持久化；transport 可并发复用。

## 二、配置（由 AuthCenter 嵌套持有）

```jsonc
"TKWF:AuthCenter:Sms": {
  "Provider": "TencentCloud",
  "TencentCloud": {
    "SecretId": "AKID…", "SecretKey": "…",
    "SdkAppId": "1400000000", "SignName": "已审核签名",
    "Region": "ap-guangzhou",
    "TemplateId": "1234567",
    "ParameterOrder": ["code"],           // 按已审核模板实际变量顺序
    "Templates": { "reset": { "TemplateId": "1234568" } },
    "TimeoutSeconds": 10
  }
}
```

> 本包**不标注** `[Options]`、不独立绑定配置节——配置单源 `TKWF:AuthCenter`（P13）。

## 三、前置条件（商务）

1. 完成实名资质 + **签名审核** + **模板审核**（控制台约 2h，运营商实名报备约 7–10 工作日）。
2. 签名状态须为「可用」、模板须为「已审核」，否则厂商返回业务错误（映射 502，错误码原样透出）。
3. 系统时间须与标准时间同步（`X-TC-Timestamp` 偏差 > 5 分钟必失败）；`date` 取 **UTC** 日历日。

## 四、错误映射

| 场景 | 异常 | 调用方 HTTP |
|---|---|---|
| 缺 `SecretId/SecretKey/SdkAppId/SignName/Region/TemplateId` 或变量 | `SmsConfigurationException` | 503 |
| `SendStatusSet[*].Code != "Ok"` | `SmsDeliveryException`（厂商码） | 502 |
| `Response.Error` | `SmsDeliveryException`（厂商码 + RequestId） | 502 |
| HTTP 非 2xx / 超时 / 响应不可解析 | `SmsDeliveryException`（`http_*`/`timeout`/`invalid_response`） | 502 |

## 五、测试

`_Tests/Extension.Sms.TencentCloud.Tests`（15 用例）：官方规范请求串哈希 `7019a55b…`、跨运行时固定签名向量、请求形状（头/UTC 日期/参数顺序）、成功/单号失败/API 错误/HTTP 错误/非法响应（3 形态）/缺配置/模板覆盖/缺变量/超时。
