using System;
using System.Linq;
using System.Threading.Tasks;
using FreeSql;
using TKW.Framework.Domain.Testing.xUnit.Container;
using TKW.Framework.Domain.Testing.xUnit.PgContainer;
using Xunit;

namespace TKWF.Ext.Testing.Pg;

/// <summary>
/// 扩展侧 PG A 级物理事务测试 Fixture（双模式：本机 PG env-first + Testcontainers Docker fallback）。
/// <para><b>模式 1（优先）· 本机/外部 PG</b>：设置环境变量 <c>TKWF_TEST_PG_CONNECTION</c>
/// （如 <c>Host=localhost;Port=5432;Username=postgres;Password=;Database=postgres</c>）——
/// 复用已有 PostgreSQL 实例，不启动 Docker；每个 Fixture 实例创建唯一临时库
/// <c>tkwf_ext_pg_{guid}</c>（不改动既有库/表），Dispose 时终止连接并
/// <c>DROP DATABASE IF EXISTS ... WITH (FORCE)</c> 清理。</para>
/// <para><b>模式 2（fallback）· Docker 容器</b>：未设置环境变量且 Docker daemon 可用时，
/// 复用框架 <see cref="PgContainerTestFixture"/>（Testcontainers，CI/干净环境默认）。</para>
/// <para><b>模式 3 · 不可用</b>：未设置环境变量且 Docker 不可用 → 本地 <c>Assert.Skip</c>（合法三态）；
/// CI 强制 <c>Assert.Fail</c>（不静默跳过）。显式设置了 <c>TKWF_TEST_PG_CONNECTION</c> 但连接/建库失败
/// 一律 <c>Assert.Fail</c>（配置错误不静默降级为 Skip）。</para>
/// <para>与框架 v4.10.187 <c>EFCoreNpgsqlEnvGatedTests</c> 的 <c>TKWF_TEST_PG_CONNECTION</c> 约定对齐，
/// 设计意图：A 级物理事务验证的核心是「真实 PG + 隔离 + 可重复」，Docker 只是隔离载体之一。</para>
/// </summary>
public sealed class PgTestFixture : IAsyncLifetime
{
    /// <summary>本机/外部 PG 连接串环境变量（与框架 env-gated PG 测试同名约定）。</summary>
    public const string ConnectionStringEnvVar = "TKWF_TEST_PG_CONNECTION";

    private PgContainerTestFixture? _dockerFixture;
    private IFreeSql? _adminFsql;
    private bool _localMode;

    /// <summary>本 Fixture 实例唯一测试库名（本机模式建库/清理用；容器模式来自框架 Fixture）。</summary>
    public string TestDatabaseName { get; private set; } = string.Empty;

    /// <summary>管理连接串（指向 postgres 系统库 / 容器 master，用于建库与清理）。</summary>
    public string MasterConnectionString { get; private set; } = string.Empty;

    /// <summary>测试库连接串（被测 FreeSql / TransactionManager 使用）。</summary>
    public string TestConnectionString { get; private set; } = string.Empty;

    /// <summary>当前环境是否具备可执行 PG 物理事务测试的实例。</summary>
    public bool IsAvailable { get; private set; }

    /// <summary>不可用原因（诊断透出——EnsureAvailable 消费，绝不静默）。</summary>
    public string? FailureReason { get; private set; }

    /// <summary>当前是否走本机/外部 PG 模式（环境变量显式指定）。</summary>
    public bool IsLocalMode => _localMode;

