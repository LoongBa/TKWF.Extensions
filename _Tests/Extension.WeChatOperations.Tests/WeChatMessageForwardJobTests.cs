using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.KeyManagement;
using TKWF.Ext.Testing.Shared;
using TKWF.Federation.WeChat.MessageGateway;

namespace TKWF.Ext.WeChatOperations.Tests;

/// <summary>
/// <see cref="WeChatMessageForwardJob"/> 幂等门与异常传播测试（v4.10.234 / A-17；Deep 审核 P1-1 补测）：
/// 已 Success 跳过 / 日志不存在丢弃 / Queued 正常投递并回写 Success / 读日志异常上抛交 Worker 重试 / 取消 OCE 传播。
/// 生产路径：<see cref="WeChatOperationsTestHost"/>（真实 DI + FreeSql SQLite 文件库 + 真实 DataService/DAC）；
/// 系统用户桥替换为测试 DI 用户（真实作业帧内由 BackgroundJobWorker System scope 提供）。
/// </summary>
public class WeChatMessageForwardJobTests : WeChatOperationsTestHost
{
    private const string Ch = "ch-job-test";

    private static WeChatMessageForwardJobArgs Args(long endpointId, long logId)
        => new(Ch, endpointId, "<xml><MsgType><![CDATA[text]]></MsgType></xml>", "m-job", "openid-job", "idem-job", logId);

    private static void ConfigureTestSystemUser(WeChatOperationsTestHost host, Func<IServiceProvider, IDomainUser> factory)
        => host.ConfigureExtraServices = s => s.Replace(
            ServiceDescriptor.Singleton<IWeChatSystemUserProvider>(sp => new DelegateWeChatSystemUserProvider(() => factory(sp))));

    private static WeChatMessageForwardJob CreateJob(IServiceProvider provider, StubDownstreamHandler handler)
    {
        var client = new DownstreamForwardClient(new HttpClient(handler), NullLogger<DownstreamForwardClient>.Instance);
        return new WeChatMessageForwardJob(provider, client, new NoopSymmetricKeyProvider(), NullLogger<WeChatMessageForwardJob>.Instance);
    }

    private static async Task<MessageForwardLogEntity> SeedLogAsync(
        DomainUser<TestUserInfo> user, int status, long? endpointId = null)
    {
        var ds = user.Use<MessageForwardLogEntityDataService>();
        return await ds.EntityCreateAsync(new MessageForwardLogEntity
        {
            ChannelId = Ch,
            MsgId = "m-job",
            FromUserName = "openid-job",
            MessageType = "text",
            DownstreamEndpointId = endpointId,
            Status = status,
            RetryCount = 0,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);
    }

    private static async Task<DownstreamEndpointEntity> SeedEndpointAsync(DomainUser<TestUserInfo> user)
    {
        var ds = user.Use<DownstreamEndpointEntityDataService>();
        return await ds.EntityCreateAsync(new DownstreamEndpointEntity
        {
            ChannelId = Ch,
            Name = "job-ep",
            BaseUrl = "https://down.example.com",
            HttpMethod = "POST",
            TimeoutSeconds = 2,
            IsEnabled = true,
            AuthType = WeChatEndpointAuthTypes.None,
            AuthTokenCipher = "",
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_LogAlreadySuccess_SkipsOutbound()
    {
        ConfigureTestSystemUser(this, sp => sp.GetRequiredService<IDomainUser>());
        using var _ = this;
        var (provider, user) = BindScope();
        var log = await SeedLogAsync(user, WeChatMessageForwardLogStatus.Success);
        var handler = new StubDownstreamHandler((_, _) => throw new InvalidOperationException("已 Success 不得再次出站"));

        await CreateJob(provider, handler).ExecuteAsync(Args(1, log.Id), TestContext.Current.CancellationToken);

        Assert.Equal(0, handler.RequestCount);
        var reloaded = await user.Use<MessageForwardLogEntityDataService>()
            .EntityGetAsync(l => l.Id == log.Id, TestContext.Current.CancellationToken);
        Assert.Equal(WeChatMessageForwardLogStatus.Success, reloaded!.Status);
    }

    [Fact]
    public async Task ExecuteAsync_LogNotFound_DiscardsWithoutOutbound()
    {
        ConfigureTestSystemUser(this, sp => sp.GetRequiredService<IDomainUser>());
        using var _ = this;
        var (provider, _) = BindScope();
        var handler = new StubDownstreamHandler((_, _) => throw new InvalidOperationException("日志不存在不得出站"));

        await CreateJob(provider, handler).ExecuteAsync(Args(1, 999_999), TestContext.Current.CancellationToken);

        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task ExecuteAsync_LogQueued_ForwardsAndWritesSuccess()
    {
        ConfigureTestSystemUser(this, sp => sp.GetRequiredService<IDomainUser>());
        using var _ = this;
        var (provider, user) = BindScope();
        var endpoint = await SeedEndpointAsync(user);
        var log = await SeedLogAsync(user, WeChatMessageForwardLogStatus.Queued, endpoint.Id);
        var handler = new StubDownstreamHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<xml>ok</xml>"),
        }));

        await CreateJob(provider, handler).ExecuteAsync(Args(endpoint.Id, log.Id), TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.RequestCount);
        var reloaded = await user.Use<MessageForwardLogEntityDataService>()
            .EntityGetAsync(l => l.Id == log.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(reloaded);
        Assert.Equal(WeChatMessageForwardLogStatus.Success, reloaded!.Status);
        Assert.Equal(200, reloaded.StatusCode);
        Assert.Null(reloaded.ErrorMsg);
        Assert.Equal(0, reloaded.RetryCount);
        Assert.NotNull(reloaded.ForwardedAt);
    }

    [Fact]
    public async Task ExecuteAsync_LogReadFails_RethrowsForWorkerRetry()
    {
        ConfigureTestSystemUser(this, sp => sp.GetRequiredService<IDomainUser>());
        using var _ = this;
        var (provider, _) = BindScope();
        provider.GetRequiredService<IFreeSql>().Ado.ExecuteNonQuery("DROP TABLE TKWF_WeChatMessageForwardLog");
        var handler = new StubDownstreamHandler((_, _) => throw new InvalidOperationException("读日志失败不得静默成功"));

        await Assert.ThrowsAnyAsync<Exception>(() =>
            CreateJob(provider, handler).ExecuteAsync(Args(1, 1), TestContext.Current.CancellationToken));

        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledToken_PropagatesOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        ConfigureTestSystemUser(this, _ => throw new OperationCanceledException(cts.Token));
        using var _ = this;
        var (provider, _) = BindScope();
        var handler = new StubDownstreamHandler((_, _) => throw new InvalidOperationException("取消不得出站"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateJob(provider, handler).ExecuteAsync(Args(1, 1), cts.Token));

        Assert.Equal(0, handler.RequestCount);
    }

    private sealed class NoopSymmetricKeyProvider : ISymmetricKeyProvider
    {
        public byte[] GetKey() => new byte[32];
        public string Encrypt(string plaintext) => throw new NotSupportedException();
        public string Decrypt(string ciphertext) => throw new NotSupportedException();
    }
}
