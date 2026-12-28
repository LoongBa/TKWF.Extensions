using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Options;
using TKW.Framework.Core.Hosting;
using TKWF.Ext.Identity;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.Identity.Tests;

/// <summary>
/// <see cref="IdentityPasswordVerifier"/> 与 <see cref="IdentityPasswordManager"/> 盐长契约回归网（v4.10.234 / A-22 / D-010；
/// Deep 审核 P1-2 补测）：32-byte SecurePassword 盐正向回环、畸形/越界 fail-closed false 不抛、null 参数抛 ANE、
/// SetPasswordAsync 16-byte 盐拒绝与低迭代存量组装串被锁定拒绝。
/// </summary>
public class IdentityPasswordVerifierTests
{
    private const string Password = "p@ssword123";

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes);

    private static string BuildHash(string password, byte[] salt, int iterations)
    {
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"{iterations}.{B64(salt)}.{B64(hash)}";
    }

    [Fact]
    public void Verify_32ByteClientSalt_RoundTrip()
    {
        var salt = new byte[32];
        RandomNumberGenerator.Fill(salt);
        var assembled = BuildHash(Password, salt, 100_000);

        Assert.True(IdentityPasswordVerifier.Verify(Password, assembled));
        Assert.False(IdentityPasswordVerifier.Verify("wrong-password", assembled));
    }

    [Theory]
    [InlineData("not-a-hash")]
    [InlineData("100000.only-two-parts")]
    [InlineData("99999.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")] // 低迭代锁定
    [InlineData("5000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")] // >5M DoS 上限
    [InlineData("abc.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")] // 非整数迭代
    [InlineData("100000.!!!not-base64!!!.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("100000.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=.!!!not-base64!!!")]
    [InlineData("100000.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=.AAAA")] // 哈希长度不符
    [InlineData("99999.AAAAAAAAAAAAAAAAAAAA==.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")] // 16-byte 盐（非 32）不命中 32 分支
    public void Verify_MalformedOrOutOfRange_FalseWithoutThrow(string crafted)
    {
        Assert.False(IdentityPasswordVerifier.Verify(Password, crafted));
    }

    [Fact]
    public void Verify_NullArguments_ThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => IdentityPasswordVerifier.Verify(null!, "100000.a.b"));
        Assert.Throws<ArgumentNullException>(() => IdentityPasswordVerifier.Verify(Password, null!));
    }

    [Fact]
    public async Task PasswordManager_16ByteSalt_ReturnsFalseAndKeepsStoredHash()
    {
        using var fsql = TestFreeSqlFactory.CreateSqlite("Data Source=:memory:", isDevelopment: true);
        IdentityTestHost.SyncSchema(fsql);
        var manager = IdentityTestHost.CreateUserManager(fsql);
        await manager.CreateUserAsync("salt16", "oldpass123", "Salt16", CancellationToken.None);
        var before = (await manager.FindByNameAsync("salt16", CancellationToken.None))!.PasswordHash;

        var options = Options.Create(new DomainOptions());
        var pm = new IdentityPasswordManager(IdentityTestHost.CreateProviderForManager(manager), options);
        var hashHex = Convert.ToHexString(new byte[32]).ToLowerInvariant();
        var salt16Hex = Convert.ToHexString(new byte[16]).ToLowerInvariant();

        Assert.False(await pm.SetPasswordAsync("salt16", hashHex, salt16Hex, CancellationToken.None));
        var after = (await manager.FindByNameAsync("salt16", CancellationToken.None))!.PasswordHash;
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task UserManager_LowIterationAssembledHash_FailsClosedNull()
    {
        using var fsql = TestFreeSqlFactory.CreateSqlite("Data Source=:memory:", isDevelopment: true);
        IdentityTestHost.SyncSchema(fsql);
        var manager = IdentityTestHost.CreateUserManager(fsql);
        var user = await manager.CreateUserAsync("lowiter", "oldpass123", "LowIter", CancellationToken.None);
        var salt = new byte[32];
        user!.PasswordHash = BuildHash("oldpass123", salt, 99_999); // 合法 PBKDF2 但 <100k → fail-closed false
        await manager.UpdateUserAsync(user, CancellationToken.None);

        Assert.Null(await manager.VerifyCredentialsAsync("lowiter", "oldpass123", CancellationToken.None));
    }
}
