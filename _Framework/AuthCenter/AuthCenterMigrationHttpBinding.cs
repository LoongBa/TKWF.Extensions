using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 账号迁移管理面 HTTP 绑定（v0.27.0 WP-D §3.3——REST 根原始流 3 路由；<b>Web 薄层</b>，不自行接入 WebExtension）：
/// <list type="bullet">
/// <item><c>POST /admin/migration/export</c>（查询串 <c>includePasswordHashes</c>/<c>includeProfile</c>/<c>includePlatformMaps</c>；
/// response 流 <c>application/x-ndjson</c> + <c>Content-Disposition</c> + <c>Cache-Control: no-store</c>）。</item>
/// <item><c>POST /admin/migration/import/preview</c>（body = 包流；200 JSON <c>ImportPlan</c>）。</item>
/// <item><c>POST /admin/migration/import</c>（查询串 <c>policy</c>/<c>forceChangePassword</c>/<c>allowIssuerMismatch</c>；body = 包流；200 JSON <c>ImportResult</c>）。</item>
/// </list>
/// <para>接线（主代理在 <c>AuthCenterWebExtension.DeclareProtocolEndpoints</c> 迁移分支内追加，不调 <c>OnHostRoot()</c> → REST 根
/// <c>{RestBasePath}/{modulePrefix}</c> = <c>/api/auth</c>；<c>RequireAuthorization()</c> 必须）：
/// <code>
/// if (endpointOptions.MigrationEndpointsEnabled)
/// {
///     builder.Map("/admin/migration/export", "POST").RequireAuthorization()
///         .WithHandler((RequestDelegate)AuthCenterMigrationHttpBinding.HandleMigrationExportAsync);
///     builder.Map("/admin/migration/import/preview", "POST").RequireAuthorization()
///         .WithHandler((RequestDelegate)AuthCenterMigrationHttpBinding.HandleMigrationPreviewAsync);
///     builder.Map("/admin/migration/import", "POST").RequireAuthorization()
///         .WithHandler((RequestDelegate)AuthCenterMigrationHttpBinding.HandleMigrationImportAsync);
/// }
/// </code></para>
/// <para>错误模型：领域 <see cref="DomainException"/> 原样向上抛由 <c>WebExceptionMiddleware</c> 统一映射 RFC 9457；
/// 仅 <see cref="MigrationBundleTooLargeException"/>（不继承 DomainException）在本层捕获——响应未开始写时输出 413 RFC 9457
/// （<c>errorCode=MIGRATION_BUNDLE_TOO_LARGE</c>），响应已开始（导出流中途超限）→ <c>ctx.Abort()</c>。</para>
/// </summary>
internal static class AuthCenterMigrationHttpBinding
{
    private const string ProblemContentType = "application/problem+json; charset=utf-8";
    private const string NdjsonContentType = "application/x-ndjson";
    private const int DefaultMaxBundleBytes = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    // ─── 路由处理器（RequestDelegate 形态：internal static Task Handler(HttpContext ctx)） ───

