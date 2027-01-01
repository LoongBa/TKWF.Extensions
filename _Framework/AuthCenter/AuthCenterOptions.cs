using System;
using System.Collections.Generic;
using TKW.Framework.Domain;

namespace TKWF.Ext.AuthCenter;

/// <summary>签名密钥配置（方案 §5.4——kid 轮换：JWK RFC 7517 语义，旧密钥签名可验证直到过期）。</summary>
public class SigningKeyConfig
{
    /// <summary>密钥版本标识（JWT header kid）。</summary>
    public string Kid { get; set; } = "";

    /// <summary>RSA 私钥 PEM 文件路径（签发用）。</summary>
    public string? PrivateKeyPath { get; set; }

    /// <summary>公钥 PEM 文件路径（可选，默认从私钥推导）。</summary>
    public string? PublicKeyPath { get; set; }

    /// <summary>签发/验签算法（v0.28.0 §4.7——仅 <c>RS256</c>/<c>ES256</c>，默认 "RS256"；其他值 / 无匹配 Active 条目 →
    /// 启动诊断 AC-DIAG-011 Error fail-fast）。</summary>
    public string Alg { get; set; } = "RS256";
}

/// <summary>登录保护策略配置（方案 §5.6——各认证方式窗口/阈值；对齐需求 §5.4 Oracle N3 补全）。</summary>
public class LoginProtectionOptions
{
    // v0.19.0 Phase 2c：短信发送/校验频控（重发 60s/小时 5/日 20/IP 20/校验尝试 5）已统一归 SmsCode
    // （SmsCodeOptions: TKWF:SmsCode 领域节）；本类不再持有 Sms* 键（避免双源/死配置）。

    /// <summary>OAuth/外部 IdP 每分钟每 IP 尝试上限（默认 10）。V0.21.0 起激活为
    /// <c>POST /login/external/{channelType}</c> 领域前置点检查阈值（<c>TKW.Framework.Utility.RateLimitChecks.IRateLimitCheck</c> key
    /// <c>ext:login:{ip}</c>，1 分钟窗口，fail-closed 429 <c>RATE_LIMITED</c> + 真实 RetryAfterSeconds）；
    /// 仍保留 AuthLoginAttempt 侧审计计数（后置观察）。</summary>
    public int OAuthPerMinutePerIp { get; set; } = 10;

    /// <summary>口令兑换每小时尝试上限（默认 5）。</summary>
    public int RedeemPerHour { get; set; } = 5;

    /// <summary>密码登录 60s 滑窗每 UId/Phone 尝试上限（默认 10——AuthLoginAttempt 审计从域滑窗阈值，防单账号爆破；
    /// AC-05（B 档）起 <c>pwd:login:{identifier}</c> IRateLimitCheck 点检查固定 5 次/10min 对齐文档，不再读本键）。</summary>
    public int PasswordPerMinutePerSubject { get; set; } = 10;

    /// <summary>密码登录每小时每 IP 尝试上限（默认 20——V0.9.0 B.9，AuthLoginAttempt 计数）。</summary>
    public int PasswordPerHourPerIp { get; set; } = 20;

    /// <summary>票据 SPA 兑换每分钟每 IP 尝试上限（默认 10——V0.10.0 P2-4 强制频控，<c>ext:ticket:{ip}</c> key——
    /// <c>IRateLimitCheck</c> 点检查；票 32B 高熵不可枚举，IP 维度纵深防御）。</summary>
    public int TicketRedeemPerMinutePerIp { get; set; } = 10;

    /// <summary>业务兑票端点每分钟每 IP 尝试上限（默认 60——V0.14.0 独立桶 <c>ext:ticket-redeem:{ip}</c>；
    /// 消费方为服务间调用（DMP Merchant 后端出口 IP 集中）——配额语义是「每后端实例」非「每用户」，
    /// 默认取登录桶 6 倍（防重试风暴 + DoS 纵深，非业务限流）；运维可独立调优，不联动登录桶）。
    /// ⚠️ 容量假设：单出口 IP 兑票峰值 &lt; 60/min，超出按本键调优。</summary>
    public int TicketRedeemServicePerMinutePerIp { get; set; } = 60;
}

