# TKWF.Sms.Aliyun — 阿里云短信提供方

**状态**: 平台网关库（非扩展，**纯协议库——无扩展自动接线**；v0.19.0 Phase 2c 起 AuthCenter 不再内建组合，消费方可自建 `TKWF.Ext.SmsCode.ISmsSender` 复用） | **版本**: V0.1.0（已发布 tag `Sms.Aliyun/v0.1.0`，2026-12-25） | **依赖**: `TKWF.Sms.Abstractions` + BCL（零第三方 SDK）

---

## 一、能力

`AliyunSmsTransport : ISmsTransport`——阿里云 [SendSms](https://help.aliyun.com/zh/sms/developer-reference/api-dysmsapi-2017-05-25-sendsms)（`2017-05-25`，RPC 风格）+ [ACS3-HMAC-SHA256（V3）](https://help.aliyun.com/zh/sdk/product-overview/v3-request-structure-and-signature) 请求签名，`POST https://dysmsapi.aliyuncs.com/?…`。

- 模板：`TemplateCode` 缺省 + `Templates[TemplateKey]` 场景覆盖。
- 变量：`ParameterNames` 是**白名单 + 改名**（canonical 键 → 模板变量名）；**未配置时仅发送 `code`**（验证码模板仅允许一个变量）；模板声明多个变量时显式列出（如 `{ "code":"code", "minutes":"minutes" }`），映射项缺失或变量名为空白 → `SmsConfigurationException`。
- 模板级语义：`ParameterNames = null` 继承根映射；`ParameterNames = {}`（空映射）= 仅发送 `code`。
- 手机号：`SmsPhoneNumbers.ToE164`（阿里接受 `+86…`）。
- 超时：默认 10s（`TimeoutSeconds`），超时 → `SmsDeliveryException("timeout")`。
- 不重试、不缓存、无持久化；transport 可并发复用。

## 二、配置（由 AuthCenter 嵌套持有）

```jsonc
"TKWF:AuthCenter:Sms": {
  "Provider": "Aliyun",
  "Aliyun": {
    "AccessKeyId": "LTAI…", "AccessKeySecret": "…",
    "SignName": "已审核签名", "RegionId": "cn-hangzhou",
    "TemplateCode": "SMS_123456789",
    "ParameterNames": { "code": "code" },   // 可选：白名单+改名；缺省仅发送 code
    "Templates": {
      "reset": {
        "TemplateCode": "SMS_987654321",
        "ParameterNames": { "code": "code" }   // canonical → 模板变量名（可不配）
      }
    },
    "TimeoutSeconds": 10
  }
}
```

> 本包**不标注** `[Options]`、不独立绑定配置节——配置单源 `TKWF:AuthCenter`（P13）。

## 三、前置条件（商务）

1. **签名**与**模板**均须审核通过（国内签名还需运营商实名报备，约 5–10 工作日）。
2. 签名/模板未审核 → `isv.SMS_SIGNATURE_ILLEGAL` / `isv.SMS_TEMPLATE_ILLEGAL`（映射 502，码原样透出）。
3. `x-acs-date` 须在 15 分钟内（UTC）；`x-acs-signature-nonce` 每请求唯一。

## 四、错误映射

| 场景 | 异常 | 调用方 HTTP |
|---|---|---|
| 缺 `AccessKeyId/AccessKeySecret/SignName/RegionId/TemplateCode` | `SmsConfigurationException` | 503 |
| `Code != "OK"` | `SmsDeliveryException`（`Code`/`Message`/`RequestId`） | 502 |
| HTTP 非 2xx（JSON 体） | `SmsDeliveryException`（保留厂商码 + 状态码） | 502 |
| 超时 / 响应不可解析 | `SmsDeliveryException`（`timeout`/`http_*`） | 502 |

## 五、测试

`_Tests/Extension.Sms.Aliyun.Tests`（17 用例）：官方「固定参数示例」canonical 哈希 `7ea06492…` + 签名 `06563a9e…`、RFC3986 编码、请求形状、默认仅 code / 显式白名单 / 映射缺失与空白名、成功/业务错误/HTTP 错误/非法 JSON/缺配置/模板覆盖与改名/超时。
