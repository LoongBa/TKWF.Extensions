# 扩展目录（catalog v1）

> 自动生成（build/gen-catalog.ps1）；commit `b3289d7` · framework `4.10.250`。手工编辑会被 -Check 门禁覆盖。

| 扩展 | kind | 状态 | 版本 | 说明 |
|------|------|------|------|------|
| Account | main | active | 0.6.1 | 账户锁定/解锁、密码重置流程、登录历史与异常检测（消费 SecurityLog 查询）。 |
| Account.Abstractions | abstractions | active | 0.1.2 |  |
| Analytics | main | active | 0.1.1 | spec 文件驱动分析查询，flint JsonDocument 单一真相透传。 |
| Approval | main | active | 0.5.0 | 流程定义/审批实例/审批任务 + 状态机 + 或签/会签 + 委派/加签/抄送/超时，不依赖外部工作流引擎。 |
| AuditLogging | main | active | 0.11.0 | 审计日志持久化（FreeSql）+ SG1 实体 + 查询 API + 统计聚合与清理。 |
| AuditLogging.Abstractions | abstractions | active | 0.4.0 |  |
| AuditLogging.Web | main | active | 0.1.0 | 业务审计受控 REST 读面（列表安全 DTO + 受控详情），opt-in。 |
| AuthCenter | main | active | 0.32.1 | 认证中心：登录/令牌体系（RS256+黑名单+Refresh rotation）、认证矩阵 Provider、外部 IdP 桥接、登录保护、票据换令牌；启动期诊断 AC-DIAG-001~009/010~013/015；标准协议面 v1（2a Discovery/JWKS/UserInfo/Introspect/Revoke/EndSession + 2b 授权码 /authorize /token /client_credentials，默认关，KeyRing 统一）；WP-C 标准登录交互与因子编排（D1 服务端口令写核）；WP-D SCIM 2.0 子集与账号迁移导出/导入（默认关）。 |
| AuthCenter.Abstractions | abstractions | active | 0.9.0 |  |
| AuthCenter.Client | main | active | 0.1.0 | 认证中心私有便捷面的无状态薄客户端（v0.1.0：业务兑票 typed client + RFC 9457 errorCode 类型化异常 + DI 注册 + 测试 handler）；不启用扩展、零实体零 SG1、不建表；不是完整 SDK，标准 OIDC/OAuth2 接入走标准库。 |
| AuthSurface | main | active | 0.7.0 | 口令兑换体系（SHA256+CAS+频控）与我的应用聚合，含批次管理端、批次模板 payload 与兑换尝试日志审计。 |
| BackgroundJobs | main | active | 0.5.0 | 执行历史与业务结果追踪 + 历史清理任务。 |
| BackgroundJobs.Quartz | main | active | 0.1.1 | Quartz AdoJobStore 一键封装（12 表自动建表/集群配置）。 |
| BlobStoring | main | active | 0.5.0 | 二进制大对象本地文件系统存储 + FreeSql 记录 + FileStream 流式下载。 |
| BlobStoring.Abstractions | abstractions | active | 0.2.0 |  |
| Calendar | main | active | 0.4.1 | 日历+事件 CRUD + 重复规则子集（日/周/月/年 + 月末钳制）+ occurrence 查询/合并 + UTC 契约。 |
| Captcha | main | active | 0.2.1 | SVG 人机验证（零第三方依赖）+ 答案 SHA256 + per-challenge 自锁 + 恒 fail-closed；Provider 扩展点。 |
| Captcha.Abstractions | abstractions | active | 0.1.0 |  |
| Dashboard | main | active | 0.1.4 | Metrics 展示层：JSON 描述符 + Widget 数据查询，不引入图表库。 |
| DataDictionary | main | active | 0.4.0 | 数据字典集中管理（定义 + 项 + 按编码查询），VEntity 读模型联邦。 |
| DataPort | main | active | 0.3.0 | 数据导入导出三层架构（核心运行库 + MiniExcel Provider + SG1 持久化），FileHash 幂等，批次重放；CreatedBy 按当前用户写入。 |
| Emailing | main | active | 0.5.0 | SMTP/MailKit 邮件发送 + FreeSql 发送记录 + 指数退避重试；契约在 Emailing.Abstractions。 |
| Emailing.Abstractions | abstractions | active | 0.1.1 |  |
| FeatureManagement | main | active | 0.5.1 | 特性开关：编译期接口判定 + Provider 链分层值 + 类型化读写 + 变更事件广播 + 管理 API（写侧 AllowedProviders fail-closed 校验）。 |
| Federation | main | active | 0.22.0 | 认证体系对外连接层：平台 IdP 连接 + 编排 + /feberation/* 端点，多通道注册与事件回复链。 |
| Federation.Abstractions | abstractions | active | 0.7.1 |  |
| Federation.Alipay | platform | active | 0.4.0 | 支付宝开放平台连接器：RSA2 双向签名 + oauth token/user info + 通知验签（出站换取链）。 |
| Federation.DingTalk | platform | active | 0.5.0 | 钉钉开放平台连接器：扫码/跳转登录 + 事件回调三道闸门（验签/解密/receiveid）+ 加密 JSON 应答。 |
| Federation.Google | platform | active | 0.3.2 | Google 平台 OIDC 通道（OidcChannelBase 派生：public sub 通配 + 端点默认 + 凭证合并）。 |
| Federation.Microsoft | platform | active | 0.3.2 | Microsoft 平台 OIDC 通道（pairwise 复合编码 + tenant 端点模板 + iss 正则白名单）。 |
| Federation.Oidc | platform | active | 0.4.0 | 通用 OIDC 通道基座：OidcChannelBase + 薄委托 Utility.OAuthClient + 自托管 IdP 直配。 |
| Federation.QQ | platform | active | 0.4.2 | QQ 互联连接器（出站-only 精简形态）：code→access_token→/me→openid 一次性链，用户级 token 不缓存。 |
| Federation.WeChat | platform | active | 0.21.0 | 微信公众号连接器：oauth/event 双通道 + 事件回复 handler 三件套 + 菜单与模板消息出站 API + 凭证解析可插拔。 |
| Federation.WeChat.MessageGateway | platform | active | 0.1.2 | 微信消息网关核心判定（路由规则/幂等键/转发决策降级链/熔断），纯逻辑零持久化零 DI。 |
| Federation.WeCom | platform | active | 0.5.0 | 企业微信网关库：双授权流 + 通讯录回调三道闸门（ReceiveId 校验 + echostr）+ external_uid 双策略。 |
| FileManagement | main | active | 0.5.0 | 目录树 + 文件元数据 SHA256/去重 + 版本化 + 配额（用户级）+ 上传 10 步安全链。 |
| HealthCheck | main | active | 0.4.0 | net10 内置 HealthChecks + /health 端点 + 内置 DB 探针；Web 装配钩子。 |
| Identity | main | active | 0.7.2 | 用户/角色/用户角色分配 + PasswordHasher 凭据验证 + VEntity 用户角色视图。 |
| Metrics | main | active | 0.3.1 | 规格文档驱动复合指标计算（复购率/留存/同期群/漏斗/时段桶/比率）+ 指标结果持久化契约。 |
| MFA | main | active | 0.6.2 | TOTP（RFC6238 自研）、短信验证码与微信口令（wechat_code，门控默认关）三方法的绑定/解绑 + 挑战-验证流 + 恢复码；secret AES-GCM 落库。 |
| Navigation | main | active | 0.2.0 | 菜单数据模型 / 贡献机制 / 权限过滤（从主框架迁出）。 |
| Navigation.Abstractions | abstractions | active | 0.1.1 |  |
| Notifications | main | active | 0.8.1 | 站内通知收件箱+订阅+事件驱动通知+多通道（Email/SignalR）+ 用户偏好路由与逐用户权限门控。 |
| Notifications.SignalR | main | active | 0.3.0 | 通知中心 SignalR 实时推送通道（Hub 类型锚 + best-effort 推送 + 端点映射），服务端非 UI。 |
| OrganizationUnit | main | active | 0.6.0 | 树形部门/团队/分组 + 物化路径 Level/Path + 循环防护/删除保护 + 用户关联 + VEntity 下推。 |
| Permissions | main | active | 0.9.10 | 方法级/端点级权限校验，fail-closed，支持多用户批量检查，编译期权限名校验（PERM001）。 |
| Permissions.Abstractions | abstractions | active | 0.2.2 |  |
| Permissions.Validation | tool | active | 0.1.2 |  |
| PrintTemplates | main | active | 0.4.1 | Scriban 沙箱渲染 + 模板版本化（Draft/Active/Archived 生命周期）。 |
| RateLimiting | main | active | 0.3.2 | ASP.NET Core 限流接线（IP/用户分区 + 429/Retry-After），与 Domain [RateLimit] 双层防护。 |
| SecurityLog | main | active | 0.6.0 | 登录/登出/改密/重置/锁定/注册/挑战事件记录 + IP/UA/结果 + 异常检测聚合 + 保留清理。 |
| SecurityLog.Abstractions | abstractions | active | 0.3.0 |  |
| Settings | main | active | 0.4.0 | 全局/用户级配置持久化 + 分层读取。 |
| Sms.Abstractions | abstractions | active | 0.1.0 |  |
| Sms.Aliyun | platform | active | 0.1.0 | 阿里云短信提供方：ACS3-HMAC-SHA256 V3 签名 + SendSms，纯 HttpClient 零第三方 SDK。 |
| Sms.TencentCloud | platform | active | 0.1.0 | 腾讯云短信提供方：TC3-HMAC-SHA256 + SendSms 2021-01-11 + 模板/参数映射，纯 HttpClient。 |
| SmsCode | main | active | 0.3.2 | 短信验证码引擎：SHA256 存储 + 单次消费 CAS + 重发作废旧码 + 频控独立桶 + CAPTCHA 门禁。 |
| SmsCode.Abstractions | abstractions | active | 0.2.1 |  |
| Tagging | main | active | 0.5.0 | 标签存储扩展：批量匹配（AC 自动机 DictMatch）+ Options 配置 + 聚合 SQL 下推。 |
| TrustCenter | main | active | 0.5.1 | 应用间信任中枢：应用注册（白名单/scope/AES-GCM credential）+ token2（ES256 独立密钥/JWKS）+ accesscode。 |
| TrustCenter.Abstractions | abstractions | active | 0.4.0 |  |
| UI.Abstractions | abstractions | active | 0.1.1 |  |
| WeChatChannels | main | active | 0.2.1 | 公众号通道配置（凭证 AES-GCM 密文 + 四唯一键）+ DB 凭证解析两源并存 + 通道注册源 + 能力派生 + 通道治理（连通性测试/结构化影响预检/业务审计/权限定义）。 |
| WeChatChannels.Abstractions | abstractions | active | 0.3.0 |  |
| WeChatOperations | main | active | 0.14.0 | 公众号运营：素材/回复规则/菜单发布链/订阅统计/交互日志 + 消息网关（路由/幂等/转发/熔断）。 |
