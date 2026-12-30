using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using TKW.Framework.Utility.OAuthServer.KeyRing;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心签名密钥环唯一单例提供者（v0.28.0 §4.7——基础设施单例，非 <c>IDomainService</c>）。
/// <para>单一 <see cref="SigningKeyRing"/> 实例供 <c>TokenService</c>（旧私有面）与标准协议面 OAuth 处理器 /
/// <c>ITokenMetadataService</c> 共用（同源 JWKS/签发/验签）。</para>
/// <para>配置 → 条目映射（<see cref="AuthCenterOptions"/>）：</para>
/// <list type="bullet">
/// <item><c>OAuth.SigningKeyManifestPath</c> 非空 → manifest 为唯一密钥源（框架 <see cref="FileSigningKeySource"/>；
/// 此时 <c>SigningKeyPath</c>/<c>SigningKeys</c> 不再作为密钥源）；</item>
/// <item>否则 <c>CurrentKid</c> = <c>Active</c>（密钥材料：<c>SigningKeys</c> 含同 kid 时用其 <c>PrivateKeyPath</c>，
/// 否则用 <c>SigningKeyPath</c>），其余 <c>SigningKeys</c> = <c>Passive</c>；<c>Alg</c> 仅 <c>RS256</c>/<c>ES256</c>；</item>
/// <item>dev 模式（无任何密钥配置且 <c>IsProduction=false</c>）→ 首建一次进程内共享临时 RSA-2048 条目
/// （<c>CurrentKid</c>，<c>Active</c>，<c>RS256</c>）并缓存于本单例。</item>
/// </list>
/// <para>全部失败 fail-loud：<see cref="SigningKeyRingException"/>（空 kid / 重复 kid / 仅公钥条目 / 无 Active /
/// <c>Alg</c> 非白名单 / 私钥不可读 / 材料非法）。仅 Active 可签（框架 <see cref="SigningKeyRing"/> 保证）。</para>
/// </summary>
internal sealed class AuthCenterSigningKeyRingProvider
{
    private readonly IOptions<AuthCenterOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private SigningKeyRing? _ring;

