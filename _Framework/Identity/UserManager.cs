using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.Cryptography;

namespace TKWF.Ext.Identity
{
    /// <summary>
    /// 用户管理实现——直接组合 4 个 SG1/xCodeGen DataService（用户 / 用户角色 / 角色 / VEntity 只读角色视图），
    /// 不再有 <c>UserStore</c>/<c>RoleStore</c> 伪层（V0.6.0 Store 红线清理）。
    /// <para>密码用主框架 <see cref="PasswordHasher"/> 散列（PBKDF2，不引第三方库）；校验直接委托框架
    /// <see cref="PasswordHasher.VerifyPassword"/>（v4.10.236 起统一承接 16-byte 服务端散列与 32-byte SecurePassword 客户端组装格式）。</para>
    /// <para>异常语义：写路径（Create/Update/Delete/Assign/Remove）异常传播，不静默吞；读路径
    /// （Get/List/GetRoles）记录 Warning 并降级返回 null/空（<c>catch when ex is not OperationCanceledException</c>）。</para>
    /// <para>V4.10.53（领域自治根治，ADR90，正确路线）：继承 <see cref="DomainServiceBase"/>——经基类
    /// <c>User</c> 获取用户上下文（IDomainUser 永不注册 DI）；DataService 经 <c>User.Use&lt;具体类&gt;()</c>
    /// NoAop 懒加载（DI004 零豁免）。<c>[DiContractIgnore]</c>：运行时手写注册（AddConstructibleService），
    /// 豁免 SG1a DI001 误报。</para>
    /// </summary>
    [DiContractIgnore]
    internal sealed class UserManager : DomainServiceBase, IUserManager
    {
        private readonly IdentityOptions _options;
        private readonly ILogger<UserManager> _logger;

        private UserEntityDataService? _userDataService;
        private UserRoleEntityDataService? _userRoleDataService;
        private RoleEntityDataService? _roleDataService;
        private UserRoleViewDataService? _userRoleViewDataService;

        private UserEntityDataService UserDataService => _userDataService ??= User.Use<UserEntityDataService>();
        private UserRoleEntityDataService UserRoleDataService => _userRoleDataService ??= User.Use<UserRoleEntityDataService>();
        private RoleEntityDataService RoleDataService => _roleDataService ??= User.Use<RoleEntityDataService>();
        private UserRoleViewDataService RoleViewDataService => _userRoleViewDataService ??= User.Use<UserRoleViewDataService>();

        public UserManager(IDomainUser user, IOptions<IdentityOptions> options, ILogger<UserManager> logger) : base(user)
        {
            _options = options?.Value ?? new IdentityOptions();
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        // ── 用户读取（读路径：失败降级 null/空 + Warning）──

        public async Task<UserEntity?> GetByIdAsync(long id, CancellationToken ct = default)
        {
            try { return await UserDataService.GetEntityByIdAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "用户读取失败: Id={Id}", id);
                return null;
            }
        }

        public async Task<UserEntity?> FindByNameAsync(string userName, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(userName)) return null;
            return await GetByUserNameAsync(NormalizeUserName(userName), ct);
        }

        public async Task<UserEntity?> GetByUserNameAsync(string normalizedUserName, CancellationToken ct = default)
        {
            try { return await UserDataService.GetByNormalizedUserNameAsync(normalizedUserName, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "用户按用户名读取失败: UserName={UserName}", normalizedUserName);
                return null;
            }
        }

        public async Task<UserEntity?> GetByEmailAsync(string email, CancellationToken ct = default)
        {
            try { return await UserDataService.GetByEmailAsync(email, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "用户按邮箱读取失败: Email={Email}", email);
                return null;
            }
        }

        public async Task<IReadOnlyList<UserEntity>> GetListAsync(int skip = 0, int take = 20, CancellationToken ct = default)
        {
            try { return await UserDataService.GetUsersPagedAsync(skip, take, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "用户列表读取失败");
                return Array.Empty<UserEntity>();
            }
        }

        // ── 用户写入（写路径：异常传播）──

        public async Task CreateAsync(UserEntity user, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(user);
            await UserDataService.CreateAsync(user, ct);
        }

        public async Task UpdateAsync(UserEntity user, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(user);
            await UserDataService.UpdateAsync(user, ct);
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            // 级联：先删用户-角色分配，再删用户
            await UserRoleDataService.DeleteByUserIdAsync(id, ct);
            await UserDataService.DeleteEntityAsync(id, ct);
        }

        public async Task<UserEntity?> CreateUserAsync(string userName, string password, string displayName, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(userName)) return null;
            if (string.IsNullOrWhiteSpace(password) || password.Length < _options.PasswordMinLength)
            {
                _logger.LogWarning("用户创建失败: 密码长度不足 {Min} 位", _options.PasswordMinLength);
                return null;
            }

