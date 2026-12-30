using System;
using System.Net;

namespace TKWF.Ext.AuthCenter.Client;

/// <summary>
/// 认证中心客户端失败的类型化载体（失败契约：网络不可用 / HttpClient 超时 / 非 2xx / 2xx 响应畸形均抛本异常；
/// 调用方 <see cref="System.Threading.CancellationToken"/> 取消不包装，原样透传
/// <see cref="OperationCanceledException"/>）。
/// <para><b>不自动重试</b>：业务兑票为单次消费票据（POST 无幂等键），客户端绝不重试——由调用方按
/// <see cref="ErrorCode"/> 与 <see cref="RetryAfterSeconds"/> 决定是否重新取票或退避后再试。</para>
/// <para><b>安全</b>：异常不携带、不记录 ticket；<see cref="RawBody"/> 为响应体截断副本（最多 2048 字符，超出以省略号标记），
/// 仅用于诊断，切勿回显给终端用户。</para>
/// </summary>
public sealed class AuthCenterClientException : Exception
{
    /// <summary>
    /// 错误码：优先 RFC 9457 ProblemDetails 的 <c>errorCode</c> 扩展字段（大小写容错，透传服务端原始码）；
    /// 服务端缺 <c>errorCode</c> 时以 <c>HTTP_{statusCode}</c> 兜底；客户端侧失败取
    /// <see cref="AuthCenterClientErrorCodes"/> 常量（<see cref="AuthCenterClientErrorCodes.Unavailable"/> /
    /// <see cref="AuthCenterClientErrorCodes.MalformedResponse"/>）。
    /// </summary>
    public string ErrorCode { get; }

    /// <summary>HTTP 状态码（仅非 2xx 响应存在；网络失败 / 超时 / 畸形 2xx 为 null）。</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>
    /// Retry-After 建议等待秒数（仅响应带合法 <c>Retry-After</c> 头时存在：整数秒直取、HTTP-date 按当前时间差值向上取整、
    /// 非法值忽略为 null）。
    /// </summary>
    public int? RetryAfterSeconds { get; }

    /// <summary>ProblemDetails <c>title</c>（容错 PascalCase/camelCase；缺失为 null）。</summary>
    public string? Title { get; }

    /// <summary>ProblemDetails <c>detail</c>（容错 PascalCase/camelCase；缺失为 null）。</summary>
    public string? Detail { get; }

    /// <summary>响应体截断副本（最多 2048 字符；缺失为 null）。</summary>
    public string? RawBody { get; }

    /// <summary>构造客户端异常。</summary>
    /// <param name="errorCode">错误码（必填非空白；见 <see cref="AuthCenterClientErrorCodes"/>）。</param>
    /// <param name="message">异常消息（调用方保证不含 ticket 等机密；空白时以 <paramref name="errorCode"/> 兜底）。</param>
    /// <param name="statusCode">HTTP 状态码（可选）。</param>
    /// <param name="retryAfterSeconds">Retry-After 秒数（可选）。</param>
    /// <param name="title">ProblemDetails title（可选）。</param>
    /// <param name="detail">ProblemDetails detail（可选）。</param>
    /// <param name="rawBody">响应体截断副本（可选）。</param>
    /// <param name="innerException">内联异常（可选；网络/超时/反序列化原始异常）。</param>
    public AuthCenterClientException(
        string errorCode,
        string message,
        HttpStatusCode? statusCode = null,
        int? retryAfterSeconds = null,
        string? title = null,
        string? detail = null,
        string? rawBody = null,
        Exception? innerException = null)
        : base(string.IsNullOrWhiteSpace(message) ? errorCode : message, innerException)
    {
        if (string.IsNullOrWhiteSpace(errorCode))
        {
            throw new ArgumentException("errorCode 不能为空或空白。", nameof(errorCode));
        }

        ErrorCode = errorCode;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        Title = title;
        Detail = detail;
        RawBody = rawBody;
    }
}
