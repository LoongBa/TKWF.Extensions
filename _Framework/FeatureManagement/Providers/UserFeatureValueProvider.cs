using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.FeatureManagement;

/// <summary>User 层 Provider（最优先——providerKey=UserId）。</summary>
[DiContractIgnore]
internal sealed class UserFeatureValueProvider : DomainServiceBase, IFeatureValueProvider
{
    private FeatureValueEntityDataService? _store;

    // ADR92/DI004：FeatureValueEntityDataService 懒加载经基类 User.Use（TryAddEnumerableConstructible 帧内供给）
    private FeatureValueEntityDataService Store => _store ??= User.Use<FeatureValueEntityDataService>();

    public UserFeatureValueProvider(IDomainUser user) : base(user)
    {
    }

    public string Name => FeatureProviders.User;

    public async Task<string?> GetOrNullAsync(string name, string providerKey, CancellationToken ct = default)
        => (await Store.GetAsync(name, FeatureProviders.User, providerKey, ct))?.Value;
}
