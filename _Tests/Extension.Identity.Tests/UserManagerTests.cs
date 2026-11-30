using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using TKW.Framework.Utility.Cryptography;

namespace TKWF.Ext.Identity.Tests;

/// <summary>
/// UserManager 测试——凭据验证/改密/角色分配门面逻辑 + 迁入的 Store 方法（用户/角色实体级 CRUD、
/// 规范化查询、用户-角色分配、写路径异常传播 / 读路径降级）。
/// <para>V0.6.0 Store 红线清理：原用户/角色 Store 测试用例并入本类，经门面 <see cref="UserManager"/>
/// 直接组合 4 个 DataService 验证。</para>
/// </summary>
public class UserManagerTests
{
    private static IFreeSql CreateFreeSql()
    {
        var fsql = new FreeSql.FreeSqlBuilder()
            .UseConnectionString(FreeSql.DataType.Sqlite, "Data Source=:memory:")
            .UseAutoSyncStructure(true)
            .Build();
        IdentityTestHost.SyncSchema(fsql);
        return fsql;
    }

    private static UserManager CreateManager(IFreeSql fsql, IdentityOptions? options = null)
        => (UserManager)IdentityTestHost.CreateUserManager(fsql, options);

    private static UserEntity NewUser(string name = "alice")
        => new()
        {
            UserName = name,
            NormalizedUserName = name.ToUpperInvariant(),
            DisplayName = name,
            PasswordHash = PasswordHasher.HashPassword("secret123"),
            IsActive = true
        };

    private static RoleEntity NewRole(string name = "Admin")
        => new() { Name = name, DisplayName = name };

    // ── 门面：凭据 / 改密 / 角色分配 ──

