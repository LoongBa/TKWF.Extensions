using System.Security.Cryptography;
using TKW.Framework.Utility.OAuthServer.KeyRing;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// 测试共享的签名 KeyRing 构造（v0.28.0 P11 断代：TokenService 密钥层统一到 <see cref="ISigningKeyRing"/>，
/// 测试按 dev 进程内 RSA-2048 构造单条 Active 条目；生产配置映射由 AuthCenterSigningKeyRingProvider 覆盖）。
/// </summary>
internal static class TestSigningKeyRing
{
    /// <summary>构造单 Active RS256 条目的测试 KeyRing（每次生成独立临时 RSA-2048 密钥）。</summary>
    public static SigningKeyRing CreateDev(string kid = "test-key-1")
    {
        using var rsa = RSA.Create(2048);
        return new SigningKeyRing(
            [new SigningKeyEntry(kid, "RS256", rsa.ExportPkcs8PrivateKeyPem(), SigningKeyState.Active)]);
    }
}
