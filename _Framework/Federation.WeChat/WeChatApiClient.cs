using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TKW.Framework.Domain.Exceptions;

namespace TKWF.Federation.WeChat;

/// <summary>
/// 微信公众平台出站 API 客户端（平台网关库——凭证经 <see cref="IWeChatCredentialResolver"/> 可插拔契约解析，
/// V0.4.1 自 <see cref="WeChatOptions.Channels"/> 直读迁移；Oracle P2-4 凭证自持语义保持，不经
/// Authentication <c>IPlatformCredentialService</c>）。
/// <para>出站能力（对齐 Authentication 既有 WeChatApiClient 模式）：</para>
/// <para>① <c>GetAccessTokenAsync</c>——<c>cgi-bin/token</c> access_token L1 缓存
/// （ConcurrentDictionary + SemaphoreSlim 并发锁防 stampede + 提前 5 分钟过期刷新）；</para>
/// <para>② <c>GetOpenIdAsync</c>——<c>sns/oauth2/access_token</c> 网页授权 code 换 openid
/// （AppSecret 服务端持有，结果不缓存——一次性 code）；</para>
/// <para>③ <c>GetUserInfoAsync</c>——<c>sns/userinfo</c> 拉取用户信息（响应裁剪，snsapi_base 场景降级 null）；</para>
/// <para>④ <b>菜单三件套（V0.4.1——自实现不引 Senparc，借鉴微信官方 JSON 结构；token 自管不动显式传参）</b>：
/// <c>CreateMenuAsync</c>（<c>cgi-bin/menu/create</c> POST 全量覆盖——raw JSON 透传，仅验证合法 JSON 对象 +
/// button 非空）/ <c>GetCurrentSelfMenuInfoAsync</c>（<c>cgi-bin/get_current_selfmenu_info</c> 结构化 poco 返回）/
/// <c>DeleteMenuAsync</c>（<c>cgi-bin/menu/delete</c>）。</para>
/// <para>⑤ <b>模板消息出站（V0.19.0——token 内聚型）</b>：<c>SendTemplateMessageAsync</c>
/// （<c>cgi-bin/message/template/send</c> POST；客户端内取 token/缓存/凭证解析；<c>errcode=40001/42001</c>
/// 清缓存重试一次；失败 502 <see cref="UpstreamServiceException"/> / 本地凭证未配置 503
/// <see cref="ServiceNotConfiguredException"/>）。<b>两种出站形态并存</b>：既有方法（菜单/用户信息等）为
/// 「调用方显式传 accessToken 型」，本方法为「token 内聚型」——新增出站 API 一律采用内聚型。</para>
/// <para>HttpClient 经 **typed client** 注入（<c>AddHttpClient&lt;WeChatApiClient&gt;</c>——ctor 收
/// <see cref="HttpClient"/> + <see cref="IWeChatCredentialResolver"/> + ILogger，对齐 Microsoft.Extensions.Http
/// 惯例；Oracle 评审点 5：库纯逻辑 + HttpClient，不引 AspNetCore，入站端点归装配层）。</para>
/// <para>零持久化零 Store（tkwf-extension 铁律）——纯内存态 access_token 缓存。</para>
/// </summary>
public sealed class WeChatApiClient
{
    private const string ApiBase = "https://api.weixin.qq.com";
    private const string TemplateUpstreamName = "wechat:template";
    private static readonly TimeSpan TokenEarlyRefresh = TimeSpan.FromMinutes(5);

    private readonly HttpClient _httpClient;
    private readonly IWeChatCredentialResolver _resolver;
    private readonly ILogger<WeChatApiClient> _logger;

    // L1 缓存：appId → (accessToken, expiresAtUtc)；SemaphoreSlim 并发锁防 stampede（对齐 Authentication 语义）
    private readonly ConcurrentDictionary<string, CachedToken> _tokenCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    /// <summary>
    /// 构造——HttpClient 经 typed client 注入（AddHttpClient&lt;WeChatApiClient&gt;——DI 生命周期托管，避免
    /// HttpClient 悬挂 socket）；<paramref name="resolver"/> <b>非空</b>（DI 容器注入——Oracle P1：
    /// <c>AddWeChatFederationChannels()</c> 已注册缺省 <see cref="OptionsWeChatCredentialResolver"/>，
    /// 不做 ctor 内 fallback 防绕过 DI 生命周期管理）。
    /// </summary>
    public WeChatApiClient(HttpClient httpClient, IWeChatCredentialResolver resolver, ILogger<WeChatApiClient> logger)
    {
        _httpClient = httpClient;
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _logger = logger ?? NullLogger<WeChatApiClient>.Instance;
    }

