using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Core.AuthController;
using TKW.Framework.Domain.Interception;

namespace TKWF.Ext.Account
{
    /// <summary>
    /// 密码重置流程默认实现——<see cref="IPasswordResetFlow"/>（主框架 V4.9.45 扩展点）。
    /// <para>发起重置生成随机码存库（<see cref="PasswordResetCodeEntityDataService"/>，FreeSql），
    /// 完成重置时校验码（存在/未用/未过期）并委托 <see cref="IAccountPasswordManager"/> 落地新密码。</para>
    /// <para>新密码采用 SecurePassword 契约：客户端已计算 PBKDF2（newClientHash + salt），服务端仅存储。</para>
    /// <para><see cref="IAccountPasswordManager"/> 经 <see cref="IServiceProvider"/> 延迟解析（消费方未注册时
    /// GetService 返回 null——重置不可用但不阻断 DI 激活）。</para>
    /// <para>V4.10.53（领域自治根治，正确路线）：**接线型**（skill §4.2）——显式 userName 参数、无需用户上下文，
    /// 不继承 <see cref="TKW.Framework.Domain.DomainServiceBase"/>、不注入 <see cref="TKW.Framework.Domain.Interfaces.IDomainUser"/>。
    /// 主框架契约 <see cref="IPasswordResetFlow"/> 非 IDomainService（不可修改主框架）——旧 ctor 注入 IDomainUser 致
    /// AuthController 普通 DI 构造失败；改后 ctor 全为 DI 可解析基础设施。</para>
    /// <para>V0.6.0 修复：A5 Store-debt cleanup 后 DataService 为 throw-factory，帧外 GetRequiredService 必抛守卫异常；
    /// 改经 <see cref="StaticDomainInterceptor.CurrentContext"/> 在 AOP 帧内 Use 具体 DataService。
    /// IAccountPasswordManager 仍是普通 DI 服务，保留 GetService；业务性“未配置/不存在/码无效”仍返回 false，
    /// 装配/数据访问故障外抛（fail-closed）。</para>
    /// </summary>
    internal sealed class DefaultPasswordResetFlow : IPasswordResetFlow
    {
        private const string AllowedChars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // 去混淆字符集

        private readonly IServiceProvider _serviceProvider;
        private readonly AccountOptions _options;
        private readonly ILogger<DefaultPasswordResetFlow> _logger;

        private PasswordResetCodeEntityDataService DataService
        {
            get
            {
                var context = StaticDomainInterceptor.CurrentContext
                    ?? throw new InvalidOperationException(
                        "[AccountReset] 密码重置流程必须在领域 AOP 帧内调用（StaticDomainInterceptor.CurrentContext 为空）。");
                var user = context.DomainUser ?? throw new InvalidOperationException("[AccountReset] AOP 帧内 DomainUser 为空。");
                return user.Use<PasswordResetCodeEntityDataService>();
            }
        }

        public DefaultPasswordResetFlow(
            IServiceProvider serviceProvider,
            IOptions<AccountOptions> options,
            ILogger<DefaultPasswordResetFlow> logger)
        {
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _options = options?.Value ?? new AccountOptions();
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// 发起重置请求（生成随机码存库，有效期 Options.ResetCodeValidityMinutes）。
        /// <para>用户不存在也返回 true（防用户枚举）。密码管理器未注册返回 false（重置不可用）。</para>
        /// </summary>
        public async Task<bool> InitiateResetAsync(string userName, CancellationToken ct = default)
        {
            var passwordManager = _serviceProvider.GetService<IAccountPasswordManager>();
            if (passwordManager == null)
            {
                _logger.LogWarning("密码重置不可用: IAccountPasswordManager 未注册");
                return false;
            }
            if (string.IsNullOrWhiteSpace(userName)) return false;

            // 消费方密码管理器为普通 DI 服务：其业务/存储故障按既定「不可用返回 false」保留；
            // DataService 装配故障（帧外/守卫）仍外抛 fail-closed。
            bool exists;
            try
            {
                exists = await passwordManager.UserExistsAsync(userName, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "密码重置不可用: UserExistsAsync UserName={UserName}", userName);
                return false;
            }
            // 防用户枚举：用户不存在也返回 true
            if (!exists) return true;

            var code = GenerateResetCode();
            await DataService.SaveAsync(new PasswordResetCodeEntity
            {
                UserName = userName,
                ResetCode = code,
                ExpireTime = DateTime.UtcNow.AddMinutes(_options.ResetCodeValidityMinutes)
            }, ct);

            return true;
        }

        /// <summary>
        /// 验证重置码并设置新密码（SecurePassword 契约：客户端已计算 PBKDF2）。
        /// <para>码无效/已用/过期 → 失败；先标记已用（幂等消费）再落地密码——避免
        /// 改密成功但标记失败时重置码可重复使用（V0.1.1 安全修复）。</para>
        /// <para>注：调换顺序后若密码落地失败，码已标记已用——用户需重新发起重置
        /// （安全侧 fail-closed 正确，重置码一次性语义保持）。</para>
        /// </summary>
        public async Task<ResetResult> CompleteResetAsync(
            string userName,
            string resetCode,
            string newClientHash,
            string salt,
            CancellationToken ct = default)
        {
            var passwordManager = _serviceProvider.GetService<IAccountPasswordManager>();
            if (passwordManager == null)
            {
                _logger.LogWarning("密码重置不可用: IAccountPasswordManager 未注册");
                return new ResetResult(false, "密码重置未启用");
            }
            if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(resetCode)) return new ResetResult(false, "参数无效");

            var record = await DataService.GetByUserNameAndCodeAsync(userName, resetCode, ct);
            if (record == null || record.IsUsed || record.ExpireTime < DateTime.UtcNow)
                return new ResetResult(false, "无效或已过期的重置码");

            // 先标记已用（幂等消费）——确保码一次性，即使后续改密失败也不可重用
            await DataService.MarkUsedAsync(record.Id, ct);

            bool ok;
            try
            {
                ok = await passwordManager.SetPasswordAsync(userName, newClientHash, salt, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "密码重置不可用: SetPasswordAsync UserName={UserName}", userName);
                return new ResetResult(false, "密码重置失败");
            }
            if (!ok) return new ResetResult(false, "密码更新失败");

            return new ResetResult(true);
        }

        /// <summary>生成 8 位随机重置码（加密随机源）。</summary>
        private static string GenerateResetCode()
        {
            Span<byte> bytes = stackalloc byte[4];
            Span<char> chars = stackalloc char[8];
            for (var i = 0; i < chars.Length; i++)
            {
                RandomNumberGenerator.Fill(bytes);
                chars[i] = AllowedChars[(int)(BitConverter.ToUInt32(bytes) % (uint)AllowedChars.Length)];
            }
            return new string(chars);
        }
    }
}