    public AuthCenterSigningKeyRingProvider(IOptions<AuthCenterOptions> options, TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>唯一密钥环（首次访问触发加载；加载失败抛 <see cref="SigningKeyRingException"/>）。</summary>
    public ISigningKeyRing Ring
    {
        get
        {
            EnsureLoaded();
            return _ring!;
        }
    }

    /// <summary>确保密钥环已加载（幂等；Initializer 系统作用域启动预检 fail-fast 用）。</summary>
    public void EnsureLoaded()
    {
        if (_ring is not null)
            return;

        lock (_gate)
        {
            if (_ring is not null)
                return;

            var options = _options.Value;
            var manifestPath = options.OAuth?.SigningKeyManifestPath;
            if (!string.IsNullOrWhiteSpace(manifestPath))
            {
                _ring = FileSigningKeySource.CreateRing(manifestPath, _timeProvider);
                return;
            }

            _ring = new SigningKeyRing(BuildEntries(options), _timeProvider);
        }
    }

    /// <summary>
    /// manifest 模式原子重载（<see cref="FileSigningKeySource.LoadEntries"/> → <see cref="SigningKeyRing.UpdateKeys"/>
    /// 下一次调用即生效；校验/加载失败保留旧快照并抛 <see cref="SigningKeyRingException"/>）。
    /// </summary>
    /// <exception cref="SigningKeyRingException">未配置 manifest / manifest 加载或校验失败。</exception>
    public void ReloadFromManifest()
    {
        lock (_gate)
        {
            var options = _options.Value;
            var manifestPath = options.OAuth?.SigningKeyManifestPath;
            if (string.IsNullOrWhiteSpace(manifestPath))
                throw new SigningKeyRingException(
                    SigningKeyRingException.SigningKeyLoadFailed,
                    "未配置 AuthCenterOptions.OAuth.SigningKeyManifestPath，无法从 manifest 重载签名密钥");

            var entries = FileSigningKeySource.LoadEntries(manifestPath);
            if (_ring is null)
                _ring = new SigningKeyRing(entries, _timeProvider);
            else
                _ring.UpdateKeys(entries);
        }
    }

    private static IReadOnlyList<SigningKeyEntry> BuildEntries(AuthCenterOptions options)
    {
        var signingKeys = options.SigningKeys ?? new List<SigningKeyConfig>();
        var currentKid = options.CurrentKid ?? string.Empty;
        var hasConfig = !string.IsNullOrWhiteSpace(options.SigningKeyPath)
            || signingKeys.Count > 0;

        if (!hasConfig)
        {
            if (!options.IsProduction)
                return CreateDevEntry(currentKid);

            throw new SigningKeyRingException(
                SigningKeyRingException.NoActiveKey,
                "生产环境（IsProduction=true）必须配置签名密钥（SigningKeyPath/SigningKeys 或 OAuth.SigningKeyManifestPath）");
        }

        if (string.IsNullOrWhiteSpace(currentKid))
            throw new SigningKeyRingException(SigningKeyRingException.InvalidKeyDefinition, "AuthCenterOptions.CurrentKid 不能为空");

        var entries = new List<SigningKeyEntry>();
        var seenKids = new HashSet<string>(StringComparer.Ordinal);
        SigningKeyConfig? currentConfig = null;

        foreach (var key in signingKeys)
        {
            if (key is null)
                throw new SigningKeyRingException(SigningKeyRingException.InvalidKeyDefinition, "SigningKeys 不得包含 null 条目");
            if (string.IsNullOrWhiteSpace(key.Kid))
                throw new SigningKeyRingException(SigningKeyRingException.InvalidKeyDefinition, "SigningKeys 条目的 Kid 不能为空");
            if (!seenKids.Add(key.Kid))
                throw new SigningKeyRingException(SigningKeyRingException.DuplicateKid, $"SigningKeys 中 kid '{key.Kid}' 重复");
            if (string.Equals(key.Kid, currentKid, StringComparison.Ordinal))
                currentConfig = key;
        }

        if (currentConfig is not null)
        {
            var alg = ValidateAlgorithm(currentConfig.Alg, currentKid);
            var currentPrivatePath = string.IsNullOrWhiteSpace(currentConfig.PrivateKeyPath)
                ? options.SigningKeyPath
                : currentConfig.PrivateKeyPath;
            var pem = ReadPrivateKeyPem(currentPrivatePath, currentKid);
            entries.Add(new SigningKeyEntry(currentKid, alg, pem, SigningKeyState.Active));
        }
        else
        {
            const string defaultAlg = "RS256";
            var pem = ReadPrivateKeyPem(options.SigningKeyPath, currentKid);
            entries.Add(new SigningKeyEntry(currentKid, defaultAlg, pem, SigningKeyState.Active));
        }

        foreach (var key in signingKeys)
        {
            if (string.Equals(key.Kid, currentKid, StringComparison.Ordinal))
                continue;

            var alg = ValidateAlgorithm(key.Alg, key.Kid);
            var pem = ReadPrivateKeyPem(key.PrivateKeyPath, key.Kid);
            entries.Add(new SigningKeyEntry(key.Kid, alg, pem, SigningKeyState.Passive));
        }

        return entries;
    }

    private static IReadOnlyList<SigningKeyEntry> CreateDevEntry(string currentKid)
    {
        if (string.IsNullOrWhiteSpace(currentKid))
            throw new SigningKeyRingException(SigningKeyRingException.InvalidKeyDefinition, "AuthCenterOptions.CurrentKid 不能为空");

        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportPkcs8PrivateKeyPem();
        return new[]
        {
            new SigningKeyEntry(currentKid, "RS256", pem, SigningKeyState.Active)
        };
    }

    private static string ValidateAlgorithm(string? alg, string kid)
    {
        if (!string.Equals(alg, "RS256", StringComparison.Ordinal)
            && !string.Equals(alg, "ES256", StringComparison.Ordinal))
            throw new SigningKeyRingException(
                SigningKeyRingException.InvalidKeyDefinition,
                $"密钥 '{kid}' 的 Alg '{alg ?? "<null>"}' 不受支持（仅允许 RS256/ES256）");
        return alg!;
    }

    private static string ReadPrivateKeyPem(string? privateKeyPath, string kid)
    {
        if (string.IsNullOrWhiteSpace(privateKeyPath))
            throw new SigningKeyRingException(
                SigningKeyRingException.InvalidKeyDefinition,
                $"密钥 '{kid}' 未配置私钥路径（仅公钥条目不可用：KeyRing 需要私钥材料）");

        string pem;
        try
        {
            pem = File.ReadAllText(privateKeyPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new SigningKeyRingException(
                SigningKeyRingException.SigningKeyLoadFailed,
                $"密钥 '{kid}' 的私钥文件不可读：{privateKeyPath}（{ex.Message}）", ex);
        }

        if (string.IsNullOrWhiteSpace(pem))
            throw new SigningKeyRingException(
                SigningKeyRingException.InvalidKeyMaterial,
                $"密钥 '{kid}' 的私钥文件为空：{privateKeyPath}");
        return pem;
    }
}
