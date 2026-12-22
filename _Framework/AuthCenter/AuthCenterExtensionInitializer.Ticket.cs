using Microsoft.Extensions.DependencyInjection;

namespace TKWF.Ext.AuthCenter;

public partial class AuthCenterExtensionInitializer<TUserInfo>
{
    /// <summary>Ticket 能力组：由 <see cref="AuthCenterCapabilityGroups"/> 单源清单驱动注册。</summary>
    private static void RegisterTicketGroup(IServiceCollection services)
        => AuthCenterCapabilityGroups.RegisterGroup(services, AuthCenterCapabilityGroups.Ticket);
}
