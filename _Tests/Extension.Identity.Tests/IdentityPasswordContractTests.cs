using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Options;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Utility.Cryptography;
using TKWF.Ext.Identity;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.Identity.Tests;

/// <summary>
/// Identity 密码盐长契约回归网（v4.10.236 / D-010 清零）：服务端 16-byte 散列与 SecurePassword 32-byte 盐
/// 组装格式统一委托框架 <see cref="PasswordHasher.VerifyPassword"/>；含 32-byte 回环、非法盐长/畸形/越界
/// fail-closed false 不抛、null 参数 ANE、SetPasswordAsync 16-byte 盐拒绝与低迭代存量组装串拒绝。
/// </summary>
public class IdentityPasswordContractTests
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

        Assert.True(PasswordHasher.VerifyPassword(Password, assembled));
        Assert.False(PasswordHasher.VerifyPassword("wrong-password", assembled));
    }

    [Fact]
    public void Verify_16ByteServerHash_RoundTrip()
    {
        var hash = PasswordHasher.HashPassword(Password, 100_000);
        Assert.True(PasswordHasher.VerifyPassword(Password, hash));
        Assert.False(PasswordHasher.VerifyPassword("wrong-password", hash));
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
    [InlineData("100000..AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")] // 空盐
    public void Verify_MalformedOrOutOfRange_FalseWithoutThrow(string crafted)
    {
        Assert.False(PasswordHasher.VerifyPassword(Password, crafted));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(24)]
    [InlineData(31)]
    [InlineData(33)]
    public void Verify_IllegalSaltLength_False(int saltLength)
    {
        var salt = new byte[saltLength];
        var hash = Rfc2898DeriveBytes.Pbkdf2(Password, salt, 100_000, HashAlgorithmName.SHA256, 32);
        var assembled = $"{100_000}.{B64(salt)}.{B64(hash)}";

        Assert.False(PasswordHasher.VerifyPassword(Password, assembled));
    }

    [Fact]
    public void Verify_NullArguments_ThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => PasswordHasher.VerifyPassword(null!, "100000.a.b"));
        Assert.Throws<ArgumentNullException>(() => PasswordHasher.VerifyPassword(Password, null!));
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
