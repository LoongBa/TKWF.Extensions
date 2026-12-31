using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.AuthCenter.DTOs;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// SCIM 2.0 用户领域服务（internal，v0.27.0 WP-D §2.2.4/§2.3~§2.9）——每个 public 方法首行 fail-closed 授权：
/// <c>client_id ∈ AuthCenterOptions.Scim.AllowedClientIds</c> 且 <c>Scopes</c> 含 <c>RequiredScope</c>（大小写不敏感集合成员）；
/// 任一不满足 → 403（<c>SCIM_CLIENT_NOT_ALLOWED</c>/<c>SCIM_SCOPE_INSUFFICIENT</c>）+ <c>ClientAuthFailed</c> 安全审计（<c>surface=scim</c>）。
/// <para>其后只做协议映射/预校验编排/写路径委托既有门面（DI004 合规：全部经 <c>User.Use&lt;T&gt;()</c> 懒加载；零 ORM/裸 DAC）。
/// 单 UoW（<see cref="ITransactionManager"/> 缺失降级 + Warning）；停用定序：先 <c>IAuthAccountService.UpdateAsync(IsEnabled=false)</c>
/// 触发标准面 <c>SubjectDisabled</c> 联动，再 <c>ITokenService.RevokeAllForUserAsync(uid,"scim-deactivate")</c> 幂等。</para>
/// <para>业务事实审计：可用性经 <c>User.GetOptionalService&lt;IBusinessAuditWriterAvailability&gt;()</c> 投影判定，装配后经 <c>User.Use&lt;IBusinessAuditWriter&gt;()</c> 解析（v0.11.0 IBusinessAuditWriter : IDomainService）；缺失/写失败仅 Warning（SCIM 场景不阻断业务）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class ScimUserService : DomainServiceBase, IScimUserService
{
    private const string UserSchema = "urn:ietf:params:scim:schemas:core:2.0:User";
    private const string ListResponseSchema = "urn:ietf:params:scim:api:messages:2.0:ListResponse";
    private const string PatchOpSchema = "urn:ietf:params:scim:api:messages:2.0:PatchOp";
    private const string ServiceProviderConfigSchema = "urn:ietf:params:scim:schemas:core:2.0:ServiceProviderConfig";
    private const string ResourceTypeSchema = "urn:ietf:params:scim:schemas:core:2.0:ResourceType";
    private const string SchemaSchema = "urn:ietf:params:scim:schemas:core:2.0:Schema";
    private const string ScimV2Prefix = "/scim/v2";

    private const int MaxUidLength = 128;
    private const int MaxDisplayNameLength = 128;
    private const int MaxEmailLength = 64;
    private const int MaxExternalIdLength = 128;
    private const int MaxPhoneLength = 256;

    private static readonly Regex FilterRegex = new(
        "^\\s*([A-Za-z][A-Za-z0-9_.]*)\\s+eq\\s+\"([^\"]*)\"\\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly IOptions<AuthCenterOptions> _options;
    private readonly ILogger<ScimUserService>? _logger;

    private IAccountProvisioningService? _provisioning;
    private IAccountProvisioningService Provisioning => _provisioning ??= User.Use<IAccountProvisioningService>();
    private IAuthAccountService? _accounts;
    private IAuthAccountService Accounts => _accounts ??= User.Use<IAuthAccountService>();
    private IAuthAccountQueryService? _queries;
    private IAuthAccountQueryService Queries => _queries ??= User.Use<IAuthAccountQueryService>();
    private ITokenService? _tokens;
    private ITokenService Tokens => _tokens ??= User.Use<ITokenService>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();
    private AuthAccountEntityDataService? _accountDataService;
    private AuthAccountEntityDataService AccountDataService => _accountDataService ??= User.Use<AuthAccountEntityDataService>();
    private UserProfileEntityDataService? _profiles;
    private UserProfileEntityDataService Profiles => _profiles ??= User.Use<UserProfileEntityDataService>();

    public ScimUserService(
        IDomainUser user,
        IOptions<AuthCenterOptions> options,
        ILogger<ScimUserService>? logger = null) : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger;
    }

    private ScimOptions ScimOptions => _options.Value.Scim ?? new ScimOptions();

    // ─── 首行 fail-closed 授权（§2.2.4/§2.9） ───

    private async Task<ScimEndpointResult?> EnsureScimAuthorizedAsync(ScimServicePrincipal principal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var scim = ScimOptions;
        var allowed = scim.AllowedClientIds;
        var isAllowed = allowed is not null
            && allowed.Any(id => string.Equals(id, principal.ClientId, StringComparison.Ordinal));
        if (!isAllowed)
        {
            await WriteClientAuthFailedAsync(principal.ClientId, "client_not_allowed", ct).ConfigureAwait(false);
            return ScimErrorBodies.Result(403, null, "SCIM_CLIENT_NOT_ALLOWED");
        }

        var requiredScope = scim.RequiredScope;
        var hasScope = !string.IsNullOrWhiteSpace(requiredScope)
            && principal.Scopes is not null
            && principal.Scopes.Any(s => string.Equals(s, requiredScope, StringComparison.OrdinalIgnoreCase));
        if (!hasScope)
        {
            await WriteClientAuthFailedAsync(principal.ClientId, "scope_insufficient", ct).ConfigureAwait(false);
            return ScimErrorBodies.Result(403, null, "SCIM_SCOPE_INSUFFICIENT");
        }

        return null;
    }

    // ─── 静态元数据端点 ───

    public async Task<ScimEndpointResult> GetServiceProviderConfigAsync(ScimServicePrincipal principal, CancellationToken ct = default)
    {
        var denied = await EnsureScimAuthorizedAsync(principal, ct).ConfigureAwait(false);
        if (denied is not null) return denied;

        var scim = ScimOptions;
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteStringArray(writer, "schemas", [ServiceProviderConfigSchema]);
            writer.WriteStartObject("patch");
            writer.WriteBoolean("supported", true);
            writer.WriteEndObject();
            writer.WriteStartObject("bulk");
            writer.WriteBoolean("supported", false);
            writer.WriteNumber("maxOperations", 0);
            writer.WriteNumber("maxPayloadSize", 0);
            writer.WriteEndObject();
            writer.WriteStartObject("filter");
            writer.WriteBoolean("supported", true);
            writer.WriteNumber("maxResults", scim.MaxPageSize);
            writer.WriteEndObject();
            writer.WriteStartObject("changePassword");
            writer.WriteBoolean("supported", false);
            writer.WriteEndObject();
            writer.WriteStartObject("sort");
            writer.WriteBoolean("supported", false);
            writer.WriteEndObject();
            writer.WriteStartObject("etag");
            writer.WriteBoolean("supported", false);
            writer.WriteEndObject();
            writer.WriteStartArray("authenticationSchemes");
            writer.WriteStartObject();
            writer.WriteString("type", "oauthbearer");
            writer.WriteString("name", "OAuth Bearer Token");
            writer.WriteString("description", "Static Bearer Secret Token ({client_id}:{client_secret})");
            writer.WriteBoolean("primary", true);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return new ScimEndpointResult(200, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    public async Task<ScimEndpointResult> GetResourceTypesAsync(ScimServicePrincipal principal, CancellationToken ct = default)
    {
        var denied = await EnsureScimAuthorizedAsync(principal, ct).ConfigureAwait(false);
        if (denied is not null) return denied;

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteStringArray(writer, "schemas", [ListResponseSchema]);
            writer.WriteNumber("totalResults", 1);
            writer.WritePropertyName("Resources");
            writer.WriteStartArray();
            writer.WriteStartObject();
            WriteStringArray(writer, "schemas", [ResourceTypeSchema]);
            writer.WriteString("id", "User");
            writer.WriteString("name", "User");
            writer.WriteString("endpoint", "/Users");
            writer.WriteString("schema", UserSchema);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return new ScimEndpointResult(200, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    public async Task<ScimEndpointResult> GetSchemasAsync(ScimServicePrincipal principal, CancellationToken ct = default)
    {
        var denied = await EnsureScimAuthorizedAsync(principal, ct).ConfigureAwait(false);
        if (denied is not null) return denied;

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteStringArray(writer, "schemas", [ListResponseSchema]);
            writer.WriteNumber("totalResults", 1);
            writer.WritePropertyName("Resources");
            writer.WriteStartArray();
            writer.WriteStartObject();
            WriteStringArray(writer, "schemas", [SchemaSchema]);
            writer.WriteString("id", UserSchema);
            writer.WriteString("name", "User");
            writer.WriteStartArray("attributes");
            foreach (var attribute in new[] { "userName", "name", "emails", "phoneNumbers", "active", "externalId" })
            {
                writer.WriteStartObject();
                writer.WriteString("name", attribute);
                writer.WriteString("mutability", attribute == "userName" ? "readOnly" : "readWrite");
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return new ScimEndpointResult(200, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    // ─── 读 ───

    public async Task<ScimEndpointResult> GetUserAsync(ScimServicePrincipal principal, string? id, CancellationToken ct = default)
    {
        var denied = await EnsureScimAuthorizedAsync(principal, ct).ConfigureAwait(false);
        if (denied is not null) return denied;

        if (string.IsNullOrWhiteSpace(id))
            return ScimErrorBodies.Result(404, null, "resource not found");
        var account = await Queries.GetByUIdAsync(id, ct).ConfigureAwait(false);
        if (account is null)
            return ScimErrorBodies.Result(404, null, "resource not found");

        var profile = await Queries.GetProfileByUIdAsync(id, ct).ConfigureAwait(false);
        var phone = await Factors.GetPrimaryPhoneAsync(id, ct).ConfigureAwait(false);
        return new ScimEndpointResult(200, SerializeUser(account, profile, phone));
    }

    public async Task<ScimEndpointResult> ListUsersAsync(
        ScimServicePrincipal principal, string? filter, string? startIndex, string? count, CancellationToken ct = default)
    {
        var denied = await EnsureScimAuthorizedAsync(principal, ct).ConfigureAwait(false);
        if (denied is not null) return denied;

        var scim = ScimOptions;
        var effectiveStartIndex = 1;
        if (!string.IsNullOrEmpty(startIndex))
        {
            if (!int.TryParse(startIndex, NumberStyles.Integer, CultureInfo.InvariantCulture, out effectiveStartIndex))
                return ScimErrorBodies.Result(400, "invalidValue", "startIndex must be an integer");
            if (effectiveStartIndex < 1)
                return ScimErrorBodies.Result(400, "invalidValue", "startIndex must be >= 1");
        }

        var effectiveCount = scim.DefaultPageSize;
        if (!string.IsNullOrEmpty(count))
        {
            if (!int.TryParse(count, NumberStyles.Integer, CultureInfo.InvariantCulture, out effectiveCount))
                return ScimErrorBodies.Result(400, "invalidValue", "count must be an integer");
            if (effectiveCount < 0)
                return ScimErrorBodies.Result(400, "invalidValue", "count must be >= 0");
        }
        if (effectiveCount > scim.MaxPageSize)
            effectiveCount = scim.MaxPageSize;

        string? filterAttr = null;
        string? filterValue = null;
        if (!string.IsNullOrWhiteSpace(filter))
        {
            var match = FilterRegex.Match(filter);
            if (!match.Success)
                return ScimErrorBodies.Result(400, "invalidFilter", "supported filter is: id|userName|externalId eq \"value\"");
            filterAttr = match.Groups[1].Value.ToLowerInvariant();
            filterValue = match.Groups[2].Value;
            if (filterAttr is not ("id" or "username" or "externalid"))
                return ScimErrorBodies.Result(400, "invalidFilter", "unsupported filter attribute");
        }

        long total;
        List<AuthAccountEntity> items;
        if (filterAttr is "id" or "username")
        {
            var uid = filterValue!;
            total = await AccountDataService.CountAsync(a => a.UId == uid, ct).ConfigureAwait(false);
            items = effectiveCount == 0
                ? new List<AuthAccountEntity>()
                : await AccountDataService.EntitySelectAsync(a => a.UId == uid, effectiveStartIndex - 1, effectiveCount,
                    q => q.OrderBy(a => a.Id), ct).ConfigureAwait(false);
        }
        else if (filterAttr == "externalid")
        {
            var profile = await Profiles.GetByScimExternalIdAsync(filterValue!, ct).ConfigureAwait(false);
            AuthAccountEntity? account = profile is null
                ? null
                : await Queries.GetByUIdAsync(profile.UId, ct).ConfigureAwait(false);
            total = account is null ? 0 : 1;
            items = account is not null && effectiveCount > 0 && effectiveStartIndex == 1
                ? new List<AuthAccountEntity> { account }
                : new List<AuthAccountEntity>();
        }
        else
        {
            total = await AccountDataService.CountAsync(null, ct).ConfigureAwait(false);
            items = effectiveCount == 0
                ? new List<AuthAccountEntity>()
                : await AccountDataService.EntitySelectAsync(null, effectiveStartIndex - 1, effectiveCount,
                    q => q.OrderBy(a => a.Id), ct).ConfigureAwait(false);
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteStringArray(writer, "schemas", [ListResponseSchema]);
            writer.WriteNumber("totalResults", total);
            writer.WriteNumber("startIndex", effectiveStartIndex);
            writer.WriteNumber("itemsPerPage", items.Count);
            writer.WritePropertyName("Resources");
            writer.WriteStartArray();
            foreach (var account in items)
            {
                var profile = await Profiles.GetByUIdAsync(account.UId, ct).ConfigureAwait(false);
                var phone = await Factors.GetPrimaryPhoneAsync(account.UId, ct).ConfigureAwait(false);
                WriteUserInto(writer, account, profile, phone);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return new ScimEndpointResult(200, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    // ─── 写：创建 ───

    public async Task<ScimEndpointResult> CreateUserAsync(ScimServicePrincipal principal, string? body, CancellationToken ct = default)
    {
        var denied = await EnsureScimAuthorizedAsync(principal, ct).ConfigureAwait(false);
        if (denied is not null) return denied;

        if (!TryParseJsonObject(body, out var document, out var parseError))
            return parseError!;
        using var doc = document!;
        var root = doc.RootElement;
        var unsupported = ValidateUnsupportedAttributes(root);
        if (unsupported is not null) return unsupported;

        if (!root.TryGetProperty("userName", out var userNameElement) || userNameElement.ValueKind != JsonValueKind.String)
            return ScimErrorBodies.Result(400, "invalidValue", "userName is required");
        var userName = (userNameElement.GetString() ?? string.Empty).Trim();
        if (!IsValidUid(userName))
            return ScimErrorBodies.Result(400, "invalidValue", "userName is invalid");

        if (root.TryGetProperty("id", out var idElement))
        {
            if (idElement.ValueKind != JsonValueKind.String)
                return ScimErrorBodies.Result(400, "invalidValue", "id must be a string");
            if (!string.Equals(idElement.GetString(), userName, StringComparison.Ordinal))
                return ScimErrorBodies.Result(400, "mutability", "id is immutable");
        }

        var active = true;
        if (root.TryGetProperty("active", out var activeElement))
        {
            if (activeElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return ScimErrorBodies.Result(400, "invalidValue", "active must be a boolean");
            active = activeElement.GetBoolean();
        }

        if (!TryReadDisplayName(root, out _, out var displayName, out var displayError))
            return displayError!;
        if (!TryReadEmailProperty(root, out _, out var email, out var emailError))
            return emailError!;
        if (!TryReadPhoneProperty(root, out _, out var phone, out var phoneError))
            return phoneError!;
        if (!TryReadExternalId(root, out _, out var externalId, out var externalError))
            return externalError!;

        if (externalId is not null && await Profiles.IsScimExternalIdTakenAsync(externalId, null, ct).ConfigureAwait(false))
            return ScimErrorBodies.Result(409, "uniqueness", "externalId already in use");

        if (phone is not null)
        {
            var phoneCheck = await ValidatePhoneAvailableAsync(phone, null, ct).ConfigureAwait(false);
            if (phoneCheck is not null) return phoneCheck;
        }

        var created = false;
        var result = await RunWriteAsync("create", async token =>
        {
            var provision = await Provisioning.ProvisionAsync(
                new ProvisionAccountRequest(userName, Phone: phone, InitialPassword: null), token).ConfigureAwait(false);
            if (!provision.Created)
            {
                var detail = provision.ConflictReason == AccountProvisioningConflictCodes.AccountExists
                    ? "userName already exists"
                    : "phone number already bound";
                return ScimErrorBodies.Result(409, "uniqueness", detail);
            }

            await Profiles.SaveScimFieldsAsync(userName, displayName, email, externalId, token).ConfigureAwait(false);

            if (!active)
            {
                var createdAccount = await Accounts.GetByUIdAsync(userName, token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("SCIM 建号后未查到账号");
                createdAccount.IsEnabled = false;
                createdAccount.UpdateTime = DateTime.UtcNow;
                await Accounts.UpdateAsync(createdAccount, token).ConfigureAwait(false);
                await Tokens.RevokeAllForUserAsync(userName, "scim-deactivate", token).ConfigureAwait(false);
            }

            created = true;
            var account = await Accounts.GetByUIdAsync(userName, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("SCIM 建号后未查到账号");
            var profile = await Profiles.GetByUIdAsync(userName, token).ConfigureAwait(false);
            var primaryPhone = await Factors.GetPrimaryPhoneAsync(userName, token).ConfigureAwait(false);
            return new ScimEndpointResult(
                201,
                SerializeUser(account, profile, primaryPhone),
                Headers: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Location"] = BuildUserLocation(userName),
                });
        }, ct).ConfigureAwait(false);

        if (result.StatusCode == 201 && created)
        {
            await WriteSecurityLogAsync(
                SecurityLogEventTypes.Provision, userName,
                $"operation=scim;surface=scim;action=create;client_id={principal.ClientId}", ct).ConfigureAwait(false);
            await WriteBusinessAuditAsync(principal.ClientId, userName, AuditActionType.Created, "scim-provision",
                new Dictionary<string, object?> { ["action"] = "create" }).ConfigureAwait(false);
        }
        return result;
    }

    // ─── 写：PUT 覆盖 ───

    public async Task<ScimEndpointResult> ReplaceUserAsync(
        ScimServicePrincipal principal, string? id, string? body, CancellationToken ct = default)
    {
        var denied = await EnsureScimAuthorizedAsync(principal, ct).ConfigureAwait(false);
        if (denied is not null) return denied;

        if (string.IsNullOrWhiteSpace(id))
            return ScimErrorBodies.Result(404, null, "resource not found");
        var account = await Queries.GetByUIdAsync(id, ct).ConfigureAwait(false);
        if (account is null)
            return ScimErrorBodies.Result(404, null, "resource not found");

        if (!TryParseJsonObject(body, out var document, out var parseError))
            return parseError!;
        using var doc = document!;
        var root = doc.RootElement;
        var unsupported = ValidateUnsupportedAttributes(root);
        if (unsupported is not null) return unsupported;

        if (root.TryGetProperty("id", out var idElement))
        {
            if (idElement.ValueKind != JsonValueKind.String)
                return ScimErrorBodies.Result(400, "invalidValue", "id must be a string");
            if (!string.Equals(idElement.GetString(), id, StringComparison.Ordinal))
                return ScimErrorBodies.Result(400, "mutability", "id is immutable");
        }
        if (root.TryGetProperty("userName", out var userNameElement))
        {
            if (userNameElement.ValueKind != JsonValueKind.String)
                return ScimErrorBodies.Result(400, "invalidValue", "userName must be a string");
            if (!string.Equals((userNameElement.GetString() ?? string.Empty).Trim(), id, StringComparison.Ordinal))
                return ScimErrorBodies.Result(400, "mutability", "userName is immutable");
        }
        if (root.TryGetProperty("meta", out var metaElement) && metaElement.ValueKind != JsonValueKind.Null)
            return ScimErrorBodies.Result(400, "mutability", "meta is immutable");

        var activeTouched = false;
        var active = account.IsEnabled;
        if (root.TryGetProperty("active", out var activeElement))
        {
            if (activeElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return ScimErrorBodies.Result(400, "invalidValue", "active must be a boolean");
            active = activeElement.GetBoolean();
            activeTouched = true;
        }

        // PUT 未提供的可选属性按清空处理（§2.4）；active 省略保持现状
        if (!TryReadDisplayName(root, out _, out var displayName, out var displayError))
            return displayError!;
        if (!TryReadEmailProperty(root, out _, out var email, out var emailError))
            return emailError!;
        if (!TryReadPhoneProperty(root, out _, out var phone, out var phoneError))
            return phoneError!;
        if (!TryReadExternalId(root, out _, out var externalId, out var externalError))
            return externalError!;

        var precheck = await PrecheckProfileAndPhoneAsync(account, phone, externalId, ct).ConfigureAwait(false);
        if (precheck is not null) return precheck;

        return await ApplyMutationAsync(principal, account, active, activeTouched, displayName, email, externalId,
            phone, phoneTouched: true, "replace", ct).ConfigureAwait(false);
    }

    // ─── 写：PATCH 原子补丁 ───

    public async Task<ScimEndpointResult> PatchUserAsync(
        ScimServicePrincipal principal, string? id, string? body, CancellationToken ct = default)
    {
        var denied = await EnsureScimAuthorizedAsync(principal, ct).ConfigureAwait(false);
        if (denied is not null) return denied;

        if (string.IsNullOrWhiteSpace(id))
            return ScimErrorBodies.Result(404, null, "resource not found");
        var account = await Queries.GetByUIdAsync(id, ct).ConfigureAwait(false);
        if (account is null)
            return ScimErrorBodies.Result(404, null, "resource not found");
        var profile = await Profiles.GetByUIdAsync(id, ct).ConfigureAwait(false);

        if (!TryParseJsonObject(body, out var document, out var parseError))
            return parseError!;
        using var doc = document!;
        var root = doc.RootElement;

        if (!root.TryGetProperty("schemas", out var schemas) || schemas.ValueKind != JsonValueKind.Array
            || !schemas.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.String
                && string.Equals(e.GetString(), PatchOpSchema, StringComparison.Ordinal)))
            return ScimErrorBodies.Result(400, "invalidSyntax", "schemas must include PatchOp");

        if (!root.TryGetProperty("Operations", out var operations) || operations.ValueKind != JsonValueKind.Array)
            return ScimErrorBodies.Result(400, "invalidSyntax", "Operations is required");
        var operationCount = operations.GetArrayLength();
        if (operationCount == 0)
            return ScimErrorBodies.Result(400, "invalidSyntax", "Operations must not be empty");
        var scim = ScimOptions;
        if (operationCount > scim.MaxPatchOperations)
            return ScimErrorBodies.Result(400, "tooMany", $"maxOperations={scim.MaxPatchOperations}");

        // 工作副本（全量预校验后再写——原子）
        var active = account.IsEnabled;
        var activeTouched = false;
        var displayName = profile?.Nickname;
        var email = profile?.Email;
        var externalId = profile?.ScimExternalId;
        var currentPhone = await Factors.GetPrimaryPhoneAsync(id, ct).ConfigureAwait(false);
        var phone = currentPhone;
        var phoneTouched = false;

        foreach (var operation in operations.EnumerateArray())
        {
            if (operation.ValueKind != JsonValueKind.Object)
                return ScimErrorBodies.Result(400, "invalidSyntax", "operation must be an object");
            if (!operation.TryGetProperty("op", out var opElement) || opElement.ValueKind != JsonValueKind.String)
                return ScimErrorBodies.Result(400, "invalidSyntax", "operation op is required");
            var op = opElement.GetString() ?? string.Empty;
            bool isRemove;
            if (string.Equals(op, "remove", StringComparison.OrdinalIgnoreCase)) isRemove = true;
            else if (string.Equals(op, "replace", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(op, "add", StringComparison.OrdinalIgnoreCase)) isRemove = false;
            else return ScimErrorBodies.Result(400, "invalidSyntax", "unsupported operation op");

            if (!operation.TryGetProperty("path", out var pathElement) || pathElement.ValueKind != JsonValueKind.String)
                return ScimErrorBodies.Result(400, "invalidPath", "operation path is required");
            var path = (pathElement.GetString() ?? string.Empty).Trim();
            if (path.Length == 0 || path.Contains('[') || path.Contains(']'))
                return ScimErrorBodies.Result(400, "invalidPath", "unsupported operation path");
            var normalizedPath = path.ToLowerInvariant();

            if (normalizedPath is "id" or "username" or "meta" || normalizedPath.StartsWith("meta.", StringComparison.Ordinal))
                return ScimErrorBodies.Result(400, "mutability", "attribute is immutable");
            if (normalizedPath == "password")
                return ScimErrorBodies.Result(400, "invalidValue", "password is not accepted");

            if (isRemove)
            {
                switch (normalizedPath)
                {
                    case "name.displayname":
                        displayName = null;
                        break;
                    case "emails":
                        email = null;
                        break;
                    case "externalid":
                        externalId = null;
                        break;
                    case "phonenumbers":
                        phone = null;
                        phoneTouched = true;
                        break;
                    case "active":
                        return ScimErrorBodies.Result(400, "invalidPath", "remove active is not supported");
                    default:
                        return ScimErrorBodies.Result(400, "invalidPath", "unsupported operation path");
                }
                continue;
            }

            if (!operation.TryGetProperty("value", out var value))
                return ScimErrorBodies.Result(400, "invalidValue", "operation value is required");

            switch (normalizedPath)
            {
                case "active":
                    if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return ScimErrorBodies.Result(400, "invalidValue", "active must be a boolean");
                    active = value.GetBoolean();
                    activeTouched = true;
                    break;
                case "name.displayname":
                    if (value.ValueKind == JsonValueKind.Null)
                    {
                        displayName = null;
                    }
                    else if (value.ValueKind == JsonValueKind.String)
                    {
                        var text = value.GetString();
                        if (text is not null && text.Length > MaxDisplayNameLength)
                            return ScimErrorBodies.Result(400, "invalidValue", "name.displayName is too long");
                        displayName = string.IsNullOrEmpty(text) ? null : text;
                    }
                    else return ScimErrorBodies.Result(400, "invalidValue", "name.displayName must be a string");
                    break;
                case "externalid":
                    if (value.ValueKind == JsonValueKind.Null)
                    {
                        externalId = null;
                    }
                    else if (value.ValueKind == JsonValueKind.String)
                    {
                        var normalized = NormalizeNullable(value.GetString());
                        if (normalized is { Length: > MaxExternalIdLength })
                            return ScimErrorBodies.Result(400, "invalidValue", "externalId is too long");
                        externalId = normalized;
                    }
                    else return ScimErrorBodies.Result(400, "invalidValue", "externalId must be a string");
                    break;
                case "emails":
                    if (!TryExtractEmail(value, out var parsedEmail, out var emailDetail))
                        return ScimErrorBodies.Result(400, "invalidValue", emailDetail ?? "invalid emails");
                    email = parsedEmail;
                    break;
                case "phonenumbers":
                    if (!TryExtractPhone(value, out var parsedPhone, out var phoneDetail))
                        return ScimErrorBodies.Result(400, "invalidValue", phoneDetail ?? "invalid phoneNumbers");
                    phone = parsedPhone;
                    phoneTouched = true;
                    break;
                default:
                    return ScimErrorBodies.Result(400, "invalidPath", "unsupported operation path");
            }
        }

        // 最后因素守卫预检（清空手机且无其他 Active 因素 → 400 invalidValue）
        if (phone is null)
        {
            var factors = await Factors.ListByUIdAsync(id, ct).ConfigureAwait(false);
            var activeFactors = factors.Count(f => f.State == 0);
            var activeSms = factors.Count(f => f.State == 0 && f.FactorType == (int)AuthFactorTypes.Sms);
            if (activeSms > 0 && activeFactors - activeSms <= 0)
                return ScimErrorBodies.Result(400, "invalidValue", "cannot remove the last login credential");
        }

        var precheck = await PrecheckProfileAndPhoneAsync(account, phone, externalId, ct).ConfigureAwait(false);
        if (precheck is not null) return precheck;

        return await ApplyMutationAsync(principal, account, active, activeTouched, displayName, email, externalId,
            phone, phoneTouched, "patch", ct).ConfigureAwait(false);
    }

    // ─── 写：DELETE（等效停用，不物理删） ───

    public async Task<ScimEndpointResult> DeleteUserAsync(ScimServicePrincipal principal, string? id, CancellationToken ct = default)
    {
        var denied = await EnsureScimAuthorizedAsync(principal, ct).ConfigureAwait(false);
        if (denied is not null) return denied;

        if (string.IsNullOrWhiteSpace(id))
            return ScimErrorBodies.Result(404, null, "resource not found");
        var account = await Queries.GetByUIdAsync(id, ct).ConfigureAwait(false);
        if (account is null)
            return ScimErrorBodies.Result(404, null, "resource not found");

        var wasEnabled = account.IsEnabled;
        var result = await RunWriteAsync("delete", async token =>
        {
            account.IsEnabled = false;
            account.UpdateTime = DateTime.UtcNow;
            await Accounts.UpdateAsync(account, token).ConfigureAwait(false);
            await Tokens.RevokeAllForUserAsync(account.UId, "scim-deactivate", token).ConfigureAwait(false);
            return new ScimEndpointResult(204, null);
        }, ct).ConfigureAwait(false);

        if (result.StatusCode == 204 && wasEnabled)
        {
            await WriteSecurityLogAsync(
                SecurityLogEventTypes.Deprovision, account.UId,
                $"operation=scim;surface=scim;action=delete;client_id={principal.ClientId}", ct).ConfigureAwait(false);
            await WriteBusinessAuditAsync(principal.ClientId, account.UId, AuditActionType.StatusChanged, "scim-deprovision",
                new Dictionary<string, object?> { ["action"] = "delete" }).ConfigureAwait(false);
        }
        return result;
    }

    // ─── 共享写路径 ───

    private async Task<ScimEndpointResult> ApplyMutationAsync(
        ScimServicePrincipal principal,
        AuthAccountEntity account,
        bool active,
        bool activeTouched,
        string? displayName,
        string? email,
        string? externalId,
        string? phone,
        bool phoneTouched,
        string action,
        CancellationToken ct)
    {
        var wasEnabled = account.IsEnabled;
        var deprovisioned = false;
        var result = await RunWriteAsync(action, async token =>
        {
            if (activeTouched)
            {
                if (!active)
                {
                    account.IsEnabled = false;
                    account.UpdateTime = DateTime.UtcNow;
                    await Accounts.UpdateAsync(account, token).ConfigureAwait(false);
                    await Tokens.RevokeAllForUserAsync(account.UId, "scim-deactivate", token).ConfigureAwait(false);
                    if (wasEnabled) deprovisioned = true;
                }
                else if (!account.IsEnabled)
                {
                    account.IsEnabled = true;
                    await Accounts.UpdateAsync(account, token).ConfigureAwait(false);
                }
            }

            await Profiles.SaveScimFieldsAsync(account.UId, displayName, email, externalId, token).ConfigureAwait(false);
            if (phoneTouched)
                await SyncPhoneAsync(account.UId, phone, token).ConfigureAwait(false);

            var freshAccount = await Accounts.GetByUIdAsync(account.UId, token).ConfigureAwait(false) ?? account;
            var freshProfile = await Profiles.GetByUIdAsync(account.UId, token).ConfigureAwait(false);
            var primaryPhone = await Factors.GetPrimaryPhoneAsync(account.UId, token).ConfigureAwait(false);
            return new ScimEndpointResult(200, SerializeUser(freshAccount, freshProfile, primaryPhone));
        }, ct).ConfigureAwait(false);

        if (result.StatusCode == 200 && deprovisioned)
        {
            await WriteSecurityLogAsync(
                SecurityLogEventTypes.Deprovision, account.UId,
                $"operation=scim;surface=scim;action={action};client_id={principal.ClientId};active=false", ct).ConfigureAwait(false);
            await WriteBusinessAuditAsync(principal.ClientId, account.UId, AuditActionType.StatusChanged, "scim-deprovision",
                new Dictionary<string, object?> { ["action"] = action, ["active"] = false }).ConfigureAwait(false);
        }
        return result;
    }

    private async Task<ScimEndpointResult> RunWriteAsync(
        string operation, Func<CancellationToken, Task<ScimEndpointResult>> action, CancellationToken ct)
    {
        var transactionManager = User.GetOptionalService<ITransactionManager>();
        if (transactionManager is null)
        {
            _logger?.LogWarning(
                "SCIM {Operation} 未解析到 ITransactionManager——降级为自动提交顺序执行，无事务原子性保护（生产宿主须装配事务管理器）",
                operation);
        }

        using var scope = transactionManager is null ? null : await transactionManager.BeginAsync(ct: ct).ConfigureAwait(false);
        try
        {
            var result = await action(ct).ConfigureAwait(false);
            if (result.StatusCode >= 400 && result.StatusCode < 500)
            {
                if (scope is not null) await scope.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return result;
            }
            if (scope is not null) await scope.CommitAsync(ct).ConfigureAwait(false);
            return result;
        }
        catch (ScimOperationException ex)
        {
            if (scope is not null) await scope.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return ex.Result;
        }
        catch (Exception ex) when (UserProfileEntityDataService.IsScimExternalIdConflict(ex))
        {
            if (scope is not null) await scope.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return ScimErrorBodies.Result(409, "uniqueness", "externalId already in use");
        }
        catch
        {
            if (scope is not null) await scope.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<ScimEndpointResult?> PrecheckProfileAndPhoneAsync(
        AuthAccountEntity account, string? phone, string? externalId, CancellationToken ct)
    {
        if (externalId is not null && await Profiles.IsScimExternalIdTakenAsync(externalId, account.UId, ct).ConfigureAwait(false))
            return ScimErrorBodies.Result(409, "uniqueness", "externalId already in use");

        if (phone is not null)
        {
            var phoneCheck = await ValidatePhoneAvailableAsync(phone, account.UId, ct).ConfigureAwait(false);
            if (phoneCheck is not null) return phoneCheck;
        }
        return null;
    }

    private async Task<ScimEndpointResult?> ValidatePhoneAvailableAsync(string phone, string? exceptUid, CancellationToken ct)
    {
        AuthFactorEntityDto? bound;
        try
        {
            bound = await Factors.GetByPhoneAsync(phone, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or AuthenticationException)
        {
            return ScimErrorBodies.Result(400, "invalidValue", "phone number is invalid");
        }
        if (bound is not null && !string.Equals(bound.UId, exceptUid, StringComparison.Ordinal))
            return ScimErrorBodies.Result(409, "uniqueness", "phone number already bound");
        return null;
    }

    private async Task SyncPhoneAsync(string uid, string? desiredPhone, CancellationToken ct)
    {
        var factors = await Factors.ListByUIdAsync(uid, ct).ConfigureAwait(false);
        var smsFactors = factors.Where(f => f.FactorType == (int)AuthFactorTypes.Sms).ToList();

        if (desiredPhone is null)
        {
            if (smsFactors.Count == 0) return;
            var activeFactors = factors.Count(f => f.State == 0);
            var activeSms = smsFactors.Count(f => f.State == 0);
            if (activeSms > 0 && activeFactors - activeSms <= 0)
                throw new ScimOperationException(ScimErrorBodies.Result(400, "invalidValue", "cannot remove the last login credential"));
            foreach (var factor in smsFactors)
            {
                try
                {
                    await Factors.UnbindAsync(uid, factor.Id, null, ct).ConfigureAwait(false);
                }
                catch (AuthenticationException ex) when (ex.Message == IAuthFactorService.LAST_FACTOR_CANNOT_UNBIND)
                {
                    throw new ScimOperationException(ScimErrorBodies.Result(400, "invalidValue", "cannot remove the last login credential"));
                }
            }
            return;
        }

        AuthFactorEntityDto bound;
        try
        {
            bound = await Factors.BindAsync(uid, AuthFactorTypes.Sms, desiredPhone, null, false,
                AuthFactorSources.Provisioning, ct).ConfigureAwait(false);
        }
        catch (AuthenticationException ex) when (ex.Message == IAuthFactorService.FACTOR_ALREADY_BOUND)
        {
            throw new ScimOperationException(ScimErrorBodies.Result(409, "uniqueness", "phone number already bound"));
        }
        catch (Exception ex) when (ex is ArgumentException
                                   || (ex is AuthenticationException && ex.Message == IAuthFactorService.IDENTIFIER_TOO_LONG))
        {
            throw new ScimOperationException(ScimErrorBodies.Result(400, "invalidValue", "phone number is invalid"));
        }

        foreach (var factor in smsFactors.Where(f => f.Id != bound.Id))
        {
            try
            {
                await Factors.UnbindAsync(uid, factor.Id, null, ct).ConfigureAwait(false);
            }
            catch (AuthenticationException ex) when (ex.Message == IAuthFactorService.LAST_FACTOR_CANNOT_UNBIND)
            {
                throw new ScimOperationException(ScimErrorBodies.Result(400, "invalidValue", "cannot remove the last login credential"));
            }
        }
    }

    // ─── 解析与校验 ───

    private static bool TryParseJsonObject(string? body, out JsonDocument? document, out ScimEndpointResult? error)
    {
        document = null;
        error = null;
        if (string.IsNullOrWhiteSpace(body))
        {
            error = ScimErrorBodies.Result(400, "invalidSyntax", "request body is required");
            return false;
        }
        try
        {
            var parsed = JsonDocument.Parse(body);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                parsed.Dispose();
                error = ScimErrorBodies.Result(400, "invalidSyntax", "request body must be a JSON object");
                return false;
            }
            document = parsed;
            return true;
        }
        catch (JsonException)
        {
            error = ScimErrorBodies.Result(400, "invalidSyntax", "invalid JSON body");
            return false;
        }
    }

    private static ScimEndpointResult? ValidateUnsupportedAttributes(JsonElement root)
    {
        if (root.TryGetProperty("password", out var password) && password.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            return ScimErrorBodies.Result(400, "invalidValue", "password is not accepted; use activation/reset flows");
        if (root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.Object)
        {
            if (name.TryGetProperty("givenName", out var given) && given.ValueKind != JsonValueKind.Null)
                return ScimErrorBodies.Result(400, "invalidValue", "name.givenName is not supported in this subset");
            if (name.TryGetProperty("familyName", out var family) && family.ValueKind != JsonValueKind.Null)
                return ScimErrorBodies.Result(400, "invalidValue", "name.familyName is not supported in this subset");
        }
        return null;
    }

    private static bool TryReadDisplayName(JsonElement root, out bool provided, out string? displayName, out ScimEndpointResult? error)
    {
        provided = false;
        displayName = null;
        error = null;
        if (!root.TryGetProperty("name", out var name)) return true;
        if (name.ValueKind == JsonValueKind.Null) return true;
        if (name.ValueKind != JsonValueKind.Object)
        {
            error = ScimErrorBodies.Result(400, "invalidValue", "name must be an object");
            return false;
        }
        if (!name.TryGetProperty("displayName", out var element)) return true;
        provided = true;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.String)
        {
            error = ScimErrorBodies.Result(400, "invalidValue", "name.displayName must be a string");
            return false;
        }
        var text = element.GetString();
        if (text is not null && text.Length > MaxDisplayNameLength)
        {
            error = ScimErrorBodies.Result(400, "invalidValue", "name.displayName is too long");
            return false;
        }
        displayName = string.IsNullOrEmpty(text) ? null : text;
        return true;
    }

    private static bool TryReadEmailProperty(JsonElement root, out bool provided, out string? email, out ScimEndpointResult? error)
    {
        provided = false;
        email = null;
        error = null;
        if (!root.TryGetProperty("emails", out var element)) return true;
        provided = true;
        if (!TryExtractEmail(element, out email, out var detail))
        {
            error = ScimErrorBodies.Result(400, "invalidValue", detail ?? "invalid emails");
            return false;
        }
        return true;
    }

    private static bool TryExtractEmail(JsonElement element, out string? email, out string? detail)
    {
        email = null;
        detail = null;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.Array)
        {
            detail = "emails must be an array";
            return false;
        }
        string? fallback = null;
        var fallbackSet = false;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                detail = "emails entries must be objects";
                return false;
            }
            if (!item.TryGetProperty("value", out var valueElement)) continue;
            if (valueElement.ValueKind == JsonValueKind.Null) continue;
            if (valueElement.ValueKind != JsonValueKind.String)
            {
                detail = "emails.value must be a string";
                return false;
            }
            var raw = valueElement.GetString();
            var type = item.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
                ? typeElement.GetString()
                : null;
            if (string.Equals(type, "work", StringComparison.OrdinalIgnoreCase))
            {
                email = NormalizeNullable(raw);
                if (email is { Length: > MaxEmailLength })
                {
                    detail = "email is too long";
                    return false;
                }
                return true;
            }
            if (!fallbackSet)
            {
                fallback = raw;
                fallbackSet = true;
            }
        }
        if (fallbackSet)
        {
            email = NormalizeNullable(fallback);
            if (email is { Length: > MaxEmailLength })
            {
                detail = "email is too long";
                return false;
            }
        }
        return true;
    }

    private static bool TryReadPhoneProperty(JsonElement root, out bool provided, out string? phone, out ScimEndpointResult? error)
    {
        provided = false;
        phone = null;
        error = null;
        if (!root.TryGetProperty("phoneNumbers", out var element)) return true;
        provided = true;
        if (!TryExtractPhone(element, out phone, out var detail))
        {
            error = ScimErrorBodies.Result(400, "invalidValue", detail ?? "invalid phoneNumbers");
            return false;
        }
        return true;
    }

    private static bool TryExtractPhone(JsonElement element, out string? phone, out string? detail)
    {
        phone = null;
        detail = null;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.Array)
        {
            detail = "phoneNumbers must be an array";
            return false;
        }
        string? primary = null;
        string? fallback = null;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                detail = "phoneNumbers entries must be objects";
                return false;
            }
            if (!item.TryGetProperty("value", out var valueElement)) continue;
            if (valueElement.ValueKind == JsonValueKind.Null) continue;
            if (valueElement.ValueKind != JsonValueKind.String)
            {
                detail = "phoneNumbers.value must be a string";
                return false;
            }
            var raw = valueElement.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                detail = "phone number is invalid";
                return false;
            }
            var normalized = raw.Trim();
            if (normalized.Length > MaxPhoneLength)
            {
                detail = "phone number is too long";
                return false;
            }
            var isPrimary = item.TryGetProperty("primary", out var primaryElement)
                && primaryElement.ValueKind == JsonValueKind.True;
            if (isPrimary) primary = normalized;
            else fallback ??= normalized;
        }
        phone = primary ?? fallback;
        return true;
    }

    private static bool TryReadExternalId(JsonElement root, out bool provided, out string? externalId, out ScimEndpointResult? error)
    {
        provided = false;
        externalId = null;
        error = null;
        if (!root.TryGetProperty("externalId", out var element)) return true;
        provided = true;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.String)
        {
            error = ScimErrorBodies.Result(400, "invalidValue", "externalId must be a string");
            return false;
        }
        externalId = NormalizeNullable(element.GetString());
        if (externalId is { Length: > MaxExternalIdLength })
        {
            error = ScimErrorBodies.Result(400, "invalidValue", "externalId is too long");
            return false;
        }
        return true;
    }

    private static string? NormalizeNullable(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsValidUid(string uid)
    {
        if (string.IsNullOrEmpty(uid) || uid.Length > MaxUidLength) return false;
        if (uid.Any(char.IsWhiteSpace) || uid.Any(char.IsControl)) return false;
        foreach (var ch in uid)
        {
            var ok = (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')
                || ch is '.' or '_' or '-' or '@' or '+';
            if (!ok) return false;
        }
        return true;
    }

    // ─── JSON 序列化 ───

    private string SerializeUser(AuthAccountEntity account, UserProfileEntity? profile, string? primaryPhone)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteUserInto(writer, account, profile, primaryPhone);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private void WriteUserInto(Utf8JsonWriter writer, AuthAccountEntity account, UserProfileEntity? profile, string? primaryPhone)
    {
        writer.WriteStartObject();
        WriteStringArray(writer, "schemas", [UserSchema]);
        writer.WriteString("id", account.UId);
        writer.WriteString("userName", account.UId);
        if (!string.IsNullOrEmpty(profile?.ScimExternalId))
            writer.WriteString("externalId", profile!.ScimExternalId);
        writer.WriteBoolean("active", account.IsEnabled);
        if (!string.IsNullOrEmpty(profile?.Nickname))
        {
            writer.WriteStartObject("name");
            writer.WriteString("displayName", profile!.Nickname);
            writer.WriteEndObject();
        }
        if (!string.IsNullOrEmpty(profile?.Email))
        {
            writer.WriteStartArray("emails");
            writer.WriteStartObject();
            writer.WriteString("value", profile!.Email);
            writer.WriteString("type", "work");
            writer.WriteBoolean("primary", true);
            writer.WriteEndObject();
            writer.WriteEndArray();
        }
        if (!string.IsNullOrEmpty(primaryPhone))
        {
            writer.WriteStartArray("phoneNumbers");
            writer.WriteStartObject();
            writer.WriteString("value", primaryPhone);
            writer.WriteBoolean("primary", true);
            writer.WriteEndObject();
            writer.WriteEndArray();
        }
        writer.WriteStartObject("meta");
        writer.WriteString("resourceType", "User");
        writer.WriteString("created", FormatUtc(account.CreateTime));
        var lastModified = profile is not null && profile.UpdateTime > account.UpdateTime ? profile.UpdateTime : account.UpdateTime;
        writer.WriteString("lastModified", FormatUtc(lastModified));
        writer.WriteString("location", BuildUserLocation(account.UId));
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static string FormatUtc(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
        return utc.ToString("O", CultureInfo.InvariantCulture);
    }

    private static void WriteStringArray(Utf8JsonWriter writer, string propertyName, IEnumerable<string> values)
    {
        writer.WriteStartArray(propertyName);
        foreach (var value in values)
            writer.WriteStringValue(value);
        writer.WriteEndArray();
    }

    private string BuildUserLocation(string uid)
    {
        var issuer = _options.Value.Issuer;
        var baseUrl = !string.IsNullOrWhiteSpace(issuer) && Uri.TryCreate(issuer, UriKind.Absolute, out _)
            ? issuer.TrimEnd('/')
            : "/auth";
        return $"{baseUrl}{ScimV2Prefix}/Users/{Uri.EscapeDataString(uid)}";
    }

    // ─── 审计（SecurityLog 经 User.Use；业务事实经 Availability 投影 + User.Use<IBusinessAuditWriter>） ───

    private async Task WriteClientAuthFailedAsync(string clientId, string reason, CancellationToken ct)
    {
        try
        {
            var sink = User.Use<ISecurityLogSink>();
            await sink.SaveAsync(new SecurityLogEntry(
                EventType: SecurityLogEventTypes.ClientAuthFailed,
                EventCategory: SecurityLogEventTypes.CategoryAuthorization,
                UserName: string.IsNullOrWhiteSpace(clientId) ? "" : clientId,
                UserId: null,
                IpAddress: null,
                UserAgent: null,
                Result: SecurityLogEventTypes.ResultFailed,
                Detail: $"operation=scim;surface=scim;reason={reason}",
                CorrelationId: null), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "SCIM 越权审计写入失败——best-effort 降级（Reason={Reason}）", reason);
        }
    }

    private async Task WriteSecurityLogAsync(string eventType, string userName, string detail, CancellationToken ct)
    {
        try
        {
            var sink = User.Use<ISecurityLogSink>();
            await sink.SaveAsync(new SecurityLogEntry(
                EventType: eventType,
                EventCategory: SecurityLogEventTypes.CategoryAuthentication,
                UserName: userName,
                UserId: null,
                IpAddress: null,
                UserAgent: null,
                Result: SecurityLogEventTypes.ResultSuccess,
                Detail: detail,
                CorrelationId: null), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "SCIM 安全审计写入失败——best-effort 降级（EventType={EventType}, UId={UId}）", eventType, userName);
        }
    }

    private async Task WriteBusinessAuditAsync(
        string clientId, string uid, string actionType, string summary, IReadOnlyDictionary<string, object?>? attributes)
    {
        try
        {
            if (User.GetOptionalService<IBusinessAuditWriterAvailability>() is null)
            {
                _logger?.LogWarning(
                    "SCIM 业务事实审计写入门面（IBusinessAuditWriter）未装配——跳过业务审计（Summary={Summary}, UId={UId}）",
                    summary, uid);
                return;
            }
            var writer = User.Use<IBusinessAuditWriter>();
            await writer.SaveStrictAsync(new BusinessAuditEntry(
                Actor: AuditActor.Service(clientId),
                Target: new AuditTarget("AuthCenter.Account", uid),
                ActionType: actionType,
                ExecutionTime: DateTimeOffset.UtcNow,
                Summary: summary,
                Attributes: attributes), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "SCIM 业务事实审计写入失败——best-effort 跳过（Summary={Summary}, UId={UId}）", summary, uid);
        }
    }

    private sealed class ScimOperationException(ScimEndpointResult result) : Exception(result.Body)
    {
        public ScimEndpointResult Result { get; } = result;
    }
}

/// <summary>SCIM 用户领域服务接口（internal；<see cref="AuthCenterScimProtocolService"/> 消费）。</summary>
internal interface IScimUserService : IDomainService
{
    Task<ScimEndpointResult> ListUsersAsync(ScimServicePrincipal principal, string? filter, string? startIndex, string? count, CancellationToken ct = default);

    Task<ScimEndpointResult> GetUserAsync(ScimServicePrincipal principal, string? id, CancellationToken ct = default);

    Task<ScimEndpointResult> CreateUserAsync(ScimServicePrincipal principal, string? body, CancellationToken ct = default);

    Task<ScimEndpointResult> ReplaceUserAsync(ScimServicePrincipal principal, string? id, string? body, CancellationToken ct = default);

    Task<ScimEndpointResult> PatchUserAsync(ScimServicePrincipal principal, string? id, string? body, CancellationToken ct = default);

    Task<ScimEndpointResult> DeleteUserAsync(ScimServicePrincipal principal, string? id, CancellationToken ct = default);

    Task<ScimEndpointResult> GetServiceProviderConfigAsync(ScimServicePrincipal principal, CancellationToken ct = default);

    Task<ScimEndpointResult> GetResourceTypesAsync(ScimServicePrincipal principal, CancellationToken ct = default);

    Task<ScimEndpointResult> GetSchemasAsync(ScimServicePrincipal principal, CancellationToken ct = default);
}
