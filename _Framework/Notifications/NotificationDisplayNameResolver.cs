using System;
using System.Text.Json;
using TKW.Framework.Localization;

namespace TKWF.Ext.Notifications;

/// <summary>
/// 通知显示名解析辅助（V0.8.0——发布快照 + 读时按读者 culture 解析的**单源**判定）。
/// <para>规则（P2 单源 / P7 fail-closed 不静默）：未设 key / 未注册 localizer / 未命中（返回 key 本身）/
/// 译文空白 / 参数 JSON 损坏 / 格式化异常（FormatException）→ 回退快照文本（发布快照或权威 <c>DisplayName</c>）。
/// key 与空串绝不作为显示名返回。</para>
/// <para>发布侧（<see cref="NotificationPublisher"/>）与读侧（REST 查询投影）共用本类——未命中判定不复制。</para>
/// </summary>
internal static class NotificationDisplayNameResolver
{
    /// <summary>发布时快照解析：按当前发布上下文 culture 解析译文；失败回退 <paramref name="fallback"/>。</summary>
    public static string ResolveForPublish(
        string fallback, string? key, System.Collections.Generic.IReadOnlyList<string>? args, IFrameworkLocalizer? localizer)
    {
        if (string.IsNullOrEmpty(key) || localizer is null)
            return fallback;
        if (args is not null && !IsValidArgs(args))
            return fallback;
        return ResolveCore(fallback, key, args, localizer);
    }

    /// <summary>读时解析：按读者当前 culture 解析键 + 参数快照；任一异常/未命中回退 <paramref name="snapshot"/>。</summary>
    public static string? ResolveForRead(
        string? snapshot, string? key, string? argsJson, IFrameworkLocalizer? localizer)
    {
        if (string.IsNullOrEmpty(key) || localizer is null)
            return snapshot;
        if (!TryParseArgs(argsJson, out var args))
            return snapshot;
        return ResolveCore(snapshot ?? string.Empty, key, args, localizer);
    }

    private static string ResolveCore(string fallback, string key, System.Collections.Generic.IReadOnlyList<string>? args, IFrameworkLocalizer localizer)
    {
        var single = localizer[key];
        if (string.IsNullOrWhiteSpace(single) || string.Equals(single, key, StringComparison.Ordinal))
            return fallback;
        if (args is null || args.Count == 0)
        {
            // P2-4：译文含占位符但 args 缺失（旧行/定义后加参数）→ 不展示未格式化模板，回退快照
            if (single.IndexOf('{') >= 0)
            {
                try
                {
                    var noArg = string.Format(single, System.Array.Empty<object>());
                    if (!string.Equals(noArg, single, StringComparison.Ordinal))
                        return fallback;
                }
                catch (FormatException)
                {
                    return fallback;
                }
            }
            return single;
        }

        try
        {
            var objects = new object[args.Count];
            for (var i = 0; i < args.Count; i++) objects[i] = args[i];
            var formatted = localizer[key, objects];
            return string.IsNullOrWhiteSpace(formatted) || string.Equals(formatted, key, StringComparison.Ordinal)
                ? fallback
                : formatted;
        }
        catch (FormatException)
        {
            // 资源模板含未闭合占位符 / 非法格式——数据缺陷不炸读路径，回退快照（P7）
            return fallback;
        }
    }

    private static bool IsValidArgs(System.Collections.Generic.IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
            if (args[i] is null)
                return false;
        return true;
    }

    private static bool TryParseArgs(string? argsJson, out System.Collections.Generic.IReadOnlyList<string>? args)
    {
        args = null;
        if (string.IsNullOrWhiteSpace(argsJson))
            return true;
        try
        {
            var parsed = JsonSerializer.Deserialize<string[]>(argsJson);
            if (parsed is null)
                return false;
            if (!IsValidArgs(parsed))
                return false;
            args = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