/// <summary>联邦建号策略（V0.11.0 方案 §6.5 T6 / §6.6——领域决策，Web 层不存在对应开关）。</summary>
public class FederatedProvisioningOptions
{
    /// <summary>外部身份首次登录时自动建号（默认 true）。false → 拒绝建号并返回 <c>ACCOUNT_NOT_PROVISIONED</c>，
    /// 账号须由管理侧预先创建并完成绑定（避免外部 IdP 用户无限自助开户）。</summary>
    public bool AutoProvision { get; set; } = true;
}

/// <summary>
/// 认证中心配置选项（方案 §5.11——TKWF:AuthCenter 节）。
/// <para>[Options("TKWF:AuthCenter")]：SG1 在消费方生成 GeneratedOptionsBindings，宿主启动期自动绑定
/// （对齐 Settings/Navigation/Permissions 先例——模式 A 双通道；亦可在消费方 ConfigureExtensions 编程覆盖）。</para>
/// <para>关键安全门：生产（IsProduction=true）缺签名密钥/默认值 → 拒绝启动（fail-fast，对齐 DMP）；开发自动生成临时密钥 + Warning。</para>
/// </summary>
[Options("TKWF:AuthCenter")]
public class AuthCenterOptions
{
    /// <summary>令牌签发者（iss——auth-instance-id，多实例隔离校验）。</summary>
    public string Issuer { get; set; } = "";

    /// <summary>
    /// 令牌受众（aud——Iter-6 v4.10.71 OAuth 资源服务器中间件配套，2026-10-11）。
    /// <para>非空时签发写 <c>aud</c> claim（值 = 资源服务器 client_id/实例资源标识）——框架中间件强校验 aud
    /// （缺失即 <c>missing_aud</c> 拒，A1），补后独立服务可统一经框架中间件验 AuthCenter token；
    /// 空（默认）= 不写 aud claim（自验路径不强制 aud）。</para>
    /// <para>⚠️ 生产建议：框架中间件场景（<c>OAuthResourceServerWebExtension</c>）必须配置本字段 +
    /// 中间件 <c>Audiences</c> 含同值；自验场景（AuthCenterWebExtension）不强制。</para>
    /// </summary>
    public string? Audience { get; set; }

    /// <summary>RSA 私钥 PEM 路径（当前签发密钥；fail-fast 门）。</summary>
    public string? SigningKeyPath { get; set; }

    /// <summary>公钥 PEM 路径（可选，默认从私钥推导）。</summary>
    public string? PublicKeyPath { get; set; }

    /// <summary>当前签发密钥 kid（SigningKeys 中匹配）。</summary>
    public string CurrentKid { get; set; } = "rsa-key-1";

    /// <summary>签名密钥集合（kid 轮换——验证遍历所有 kid 匹配）。</summary>
    public List<SigningKeyConfig> SigningKeys { get; set; } = [];

    /// <summary>Access Token 有效期（分钟，默认 120）。</summary>
    public int AccessTokenExpirationMinutes { get; set; } = 120;

    /// <summary>Long-lived Token 有效期（天，默认 7——壳端/低敏）。</summary>
    public int LongLivedTokenExpirationDays { get; set; } = 7;

    /// <summary>Refresh Token 有效期（天，默认 30，rotation）。</summary>
    public int RefreshTokenExpirationDays { get; set; } = 30;

    /// <summary>一次性票据有效期（分钟，默认 5）。</summary>
    public int TicketExpirationMinutes { get; set; } = 5;

