namespace TKWF.Ext.AuthSurface;

/// <summary>
/// 兑换业务错误码（镜像 AuthCenter OAuthTicketErrorCodes 范式）——经 BCL <c>AuthenticationException</c> 抛出
/// （<c>new AuthenticationException(RedemptionErrorCodes.Xxx)</c>，对齐 AuthCenter 票据/兑换域惯例）。
/// </summary>
public static class RedemptionErrorCodes
{
    /// <summary>兑换码不存在（无效码）。</summary>
    public const string CodeInvalid = "REDEMPTION_CODE_INVALID";

    /// <summary>兑换码已被兑换（一码一兑）。</summary>
    public const string CodeUsed = "REDEMPTION_CODE_USED";

    /// <summary>兑换码已过期（ExpireAtUtc 已过——顺手惰性翻转 Status=2）。</summary>
    public const string CodeExpired = "REDEMPTION_CODE_EXPIRED";

    /// <summary>兑换码已被吊销（v0.3.0 批次管理端整批/单码吊销——Status=3，CAS 谓词 Status==0 天然排斥）。</summary>
    public const string RedemptionCodeRevoked = "REDEMPTION_CODE_REVOKED";

    // 频控拒绝不属业务错误码（D-001 口径）：兑换尝试频控超限抛框架 RateLimitedException
    // （429 + RATE_LIMITED + 真实 RetryAfterSeconds + Scope=redemption:redeem:{userId}）——
    // 旧 REDEMPTION_TOO_MANY_ATTEMPTS（AuthenticationException → 401）已断代删除，不保留别名。
}

/// <summary>
/// 兑换尝试日志结果常量（v0.5.0）——与 <see cref="RedemptionErrorCodes"/> 同源（失败态直接取错误码字面量，成功态 <see cref="Redeemed"/>），
/// 禁止另立第二套结果词汇。频控拒绝（<see cref="TKW.Framework.Domain.Exceptions.RateLimitedException"/>）不落日志行（防拒绝路径写入放大）。
/// </summary>
public static class RedemptionAttemptResults
{
    /// <summary>兑换成功（Status 翻转 Redeemed）。</summary>
    public const string Redeemed = "REDEEMED";

    /// <summary>无效兑换码（对齐 <see cref="RedemptionErrorCodes.CodeInvalid"/>）。</summary>
    public const string CodeInvalid = RedemptionErrorCodes.CodeInvalid;

    /// <summary>已兑换（对齐 <see cref="RedemptionErrorCodes.CodeUsed"/>）。</summary>
    public const string CodeUsed = RedemptionErrorCodes.CodeUsed;

    /// <summary>已过期（对齐 <see cref="RedemptionErrorCodes.CodeExpired"/>）。</summary>
    public const string CodeExpired = RedemptionErrorCodes.CodeExpired;

    /// <summary>已吊销（对齐 <see cref="RedemptionErrorCodes.RedemptionCodeRevoked"/>）。</summary>
    public const string RedemptionCodeRevoked = RedemptionErrorCodes.RedemptionCodeRevoked;
}