            var user = new UserEntity
            {
                UserName = userName.Trim(),
                NormalizedUserName = NormalizeUserName(userName),
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? userName.Trim() : displayName,
                PasswordHash = PasswordHasher.HashPassword(password),
                IsActive = true
            };
            await CreateAsync(user, ct);
            return user.Id > 0 ? user : null;
        }

        public async Task UpdateUserAsync(UserEntity user, CancellationToken ct = default)
            => await UpdateAsync(user, ct);

        public async Task DeleteUserAsync(long id, CancellationToken ct = default)
            => await DeleteAsync(id, ct);

        public async Task ChangePasswordAsync(long userId, string newPassword, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < _options.PasswordMinLength)
            {
                _logger.LogWarning("密码修改失败: 密码长度不足 {Min} 位", _options.PasswordMinLength);
                return;
            }

            var user = await GetByIdAsync(userId, ct);
            if (user == null) return;

            user.PasswordHash = PasswordHasher.HashPassword(newPassword);
            user.UpdateTime = DateTimeOffset.Now;
            await UpdateAsync(user, ct);
        }

        public async Task<UserEntity?> VerifyCredentialsAsync(string userName, string password, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password)) return null;

            var user = await FindByNameAsync(userName, ct);
            if (user == null) return null;

            // 禁用用户不可登录
            if (!user.IsActive) return null;

            if (string.IsNullOrEmpty(user.PasswordHash)) return null;

            return PasswordHasher.VerifyPassword(password, user.PasswordHash!) ? user : null;
        }

        // ── 用户-角色（读降级 / 写传播）──

        public async Task<IReadOnlyList<RoleEntity>> GetRolesAsync(long userId, CancellationToken ct = default)
        {
            try
            {
                // VEntity：跨表 JOIN（IdentityUserRole → IdentityRole）单查询下推 DB，替代两步查询。
                // 视图行映射回 RoleEntity，接口签名不变。
                var views = await RoleViewDataService.GetRolesByUserIdAsync(userId, ct);
                return views.Select(v => new RoleEntity
                {
                    Id = v.Id,
                    Name = v.Name,
                    DisplayName = v.DisplayName,
                    IsSystemRole = v.IsSystemRole,
                    CreateTime = v.CreateTime,
                    UpdateTime = v.UpdateTime
                }).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "用户角色读取失败: UserId={UserId}", userId);
                return Array.Empty<RoleEntity>();
            }
        }

        public async Task<IReadOnlyList<RoleEntity>> GetUserRolesAsync(long userId, CancellationToken ct = default)
            => await GetRolesAsync(userId, ct);

        public async Task AssignRoleAsync(long userId, long roleId, CancellationToken ct = default)
        {
            var exists = await UserRoleDataService.ExistsAsync(userId, roleId, ct);
            if (exists) return; // 幂等
            await UserRoleDataService.CreateAsync(new UserRoleEntity { UserId = userId, RoleId = roleId }, ct);
        }

        public async Task AssignRolesAsync(long userId, IEnumerable<long> roleIds, CancellationToken ct = default)
        {
            if (roleIds == null) return;

            var desired = roleIds.Distinct().ToList();

            // 先分配目标角色（幂等）——中途失败时旧角色仍保留，避免角色丢失（V0.1.1 原子性修复）
            foreach (var roleId in desired)
            {
                await AssignRoleAsync(userId, roleId, ct);
            }

            // 再清理不在目标集的旧角色
            var existing = await GetRolesAsync(userId, ct);
            foreach (var role in existing)
            {
                if (!desired.Contains(role.Id))
                    await RemoveRoleAsync(userId, role.Id, ct);
            }
        }

        public async Task RemoveRoleAsync(long userId, long roleId, CancellationToken ct = default)
            => await UserRoleDataService.DeleteAsync(userId, roleId, ct);

        // ── 角色读取（读路径：失败降级 null/空 + Warning）──

        public async Task<RoleEntity?> GetRoleByIdAsync(long id, CancellationToken ct = default)
        {
            try { return await RoleDataService.GetEntityByIdAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "角色读取失败: Id={Id}", id);
                return null;
            }
        }

        public async Task<RoleEntity?> GetRoleByNameAsync(string name, CancellationToken ct = default)
        {
            try { return await RoleDataService.GetByNameAsync(name, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "角色按名称读取失败: Name={Name}", name);
                return null;
            }
        }

        public async Task<IReadOnlyList<RoleEntity>> GetRoleListAsync(int skip = 0, int take = 20, CancellationToken ct = default)
        {
            try { return await RoleDataService.GetRolesPagedAsync(skip, take, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "角色列表读取失败");
                return Array.Empty<RoleEntity>();
            }
        }

        // ── 角色写入（写路径：异常传播）──

        public async Task CreateRoleAsync(RoleEntity role, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(role);
            await RoleDataService.CreateAsync(role, ct);
        }

        public async Task<RoleEntity?> CreateRoleAsync(string name, string displayName, bool isSystemRole = false, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;

            var role = new RoleEntity
            {
                Name = name.Trim(),
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? name.Trim() : displayName,
                IsSystemRole = isSystemRole
            };
            await CreateRoleAsync(role, ct);
            return role.Id > 0 ? role : null;
        }

        public async Task UpdateRoleAsync(RoleEntity role, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(role);
            await RoleDataService.UpdateAsync(role, ct);
        }

        public async Task<bool> DeleteRoleAsync(long id, CancellationToken ct = default)
        {
            // 保护逻辑：系统角色 / 已分配用户 → 拒绝删除（非错误，返回 false）；DB 异常传播
            var role = await RoleDataService.GetEntityByIdAsync(id, ct);
            if (role == null) return false;
            if (role.IsSystemRole) return false;
            if (await UserRoleDataService.RoleHasUsersAsync(id, ct)) return false;

            await RoleDataService.DeleteEntityAsync(id, ct);
            return true;
        }

        /// <summary>用户名规范化（大写，供大小写无关查询）。</summary>
        private static string NormalizeUserName(string userName) => userName.Trim().ToUpperInvariant();
    }
}
