using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心扩展初始化器——v0.20.0 Phase 3（P3-1/P3-2/P3-3）：凭证/凭证切片契约（Abstractions）与 12 个单切片适配器；
/// 装配按能力组拆分为 partial 文件（Token / Account / Login / Authorization / Ticket），组清单单源
/// <see cref="AuthCenterCapabilityGroups"/>；保持 <c>AddConstructibleService</c> 守卫工厂、Domain/Web 正交、DataService 零手注册。
/// <para>v0.20.0 Phase 2c：短信统一委托 SmsCode（<see cref="ISmsCodeService"/>，缺引擎 503 <c>SMS_CODE_ENGINE_NOT_ENABLED</c>）。</para>
/// </summary>
[TKWFExtension("AuthCenter")]
[TKWFExtensionCapability(ServiceType = typeof(ITokenService), QuerySurface = "FullIQueryable")]
[TKWFExtensionDependency(DependencyType = typeof(TKWF.Ext.Emailing.IEmailSender), MinVersion = "0.1.1")]
[TKWFExtensionDependency(DependencyType = typeof(ISmsCodeService), MinVersion = "0.1.0-preview.0")]
public partial class AuthCenterExtensionInitializer<TUserInfo> : ExtensionInitializer<TUserInfo>
    where TUserInfo : class, IUserInfo, new()
{
    /// <summary>扩展名称。</summary>
    public override string Name => "AuthCenter";

    /// <summary>扩展描述。</summary>
    public override string Description =>
        "认证中心扩展——令牌体系（RS256 JWT + Refresh rotation + 黑名单）/ 认证矩阵 / 登录保护 / 票据换令牌（PKCE）/ 身份适配层 / 跨系统映射（短信验证码引擎唯一归 SmsCode，本扩展经 SmsCode.Abstractions 委托）";

    /// <summary>
    /// 注册认证中心服务（按 5 个能力组拆组）：
    /// 基础设施（Options fallback + IRateLimitCheck fallback）→ Token / Account / Login / Authorization / Ticket 组。
    /// </summary>
    public override void ConfigureServices(IServiceCollection services)
    {
        // Options 默认值兜底（门面 ctor 依赖 IOptions<AuthCenterOptions>；SG1 [Options] 已在消费方自动绑定 TKWF:AuthCenter 节）
        services.AddOptions<AuthCenterOptions>();

        // 频控 fallback（V4.10.53）：消费方注册 SqlCountRateLimitCheck 可覆盖（TryAdd 语义业务可覆盖）
        services.TryAddSingleton<IRateLimitCheck, MemoryRateLimitCheck>();

        RegisterTokenGroup(services);
        RegisterAccountGroup(services);
        RegisterLoginGroup(services);
        RegisterAuthorizationGroup(services);
        RegisterTicketGroup(services);
    }

    /// <summary>
    /// 幂等初始化——签名密钥 fail-fast 预检（生产缺 Issuer/密钥 → InvalidOperationException 拒绝启动；开发自动生成临时密钥 + Warning）。
    /// </summary>
    public override async Task InitializeAsync(IServiceProvider sp)
    {
        var host = sp.GetRequiredService<DomainHost<TUserInfo>>();
        await using var sysScope = await host.BeginSystemScopeAsync(); // 不传 sp——框架内部建子 scope

        var tokenService = sysScope.System.Use<ITokenService>();
        if (tokenService is TokenService concrete)
            concrete.EnsureKeysLoaded(); // 触发 _keys 懒加载（生产 fail-fast）
    }
}
