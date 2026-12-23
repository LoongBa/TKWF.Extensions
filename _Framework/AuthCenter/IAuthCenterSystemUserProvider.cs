using System;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心系统用户供给器（内部桥——清理作业 SystemActor 帧内取系统用户；镜像 WeChatOperations 先例）。
/// <para>作业类非泛型（<c>IBackgroundJob</c>），无法直接引用 <c>IDomainUserAccessor&lt;TUserInfo&gt;</c>——
/// 由泛型 Initializer 闭包 TUserInfo 注册本桥（<c>StandaloneDomainUserAccessor&lt;TUserInfo&gt;.DomainUser</c>）。</para>
/// </summary>
internal interface IAuthCenterSystemUserProvider
{
    /// <summary>取当前 SystemActor 帧内系统用户（帧外抛 InvalidOperationException——fail-fast）。</summary>
    IDomainUser GetSystemUser();
}

/// <summary>委托形态实现（Initializer 闭包 accessor 注册——避免新 DI 类型）。</summary>
internal sealed class DelegateAuthCenterSystemUserProvider : IAuthCenterSystemUserProvider
{
    private readonly Func<IDomainUser> _factory;

    public DelegateAuthCenterSystemUserProvider(Func<IDomainUser> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public IDomainUser GetSystemUser() => _factory();
}
