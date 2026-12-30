using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using TKW.Framework.Utility.OAuthServer;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 标准协议面 JSON / 重定向序列化辅助（v0.29.0 2b T0——2b/既有协议服务复用单一实现；显式 <see cref="Utf8JsonWriter"/>，
/// AOT 安全 + 精确 snake_case 字段 + 省略 null）。
/// </summary>
internal static class OAuthProtocolJson
{
    /// <summary>构造 OAuth 标准错误体 <c>{error, error_description?, state?}</c>（空值省略键）。</summary>
    public static string SerializeError(OAuthError error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("error", error.Error);
            if (!string.IsNullOrEmpty(error.ErrorDescription))
                writer.WriteString("error_description", error.ErrorDescription);
            if (!string.IsNullOrEmpty(error.State))
                writer.WriteString("state", error.State);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// 构造回跳 <c>Location</c>：在 <paramref name="redirectUri"/> 既有查询串后以 <c>&amp;</c> 追加参数
    /// （参数名/值 <c>Uri.EscapeDataString</c> 编码；值为 null/空的参数跳过；无有效参数时原样返回）。
    /// <para>用法：<c>BuildRedirectLocation(redirectUri, ("code", code), ("state", state), ("iss", iss))</c>。</para>
    /// </summary>
    public static string BuildRedirectLocation(string redirectUri, params (string Name, string? Value)[] parameters)
    {
        if (string.IsNullOrEmpty(redirectUri))
            throw new ArgumentException("redirectUri 不能为空", nameof(redirectUri));

        if (parameters is null || parameters.Length == 0)
            return redirectUri;

        var parts = new List<string>(parameters.Length);
        foreach (var (name, value) in parameters)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(value))
                continue;
            parts.Add(name + "=" + Uri.EscapeDataString(value));
        }

        if (parts.Count == 0)
            return redirectUri;

        var builder = new UriBuilder(redirectUri);
        var existing = builder.Query;
        var appended = string.Join("&", parts);
        builder.Query = string.IsNullOrEmpty(existing) || existing == "?"
            ? appended
            : existing.TrimStart('?') + "&" + appended;
        return builder.Uri.AbsoluteUri;
    }

    /// <summary>序列化 <c>/token</c> 成功响应（<c>access_token</c>/<c>token_type</c>/<c>expires_in</c> + 可选
    /// <c>refresh_token</c>/<c>id_token</c>/<c>scope</c>；空值省略键）。</summary>
    public static string SerializeTokenResponse(ServerTokenResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("access_token", response.AccessToken);
            writer.WriteString("token_type", response.TokenType);
            writer.WriteNumber("expires_in", response.ExpiresIn);
            if (!string.IsNullOrEmpty(response.RefreshToken))
                writer.WriteString("refresh_token", response.RefreshToken);
            if (!string.IsNullOrEmpty(response.IdToken))
                writer.WriteString("id_token", response.IdToken);
            if (!string.IsNullOrEmpty(response.Scope))
                writer.WriteString("scope", response.Scope);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// 在既有 JSON 对象（如 <c>DiscoveryDocumentBuilder.Build</c> 产出的 <see cref="JsonElement"/>）上追加一个布尔属性，
    /// 返回新的 JSON 串（复制既有属性 + 追加 <paramref name="name"/>=<paramref name="value"/>；供
    /// <c>authorization_response_iss_parameter_supported</c> 等框架未配置字段追加使用）。
    /// </summary>
    public static string AppendBooleanProperty(JsonElement document, string name, bool value)
    {
        if (document.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("document 必须是 JSON 对象", nameof(document));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("name 不能为空", nameof(name));

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var property in document.EnumerateObject())
                property.WriteTo(writer);
            writer.WriteBoolean(name, value);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
