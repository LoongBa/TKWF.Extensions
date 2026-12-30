namespace TKWF.Ext.AuthCenter;

/// <summary>标准登录交互与因子编排领域配置（v0.26.0 WP-C §6.1——领域节 <c>TKWF:AuthCenter:LoginInteraction</c>，
/// 挂 <see cref="AuthCenterOptions.LoginInteraction"/>）。
/// <para>P13 领域决策：登录 UI 同源策略、句柄/挑战 TTL、rehash 开关、第二因素 proof TTL、限流阈值等安全决策全部由领域持有；
/// Web 层仅暴露面开关 <see cref="AuthCenterEndpointOptions.LoginInteractionEndpointsEnabled"/>（不存在同名双源）。</para></summary>
public class LoginInteractionOptions
{
    /// <summary>登录 UI 地址（默认 null）：相对路径（推荐，如 <c>/auth/login-ui</c>，随宿主根解析 = 与 <c>/authorize</c> 天然同源）
    /// 或绝对 URL（必须与 <see cref="AuthCenterOptions.Issuer"/> 的 scheme+host+port 完全一致，不得含 query/fragment）；
    /// 跨源不支持（启动诊断 AC-DIAG-008）。</summary>
    public string? LoginUiUrl { get; set; }

    /// <summary><c>auth_request</c> 句柄 TTL（秒，默认 300；合法范围 [60, 900]，越界启动 fail-fast）。</summary>
    public int AuthRequestTtlSeconds { get; set; } = 300;

    /// <summary>rehash-on-login 开关（默认 true；领域决策，Web 层无开关）。</summary>
    public bool RehashOnLogin { get; set; } = true;

    /// <summary>第二因素 proof 去重记录 TTL（秒，默认 120；合法范围 [1, 120]，硬上限 120，越界启动 fail-fast）。</summary>
    public int SecondFactorProofTtlSeconds { get; set; } = 120;

    /// <summary>Email OTP 因子配置（验证码长度固定 6 位，不可配弱化）。</summary>
    public EmailOtpOptions EmailOtp { get; set; } = new();

    /// <summary>登录交互频控阈值（领域单一源；全项须 ≥ 1，否则启动 fail-fast）。</summary>
    public LoginInteractionRateLimitOptions RateLimits { get; set; } = new();
}

/// <summary>Email OTP 因子配置（v0.26.0 WP-C §6.1——挂 <see cref="LoginInteractionOptions.EmailOtp"/>）。</summary>
public class EmailOtpOptions
{
    /// <summary>验证码有效期（秒，默认 300）。</summary>
    public int TtlSeconds { get; set; } = 300;

    /// <summary>单个挑战最大尝试次数（默认 5；达到即该挑战作废，后续一律统一失败）。</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>验证码邮件主题模板（默认 "登录验证码"）。</summary>
    public string SubjectTemplate { get; set; } = "登录验证码";

    /// <summary>验证码邮件正文模板（默认含 <c>{code}</c> / <c>{expiresInMinutes}</c> 占位符）。</summary>
    public string BodyTemplate { get; set; } = "您的登录验证码：{code}（{expiresInMinutes} 分钟内有效）";

    /// <summary>重发间隔（秒，默认 60；对应频控桶 <c>oauth:li:email-otp:resend:{identifier}</c> 的窗口）。</summary>
    public int ResendIntervalSeconds { get; set; } = 60;
}

/// <summary>登录交互频控阈值（v0.26.0 WP-C §5.3——领域单一源；全项须 ≥ 1，否则启动 fail-fast）。
/// <para>键形如 <c>oauth:li:*</c>；未标注的均为 1 分钟窗口。</para></summary>
public class LoginInteractionRateLimitOptions
{
    /// <summary>GET 元数据每 IP 每分钟上限（默认 60；键 <c>oauth:li:meta:{ip}</c>）。</summary>
    public int MetaPerMinutePerIp { get; set; } = 60;

    /// <summary>挑战（标识维）每分钟上限（默认 10；键 <c>oauth:li:challenge:{method}:{identifier}</c>；SMS/Email 实际发送频控归 SmsCode/EmailOtp 自持，不双计数）。</summary>
    public int ChallengePerMinutePerIdentifier { get; set; } = 10;

    /// <summary>挑战 IP 兜底每分钟上限（默认 30；键 <c>oauth:li:challenge-ip:{ip}</c>）。</summary>
    public int ChallengePerMinutePerIp { get; set; } = 30;

    /// <summary>校验（标识维）每 10 分钟上限（默认 5；键 <c>oauth:li:verify:{method}:{identifier}</c>，对齐 <c>pwd:login:{identifier}</c> 口径）。</summary>
    public int VerifyPerTenMinutesPerIdentifier { get; set; } = 5;

    /// <summary>校验 IP 维每小时上限（默认 20；键 <c>oauth:li:verify-ip:{ip}</c>，对齐 <c>PasswordPerHourPerIp=20</c>）。</summary>
    public int VerifyPerHourPerIp { get; set; } = 20;

    /// <summary>第二因素 proof 提交每标识每分钟上限（默认 10；键 <c>oauth:li:proof:{identifier}</c>）。</summary>
    public int ProofPerMinutePerIdentifier { get; set; } = 10;

    /// <summary>Email OTP 重发间隔内上限（默认 1；键 <c>oauth:li:email-otp:resend:{identifier}</c>，窗口 = <see cref="EmailOtpOptions.ResendIntervalSeconds"/> 默认 60s）。</summary>
    public int EmailOtpResendPerInterval { get; set; } = 1;

    /// <summary>Email OTP 每标识每小时上限（默认 5；键 <c>oauth:li:email-otp:hour:{identifier}</c>）。</summary>
    public int EmailOtpPerHourPerIdentifier { get; set; } = 5;

    /// <summary>Email OTP 每标识每日上限（默认 20；键 <c>oauth:li:email-otp:day:{identifier}</c>）。</summary>
    public int EmailOtpPerDayPerIdentifier { get; set; } = 20;

    /// <summary>complete 每 IP 每分钟上限（默认 30；键 <c>oauth:li:complete:{ip}</c>，防探测/爆破）。</summary>
    public int CompletePerMinutePerIp { get; set; } = 30;
}
