using System;
using TKW.Framework.Domain.Testing.xUnit.Container;
using Xunit;

namespace TKWF.Ext.Testing.Pg;

/// <summary>
/// 扩展侧 PG A 级物理事务测试标记（双模式发现期守卫）：
/// 设置了 <see cref="PgTestFixture.ConnectionStringEnvVar"/>（本机/外部 PG 模式）→ 不 Skip（由运行期
/// <see cref="PgTestFixture.EnsureAvailable"/> 校验连接）；未设置且 Docker daemon 不可用 → 发现期 Skip
/// （框架 <c>[PgContainerRequired]</c> 的本地合法三态；CI 仍由容器/管道保证可用）。
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class ExtPgRequiredAttribute : FactAttribute
{
    public ExtPgRequiredAttribute()
    {
        var localConnection = Environment.GetEnvironmentVariable(PgTestFixture.ConnectionStringEnvVar);
        if (string.IsNullOrWhiteSpace(localConnection) && !DockerDaemonGuard.IsDockerDaemonAvailable)
        {
            Skip = $"未设置 {PgTestFixture.ConnectionStringEnvVar} 且 Docker daemon 不可用，跳过 PG 容器测试"
                + "（A 级物理事务测试；可设置该环境变量复用本机 PG 或启动 Docker 运行）。";
        }
    }
}
