# ADR-Sms-短信接入模块归属与协议实现

## 状态

**已采纳**（2026-12-07，方案 R1/R2 评审 PASS WITH CONDITIONS）。取代历史文档中「短信渠道实现归消费方 / 冻结」的表述（`docs/授权面/v0.4.0-…-开发方案.md` 第 1 项、`docs/适配通知/v0.4.0-…-适配通知.md` 第四节第 1 条）。

## 一、目的与目标

在商务开通前先交付**与厂商 SDK 解耦**的腾讯云/阿里云短信协议模块，使认证中心扩展具备内建生产短信能力：消费方只配置凭证与已审核模板即可发送（零代码），未配置时保持 503 fail-fast。目标状态：`TKWF.Sms.Abstractions`（契约）+ `TKWF.Sms.TencentCloud` / `TKWF.Sms.Aliyun`（纯协议库）+ AuthCenter 组合根装配；三包零第三方 SDK、零 DI 生命周期、零持久化。

## 二、问题

- **归属真空**：AuthCenter 仅有 `ISmsSender` 抽象且文档写「消费方实现」；SmsCode / MFA 各自另有投递抽象（三处并行）。用户 2026-12-01 裁定腾讯云生产实现归认证中心扩展、消费方零实现——与现行文档冲突，且无任何厂商协议实现。
- **契约不匹配**：国内短信必须「签名 + 已审核模板 + 模板变量」，既有 `SmsMessage(Phone, Content)` 只有正文文本，无法映射腾讯 `TemplateParamSet`（有序）/ 阿里 `TemplateParam`（命名）。
- **配置安全**：凭证/模板属于领域安全决策；若按「消费方实现 + 各自配置节」扩散，会出现双源与误配（P13 冲突），也无法满足 T-10 指定的 `TKWF:AuthCenter:Sms:TencentCloud:{...}` 路径。
- **可观测性**：配置缺失（503）与厂商故障（502）必须可区分，否则运维无法判断「没配」还是「对面挂了」。

## 三、使用场景

**适用**：
- 消费方（EduPlatform / DMP-Lite）启用 AuthCenter 短信登录/绑定/找回，希望零代码接入国内短信。
- 商务未开通阶段先完成接线与离线验收（签名单测 + HTTP 形状），开通后仅填配置。
- 未来 SmsCode / MFA 需要内建投递时，复用同一 `ISmsTransport` 写薄适配器。

**不适用**：
- 需要校验服务化的 OTP（Twilio Verify 形态）——同门面换实现，非本 ADR。
- 国际短信区域参数语义（Endpoint 可配但未验证）。
- 发送状态回执轮询/到达率统计/自动重试（明确推迟）。
- SmsCode / MFA 的现成适配器（本迭代非目标，契约预留）。

## 四、决策

| # | 决策 | 理由 |
|---|---|---|
| D1 | **三包**：`TKWF.Sms.Abstractions` + `TKWF.Sms.TencentCloud` + `TKWF.Sms.Aliyun` | 对齐 `Federation.Abstractions` + 平台库先例；契约 ≥2 实现方 + 多潜在消费者（AuthCenter/SmsCode/MFA），契包租金成立；单包会耦合两厂商演进 |
| D2 | 契约 = `SmsDispatchRequest(PhoneNumber, TemplateKey, Parameters, FallbackText)` + `ISmsTransport`；AuthCenter 保留 `ISmsSender` 作为领域缝，`AuthCenterSmsSender` 适配 | 不把 AuthCenter 领域形状泄进协议契约；`TemplateKey` + 命名变量可映射两厂商模板，避免冻结「厂商模板号」 |
| D3 | 配置单源：提供方 POCO 嵌套于 `AuthCenterOptions.Sms`，不标 `[Options]`、不独立绑节 | P13：渠道/凭证/模板=领域安全决策；T-10 指定路径；消除双源（登记为偏离 D1，见下） |
| D4 | 发送时校验（配置缺失 → 503），非启动失败 | 未开通/测试环境须可启动；503 对齐框架 `ServiceNotConfiguredException` 映射 |
| D5 | 阿里云选 **ACS3-HMAC-SHA256（V3）**；腾讯云 TC3-HMAC-SHA256 | V3 为阿里现行推荐且有官方固定向量；腾讯 TC3 为现行标准；均零 SDK |
| D6 | 异常语义：`SmsConfigurationException` → 503；`SmsDeliveryException` → 502（`UpstreamServiceException`）；不重试 | 框架已定义 503/502 语义；短信非幂等，重试产生费用 |
| D7 | AuthCenter **静态引用**两个提供方包，组合根按 `Provider` 选择 | 消费方零代码的前提；包体量小（纯协议类）；拆分触发见下 |

### 平台库分类判据（防越界）

`TKWF.Sms.*` 属**平台库**（非扩展），判据四条同时成立：
1. 包名非 `TKWF.Ext.*` 前缀；
2. 零 DI 注册、零配置绑定、零 Initializer；
3. 零持久化（无实体/Store/ORM）；
4. 永不标注 `[TKWFExtension]`。

任一越界（如引入配置节/DI/持久化/扩展特性）即视为「扩展化」，触发拆分评审（本 ADR D7 的拆分触发：第三提供方出现、单包体量超阈值、或需独立生命周期）。

### 偏离登记

- **偏离 1**：提供方 Options 不标 `[Options]`、不自持配置节（偏离 `Federation.WeChatOptions` 平台库自持先例）。批准依据：用户 T-10 指定路径 + P13 单源；风险：低（反而消除双源）。
- **偏离 2**：AuthCenter 直接引用提供方**实现**包（不走 Abstractions 间接）。合法性前提 = 平台库分类成立（非扩展→扩展依赖，TKWF0022 语义不触发）；批准依据：用户 T-10 + `Federation.*` 先例；风险：提供方包若演化为扩展则依赖语义失效；缓解 = 上文分类判据 + 拆分触发。

## 五、后果

- 正面：消费方零代码；协议单源（厂商报文/签名只在 `TKWF.Sms.*`）；503/502 语义清晰；签名单测离线可验收。
- 代价：AuthCenter NuGet 携带两个提供方包（体量小）；配置面新增 `TKWF:AuthCenter:Sms`（需适配通知）。
- 后续：SmsCode/MFA 适配器、国际短信、回执轮询、多凭证——按触发条件另行立项。
