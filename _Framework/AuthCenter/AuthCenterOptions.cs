using System;
using System.Collections.Generic;
using TKW.Framework.Domain;
using TKWF.Sms;
using TKWF.Sms.Aliyun;
using TKWF.Sms.TencentCloud;

namespace TKWF.Ext.AuthCenter;

/// <summary>验签模式（方案 §5.8/§5.11——VerifyMode）。</summary>
public enum VerifyMode
{
    /// <summary>本地公钥验签（默认——共享公钥本地验签，零网络依赖）。</summary>
    LocalPublicKey = 0,

    /// <summary>远程 introspection（装配层替换 ITokenVerifier 实现）。</summary>
    RemoteIntrospection = 1
}

/// <summary>签名密钥配置（方案 §5.4——kid 轮换：JWK RFC 7517 语义，旧密钥签名可验证直到过期）。</summary>
public class SigningKeyConfig
{
    /// <summary>密钥版本标识（JWT header kid）。</summary>
    public string Kid { get; set; } = "";

    /// <summary>RSA 私钥 PEM 文件路径（签发用）。</summary>
    public string? PrivateKeyPath { get; set; }

    /// <summary>公钥 PEM 文件路径（可选，默认从私钥推导）。</summary>
    public string? PublicKeyPath { get; set; }
}

/// <summary>登录保护策略配置（方案 §5.6——各认证方式窗口/阈值；对齐需求 §5.4 Oracle N3 补全）。</summary>
public class LoginProtectionOptions
{
    /// <summary>短信重发最小间隔（秒，默认 60）。</summary>
    public int SmsResendIntervalSeconds { get; set; } = 60;

    /// <summary>短信每小时每手机号上限（默认 5）。</summary>
    public int SmsHourlyLimitPerPhone { get; set; } = 5;

    /// <summary>短信每天每手机号上限（默认 20）。</summary>
    public int SmsDailyLimitPerPhone { get; set; } = 20;

    /// <summary>短信每小时每 IP 上限（默认 20）。</summary>
    public int SmsHourlyLimitPerIp { get; set; } = 20;

    /// <summary>短信校验每账号每小时尝试上限（默认 5——校验频控）。</summary>
    public int SmsVerifyAttemptsPerHour { get; set; } = 5;

    /// <summary>OAuth 每分钟每 IP 尝试上限（默认 10，AuthLoginAttempt 计数）。</summary>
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
    /// 空（默认）= 不写 aud（向后兼容既有 token 契约，自验路径宽松不强制 aud）。</para>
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

    /// <summary>平台凭证 AES-GCM 密钥派生文件路径（PlatformCredential 加解密）。</summary>
    public string? SecretEncryptionKeyPath { get; set; }

    /// <summary>验签模式（默认本地公钥）。</summary>
    public VerifyMode VerifyMode { get; set; } = VerifyMode.LocalPublicKey;

    /// <summary>登录保护策略（各认证方式窗口/阈值）。</summary>
    public LoginProtectionOptions LoginProtection { get; set; } = new();

    /// <summary>联邦建号策略（V0.11.0 方案 §6.5 T6——<c>TKWF:AuthCenter:FederatedProvisioning</c>）。</summary>
    public FederatedProvisioningOptions FederatedProvisioning { get; set; } = new();

    /// <summary>密码策略（V0.9.0 ADR-密码策略与口令协议 决策 5——领域配置节 <c>TKWF:AuthCenter:PasswordPolicy</c>，
    /// Web 层不存在对应开关——安全行为不可由表现层关闭）。</summary>
    public PasswordPolicyOptions PasswordPolicy { get; set; } = new();

    /// <summary>
    /// 短信投递配置（V0.17.0——领域节 <c>TKWF:AuthCenter:Sms</c>）。
    /// <para>Provider 选择 + 各提供方凭证/模板均在此单源持有；Web 层无对应开关（P13）。
    /// 未配置 Provider 时生产 503、开发日志 mock（既有语义）。</para>
    /// </summary>
    public SmsOptions Sms { get; set; } = new();

    /// <summary>生产标记（true = fail-fast 门——缺密钥/默认值拒绝启动；开发自动生成 + Warning）。</summary>
    public bool IsProduction { get; set; }
}

/// <summary>
/// 短信投递配置（<c>TKWF:AuthCenter:Sms</c>）——提供方选择 + 凭证/模板（单源，P13）。
/// </summary>
public class SmsOptions
{
    /// <summary>提供方（默认 <see cref="SmsProviderKind.None"/> = 未配置：生产 503 / 开发日志 mock）。</summary>
    public SmsProviderKind Provider { get; set; } = SmsProviderKind.None;

    /// <summary>腾讯云配置（<c>TKWF:AuthCenter:Sms:TencentCloud</c>）。</summary>
    public TencentCloudSmsOptions TencentCloud { get; set; } = new();

    /// <summary>阿里云配置（<c>TKWF:AuthCenter:Sms:Aliyun</c>）。</summary>
    public AliyunSmsOptions Aliyun { get; set; } = new();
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

    /// <summary>Email 找回主题模板（默认 "找回密码验证码"——自建占位符纯文本，不引 PrintTemplates；支持 {code} 占位符）。</summary>
    public string ResetEmailSubjectTemplate { get; set; } = "找回密码验证码";

    /// <summary>Email 找回正文模板（默认含 {code}/{expiresInMinutes} 占位符——自建占位符纯文本，IsHtml=false）。</summary>
    public string ResetEmailBodyTemplate { get; set; } = "您的找回密码验证码：{code}（{expiresInMinutes} 分钟内有效）";
}
