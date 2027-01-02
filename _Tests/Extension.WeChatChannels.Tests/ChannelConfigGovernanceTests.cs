using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.KeyManagement;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.WeChatChannels.Tests;

/// <summary>
/// V0.3.0 凭证/身份/冲突 fail-closed 校验测试——非 null 空白凭证拒绝、null 保持、非空轮换；
/// ChannelId/AppId 不可变；ChannelId/AppId/Alias 冲突结构化错误码。
/// </summary>
public class ChannelConfigGovernanceTests : WeChatChannelsTestHost
{
    private static SaveChannelRequest Request(
        long? id, string channelId, string appId, string? alias = null,
        string? appSecret = null, string? token = null, string? aesKey = null) =>
        new(Id: id, ChannelId: channelId, AppId: appId, DisplayName: "治理测试", IsEnabled: true,
            ChannelType: "wechat_event", AppSecret: appSecret, Token: token, EncodingAesKey: aesKey, Alias: alias);

    private static string Decrypt(IServiceProvider provider, string cipher)
        => provider.GetRequiredKeyedService<ISymmetricKeyProvider>(SymmetricKeyProviderKeys.WeChatChannels).Decrypt(cipher);

    [Fact]
    public async Task Save_BlankCredential_NewOrUpdate_ThrowsCredentialInvalid_AndLeavesRowUnchanged()
    {
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();

        var createEx = await Assert.ThrowsAsync<DomainException>(() =>
            service.SaveChannelAsync(Request(null, "ch-cred-blank", "wx-cred-blank", appSecret: "   "), ct));
        Assert.Equal(WeChatChannelErrorCodes.ChannelCredentialInvalid, createEx.ErrorCode);
        Assert.Null(await service.GetByChannelIdAsync("ch-cred-blank", ct));

        var id = await service.SaveChannelAsync(Request(null, "ch-cred-blank2", "wx-cred-blank2", appSecret: "s1"), ct);
        var beforeCipher = (await provider.GetRequiredService<IFreeSql>().Select<WeChatChannelConfigEntity>()
            .Where(e => e.Id == id).FirstAsync(ct)).AppSecretCipher;

        var updateEx = await Assert.ThrowsAsync<DomainException>(() =>
            service.SaveChannelAsync(Request(id, "ch-cred-blank2", "wx-cred-blank2", token: " "), ct));
        Assert.Equal(WeChatChannelErrorCodes.ChannelCredentialInvalid, updateEx.ErrorCode);
        var after = await provider.GetRequiredService<IFreeSql>().Select<WeChatChannelConfigEntity>()
            .Where(e => e.Id == id).FirstAsync(ct);
        Assert.Equal(beforeCipher, after.AppSecretCipher);
        Assert.Equal("", after.TokenCipher);
    }

    [Fact]
    public async Task Save_CredentialNullKeeps_NonNullRotates()
    {
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();

        var id = await service.SaveChannelAsync(Request(null, "ch-cred-rotate", "wx-cred-rotate",
            appSecret: "secret-v1", token: null, aesKey: null), ct);
        var first = await provider.GetRequiredService<IFreeSql>().Select<WeChatChannelConfigEntity>()
            .Where(e => e.Id == id).FirstAsync(ct);
        Assert.Equal("secret-v1", Decrypt(provider, first.AppSecretCipher));
        Assert.Equal("", first.TokenCipher);

        // null 保持既有、非空轮换新字段
        await service.SaveChannelAsync(Request(id, "ch-cred-rotate", "wx-cred-rotate",
            appSecret: null, token: "token-v2", aesKey: null), ct);
        var second = await provider.GetRequiredService<IFreeSql>().Select<WeChatChannelConfigEntity>()
            .Where(e => e.Id == id).FirstAsync(ct);
        Assert.Equal(first.AppSecretCipher, second.AppSecretCipher);
        Assert.Equal("token-v2", Decrypt(provider, second.TokenCipher));

        // 非空轮换 AppSecret
        await service.SaveChannelAsync(Request(id, "ch-cred-rotate", "wx-cred-rotate",
            appSecret: "secret-v2", token: null, aesKey: null), ct);
        var third = await provider.GetRequiredService<IFreeSql>().Select<WeChatChannelConfigEntity>()
            .Where(e => e.Id == id).FirstAsync(ct);
        Assert.NotEqual(first.AppSecretCipher, third.AppSecretCipher);
        Assert.Equal("secret-v2", Decrypt(provider, third.AppSecretCipher));
        Assert.Equal(second.TokenCipher, third.TokenCipher);
    }

    [Fact]
    public async Task Save_Update_ChannelIdOrAppId_ThrowsImmutable()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request(null, "ch-imm-1", "wx-imm-1"), ct);

        var idEx = await Assert.ThrowsAsync<DomainException>(() =>
            service.SaveChannelAsync(Request(id, "ch-imm-2", "wx-imm-1"), ct));
        Assert.Equal(WeChatChannelErrorCodes.ChannelIdImmutable, idEx.ErrorCode);

        var appEx = await Assert.ThrowsAsync<DomainException>(() =>
            service.SaveChannelAsync(Request(id, "ch-imm-1", "wx-imm-2"), ct));
        Assert.Equal(WeChatChannelErrorCodes.ChannelAppIdImmutable, appEx.ErrorCode);

        var dto = await service.GetByChannelIdAsync("ch-imm-1", ct);
        Assert.NotNull(dto);
        Assert.Equal("wx-imm-1", dto!.AppId);
    }

    [Fact]
    public async Task Save_Conflicts_ReturnStructuredErrorCodes()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        await service.SaveChannelAsync(Request(null, "ch-conf-a", "wx-conf-a", alias: "alias-conf"), ct);
        await service.SaveChannelAsync(Request(null, "ch-conf-b", "wx-conf-b"), ct);

        var appEx = await Assert.ThrowsAsync<DomainException>(() =>
            service.SaveChannelAsync(Request(null, "ch-conf-d", "wx-conf-a"), ct));
        Assert.Equal(WeChatChannelErrorCodes.ChannelAppIdInUse, appEx.ErrorCode);

        var aliasEx = await Assert.ThrowsAsync<DomainException>(() =>
            service.SaveChannelAsync(Request(null, "ch-conf-c", "wx-conf-c", alias: "alias-conf"), ct));
        Assert.Equal(WeChatChannelErrorCodes.ChannelAliasInUse, aliasEx.ErrorCode);

        // 更新时对原本无 Alias 的行一次性设置但被占用 → CHANNEL_ALIAS_IN_USE
        var idB = (await service.GetByChannelIdAsync("ch-conf-b", ct))!.Id;
        var updateAliasEx = await Assert.ThrowsAsync<DomainException>(() =>
            service.SaveChannelAsync(Request(idB, "ch-conf-b", "wx-conf-b", alias: "alias-conf"), ct));
        Assert.Equal(WeChatChannelErrorCodes.ChannelAliasInUse, updateAliasEx.ErrorCode);

        // same value update passes
        var idA = (await service.GetByChannelIdAsync("ch-conf-a", ct))!.Id;
        await service.SaveChannelAsync(Request(idA, "ch-conf-a", "wx-conf-a", alias: "alias-conf"), ct);
    }
}