    internal static async Task HandleMigrationExportAsync(HttpContext ctx)
    {
        var user = GetUser(ctx);
        var service = user.Use<IAccountMigrationService>();
        var includePasswordHashes = ReadBoolQuery(ctx, "includePasswordHashes", defaultValue: false);
        var includeProfile = ReadBoolQuery(ctx, "includeProfile", defaultValue: true);
        var includePlatformMaps = ReadBoolQuery(ctx, "includePlatformMaps", defaultValue: false);

        ctx.Response.StatusCode = StatusCodes.Status200OK;
        ctx.Response.ContentType = NdjsonContentType;
        ctx.Response.Headers["Content-Disposition"] = "attachment; filename=\"authcenter-migration.ndjson\"";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        try
        {
            await service.ExportAsync(
                new AccountExportRequest(includePasswordHashes, includeProfile, includePlatformMaps),
                ctx.Response.Body,
                ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (MigrationBundleTooLargeException)
        {
            if (!ctx.Response.HasStarted)
            {
                await WriteProblemAsync(
                    ctx,
                    StatusCodes.Status413PayloadTooLarge,
                    "MIGRATION_BUNDLE_TOO_LARGE",
                    "Migration bundle too large",
                    "导出包超过配置的 AuthCenterOptions.Migration.MaxBundleBytes 上限，已中止（未产出截断包）。").ConfigureAwait(false);
            }
            else
            {
                ctx.Abort();
            }
        }
    }

    internal static async Task HandleMigrationPreviewAsync(HttpContext ctx)
    {
        var user = GetUser(ctx);
        var service = user.Use<IAccountMigrationService>();
        try
        {
            var plan = await service.PreviewImportAsync(ctx.Request.Body, ctx.RequestAborted).ConfigureAwait(false);
            await WriteJsonAsync(ctx, plan).ConfigureAwait(false);
        }
        catch (MigrationBundleTooLargeException)
        {
            await WriteProblemAsync(
                ctx,
                StatusCodes.Status413PayloadTooLarge,
                "MIGRATION_BUNDLE_TOO_LARGE",
                "Migration bundle too large",
                "上传的迁移包超过配置的 AuthCenterOptions.Migration.MaxBundleBytes 上限。").ConfigureAwait(false);
        }
    }

    internal static async Task HandleMigrationImportAsync(HttpContext ctx)
    {
        var user = GetUser(ctx);
        var service = user.Use<IAccountMigrationService>();
        var policy = ReadPolicyQuery(ctx, "policy", ImportConflictPolicy.Skip);
        var forceChangePassword = ReadBoolQuery(ctx, "forceChangePassword", defaultValue: false);
        var allowIssuerMismatch = ReadBoolQuery(ctx, "allowIssuerMismatch", defaultValue: false);

        var maxBundleBytes = ResolveMaxBundleBytes(ctx);
        if (ctx.Request.ContentLength is long contentLength && contentLength > maxBundleBytes)
        {
            await WriteProblemAsync(
                ctx,
                StatusCodes.Status413PayloadTooLarge,
                "MIGRATION_BUNDLE_TOO_LARGE",
                "Migration bundle too large",
                "上传的迁移包超过配置的 AuthCenterOptions.Migration.MaxBundleBytes 上限。").ConfigureAwait(false);
            return;
        }

        try
        {
            var result = await service.ImportAsync(
                new ImportRequest(policy, forceChangePassword, allowIssuerMismatch),
                ctx.Request.Body,
                ctx.RequestAborted).ConfigureAwait(false);
            await WriteJsonAsync(ctx, result).ConfigureAwait(false);
        }
        catch (MigrationBundleTooLargeException)
        {
            if (!ctx.Response.HasStarted)
            {
                await WriteProblemAsync(
                    ctx,
                    StatusCodes.Status413PayloadTooLarge,
                    "MIGRATION_BUNDLE_TOO_LARGE",
                    "Migration bundle too large",
                    "上传的迁移包超过配置的 AuthCenterOptions.Migration.MaxBundleBytes 上限。").ConfigureAwait(false);
            }
            else
            {
                ctx.Abort();
            }
        }
    }

    // ─── 辅助 ───

    private static IDomainUser GetUser(HttpContext ctx)
    {
        if (ctx.Items["DomainUser"] is not IDomainUser user)
            throw new InvalidOperationException(
                "已认证领域帧缺失——迁移端点须经 UseWebSession/认证管线且路由声明 RequireAuthorization()。");
        return user;
    }

    private static async Task WriteJsonAsync<T>(HttpContext ctx, T payload)
    {
        ctx.Response.StatusCode = StatusCodes.Status200OK;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        var json = JsonSerializer.Serialize(payload, CamelJson);
        await ctx.Response.WriteAsync(json, ctx.RequestAborted).ConfigureAwait(false);
    }

    private static async Task WriteProblemAsync(HttpContext ctx, int status, string errorCode, string title, string detail)
    {
        if (ctx.Response.HasStarted)
            return;
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = ProblemContentType;
        ctx.Response.Headers["Cache-Control"] = "no-store";
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "about:blank");
            writer.WriteString("title", title);
            writer.WriteNumber("status", status);
            writer.WriteString("errorCode", errorCode);
            writer.WriteString("detail", detail);
            writer.WriteEndObject();
        }
        var json = Encoding.UTF8.GetString(buffer.WrittenSpan);
        await ctx.Response.WriteAsync(json, ctx.RequestAborted).ConfigureAwait(false);
    }

    private static bool ReadBoolQuery(HttpContext ctx, string name, bool defaultValue)
    {
        if (!ctx.Request.Query.TryGetValue(name, out var values) || values.Count == 0 || string.IsNullOrWhiteSpace(values[0]))
            return defaultValue;
        var raw = values[0]!.Trim();
        if (bool.TryParse(raw, out var parsed))
            return parsed;
        throw new DomainException($"查询参数 {name} 必须为 true/false")
        {
            ErrorCode = "MIGRATION_PACKAGE_INVALID",
            HttpStatus = StatusCodes.Status400BadRequest,
        };
    }

    private static ImportConflictPolicy ReadPolicyQuery(HttpContext ctx, string name, ImportConflictPolicy defaultValue)
    {
        if (!ctx.Request.Query.TryGetValue(name, out var values) || values.Count == 0 || string.IsNullOrWhiteSpace(values[0]))
            return defaultValue;
        var raw = values[0]!.Trim();
        if (Enum.TryParse<ImportConflictPolicy>(raw, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
            return parsed;
        throw new DomainException($"查询参数 {name} 非法（仅支持 Skip/Fail/Overwrite）")
        {
            ErrorCode = "MIGRATION_PACKAGE_INVALID",
            HttpStatus = StatusCodes.Status400BadRequest,
        };
    }

    private static int ResolveMaxBundleBytes(HttpContext ctx)
    {
        var configured = ctx.RequestServices?
            .GetService<IOptions<AuthCenterOptions>>()?
            .Value?
            .Migration?
            .MaxBundleBytes;
        return configured is > 0 ? configured.Value : DefaultMaxBundleBytes;
    }
}
