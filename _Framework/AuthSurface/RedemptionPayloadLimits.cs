using System;
using System.Text;

namespace TKWF.Ext.AuthSurface;

/// <summary>
/// 兑换码 payload 容量约束（v0.5.0——单/批次模板共用单源）：明文 <b>UTF-8 字节数 ≤ 2800</b>（字符数亦 ≤ 2800）。
/// <para>密文列 <c>PayloadEncrypted</c>/<c>PayloadTemplateEncrypted</c> <c>VARCHAR(4000)</c> 容量保障：
/// AES-GCM 单段 base64(nonce 12 ‖ cipher N ‖ tag 16) 长度 = <c>4*ceil((N+28)/3)</c>，N≤2800 时最大 3772 ≤ 4000；
/// 多字节字符（如中文 3 字节/字）受字节上限约束更紧，避免按字符校验通过后密文越界（PG 22001）。</para>
/// <para>公开契约面（消费方管理端表单预校验同源，避免硬编码漂移）；超限抛 <see cref="ArgumentException"/>（P7 fail-loud）。</para>
/// </summary>
public static class RedemptionPayloadLimits
{
    /// <summary>payload 明文 UTF-8 字节上限（密文列 VARCHAR(4000) 的真实容量口径）。</summary>
    public const int MaxUtf8Bytes = 2800;

    /// <summary>payload 明文字符上限（单字节 ASCII 与 <see cref="MaxUtf8Bytes"/> 同值；多字节字符受字节上限更紧约束）。</summary>
    public const int MaxChars = MaxUtf8Bytes;

    /// <summary>校验 payload 是否在容量上限内；超限抛 <see cref="ArgumentException"/>（空白不在此校验——由调用方按"无 payload"处理）。</summary>
    /// <param name="payload">待校验明文（null 直接通过）。</param>
    /// <param name="paramName">异常参数名（调用方对应参数）。</param>
    public static void Validate(string? payload, string paramName)
    {
        if (payload is null) return;
        var bytes = Encoding.UTF8.GetByteCount(payload);
        if (payload.Length > MaxChars || bytes > MaxUtf8Bytes)
            throw new ArgumentException(
                $"兑换码附加信息 payload 超长——上限 {MaxChars} 字符且 UTF-8 字节数 ≤{MaxUtf8Bytes}（当前 {payload.Length} 字符 / {bytes} 字节）",
                paramName);
    }
}
