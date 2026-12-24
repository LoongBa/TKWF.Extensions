namespace TKWF.Ext.MFA;

/// <summary>
/// 多因素认证配置选项。
/// <para>通过 <c>services.AddOptions&lt;MfaOptions&gt;().BindConfiguration("TKWF:Mfa")</c> 绑定（模式 A 双通道）。</para>
/// <para>Oracle 评审（bg_025c18fc）Q7 全部默认值确认合理。</para>
/// </summary>
public class MfaOptions
{
    /// <summary>挑战票据/SMS 码 TTL（秒，默认 5 分钟——对齐 OAuthTicket/SmsRecord 同窗）。</summary>
    public int ChallengeTtlSeconds { get; set; } = 300;

    /// <summary>TOTP 时间步（秒，RFC 6238 标准 30）。</summary>
    public int TotpTimeStepSeconds { get; set; } = 30;

    /// <summary>TOTP 码位数（RFC 6238 标准 6）。</summary>
    public int TotpDigits { get; set; } = 6;

    /// <summary>TOTP 前后容差窗口（±1 步防时钟漂移，对齐 Google Authenticator）。</summary>
    public int TotpClockSkewWindows { get; set; } = 1;

    /// <summary>验证尝试频控上限（滑动窗口内最大尝试次数，默认 5 次）。</summary>
    public int MaxVerifyAttemptsPerWindow { get; set; } = 5;

    /// <summary>验证尝试频控窗口（分钟，默认 5 分钟）。</summary>
    public int VerifyAttemptWindowMinutes { get; set; } = 5;

    /// <summary>短信发码每用户小时上限（默认 5 条；&lt;=0 时按 1 处理——⚠️ 多实例部署内存窗口不跨实例，须外部限流器或单实例，Oracle C8）。</summary>
    public int SmsMaxPerHour { get; set; } = 5;

    /// <summary>恢复码数量（默认 8——Google/ABP 10 码同量级；格式 8 位字母数字去易混淆字符）。</summary>
    public int RecoveryCodeCount { get; set; } = 8;

    /// <summary>
    /// MFA secret AES-GCM 密钥派生文件路径（TOTP secret 加解密；前 32 字节）。
    /// <para>⚠️ 生产（<see cref="IsProduction"/>）缺此配置 → fail-fast 拒启动（对齐 Authentication SecretEncryptionKeyPath 策略）。</para>
    /// </summary>
    public string? SecretEncryptionKeyPath { get; set; }

    /// <summary>生产环境门（true = 密钥缺失 fail-fast 拒启动；false = 开发生成临时密钥 + Warning）。</summary>
    public bool IsProduction { get; set; }

    /// <summary>微信口令通道配置（TKWF:Mfa:WeChatCode）。</summary>
    public MfaWeChatCodeOptions WeChatCode { get; set; } = new();
}

/// <summary>微信口令 MFA 通道配置（TKWF:Mfa:WeChatCode 节——领域决策，无表现层开关；P13）。</summary>
public class MfaWeChatCodeOptions
{
    /// <summary>微信口令通道总开关（默认 false fail-closed——关闭时 GetEnabledMethodsAsync 不列出 wechat_code，直调 Enroll/ConfirmEnroll/RequestChallenge/VerifyChallenge 拒绝）。</summary>
    public bool Enabled { get; set; }

    /// <summary>每用户每小时发送上限（默认 5——IRateLimitCheck key mfa:wechat_code:user:{userId}；&lt;=0 时按 1 处理）。</summary>
    public int MaxPerHour { get; set; } = 5;
}