    /// <summary>启用认证方式（fail-closed——集合外 Provider 不接线；默认 ["sms","password","federated"]——
    /// T5 2026-10-09 三层边界：原 "wechat" 改 "federated"（微信双源 Provider 已删，外部 IdP 认证统一经桥接门面）。</summary>
    public string[] EnabledAuthTypes { get; set; } = ["sms", "password", "federated"];

    /// <summary>票据换取 redirect_uri 白名单（app_id 校验 + 白名单——防跨应用抢先消费）。</summary>
    public string[] RedirectUriWhitelist { get; set; } = [];

    /// <summary>登录保护策略（各认证方式窗口/阈值）。</summary>
    public LoginProtectionOptions LoginProtection { get; set; } = new();

    /// <summary>联邦建号策略（V0.11.0 方案 §6.5 T6——<c>TKWF:AuthCenter:FederatedProvisioning</c>）。</summary>
    public FederatedProvisioningOptions FederatedProvisioning { get; set; } = new();

    /// <summary>令牌黑名单过期清理（V0.21.0——<c>TKWF:AuthCenter:BlacklistCleanup</c> 领域节）。</summary>
    public BlacklistCleanupOptions BlacklistCleanup { get; set; } = new();

    /// <summary>密码策略（V0.9.0 ADR-密码策略与口令协议 决策 5——领域配置节 <c>TKWF:AuthCenter:PasswordPolicy</c>，
    /// Web 层不存在对应开关——安全行为不可由表现层关闭）。</summary>
    public PasswordPolicyOptions PasswordPolicy { get; set; } = new();

    /// <summary>标准协议面（OAuth 2.1 / OIDC）领域配置（v0.28.0 §6.1——领域节 <c>TKWF:AuthCenter:OAuth</c>，P13 领域决策；
    /// 含 KeyRing manifest 路径、TTL、scope→claims、CORS 白名单、限流阈值、客户端 seed、会话空闲 TTL 与清理作业）。
    /// 既有字段语义不变；Web 层不存在对应开关。</summary>
    public OAuthProtocolOptions OAuth { get; set; } = new();

    /// <summary>标准登录交互与因子编排领域配置（v0.26.0 WP-C §6.1——领域节 <c>TKWF:AuthCenter:LoginInteraction</c>，P13 领域决策；
    /// 含登录 UI 地址、<c>auth_request</c> TTL、rehash 开关、第二因素 proof TTL、Email OTP 与限流阈值）。
    /// Web 层仅暴露面开关 <see cref="AuthCenterEndpointOptions.LoginInteractionEndpointsEnabled"/>，无同名双源。</summary>
    public LoginInteractionOptions LoginInteraction { get; set; } = new();

    /// <summary>SCIM 2.0 服务端子集领域配置（v0.27.0 WP-D §5.2——领域节 <c>TKWF:AuthCenter:Scim</c>，P13 领域决策；
    /// 含允许客户端列表（默认空 = 拒绝所有，fail-closed）、必需 scope、分页与限流/请求体上限）。
    /// Web 层仅暴露面开关 <see cref="AuthCenterEndpointOptions.ScimEndpointsEnabled"/>，不存在放宽 SCIM 安全判定的开关。</summary>
    public ScimOptions Scim { get; set; } = new();

    /// <summary>账号迁移领域配置（v0.27.0 WP-D §5.2——领域节 <c>TKWF:AuthCenter:Migration</c>，P13 领域决策；
    /// 含领域能力门（默认 false）、包体上限、包加密口令、KDF 迭代与限流阈值）。
    /// Web 层仅暴露面开关 <see cref="AuthCenterEndpointOptions.MigrationEndpointsEnabled"/>，同名双源禁止。</summary>
    public MigrationOptions Migration { get; set; } = new();

    /// <summary>生产标记（true = fail-fast 门——缺密钥/默认值拒绝启动；开发自动生成 + Warning）。</summary>
    public bool IsProduction { get; set; }
}