    [Fact]
    public async Task CreateUserAsync_HashesPassword()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);

        var user = await manager.CreateUserAsync("alice", "secret123", "Alice", CancellationToken.None);

        Assert.NotNull(user);
        Assert.True(user!.Id > 0);
        var saved = await manager.GetByIdAsync(user.Id, CancellationToken.None);
        Assert.NotEqual("secret123", saved!.PasswordHash);
        Assert.True(PasswordHasher.VerifyPassword("secret123", saved.PasswordHash!));
        Assert.Equal("ALICE", saved.NormalizedUserName);
    }

    [Fact]
    public async Task CreateUserAsync_ShortPassword_ReturnsNull()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql, new IdentityOptions { PasswordMinLength = 6 });

        var user = await manager.CreateUserAsync("alice", "123", "Alice", CancellationToken.None);

        Assert.Null(user);
        var list = await manager.GetListAsync(take: 100, ct: CancellationToken.None);
        Assert.Empty(list);
    }

    [Fact]
    public async Task FindByNameAsync_IsCaseInsensitive()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        await manager.CreateUserAsync("Alice", "secret123", "Alice", CancellationToken.None);

        var user = await manager.FindByNameAsync("alice", CancellationToken.None);

        Assert.NotNull(user);
        Assert.Equal("Alice", user!.UserName);
    }

    [Fact]
    public async Task VerifyCredentials_CorrectPassword_ReturnsUser()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var created = await manager.CreateUserAsync("alice", "secret123", "Alice", CancellationToken.None);

        var user = await manager.VerifyCredentialsAsync("alice", "secret123", CancellationToken.None);

        Assert.NotNull(user);
        Assert.Equal(created!.Id, user!.Id);
    }

    [Fact]
    public async Task VerifyCredentials_WrongPassword_ReturnsNull()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        await manager.CreateUserAsync("alice", "secret123", "Alice", CancellationToken.None);

        var user = await manager.VerifyCredentialsAsync("alice", "wrongpass", CancellationToken.None);

        Assert.Null(user);
    }

    [Fact]
    public async Task VerifyCredentials_UnknownUser_ReturnsNull()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);

        var user = await manager.VerifyCredentialsAsync("nobody", "secret123", CancellationToken.None);

        Assert.Null(user);
    }

    [Fact]
    public async Task VerifyCredentials_DisabledUser_ReturnsNull()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var created = await manager.CreateUserAsync("alice", "secret123", "Alice", CancellationToken.None);
        created!.IsActive = false;
        await manager.UpdateUserAsync(created, CancellationToken.None);

        var user = await manager.VerifyCredentialsAsync("alice", "secret123", CancellationToken.None);

        Assert.Null(user);
    }

    [Fact]
    public async Task ChangePasswordAsync_UpdatesHash()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var created = await manager.CreateUserAsync("alice", "secret123", "Alice", CancellationToken.None);

        await manager.ChangePasswordAsync(created!.Id, "newpass456", CancellationToken.None);

        var user = await manager.VerifyCredentialsAsync("alice", "newpass456", CancellationToken.None);
        Assert.NotNull(user);
        var old = await manager.VerifyCredentialsAsync("alice", "secret123", CancellationToken.None);
        Assert.Null(old);
    }

    [Fact]
    public async Task AssignRolesAsync_ReplacesExisting()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = await manager.CreateUserAsync("alice", "secret123", "Alice", CancellationToken.None);
        var role1 = await manager.CreateRoleAsync("Role1", "角色1", false, CancellationToken.None);
        var role2 = await manager.CreateRoleAsync("Role2", "角色2", false, CancellationToken.None);
        var role3 = await manager.CreateRoleAsync("Role3", "角色3", false, CancellationToken.None);

        await manager.AssignRolesAsync(user!.Id, new[] { role1!.Id, role2!.Id }, CancellationToken.None);
        await manager.AssignRolesAsync(user.Id, new[] { role2!.Id, role3!.Id }, CancellationToken.None);

        var roles = await manager.GetUserRolesAsync(user.Id, CancellationToken.None);

        Assert.Equal(2, roles.Count);
        Assert.Contains(roles, r => r.Name == "Role2");
        Assert.Contains(roles, r => r.Name == "Role3");
        Assert.DoesNotContain(roles, r => r.Name == "Role1");
    }

    [Fact]
    public async Task DeleteUserAsync_RemovesUserAndAssignments()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = await manager.CreateUserAsync("alice", "secret123", "Alice", CancellationToken.None);
        var role = await manager.CreateRoleAsync("Admin", "管理员", true, CancellationToken.None);
        await manager.AssignRolesAsync(user!.Id, new[] { role!.Id }, CancellationToken.None);

        await manager.DeleteUserAsync(user.Id, CancellationToken.None);

        Assert.Null(await manager.GetByIdAsync(user.Id, CancellationToken.None));
        Assert.Empty(await manager.GetUserRolesAsync(user.Id, CancellationToken.None));
        // 角色保留
        var savedRole = await manager.GetRoleByIdAsync(role!.Id, CancellationToken.None);
        Assert.NotNull(savedRole);
    }

    [Fact]
    public async Task CreateRoleAsync_ReturnsRole()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);

        var role = await manager.CreateRoleAsync("Editor", "编辑", false, CancellationToken.None);

        Assert.NotNull(role);
        Assert.True(role!.Id > 0);
        Assert.False(role.IsSystemRole);
    }

    [Fact]
    public async Task DeleteRoleAsync_SystemRole_ReturnsFalse()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var role = await manager.CreateRoleAsync("Admin", "管理员", true, CancellationToken.None);

        var result = await manager.DeleteRoleAsync(role!.Id, CancellationToken.None);

        Assert.False(result);
        var savedRole = await manager.GetRoleByIdAsync(role!.Id, CancellationToken.None);
        Assert.NotNull(savedRole);
    }

    // ── 迁入：用户实体级 CRUD / 规范化查询 / 用户-角色分配 ──

    [Fact]
    public async Task CreateAsync_SetsId()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser();

        await manager.CreateAsync(user, CancellationToken.None);

        Assert.True(user.Id > 0);
        var saved = await manager.GetByIdAsync(user.Id, CancellationToken.None);
        Assert.Equal("alice", saved!.UserName);
    }

    [Fact]
    public async Task GetByIdAsync_ReturnsUser()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser();
        await manager.CreateAsync(user, CancellationToken.None);

        var result = await manager.GetByIdAsync(user.Id, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(user.Id, result!.Id);
    }

    [Fact]
    public async Task GetByUserNameAsync_MatchesNormalized()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser("Alice");
        await manager.CreateAsync(user, CancellationToken.None);

        var result = await manager.GetByUserNameAsync("ALICE", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("Alice", result!.UserName);
    }

    [Fact]
    public async Task GetByUserNameAsync_NotExists_ReturnsNull()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);

        var result = await manager.GetByUserNameAsync("NOBODY", CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetByEmailAsync_ReturnsUser()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser();
        user.Email = "alice@example.com";
        await manager.CreateAsync(user, CancellationToken.None);

        var result = await manager.GetByEmailAsync("alice@example.com", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("alice@example.com", result!.Email);
    }

    [Fact]
    public async Task GetListAsync_ReturnsPaged()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        for (var i = 0; i < 3; i++)
            await manager.CreateAsync(NewUser($"user{i}"), CancellationToken.None);

        var list = await manager.GetListAsync(0, 2, CancellationToken.None);

        Assert.Equal(2, list.Count);
        var all = await manager.GetListAsync(take: 100, ct: CancellationToken.None);
        Assert.Equal(3, all.Count);
    }

    [Fact]
    public async Task UpdateAsync_UpdatesUser()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser();
        await manager.CreateAsync(user, CancellationToken.None);
        user.DisplayName = "Alice Updated";

        await manager.UpdateAsync(user, CancellationToken.None);

        var saved = await manager.GetByIdAsync(user.Id, CancellationToken.None);
        Assert.Equal("Alice Updated", saved!.DisplayName);
    }

    [Fact]
    public async Task DeleteAsync_CascadesUserRoles()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser();
        await manager.CreateAsync(user, CancellationToken.None);
        var role = new RoleEntity { Name = "Admin", DisplayName = "管理员" };
        await manager.CreateRoleAsync(role, CancellationToken.None);
        await manager.AssignRoleAsync(user.Id, role.Id, CancellationToken.None);

        await manager.DeleteAsync(user.Id, CancellationToken.None);

        Assert.Null(await manager.GetByIdAsync(user.Id, CancellationToken.None));
        Assert.Empty(await manager.GetRolesAsync(user.Id, CancellationToken.None));
        // 角色本身保留
        var roleList = await manager.GetRoleListAsync(take: 100, ct: CancellationToken.None);
        Assert.Single(roleList);
    }

    [Fact]
    public async Task AssignRole_And_GetRoles_Work()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser();
        await manager.CreateAsync(user, CancellationToken.None);
        var role = new RoleEntity { Name = "Admin", DisplayName = "管理员" };
        await manager.CreateRoleAsync(role, CancellationToken.None);

        await manager.AssignRoleAsync(user.Id, role.Id, CancellationToken.None);
        var roles = await manager.GetRolesAsync(user.Id, CancellationToken.None);

        Assert.Single(roles);
        Assert.Equal("Admin", roles[0].Name);
    }

    [Fact]
    public async Task AssignRole_Duplicate_IsIdempotent()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser();
        await manager.CreateAsync(user, CancellationToken.None);
        var role = new RoleEntity { Name = "Admin", DisplayName = "管理员" };
        await manager.CreateRoleAsync(role, CancellationToken.None);

        await manager.AssignRoleAsync(user.Id, role.Id, CancellationToken.None);
        await manager.AssignRoleAsync(user.Id, role.Id, CancellationToken.None);

        var roles = await manager.GetRolesAsync(user.Id, CancellationToken.None);
        Assert.Single(roles);
    }

    [Fact]
    public async Task RemoveRole_Works()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser();
        await manager.CreateAsync(user, CancellationToken.None);
        var role = new RoleEntity { Name = "Admin", DisplayName = "管理员" };
        await manager.CreateRoleAsync(role, CancellationToken.None);
        await manager.AssignRoleAsync(user.Id, role.Id, CancellationToken.None);

        await manager.RemoveRoleAsync(user.Id, role.Id, CancellationToken.None);

        var roles = await manager.GetRolesAsync(user.Id, CancellationToken.None);
        Assert.Empty(roles);
    }

    [Fact]
    public async Task GetRoles_NoAssignment_ReturnsEmpty()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var user = NewUser();
        await manager.CreateAsync(user, CancellationToken.None);

        var roles = await manager.GetRolesAsync(user.Id, CancellationToken.None);

        Assert.Empty(roles);
    }

    [Fact]
    public async Task CreateAsync_NullEntity_Throws()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);

        // 写路径不静默：null 实体 → ArgumentNullException
        await Assert.ThrowsAsync<ArgumentNullException>(() => manager.CreateAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => manager.UpdateAsync(null!, CancellationToken.None));

        var list = await manager.GetListAsync(take: 100, ct: CancellationToken.None);
        Assert.Empty(list);
    }

    // ── 迁入：角色实体级 CRUD / 名称查询 / 删除保护 ──

    [Fact]
    public async Task CreateRoleEntity_SetsId()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var role = NewRole();

        await manager.CreateRoleAsync(role, CancellationToken.None);

        Assert.True(role.Id > 0);
        var saved = await manager.GetRoleByIdAsync(role.Id, CancellationToken.None);
        Assert.Equal("Admin", saved!.Name);
    }

    [Fact]
    public async Task GetRoleByIdAsync_ReturnsRole()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var role = NewRole();
        await manager.CreateRoleAsync(role, CancellationToken.None);

        var result = await manager.GetRoleByIdAsync(role.Id, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(role.Id, result!.Id);
    }

    [Fact]
    public async Task GetRoleByNameAsync_ReturnsRole()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var role = NewRole("Admin");
        await manager.CreateRoleAsync(role, CancellationToken.None);

        var result = await manager.GetRoleByNameAsync("Admin", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("Admin", result!.Name);
    }

    [Fact]
    public async Task GetRoleByNameAsync_NotExists_ReturnsNull()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);

        var result = await manager.GetRoleByNameAsync("NOBODY", CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetRoleListAsync_ReturnsPaged()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        for (var i = 0; i < 3; i++)
            await manager.CreateRoleAsync(NewRole($"Role{i}"), CancellationToken.None);

        var list = await manager.GetRoleListAsync(0, 2, CancellationToken.None);

        Assert.Equal(2, list.Count);
        var all = await manager.GetRoleListAsync(take: 100, ct: CancellationToken.None);
        Assert.Equal(3, all.Count);
    }

    [Fact]
    public async Task UpdateRoleAsync_UpdatesRole()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var role = NewRole("Admin");
        await manager.CreateRoleAsync(role, CancellationToken.None);
        role.DisplayName = "超级管理员";

        await manager.UpdateRoleAsync(role, CancellationToken.None);

        var saved = await manager.GetRoleByIdAsync(role.Id, CancellationToken.None);
        Assert.Equal("超级管理员", saved!.DisplayName);
    }

    [Fact]
    public async Task DeleteRoleAsync_NormalRole_ReturnsTrue()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var role = NewRole("Editor");
        await manager.CreateRoleAsync(role, CancellationToken.None);

        var result = await manager.DeleteRoleAsync(role.Id, CancellationToken.None);

        Assert.True(result);
        var list = await manager.GetRoleListAsync(take: 100, ct: CancellationToken.None);
        Assert.Empty(list);
    }

    [Fact]
    public async Task DeleteRoleAsync_AssignedRole_ReturnsFalse()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);
        var role = NewRole("Admin");
        await manager.CreateRoleAsync(role, CancellationToken.None);
        var user = NewUser("bob");
        await manager.CreateAsync(user, CancellationToken.None);
        await manager.AssignRoleAsync(user.Id, role.Id, CancellationToken.None);

        var result = await manager.DeleteRoleAsync(role.Id, CancellationToken.None);

        Assert.False(result);
        Assert.NotNull(await manager.GetRoleByIdAsync(role.Id, CancellationToken.None));
    }

    [Fact]
    public async Task DeleteRoleAsync_NotExists_ReturnsFalse()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);

        var result = await manager.DeleteRoleAsync(999, CancellationToken.None);

        Assert.False(result);
    }

    [Fact]
    public async Task CreateRoleEntity_NullEntity_Throws()
    {
        var fsql = CreateFreeSql();
        var manager = CreateManager(fsql);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => manager.CreateRoleAsync((RoleEntity)null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => manager.UpdateRoleAsync(null!, CancellationToken.None));
    }
}
