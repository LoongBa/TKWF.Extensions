using Microsoft.Extensions.DependencyInjection;

namespace TKWF.Ext.AuthCenter;

public partial class AuthCenterExtensionInitializer<TUserInfo>
{
    /// <summary>Account 能力组：由 <see cref="AuthCenterCapabilityGroups"/> 单源清单驱动注册。</summary>
    private static void RegisterAccountGroup(IServiceCollection services)
        => AuthCenterCapabilityGroups.RegisterGroup(services, AuthCenterCapabilityGroups.Account);
}