/// <summary>
/// 令牌黑名单过期清理配置（V0.21.0——领域节 <c>TKWF:AuthCenter:BlacklistCleanup</c>，P13 领域决策）。
/// <para>启用后：Initializer 系统作用域启动期经 <see cref="TKW.Framework.Domain.BackgroundJobs.IRecurringBackgroundJobManager"/>
/// 注册周期作业 <c>AuthTokenBlacklistCleanupJob</c>（Quartz/Hangfire Provider 必须装配；未装配 → Warning 提示可手工调用
/// <c>ITokenBlacklistCleanupService</c>）。清理幂等；多实例/重复启动重复注册无害（只删过期行）。</para>
/// </summary>
public class BlacklistCleanupOptions
{
    /// <summary>是否启用周期清理（默认 true；装配 Quartz/Hangfire 的消费方自动获得每日 03:00 清理任务）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>周期 cron（Unix 5-field，默认 "0 3 * * *" = 每日 03:00；非法 cron 由 Provider 校验抛错 fail-fast）。</summary>
    public string Cron { get; set; } = "0 3 * * *";

    /// <summary>单批删除条数（默认 500）。</summary>
    public int BatchSize { get; set; } = 500;

    /// <summary>单次清理最多轮数（默认 100；每轮删 BatchSize 条）。</summary>
    public int MaxRounds { get; set; } = 100;
}

/// <summary>密码策略配置（V0.9.0 ADR-密码策略与口令协议 决策 5——复杂度/历史/轮换/初始密码，领域节挂
/// <see cref="AuthCenterOptions.PasswordPolicy"/> <c>TKWF:AuthCenter:PasswordPolicy</c>）。</summary>
public class PasswordPolicyOptions
{
    /// <summary>最小密码长度（默认 8——复杂度校验下限）。</summary>
    public int MinLength { get; set; } = 8;

    /// <summary>密码类别最低数（默认 2——大写/小写/数字/符号中至少含 N 类；0 = 不强制类别）。</summary>
    public int MinCategories { get; set; } = 2;

    /// <summary>历史密码保留代数（默认 3——防重用：新密码不得与最近 N 代相同；0 = 不查历史）。</summary>
    public int HistoryRetentionCount { get; set; } = 3;

    /// <summary>强制轮换周期（天，默认 0 = 关闭——按历史表最近改密时间判定过期）。</summary>
    public int RotationDays { get; set; }

    /// <summary>复杂度/历史/轮换校验是否启用（fail-closed——true 时单入口强制校验，false 时跳过校验但仍记录历史）。</summary>
    public bool EnforcePolicy { get; set; } = true;

    /// <summary>重置码有效期（分钟，默认 30——SMS/Email 找回通道统一 TTL；v0.9.1 配置化替代原硬编码 30）。</summary>
    public int ResetCodeValidityMinutes { get; set; } = 30;

    /// <summary>Email 找回重发间隔（秒，默认 60——对齐 SMS 重发频控；Email 发起独立频控窗口）。</summary>
    public int ResetEmailResendIntervalSeconds { get; set; } = 60;

    /// <summary>Email 找回重置码完成校验尝试上限（15min 窗，按账号 UId 桶；默认 5——镜像 SmsCode <c>VerifyAttemptsPerWindow</c>；超限抛 <c>RateLimitedException</c> RATE_LIMITED；≤0 按 1 兜底）。</summary>
    public int ResetEmailVerifyAttemptsPerWindow { get; set; } = 5;

    /// <summary>Email 找回主题模板（默认 "找回密码验证码"——自建占位符纯文本，不引 PrintTemplates；支持 {code} 占位符）。</summary>
    public string ResetEmailSubjectTemplate { get; set; } = "找回密码验证码";

    /// <summary>Email 找回正文模板（默认含 {code}/{expiresInMinutes} 占位符——自建占位符纯文本，IsHtml=false）。</summary>
    public string ResetEmailBodyTemplate { get; set; } = "您的找回密码验证码：{code}（{expiresInMinutes} 分钟内有效）";
}
