using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.Federation.Tests;

/// <summary>
/// Federation 连接层测试公共设施——SQLite 内存库（认证内核 AuthAccount/PlatformAccountMap/UserProfile + 关注域实体）+ 密钥。
/// <para><b>TrustCenter 剥离（2026-10-09）</b>：原 SsoTestHost 迁 TrustCenter.Tests 改名 TrustCenterTestHost（信任内核 2 实体）；
/// 本类为 Federation.Tests 自持连接层设施——认证内核实体（SsoProfileService 消费 ISsoAccountQueryService 需 AuthAccount +
/// UserProfile）+ 关注域实体（I2）+ 密钥助手（RSA 认证内核）。
/// <para><b>E9 断代移除（2026-12-25）</b>：原连接层通道注册表系已整批删除，实体列表不再包含。</para></para>
/// </summary>
internal static class FederationTestHost
{
    /// <summary>认证内核实体（SsoProfileService 跨扩展消费）+ 关注域两实体（FollowEvent/FollowState）。
    /// <para>V0.11.0（Iteration 1）：+AuthFactorEntity/AuthFactorEventEntity/AuthAccountFreezeEntity——认证关系模型
    /// 三新实体（ISsoAccountQueryService.GetByUIdAsync 经 GetAuthLevelAsync 走 AuthFactorEntityDataService——因素行 = AuthLevel 唯一权威）。</para>
    /// <para>I2（渠道关注关系域）：+FollowEventEntity/FollowStateEntity——关注域事实与状态（FollowStateServiceTests/守卫宿主）。
/// E9 后连接层不再含通道注册表实体（整批断代移除）。</para></summary>
    private static readonly Type[] EntityTypes =
    [
        typeof(AuthAccountEntity), typeof(PlatformAccountMapEntity), typeof(UserProfileEntity),
        typeof(AuthFactorEntity), typeof(AuthFactorEventEntity), typeof(AuthAccountFreezeEntity),
        typeof(FollowEventEntity), typeof(FollowStateEntity)
    ];

    /// <summary>注册全部实体真实 FreeSqlEntityDAC（IEntityDAC&lt;T&gt; singleton）。</summary>
    public static void RegisterEntityDacs(IServiceCollection services)
    {
        foreach (var entityType in EntityTypes)
        {
            var dacType = typeof(IEntityDAC<>).MakeGenericType(entityType);
            var implType = typeof(FreeSqlEntityDAC<>).MakeGenericType(entityType);
            services.AddSingleton(dacType, implType);
        }
    }

    /// <summary>建表（SyncStructure——SQLite 方言）。</summary>
    public static void SyncSchema(IFreeSql fsql)
    {
        foreach (var entityType in EntityTypes)
            fsql.CodeFirst.SyncStructure(entityType);
    }

    /// <summary>创建 SQLite 内存库 + 建表。</summary>
    public static IFreeSql CreateInMemoryFreeSql()
    {
        var fsql = new FreeSqlBuilder()
            .UseConnectionString(DataType.Sqlite, "Data Source=:memory:")
            .UseAutoSyncStructure(true)
            .Build();
        SyncSchema(fsql);
        return fsql;
    }

    private static string? _rsaDir;
    private static readonly object RsaGate = new();

    /// <summary>生成 RSA 测试密钥 PEM（认证内核 AuthCenterOptions 用——临时目录，缓存复用）。</summary>
    public static (string PrivateKeyPath, string PublicKeyPath) CreateRsaKeyFiles()
    {
        lock (RsaGate)
        {
            _rsaDir ??= Path.Combine(Path.GetTempPath(), "tkwf-federation-tests-rsa-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_rsaDir);
            var privatePath = Path.Combine(_rsaDir, "auth-private.pem");
            var publicPath = Path.Combine(_rsaDir, "auth-public.pem");
            if (File.Exists(privatePath)) return (privatePath, publicPath);
            var rsa = RSA.Create(2048);
            File.WriteAllText(privatePath, rsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(publicPath, rsa.ExportSubjectPublicKeyInfoPem());
            rsa.Dispose();
            return (privatePath, publicPath);
        }
    }

    /// <summary>构造测试用 AuthCenterOptions（认证内核——SsoProfileService 消费 ISsoAccountQueryService 实现）。</summary>
    public static AuthCenterOptions CreateAuthOptions()
    {
        var (privatePath, publicPath) = CreateRsaKeyFiles();
        return new AuthCenterOptions
        {
            Issuer = "auth-test",
            SigningKeyPath = privatePath,
            PublicKeyPath = publicPath,
            CurrentKid = "test-key-1",
            SigningKeys = [new SigningKeyConfig { Kid = "test-key-1", PrivateKeyPath = privatePath, PublicKeyPath = publicPath }],
            IsProduction = false,
            RedirectUriWhitelist = ["https://app.example.com/callback"],
        };
    }

    private static string? _aesDir;
    private static readonly object AesGate = new();

    /// <summary>构造测试用 AES-GCM 密钥文件（keyed Federation 对称密钥 provider——SsoSubAppBridge/HMAC 测试用；临时目录，缓存复用）。</summary>
    public static string CreateAesKeyPath()
    {
        lock (AesGate)
        {
            _aesDir ??= Path.Combine(Path.GetTempPath(), "tkwf-federation-tests-aes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_aesDir);
            var keyPath = Path.Combine(_aesDir, "channel-registry-aes.key");
            if (!File.Exists(keyPath))
                File.WriteAllBytes(keyPath, RandomNumberGenerator.GetBytes(32));
            return keyPath;
        }
    }

    /// <summary>
    /// 构建生产路径等价测试桩——真实 FreeSqlEntityDAC + 可选附加服务注册。
    /// 门面直构传本桩（经基类 User 取上下文）；桩内 Use&lt;T&gt;() 走生产 NoAop 路径等价
    /// （具体类 ActivatorUtilities 直建，接口 GetRequiredService——对齐 AuthenticationTestHost.CreateStub）。
    /// </summary>
    public static StubDomainUser CreateStub(IFreeSql fsql, Action<IServiceCollection, StubDomainUser>? register = null)
    {
        var user = new StubDomainUser();
        var services = new ServiceCollection();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        RegisterEntityDacs(services);
        register?.Invoke(services, user);
        user.ServiceProvider = services.BuildServiceProvider();
        return user;
    }
}
