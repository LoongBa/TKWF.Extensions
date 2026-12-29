# TKWF.Ext.SmsCode.Abstractions 短信验证码契约包技术规范

**状态**: 契约包（Abstractions） | **版本**: **V0.2.1（已发布 tag `SmsCode.Abstractions/v0.2.1`，2026-12-26；前版 V0.1.0 功能线 2026-12-22——Phase 2c：自 SmsCode 抽出契约，AuthCenter 短信委托经此契约）** | **框架**: .NET 10 | **依赖**: `TKWF.Domain`（CPM，仅 `IDomainService` 契约）

---

## 一、定位

短信验证码引擎（`TKWF.Ext.SmsCode`）的跨扩展/消费方契约包——**零实体、零 SG1、零持久化、零运行时实现**。

| 项 | 说明 |
|----|------|
| 包名 | `TKWF.Ext.SmsCode.Abstractions`（MinVerTagPrefix `SmsCode.Abstractions/v`） |
| 命名空间 | `TKWF.Ext.SmsCode`（与主包同命名空间，消费方仅需 `using TKWF.Ext.SmsCode;`） |
| 使用方 | 消费方（实现 `ISmsSender` / `ISmsCodeScopeResolver`，调用 `ISmsCodeService`）；**AuthCenter v0.19.0 起**委托本契约实现短信验证/登录/找回；SmsCode 主包实现本契约 |
| 不含 | 引擎实现、实体/SG1 数据底座、Options、频控/落库/门禁逻辑——全部归 `TKWF.Ext.SmsCode` 主包 |

---

## 二、契约清单

| 类型 | 角色 | 说明 |
|------|------|------|
| `SmsScenes` | 场景常量 | v0.2.0 闭集：`login` / `register` / `bind` / `reset`（未知场景 fail-closed） |
| `SmsMessage` | 消息 record | `(Phone, Content, Code?, Scene?, ExpiresInMinutes?)`——v0.2.0 加性模板变量，两参构造仍可用 |
| `ISmsSender` | SPI | 消费方实现发送渠道（TryAdd 语义；生产未装配 503 / dev mock 日志） |
| `ISmsCodeScopeResolver` | SPI | 租户维度作用域（DMP：`merchant:{MerchantUId}`；空串=无租户；null=缺失 fail-closed） |
| `ISmsCodeService` | 服务门面 | `IDomainService`；`SendCodeAsync(scene, subject, deliveryTarget, captchaToken, ct)` / `VerifyCodeAsync(scene, subject, code, ct)`——经 `User.Use<ISmsCodeService>()` 调用（AOP 帧内） |
| `SmsCodeSendResult` / `SmsCodeSendFailure` | 类型化结果 | `Sent` / `Failure`（`None`/`CaptchaFailed`/`RateLimited`/`SenderUnavailable`/`UnknownScene`/`ScopeMissing`）/ `RetryAfterSeconds` |
| `SmsCodeVerifyResult` / `SmsCodeFailure` | 类型化结果 | `Verified` / `Failure`（`None`/`NotFound`/`Expired`/`Mismatch`/`RateLimited`/`UnknownScene`/`ScopeMissing`）/ `RetryAfterSeconds`（频控命中时真实剩余等待秒，≥1；非频控为 null） |

> **错误契约分层**：引擎层返回类型化结果；HTTP 错误码映射归消费方门面/端点层（AuthCenter 映射表见 `docs/AuthCenter/v0.19.0-Phase2c-SMS双引擎收敛-方向评估与方案.md` §六.1）。

---

## 三、引用方式

```xml
<!-- DLL 模式 / 项目引用：跨扩展或消费方实现 ISmsSender 时引用契约包 -->
<ProjectReference Include="..\..\_Framework\SmsCode.Abstractions\TKWF.Ext.SmsCode.Abstractions.csproj" />
<!-- 运行时还需 SmsCode 主包（引擎实现）——契约包不携带实现 -->
<ProjectReference Include="..\..\_Framework\SmsCode\TKWF.Ext.SmsCode.csproj" />
```

- NuGet 模式：`PackageReference Include="TKWF.Ext.SmsCode.Abstractions"`（版本集中 `Directory.Packages.props`）。
- 消费方启用 SmsCode 扩展：`[TKWFEnabledExtension(typeof(SmsCodeExtensionInitializer<>))]` + `registry.Enable("SmsCode")`（见 `_Framework/SmsCode/README.md`）。

---

## 四、变更记录

| 日期 | 版本 | 变更 |
|------|------|------|
| 2026-12-22 | v0.1.0 | Phase 2c（Oracle 方向 A）：自 `TKWF.Ext.SmsCode` 抽出 `ISmsCodeService`/`ISmsSender`/`SmsMessage`/`SmsScenes`/结果类型/`ISmsCodeScopeResolver`；`SmsMessage` 加性模板变量 `Code/Scene/ExpiresInMinutes`；场景闭集扩 `register/bind/reset`（login RequiresCaptcha=true 不变，其余默认 false） |
