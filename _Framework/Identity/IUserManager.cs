using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.Identity
{
    /// <summary>
    /// 用户管理门面——用户 CRUD、凭据验证（供消费方 UserHelper 登录钩子调用）、用户-角色分配、角色 CRUD。
    /// <para>V0.6.0 Store 红线清理后不再有 Store 中间层：门面直接组合 4 个 SG1 DataService
    /// （用户 / 用户角色 / 角色 / VEntity 只读角色视图）。凭据/密码高层方法（<see cref="CreateUserAsync"/>、
    /// <see cref="ChangePasswordAsync"/>、<see cref="VerifyCredentialsAsync"/>）与实体级 CRUD 同在门面。</para>
    /// <para>异常语义：写路径（Create/Update/Delete/Assign/Remove）异常传播；读路径降级返回 null / 空 +
    /// Warning 日志。</para>
    /// <para>由扩展默认实现（<see cref="UserManager"/>），消费方可自定义（V0.5.0 起 AddConstructibleService 注册——经
    /// <c>AddScoped&lt;IUserManager, MyCustomManager&gt;()</c> 覆盖）。</para>
    /// </summary>
    public interface IUserManager : IDomainService
    {
        // ── 用户读取（读路径：失败降级 null / 空）──

        /// <summary>按 ID 读取用户（不存在返回 null）。</summary>
        Task<UserEntity?> GetByIdAsync(long id, CancellationToken ct = default);

        /// <summary>按登录名读取用户（大小写不敏感；不存在返回 null）。</summary>
        Task<UserEntity?> FindByNameAsync(string userName, CancellationToken ct = default);

        /// <summary>按规范化用户名（大写）读取用户（不存在返回 null）。</summary>
        Task<UserEntity?> GetByUserNameAsync(string normalizedUserName, CancellationToken ct = default);

        /// <summary>按邮箱读取用户（不存在返回 null）。</summary>
        Task<UserEntity?> GetByEmailAsync(string email, CancellationToken ct = default);

        /// <summary>分页读取用户列表（按 Id 倒序）。</summary>
        Task<IReadOnlyList<UserEntity>> GetListAsync(int skip = 0, int take = 20, CancellationToken ct = default);

        // ── 用户写入（写路径：异常传播，不静默吞）──

        /// <summary>创建用户实体（回写自增 Id；写入失败抛异常）。</summary>
        Task CreateAsync(UserEntity user, CancellationToken ct = default);

        /// <summary>更新用户实体（写入失败抛异常）。</summary>
        Task UpdateAsync(UserEntity user, CancellationToken ct = default);

        /// <summary>删除用户（级联清理角色分配；写入失败抛异常）。</summary>
        Task DeleteAsync(long id, CancellationToken ct = default);

        /// <summary>创建用户（密码用 <c>PasswordHasher</c> 散列存储；持久化失败抛异常）。</summary>
        Task<UserEntity?> CreateUserAsync(string userName, string password, string displayName, CancellationToken ct = default);

        /// <summary>更新用户（写入失败抛异常）。</summary>
        Task UpdateUserAsync(UserEntity user, CancellationToken ct = default);

        /// <summary>删除用户（级联清理角色分配；写入失败抛异常）。</summary>
        Task DeleteUserAsync(long id, CancellationToken ct = default);

        /// <summary>修改用户密码（重新散列存储；写入失败抛异常）。</summary>
        Task ChangePasswordAsync(long userId, string newPassword, CancellationToken ct = default);

        /// <summary>
        /// 凭据验证——供消费方 <c>DomainUserHelperBase.OnLoginByPasswordAsync</c> 调用。
        /// <para>成功返回用户实体；用户不存在 / 密码错误 / 禁用返回 null。</para>
        /// </summary>
        Task<UserEntity?> VerifyCredentialsAsync(string userName, string password, CancellationToken ct = default);

        // ── 用户-角色（读降级 / 写传播）──

        /// <summary>读取用户的所有角色（VEntity JOIN 单查询；未分配返回空列表）。</summary>
        Task<IReadOnlyList<RoleEntity>> GetRolesAsync(long userId, CancellationToken ct = default);

        /// <summary>读取用户的所有角色（VEntity JOIN 单查询；未分配返回空列表）。</summary>
        Task<IReadOnlyList<RoleEntity>> GetUserRolesAsync(long userId, CancellationToken ct = default);

        /// <summary>为用户分配单个角色（幂等，重复分配忽略；写入失败抛异常）。</summary>
        Task AssignRoleAsync(long userId, long roleId, CancellationToken ct = default);

        /// <summary>为用户全量分配角色（先分配目标角色，再清理不在目标集的旧角色；写入失败抛异常）。</summary>
        Task AssignRolesAsync(long userId, IEnumerable<long> roleIds, CancellationToken ct = default);

        /// <summary>移除用户的一个角色（写入失败抛异常）。</summary>
        Task RemoveRoleAsync(long userId, long roleId, CancellationToken ct = default);

        // ── 角色读取（读路径：失败降级 null / 空）──

        /// <summary>按 ID 读取角色（不存在返回 null）。</summary>
        Task<RoleEntity?> GetRoleByIdAsync(long id, CancellationToken ct = default);

        /// <summary>按角色名读取角色（不存在返回 null）。</summary>
        Task<RoleEntity?> GetRoleByNameAsync(string name, CancellationToken ct = default);

        /// <summary>分页读取角色列表（按 Id 倒序）。</summary>
        Task<IReadOnlyList<RoleEntity>> GetRoleListAsync(int skip = 0, int take = 20, CancellationToken ct = default);

        // ── 角色写入（写路径：异常传播）──

        /// <summary>创建角色实体（回写自增 Id；写入失败抛异常）。</summary>
        Task CreateRoleAsync(RoleEntity role, CancellationToken ct = default);

        /// <summary>创建角色（<paramref name="isSystemRole"/> = true 表示系统内置，不可删除；写入失败抛异常）。</summary>
        Task<RoleEntity?> CreateRoleAsync(string name, string displayName, bool isSystemRole = false, CancellationToken ct = default);

        /// <summary>更新角色实体（写入失败抛异常）。</summary>
        Task UpdateRoleAsync(RoleEntity role, CancellationToken ct = default);

        /// <summary>删除角色（系统角色/已分配角色不可删除，返回 false；写入失败抛异常）。</summary>
        Task<bool> DeleteRoleAsync(long id, CancellationToken ct = default);
    }
}