    /// <summary>
    /// 获取 access_token（<c>cgi-bin/token</c>——L1 缓存 + 并发锁 + 提前 5 分钟过期刷新）。
    /// <para>凭证经 <see cref="IWeChatCredentialResolver"/> 按 <paramref name="appId"/> 精确解析（Oracle P2-4 自持）。
    /// <paramref name="appType"/> 保留签名对齐 Authentication 既有 <c>IWeChatApiClient</c>——本库渠道均为公众号
    /// mp 形态（配置节 <c>TKWF:Federation:WeChat</c>），解析不依赖 appType。</para>
    /// </summary>
    public async Task<string> GetAccessTokenAsync(string appId, string appType, CancellationToken ct = default)
    {
        if (_tokenCache.TryGetValue(appId, out var cached) && cached.ExpiresAtUtc > DateTime.UtcNow)
            return cached.AccessToken;

        await _tokenLock.WaitAsync(ct);
        try
        {
            // 双检（锁内复查缓存）
            if (_tokenCache.TryGetValue(appId, out cached) && cached.ExpiresAtUtc > DateTime.UtcNow)
                return cached.AccessToken;

            var secret = await ResolveCredentialAsync(appId, ct);

            // cgi-bin/token?grant_type=client_credential&appid=&secret=
            var url = $"{ApiBase}/cgi-bin/token?grant_type=client_credential&appid={Uri.EscapeDataString(secret.AppId)}&secret={Uri.EscapeDataString(secret.AppSecret)}";
            using var resp = await _httpClient.GetAsync(url, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("errcode", out var err) && err.GetInt32() != 0)
            {
                // FW-06：40001（invalid credential）/42001（access_token expired）→ 缓存中 token 已失效（或凭证不匹配致新取失败），
                // 先清失效缓存键（下次调用重新获取），再抛异常——最小语义：失效缓存不被陈旧 token 长期占据
                var errCode = err.GetInt32();
                if (errCode == 40001 || errCode == 42001)
                    _tokenCache.TryRemove(appId, out _);
                throw new InvalidOperationException($"微信 access_token 获取失败：{json}");
            }

            var token = root.GetProperty("access_token").GetString()!;
            var expiresIn = root.GetProperty("expires_in").GetInt32();
            _tokenCache[appId] = new CachedToken(token, DateTime.UtcNow.AddSeconds(expiresIn).Subtract(TokenEarlyRefresh));
            return token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    /// <summary>
    /// 凭证明文连通性探测（不触碰 L1 <c>_tokenCache</c>——不复用缓存 token、不写入探测 token、不清理生产缓存）。
    /// <para>经 <see cref="_resolver"/> 解析凭证明文（与生产出站同源：DB 优先降级 Options）；直连 <c>cgi-bin/token</c>
    /// 校验后丢弃 access_token，只返回结构化结果（成功/错误码/errcode/耗时）；<c>Message</c> 脱敏限长，不含 token/secret/URL。</para>
    /// <para>⚠️ 上游副作用：<c>cgi-bin/token</c> 成功签发新 token 会使微信侧旧 token 失效（约 5 分钟宽限）。<b>仅模板消息
    /// <see cref="SendTemplateMessageAsync"/> 遇 40001/42001 自动清缓存重试一次</b>；菜单发布/拉取/删除、OAuth 等直接使用本地缓存
    /// token 的出站调用在本地缓存过期（提前 5 分钟刷新，最长约 2 小时）前可能持续返回 40001/42001，需重试/清缓存/重启进程或等待过期；
    /// <see cref="GetAccessTokenAsync"/> 命中本地缓存时不会校验上游/不会自动清缓存。</para>
    /// <para>调用方取消原样抛出（<see cref="OperationCanceledException"/>）；超时（<see cref="TaskCanceledException"/> 且
    /// ct 未取消 / HttpClient.Timeout）映射为 <c>WECHAT_UPSTREAM_TIMEOUT</c>。</para>
    /// </summary>
    public async Task<WeChatCredentialProbeResult> ProbeCredentialsAsync(string appId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        WeChatChannelConfig? credential;
        try
        {
            credential = await _resolver.ResolveAsync(appId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 凭证解析异常：仅 InvalidOperationException（DbWeChatCredentialResolver 解密失败）归凭证无效；
            // 其余异常（基础设施/未知）归上游错误；仅记录异常类型（不记录可能含敏感信息的消息/堆栈）
            var isCredentialError = ex is InvalidOperationException;
            _logger.LogWarning("微信凭证探测：凭证解析失败（appId={AppId}，异常类型={ExceptionType}）", appId, ex.GetType().Name);
            return Fail(isCredentialError ? "WECHAT_CREDENTIAL_INVALID" : "WECHAT_UPSTREAM_ERROR",
                isCredentialError ? "凭证解析失败" : "凭证解析异常", null);
        }

        if (credential is null || string.IsNullOrWhiteSpace(credential.AppSecret))
            return Fail("WECHAT_CREDENTIAL_MISSING", "凭证未配置", null);

        var url = $"{ApiBase}/cgi-bin/token?grant_type=client_credential&appid={Uri.EscapeDataString(credential.AppId)}&secret={Uri.EscapeDataString(credential.AppSecret)}";
        string json;
        try
        {
            using var resp = await _httpClient.GetAsync(url, ct);
            json = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("微信凭证探测：上游 HTTP {StatusCode}（appId={AppId}）", (int)resp.StatusCode, appId);
                return Fail("WECHAT_UPSTREAM_ERROR", $"微信上游 HTTP {(int)resp.StatusCode}", null);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            // HttpClient.Timeout（非调用方取消）→ 上游超时；其余 TaskCanceled 同归超时（调用方取消已在上方重抛）
            _logger.LogWarning("微信凭证探测超时（appId={AppId}，异常类型={ExceptionType}）", appId, ex.GetType().Name);
            return Fail("WECHAT_UPSTREAM_TIMEOUT", "微信上游超时", null);
        }
        catch (HttpRequestException ex)
        {
            // 不记录异常对象/消息（可能含请求 URL）；仅类型
            _logger.LogWarning("微信凭证探测网络异常（appId={AppId}，异常类型={ExceptionType}）", appId, ex.GetType().Name);
            return Fail("WECHAT_UPSTREAM_ERROR", "微信上游网络异常", null);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Fail("WECHAT_UPSTREAM_ERROR", "微信响应协议异常", null);

            if (root.TryGetProperty("errcode", out var err)
                && err.ValueKind == JsonValueKind.Number
                && err.TryGetInt32(out var errCode)
                && errCode != 0)
            {
                var rawMsg = root.TryGetProperty("errmsg", out var msgElem) && msgElem.ValueKind == JsonValueKind.String
                    ? msgElem.GetString()
                    : null;
                var safeMsg = SanitizeMessage(rawMsg, credential.AppSecret) ?? "微信返回错误";
                var code = errCode switch
                {
                    40001 or 40013 or 40125 or 41002 or 41004 or 40002 => "WECHAT_CREDENTIAL_INVALID",
                    40164 => "WECHAT_IP_NOT_ALLOWED",
                    45009 or 45011 or 45064 => "WECHAT_RATE_LIMITED",
                    _ => "WECHAT_UPSTREAM_ERROR",
                };
                return Fail(code, safeMsg, errCode);
            }

            if (root.TryGetProperty("access_token", out var tokenElem)
                && tokenElem.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(tokenElem.GetString()))
            {
                stopwatch.Stop();
                return new WeChatCredentialProbeResult(true, null, "ok", null, stopwatch.ElapsedMilliseconds);
            }

            return Fail("WECHAT_UPSTREAM_ERROR", "微信响应缺少 access_token", null);
        }
        catch (JsonException ex)
        {
            // 不记录异常对象/响应体（响应/异常可能含敏感信息）
            _logger.LogWarning("微信凭证探测响应解析失败（appId={AppId}，异常类型={ExceptionType}）", appId, ex.GetType().Name);
            return Fail("WECHAT_UPSTREAM_ERROR", "微信响应解析失败", null);
        }

        WeChatCredentialProbeResult Fail(string errorCode, string message, int? upstreamErrCode)
        {
            stopwatch.Stop();
            return new WeChatCredentialProbeResult(false, errorCode, message, upstreamErrCode, stopwatch.ElapsedMilliseconds);
        }
    }

    private static readonly Regex SensitiveQueryPattern = new(
        @"(?i)(secret|access_token|appsecret|app_secret|token)\s*[""']?\s*[:=]\s*[""']?[^""'\s&,}]+",
        RegexOptions.Compiled);

    private static readonly Regex UrlPattern = new(@"https?://\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>探测消息脱敏：移除 URL、凭证明文与敏感键值（key=value / key: value / JSON 形态）、压缩空白并限长（绝不回显 secret/access_token）。</summary>
    private static string? SanitizeMessage(string? message, string? appSecret)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        var normalized = message.Replace('\r', ' ').Replace('\n', ' ');
        if (!string.IsNullOrEmpty(appSecret))
            normalized = normalized.Replace(appSecret, "***", StringComparison.Ordinal);
        normalized = UrlPattern.Replace(normalized, "[url]");
        normalized = SensitiveQueryPattern.Replace(normalized, "$1=***");
        normalized = normalized.Trim();
        if (normalized.Length > 200) normalized = normalized[..200];
        return normalized;
    }

    /// <summary>
    /// 用微信授权 code 换 openid（<c>sns/oauth2/access_token</c>——按发起授权绑定的 AppId 精确解析凭证，
    /// 微信 code 与 AppId 绑定；结果不缓存——一次性 code）。
    /// </summary>
    public async Task<string> GetOpenIdAsync(string appId, string code, CancellationToken ct = default)
    {
        var secret = await ResolveCredentialAsync(appId, ct);

        // sns/oauth2/access_token?appid=&secret=&code=&grant_type=authorization_code（网页授权 code 换 openid）
        var url = $"{ApiBase}/sns/oauth2/access_token?appid={Uri.EscapeDataString(secret.AppId)}&secret={Uri.EscapeDataString(secret.AppSecret)}&code={Uri.EscapeDataString(code)}&grant_type=authorization_code";
        using var resp = await _httpClient.GetAsync(url, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("errcode", out var err) && err.GetInt32() != 0)
            throw new InvalidOperationException($"微信授权 code 换取 openid 失败：{json}");
        return root.GetProperty("openid").GetString()!;
    }

    /// <summary>
    /// 拉取用户信息（<c>sns/userinfo</c>——需 snsapi_userinfo 授权；snsapi_base 仅 openid 无用户信息，降级返回 null）。
    /// </summary>
    public async Task<WeChatUserInfo?> GetUserInfoAsync(string accessToken, string openid, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/sns/userinfo?access_token={Uri.EscapeDataString(accessToken)}&openid={Uri.EscapeDataString(openid)}&lang=zh_CN";
        using var resp = await _httpClient.GetAsync(url, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("errcode", out var err) && err.GetInt32() != 0)
        {
            _logger.LogWarning("微信 sns/userinfo 获取失败：{Json}（snsapi_base 场景无用户信息——返回 null 降级）", json);
            return null;
        }
        return new WeChatUserInfo(
            root.GetProperty("openid").GetString()!,
            root.TryGetProperty("nickname", out var nick) ? nick.GetString() : null,
            root.TryGetProperty("headimgurl", out var av) ? av.GetString() : null,
            root.TryGetProperty("unionid", out var uni) ? uni.GetString() : null);
    }

    /// <summary>
    /// 拉取关注状态（<c>cgi-bin/user/info</c>——subscribe 字段；I2 §3.5 关注状态反查 IFollowChannelQuery 实现源）。
    /// <para>用户未关注（subscribe=0）→ 返回 IsFollowing=false；关注（1）→ true；API 失败（errcode）→ null
    /// （调用方自行处置——对账路径不打 try/catch 兜底，方案 §3.5）。</para>
    /// </summary>
    public async Task<WeChatFollowStateInfo?> GetFollowStateAsync(string accessToken, string openid, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/cgi-bin/user/info?access_token={Uri.EscapeDataString(accessToken)}&openid={Uri.EscapeDataString(openid)}";
        using var resp = await _httpClient.GetAsync(url, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("errcode", out var err) && err.GetInt32() != 0)
        {
            _logger.LogWarning("微信 cgi-bin/user/info 拉取失败：{Json}（关注状态反查降级 null）", json);
            return null;
        }
        var subscribed = root.TryGetProperty("subscribe", out var sub) && sub.GetInt32() == 1;
        DateTime? subscribeTime = null;
        if (subscribed && root.TryGetProperty("subscribe_time", out var subTime))
            subscribeTime = DateTimeOffset.FromUnixTimeSeconds(subTime.GetInt64()).UtcDateTime;
        return new WeChatFollowStateInfo(subscribed, subscribeTime);
    }

    /// <summary>
    /// 创建/全量覆盖自定义菜单（<c>cgi-bin/menu/create</c> POST——方案 §3.2.1，自实现不引 Senparc）。
    /// <para><paramref name="menuJson"/> 为<b>完整按钮结构 raw JSON 透传</b>（编辑器自由形态——click/view/
    /// miniprogram/media_id/article_id/view_limited 等类型参数各异）；仅验证<b>合法 JSON 对象 + button 非空数组</b>，
    /// 结构自由形态不做类型化校验。</para>
    /// <para>成功（<c>errcode==0</c>）返回 <c>errmsg</c>（如 "ok"）；失败抛
    /// <see cref="InvalidOperationException"/> 含微信错误码（<c>errcode/errmsg</c> 原文）。</para>
    /// </summary>
    public async Task<string> CreateMenuAsync(string accessToken, string menuJson, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(menuJson);

        // 提交 = raw JSON 透传——仅验证合法 JSON 对象 + button 非空（自由形态不做类型化校验）
        JsonDocument validation;
        try
        {
            validation = JsonDocument.Parse(menuJson);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("菜单 JSON 不是合法 JSON", nameof(menuJson), ex);
        }
        using (validation)
        {
            var root = validation.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("菜单 JSON 必须为合法 JSON 对象（button 数组承载）", nameof(menuJson));
            if (!root.TryGetProperty("button", out var button)
                || button.ValueKind != JsonValueKind.Array
                || button.GetArrayLength() == 0)
                throw new ArgumentException("菜单 JSON 必须包含非空 button 数组", nameof(menuJson));
        }

        var url = $"{ApiBase}/cgi-bin/menu/create?access_token={Uri.EscapeDataString(accessToken)}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(menuJson, Encoding.UTF8, "application/json"),
        };
        using var resp = await _httpClient.SendAsync(req, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var rootResp = doc.RootElement;
        if (rootResp.TryGetProperty("errcode", out var err) && err.GetInt32() != 0)
            throw new InvalidOperationException($"微信菜单创建失败：{json}");

        return rootResp.TryGetProperty("errmsg", out var msg) ? msg.GetString() ?? string.Empty : string.Empty;
    }

    /// <summary>
    /// 拉取当前生效菜单（<c>cgi-bin/get_current_selfmenu_info</c>——方案 §3.2.1，返回结构化 poco 供展示/回填编辑器）。
    /// <para>成功返回 <see cref="WeChatSelfMenuInfoResult"/>（<see cref="WeChatSelfMenuInfoResult.SelfMenuInfo"/>
    /// 可能为 null——<c>is_menu_open</c>=0 / 微信侧未返回 <c>selfmenu_info</c> 时按"无菜单"处理）；
    /// 失败抛 <see cref="InvalidOperationException"/> 含微信错误码（如 46003 菜单不存在）。</para>
    /// </summary>
    public async Task<WeChatSelfMenuInfoResult?> GetCurrentSelfMenuInfoAsync(string accessToken, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/cgi-bin/get_current_selfmenu_info?access_token={Uri.EscapeDataString(accessToken)}";
        using var resp = await _httpClient.GetAsync(url, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("errcode", out var err) && err.GetInt32() != 0)
            throw new InvalidOperationException($"微信当前菜单查询失败：{json}");

        if (!root.TryGetProperty("selfmenu_info", out _))
            return null;   // 未配置菜单（is_menu_open=0 / 字段缺失）→ null（调用方按"无菜单"处理）

        return root.Deserialize<WeChatSelfMenuInfoResult>();
    }

    /// <summary>
    /// 删除当前自定义菜单（<c>cgi-bin/menu/delete</c>——方案 §3.2.1）。成功（<c>errcode==0</c>）无返回；
    /// 失败抛 <see cref="InvalidOperationException"/> 含微信错误码。
    /// </summary>
    public async Task DeleteMenuAsync(string accessToken, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/cgi-bin/menu/delete?access_token={Uri.EscapeDataString(accessToken)}";
        using var resp = await _httpClient.GetAsync(url, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("errcode", out var err) && err.GetInt32() != 0)
            throw new InvalidOperationException($"微信菜单删除失败：{json}");
    }

    /// <summary>
    /// 发送公众号模板消息（<c>cgi-bin/message/template/send</c> POST——token 内聚型出站 API，V0.19.0）。
    /// <para>客户端内取 access_token（L1 缓存 + 并发锁 + 凭证解析），<c>errcode=40001/42001</c>（token 被提前失效）
    /// 清该 <paramref name="appId"/> 缓存键并重试一次（模板请求总次数上限 1 或 2，无第三次）。</para>
    /// <para>错误语义分层：本地凭证未配置（<see cref="IWeChatCredentialResolver.ResolveAsync"/> 未命中）→
    /// <see cref="ServiceNotConfiguredException"/>（503，<c>ServiceName="wechat:template"</c>）；已配置但 token 端点失败/
    /// 模板接口 errcode≠0/HTTP 非 2xx/网络超时/协议异常 → <see cref="UpstreamServiceException"/>（502，
    /// <c>UpstreamName="wechat:template"</c>，<c>UpstreamStatusCode</c> 为 errcode 或 HTTP 状态码）；调用方取消 →
    /// <see cref="OperationCanceledException"/> 原样传播。</para>
    /// <para>安全约束：异常消息不含 access_token / AppSecret / 请求 URL（含 query token）与响应体；日志不含 token/AppSecret/请求 URL，
    /// 仅允许经脱敏截断（遮蔽 token/secret 参数值与模板 value）的响应片段；不记录模板 Data 值。</para>
    /// </summary>
    public async Task SendTemplateMessageAsync(
        string appId,
        WeChatTemplateMessage message,
        CancellationToken ct = default)
    {
        // ① 参数预检（无 HTTP 调用）
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(message.ToUserOpenId, nameof(message.ToUserOpenId));
        ArgumentException.ThrowIfNullOrWhiteSpace(message.TemplateId, nameof(message.TemplateId));
        if (message.Data is null)
            throw new ArgumentNullException(nameof(message.Data), "模板消息 data 不能为 null");
        foreach (var kv in message.Data)
        {
            if (string.IsNullOrWhiteSpace(kv.Key))
                throw new ArgumentException("模板消息 data 键不能为空白", nameof(message.Data));
            if (kv.Value is null)
                throw new ArgumentException($"模板消息 data 值不能为 null：key={kv.Key}", nameof(message.Data));
        }

        // ② token 获取（内聚型）
        var token = await GetTemplateTokenAsync(appId, ct);

        // ③ 首次发送
        var (errCode, errMsg) = await SendTemplateCoreAsync(appId, token, message, ct);
        if (errCode == 0)
            return;
        if (errCode != 40001 && errCode != 42001)
            throw BuildTemplateUpstreamException(errCode, errMsg);

        // ④ 失效重试（仅一次）：清该 appId 缓存键 → 重取 token → 再发一次（无第三次）
        _tokenCache.TryRemove(appId, out _);
        _logger.LogWarning(
            "微信模板消息 access_token 失效（appId={AppId}, errcode={ErrCode}）——清缓存并重试一次",
            appId, errCode);

        var token2 = await GetTemplateTokenAsync(appId, ct);
        var (errCode2, errMsg2) = await SendTemplateCoreAsync(appId, token2, message, ct);
        if (errCode2 == 0)
            return;
        if (errCode2 == 40001 || errCode2 == 42001)
            _tokenCache.TryRemove(appId, out _);
        throw BuildTemplateUpstreamException(errCode2, errMsg2);
    }

    /// <summary>模板消息 token 获取 + 失败归因（未配置 → 503 <see cref="ServiceNotConfiguredException"/>；
    /// 已配置但 token 端点失败 → 502 <see cref="UpstreamServiceException"/>；调用方取消原样传播）。</summary>
    private async Task<string> GetTemplateTokenAsync(string appId, CancellationToken ct)
    {
        try
        {
            return await GetAccessTokenAsync(appId, "mp", ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 失败路径复查凭证解析器（权威判据：返回 null = 未配置；仅失败路径，happy path 零开销）
            bool isConfigured;
            try
            {
                isConfigured = await _resolver.ResolveAsync(appId, CancellationToken.None) is not null;
            }
            catch (Exception)
            {
                // 复查自身抛异常——无法确认未配置，按上游/未知失败处理（502）
                // 异常消息仅含 appId（不嵌入 ex.Message——防上游响应/请求 URL 透出 token/secret）；原始异常保留为 InnerException
                throw new UpstreamServiceException(
                    TemplateUpstreamName,
                    $"微信 access_token 获取失败（appId={appId}；凭证解析器复查异常）",
                    upstreamStatusCode: null,
                    innerException: ex);
            }

            if (!isConfigured)
                throw new ServiceNotConfiguredException(
                    TemplateUpstreamName,
                    $"微信凭证未配置：appId={appId}（模板消息出站需要 IWeChatCredentialResolver 命中）",
                    innerException: ex);

            throw new UpstreamServiceException(
                TemplateUpstreamName,
                $"微信 access_token 获取失败（appId={appId}）",
                upstreamStatusCode: null,
                innerException: ex);
        }
    }

    /// <summary>模板消息单次发送（构造请求 + HTTP 非 2xx / 网络 / 协议异常落型 + 解析 errcode）。</summary>
    private async Task<(int ErrCode, string ErrMsg)> SendTemplateCoreAsync(
        string appId,
        string accessToken,
        WeChatTemplateMessage message,
        CancellationToken ct)
    {
        var request = new TemplateSendRequest(
            message.ToUserOpenId,
            message.TemplateId,
            string.IsNullOrWhiteSpace(message.Url) ? null : message.Url,
            message.Data.ToDictionary(kv => kv.Key, kv => new TemplateDataValue(kv.Value)));
        var url = $"{ApiBase}/cgi-bin/message/template/send?access_token={Uri.EscapeDataString(accessToken)}";

        string json;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json"),
            };
            using var resp = await _httpClient.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                // 异常消息仅含 HTTP 状态码（不嵌入响应体——反向代理错误页可能回显含 access_token 的请求 URL）；
                // 脱敏后的截断片段仅进日志
                _logger.LogWarning(
                    "微信模板消息发送失败：HTTP {StatusCode}（appId={AppId}，响应片段={Snippet}）",
                    (int)resp.StatusCode, appId, ToSafeLogSnippet(body));
                throw new UpstreamServiceException(
                    TemplateUpstreamName,
                    $"微信模板消息发送失败：HTTP {(int)resp.StatusCode}",
                    upstreamStatusCode: (int)resp.StatusCode);
            }
            json = body;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (UpstreamServiceException)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            // HttpClient.Timeout（非调用方取消）→ 上游超时
            throw new UpstreamServiceException(
                TemplateUpstreamName, "微信模板消息发送超时", upstreamStatusCode: null, innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            // 异常消息仅含 appId（不嵌入 ex.Message——防请求 URL 细节透出）；原始异常保留为 InnerException
            throw new UpstreamServiceException(
                TemplateUpstreamName, $"微信模板消息发送网络异常（appId={appId}）", upstreamStatusCode: null, innerException: ex);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("errcode", out var err)
                || err.ValueKind != JsonValueKind.Number
                || !err.TryGetInt32(out var errCode))
            {
                // 异常消息不含原始响应体（防回显 token/URL）；脱敏截断片段仅进日志
                _logger.LogWarning(
                    "微信模板消息响应协议异常：缺少合法 errcode（appId={AppId}，响应片段={Snippet}）",
                    appId, ToSafeLogSnippet(json));
                throw new UpstreamServiceException(
                    TemplateUpstreamName,
                    "微信模板消息响应协议异常：缺少合法 errcode",
                    upstreamStatusCode: null);
            }

            var errMsg = root.TryGetProperty("errmsg", out var msg) && msg.ValueKind == JsonValueKind.String
                ? msg.GetString() ?? string.Empty
                : string.Empty;
            if (errCode == 0)
                _logger.LogDebug(
                    "微信模板消息发送成功（appId={AppId}, msgid={MsgId}）",
                    appId,
                    root.TryGetProperty("msgid", out var mid) ? mid.ToString() : "-");
            return (errCode, errMsg);
        }
        catch (JsonException ex)
        {
            throw new UpstreamServiceException(
                TemplateUpstreamName, "微信模板消息响应不是合法 JSON", upstreamStatusCode: null, innerException: ex);
        }
    }

    /// <summary>模板消息上游失败落型（消息含 errcode/errmsg，不含 token/URL）。</summary>
    private static UpstreamServiceException BuildTemplateUpstreamException(int errCode, string errMsg)
        => new(
            TemplateUpstreamName,
            $"微信模板消息发送失败：errcode={errCode} errmsg={errMsg}",
            upstreamStatusCode: errCode);

    private const int MaxLogSnippetLength = 200;

    // 覆盖 key=value / key: value、可选引号（JSON `"access_token": "x"`）、URL 编码 `%3D`
    private static readonly Regex SensitiveParamRegex = new(
        @"(?i)\b(access_token|secret|appsecret|app_secret)""?\s*(?:%3D|[:=])\s*""?[^&\s""'<>]+",
        RegexOptions.Compiled);

    // 模板 data 值回显（如代理记录请求体 `"value":"123456"`）→ 遮蔽
    private static readonly Regex TemplateValueRegex = new(
        @"""(?i:value)""\s*:\s*""[^""]*""",
        RegexOptions.Compiled);

    /// <summary>日志用响应片段脱敏：截断至 200 字符（不拆代理对）+ 遮蔽 access_token/secret 等参数值（含引号/JSON/URL 编码形态）
    /// 与模板 `value` 值。仅用于日志，异常消息不嵌入响应体。</summary>
    private static string ToSafeLogSnippet(string? body)
    {
        if (string.IsNullOrEmpty(body))
            return string.Empty;
        var cut = Math.Min(body.Length, MaxLogSnippetLength);
        if (cut < body.Length && char.IsHighSurrogate(body[cut - 1]))
            cut--;
        var snippet = SensitiveParamRegex.Replace(body[..cut], "$1=***");
        return TemplateValueRegex.Replace(snippet, "\"value\":\"***\"");
    }

    /// <summary>
    /// 凭证解析——经 <see cref="IWeChatCredentialResolver"/>（V0.4.1 可插拔契约；缺省
    /// <see cref="OptionsWeChatCredentialResolver"/> 读 <see cref="WeChatOptions.Channels"/> 按 AppId 精确匹配——
    /// Oracle P2-4 凭证自持，不经 Authentication；未命中 → 抛凭证未配置异常（现状 <c>ResolveCredential</c> 语义迁移）。
    /// </summary>
    private async Task<WeChatChannelConfig> ResolveCredentialAsync(string appId, CancellationToken ct)
    {
        var config = await _resolver.ResolveAsync(appId, ct);
        return config
            ?? throw new InvalidOperationException($"微信凭证未配置：appId={appId}（IWeChatCredentialResolver 未命中——Channels 无匹配项或为空）");
    }

    private sealed record CachedToken(string AccessToken, DateTime ExpiresAtUtc);

    private sealed record TemplateDataValue([property: JsonPropertyName("value")] string Value);

    private sealed record TemplateSendRequest(
        [property: JsonPropertyName("touser")] string ToUser,
        [property: JsonPropertyName("template_id")] string TemplateId,
        [property: JsonPropertyName("url"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url,
        [property: JsonPropertyName("data")] IReadOnlyDictionary<string, TemplateDataValue> Data);
}
