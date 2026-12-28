using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Core.Hosting;
using TKWF.Ext.Account;

namespace TKWF.Ext.Identity;

/// <summary>
/// Identity 密码落地适配器（V0.3.0）——Account 密码重置流程的 <see cref="IAccountPasswordManager"/> 开箱实现，
/// 消费方启用 Identity + Account 后**零手写**获得密码重置落地（重置码验证后新密码写入 Identity 用户表）。
/// <para>组装方案（Oracle 调研实证，2026-09-07）：SecurePassword 语义的 newClientHash(hex) + salt(hex)
/// 组装为 PasswordHasher 格式 <c>"{iterations}.{base64salt}.{base64hash}"</c>——登录走标准 Password 模式
/// （<c>VerifyCredentialsAsync</c> 明文验证，经 <c>IdentityPasswordVerifier</c> 解析格式内嵌迭代重算比对——
/// 16 bytes 服务端散列委托框架 <c>PasswordHasher.VerifyPassword</c>，32 bytes SecurePassword 客户端组装格式
/// 按同源 fail-closed 规则校验；框架统一盐长契约后收敛）。
/// 迭代次数从 <c>IOptions&lt;DomainOptions&gt;.Value.Auth.Pbkdf2Iterations</c> 注入（与框架 RequestChallenge
/// 下发客户端单一来源，用户裁定可配置——不可硬编码否则登录必失败）。</para>
/// <para>keysize 前提（已实证）：客户端 PBKDF2 输出 = 32 bytes（ts-client crypto.ts L42-46 <c>deriveBits(..., 256)</c>），
/// 与服务端 PasswordHasher.KeySize=32 一致；适配器校验 hash 长度，不符返回 false。</para>
/// <para>V4.10.53（领域自治根治，正确路线）：**接线型**（skill §4.2）——跨扩展契约
/// <see cref="IAccountPasswordManager"/>（Account.Abstractions）非 IDomainService（不可修改契约），
/// Account.<c>DefaultPasswordResetFlow</c> 经 <see cref="IServiceProvider"/>.GetService 解析（C1 普通 DI）——
/// <c>AddConstructibleService</c> 编译约束（where TInterface : IDomainService）不满足。
/// 旧 ctor(IDomainUser) 在普通 DI 构造时 IDomainUser 无可解析（永不注册 DI——D01）生产必失败（真实故障）；
/// 改 ctor(<see cref="IServiceProvider"/>, IOptions&lt;DomainOptions&gt;)——<see cref="IUserManager"/> 经
/// C1 延迟解析（<c>GetRequiredService</c>，消费链内已注册）。</para>
/// </summary>
public sealed class IdentityPasswordManager : IAccountPasswordManager
{
    private readonly IServiceProvider _serviceProvider;
    private readonly int _iterations;
    private IUserManager? _userManager;

    private IUserManager UserManager => _userManager ??= _serviceProvider.GetRequiredService<IUserManager>();

    public IdentityPasswordManager(IServiceProvider serviceProvider, IOptions<DomainOptions> options)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _iterations = options?.Value.Auth.Pbkdf2Iterations ?? 600000;
    }

    /// <summary>用户是否存在（防用户枚举）。</summary>
    public async Task<bool> UserExistsAsync(string userName, CancellationToken ct = default)
        => await UserManager.FindByNameAsync(userName, ct) is not null;

    /// <summary>设置用户密码——SecurePassword 语义 clientHash+salt 组装为 PasswordHasher 格式直存。</summary>
    public async Task<bool> SetPasswordAsync(string userName, string newClientHash, string salt, CancellationToken ct = default)
    {
        var user = await UserManager.FindByNameAsync(userName, ct);
        if (user is null) return false;
        try
        {
            var saltBytes = Convert.FromHexString(salt);
            var hashBytes = Convert.FromHexString(newClientHash);
            if (hashBytes.Length != 32) return false;      // 组装前提：客户端 PBKDF2 keysize = 32 bytes（PasswordHasher.KeySize）
            // SecurePassword 客户端盐 = 32 bytes（AuthController/DomainUserHelperBase/IAuthAccountService 契约）——
            // 本适配器只写客户端组装格式（服务端散列格式由 PasswordHasher.HashPassword 内部生成，不经本方法）
            if (saltBytes.Length != 32) return false;
            user.PasswordHash = $"{_iterations}.{Convert.ToBase64String(saltBytes)}.{Convert.ToBase64String(hashBytes)}";
            user.UpdateTime = DateTimeOffset.Now;
            await UserManager.UpdateUserAsync(user, ct);
            return true;
        }
        catch (FormatException) { return false; }              // hex 解析失败（非 hex 字符/奇数长度）
        catch (ArgumentNullException) { return false; }        // null/空输入（P2-4）
    }
}