    public async ValueTask InitializeAsync()
    {
        var rawConn = Environment.GetEnvironmentVariable(ConnectionStringEnvVar);
        if (!string.IsNullOrWhiteSpace(rawConn))
        {
            _localMode = true;
            await InitializeLocalAsync(rawConn.Trim());
            return;
        }

        if (!DockerDaemonGuard.IsDockerDaemonAvailable)
        {
            FailureReason = $"未设置 {ConnectionStringEnvVar} 且 Docker daemon 不可用"
                + $"（{DockerDaemonGuard.LastProbeException?.Message ?? "探测失败"}）";
            return;
        }

        try
        {
            _dockerFixture = new PgContainerTestFixture();
            await _dockerFixture.InitializeAsync();
            MasterConnectionString = _dockerFixture.MasterConnectionString;
            TestConnectionString = _dockerFixture.TestConnectionString;
            TestDatabaseName = _dockerFixture.TestDatabaseName;
            IsAvailable = _dockerFixture.IsContainerAvailable;
            FailureReason = _dockerFixture.FailureReason;
        }
        catch (Exception ex)
        {
            FailureReason = $"PG 容器初始化异常: {ex}";
            IsAvailable = false;
            if (_dockerFixture is not null)
            {
                try { await _dockerFixture.DisposeAsync(); } catch { /* 清理失败不掩盖根因 */ }
                _dockerFixture = null;
            }
        }
    }

    private async Task InitializeLocalAsync(string rawConn)
    {
        try
        {
            TestDatabaseName = $"tkwf_ext_pg_{Guid.NewGuid():N}";
            MasterConnectionString = WithDatabase(rawConn, "postgres");
            TestConnectionString = WithDatabase(MasterConnectionString, TestDatabaseName);

            _adminFsql = new FreeSqlBuilder()
                .UseConnectionString(DataType.PostgreSQL, MasterConnectionString)
                .Build();
            await _adminFsql.Ado.ExecuteNonQueryAsync($"CREATE DATABASE \"{TestDatabaseName}\";");

            IsAvailable = true;
            FailureReason = null;
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            FailureReason = $"本机 PG（{ConnectionStringEnvVar}）初始化失败: {ex.Message}";
            _adminFsql?.Dispose();
            _adminFsql = null;
        }
    }

    /// <summary>
    /// 测试体入口（每 Fact 首行）：环境不可用时显式决策——显式配置本机 PG 但初始化失败 /
    /// CI → <see cref="Assert.Fail"/>；本地无配置且无 Docker → <see cref="Assert.Skip"/>。
    /// </summary>
    public void EnsureAvailable()
    {
        if (IsAvailable) return;

        var msg = FailureReason ?? "PG 测试环境不可用（无失败详情）。";
        if (_localMode || IsCiEnvironment())
            Assert.Fail($"PG A 级物理事务测试环境不可用——{msg}");
        else
            Assert.Skip($"PG A 级物理事务测试跳过（本地无 {ConnectionStringEnvVar} 且无 Docker，CI 强制）——{msg}");
    }

    /// <summary>CI 环境判定（GitHub Actions 等标准 CI 环境变量；与框架 PgContainerTestFixture 同口径）。</summary>
    public static bool IsCiEnvironment()
        => Environment.GetEnvironmentVariable("CI") == "true"
           || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";

    public async ValueTask DisposeAsync()
    {
        if (_localMode)
        {
            if (_adminFsql is not null)
            {
                try
                {
                    // 终止测试库残留连接（含 FreeSql/Npgsql 连接池）后强制删除临时库，不留孤儿库。
                    await _adminFsql.Ado.ExecuteNonQueryAsync(
                        $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{TestDatabaseName}' AND pid <> pg_backend_pid();");
                    await _adminFsql.Ado.ExecuteNonQueryAsync(
                        $"DROP DATABASE IF EXISTS \"{TestDatabaseName}\" WITH (FORCE);");
                }
                finally
                {
                    _adminFsql.Dispose();
                    _adminFsql = null;
                }
            }
            return;
        }

        if (_dockerFixture is not null)
        {
            await _dockerFixture.DisposeAsync();
            _dockerFixture = null;
        }
    }

    /// <summary>替换连接串 Database 段（无则追加）；保留 Host/Port/Username/Password 等其余参数。</summary>
    private static string WithDatabase(string connectionString, string database)
    {
        var parts = connectionString
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .ToList();
        var replaced = false;
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].StartsWith("Database=", StringComparison.OrdinalIgnoreCase))
            {
                parts[i] = $"Database={database}";
                replaced = true;
            }
        }
        if (!replaced) parts.Add($"Database={database}");
        return string.Join(";", parts) + ";";
    }
}
