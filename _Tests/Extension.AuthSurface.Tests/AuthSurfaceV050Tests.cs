using System.Security.Authentication;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Transactions;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthSurface.Tests;

/// <summary>
/// AuthSurface v0.5.0 测试——批次模板 payload（密文落库/每码独立 nonce/超长与损坏 fail-loud）+
/// 兑换尝试日志（只追加审计/频控拒绝不落行/成功路径同事务/分页过滤/保留期清理）+ 频控 DI 覆盖。
/// </summary>
public class AuthSurfaceV050Tests
{
    private static ServiceProvider CreateProvider(IFreeSql fsql, Action<IServiceCollection>? configure = null)
        => AuthSurfaceTestHost.CreateProvider(fsql, configure);

    private static DomainUser<TestUserInfo> BindUser(ServiceProvider sp, string userId = "u-1001")
    {
        DomainUser<TestUserInfo>.BindScope(sp);
        return new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo(userId, "测试用户") };
    }

    private static CreateCodeBatchRequest BatchRequest(
        int quantity = 3, string? payloadTemplate = null)
        => new(
            Name: "模板批次",
            ProductName: "英语陪练",
            TargetAppId: "peilian",
            ValidityDays: 30,
            ExpireAtUtc: DateTime.UtcNow.AddDays(30),
            Quantity: quantity,
            CreatedBy: "admin-1",
            PayloadTemplate: payloadTemplate);

    // ── 批次模板 payload ──

    [Fact]
    public async Task CreateBatch_WithTemplate_StoresEncryptedOnly_HasPayloadTrue()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        const string template = """{"course":"英语陪练","duration":"30天"}""";

        var dto = await user.Use<ICodeBatchService>().CreateBatchAsync(BatchRequest(3, template), TestContext.Current.CancellationToken);

        Assert.True(dto.HasPayload);
        var head = await fsql.Select<CodeBatchEntity>().Where(e => e.Id == dto.Id).ToOneAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(head!.PayloadTemplateEncrypted);
        Assert.NotEqual(template, head.PayloadTemplateEncrypted);
        Assert.DoesNotContain("英语陪练", head.PayloadTemplateEncrypted);   // 明文不落库
        Assert.DoesNotContain("30天", head.PayloadTemplateEncrypted);

        var detail = await user.Use<ICodeBatchService>().GetBatchAsync(dto.Id, TestContext.Current.CancellationToken);
        Assert.True(detail.Batch.HasPayload);
    }

    [Fact]
    public async Task CreateBatch_WithoutOrBlankTemplate_HasPayloadFalse_ColumnNull()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();

        var noTemplate = await facade.CreateBatchAsync(BatchRequest(1, null), TestContext.Current.CancellationToken);
        var blankTemplate = await facade.CreateBatchAsync(BatchRequest(1, "   "), TestContext.Current.CancellationToken);

        Assert.False(noTemplate.HasPayload);
        Assert.False(blankTemplate.HasPayload);
        var rows = await fsql.Select<CodeBatchEntity>().Where(e => e.Id == noTemplate.Id || e.Id == blankTemplate.Id).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Null(r.PayloadTemplateEncrypted));
    }

    [Fact]
    public async Task CreateBatch_TemplateOversized_Throws_AndMaxAllowedSucceeds()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            facade.CreateBatchAsync(BatchRequest(1, new string('a', RedemptionPayloadLimits.MaxChars + 1)), TestContext.Current.CancellationToken));
        Assert.Contains("payload", ex.Message);

        var ok = await facade.CreateBatchAsync(BatchRequest(1, new string('a', RedemptionPayloadLimits.MaxChars)), TestContext.Current.CancellationToken);
        Assert.True(ok.HasPayload);
    }

    [Fact]
    public async Task Payload_Multibyte_EnforcesUtf8ByteLimit_SoCipherStaysWithinVarchar4000()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();
        var cmd = user.Use<IRedemptionCommandService>();

        // 934 个中文字符 = 2802 UTF-8 字节 > 2800：按字符数看似合法，但密文 base64 会超过 VARCHAR(4000)——须拒绝
        var overBytes = new string('中', 934);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            facade.CreateBatchAsync(BatchRequest(1, overBytes), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            cmd.CreateCodeAsync("精品课程 A", "edu-course", null, TestContext.Current.CancellationToken, overBytes));

        // 933 个中文字符 = 2799 字节 ≤ 2800：允许，且密文长度 ≤ 4000
        var atLimit = new string('中', 933);
        var batch = await facade.CreateBatchAsync(BatchRequest(1, atLimit), TestContext.Current.CancellationToken);
        Assert.True(batch.HasPayload);
        var head = await fsql.Select<CodeBatchEntity>().Where(e => e.Id == batch.Id).ToOneAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(head!.PayloadTemplateEncrypted);
        Assert.InRange(head.PayloadTemplateEncrypted!.Length, 1, 4000);

        var code = await cmd.CreateCodeAsync("精品课程 A", "edu-course", null, TestContext.Current.CancellationToken, atLimit);
        var row = await fsql.Select<RedemptionCodeEntity>()
            .Where(e => e.CodeHash == RedemptionCodeGenerator.Hash(code)).ToOneAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(row!.PayloadEncrypted);
        Assert.InRange(row.PayloadEncrypted!.Length, 1, 4000);
    }

    [Fact]
    public async Task GetBatch_EmptyStringTemplateEncrypted_TreatedAsNoPayload()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();
        var batch = await facade.CreateBatchAsync(BatchRequest(1, "template"), TestContext.Current.CancellationToken);

        // 异常存量数据（人工写入空串）——HasPayload 与生成路径 IsNullOrEmpty 口径一致
        await fsql.Update<CodeBatchEntity>().Where(e => e.Id == batch.Id)
            .Set(e => e.PayloadTemplateEncrypted, "")
            .ExecuteAffrowsAsync(TestContext.Current.CancellationToken);

        var detail = await facade.GetBatchAsync(batch.Id, TestContext.Current.CancellationToken);
        Assert.False(detail.Batch.HasPayload);
    }

    [Fact]
    public async Task GenerateBatch_WithTemplate_EachCodeIndependentlyEncrypted_AndInheritsPayload()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        await AuthSurfaceTestHost.SeedAccountAsync(fsql, "u-1001");
        var user = BindUser(sp, "u-1001");
        const string template = """{"course":"英语陪练","order":"统一模板"}""";
        var facade = user.Use<ICodeBatchService>();
        var batch = await facade.CreateBatchAsync(BatchRequest(3, template), TestContext.Current.CancellationToken);

        var plains = new List<string>();
        await facade.GenerateBatchAsync(batch.Id, (plain, _) => { plains.Add(plain); return Task.CompletedTask; }, TestContext.Current.CancellationToken);

        var rows = await fsql.Select<RedemptionCodeEntity>().Where(e => e.BatchId == batch.Id).OrderBy(e => e.Id).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.NotNull(r.PayloadEncrypted);
            Assert.DoesNotContain("英语陪练", r.PayloadEncrypted);
            Assert.DoesNotContain("统一模板", r.PayloadEncrypted);
        });
        // 每码独立 nonce → 相同明文密文各异
        Assert.Equal(3, rows.Select(r => r.PayloadEncrypted).Distinct().Count());

        // 查询门面可读 + 兑换返回模板明文
        var query = user.Use<IRedemptionQueryService>();
        foreach (var row in rows)
            Assert.Equal(template, await query.GetPayloadAsync(row.Id, TestContext.Current.CancellationToken));

        var dto = await user.Use<IRedemptionCommandService>().RedeemAsync("u-1001", plains[0], TestContext.Current.CancellationToken);
        Assert.Equal(template, dto.Payload);
    }

    [Fact]
    public async Task GenerateBatch_WithoutTemplate_CodesHaveNullPayload()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();
        var batch = await facade.CreateBatchAsync(BatchRequest(2, null), TestContext.Current.CancellationToken);

        await facade.GenerateBatchAsync(batch.Id, (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken);

        var rows = await fsql.Select<RedemptionCodeEntity>().Where(e => e.BatchId == batch.Id).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Null(r.PayloadEncrypted));
    }

    [Fact]
    public async Task GenerateBatch_CorruptTemplateCiphertext_FailsLoud_RemainsDraft_NoCodes()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();
        var recording = Assert.IsType<RecordingTransactionManager>(sp.GetRequiredService<ITransactionManager>());
        var batch = await facade.CreateBatchAsync(BatchRequest(2, "template"), TestContext.Current.CancellationToken);

        // 篡改模板密文（合法 base64 但 GCM 认证失败）
        await fsql.Update<CodeBatchEntity>().Where(e => e.Id == batch.Id)
            .Set(e => e.PayloadTemplateEncrypted, Convert.ToBase64String(new byte[28]))
            .ExecuteAffrowsAsync(TestContext.Current.CancellationToken);

        var rollbacksBefore = recording.RollbackCount;
        await Assert.ThrowsAnyAsync<CryptographicException>(() =>
            facade.GenerateBatchAsync(batch.Id, (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken));

        var head = await fsql.Select<CodeBatchEntity>().Where(e => e.Id == batch.Id).ToOneAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, head!.Status);                           // 仍 DRAFT
        Assert.Equal(0, head.GeneratedCount);
        Assert.Equal(0, await fsql.Select<RedemptionCodeEntity>().Where(e => e.BatchId == batch.Id).CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, recording.CommitCount);                  // 无提交
        Assert.Equal(1, recording.RollbackCount - rollbacksBefore);
    }

    // ── 兑换尝试日志 ──

    [Fact]
    public async Task Redeem_Success_LogsRedeemedAttempt_AndCommitsInSameTransaction()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        await AuthSurfaceTestHost.SeedAccountAsync(fsql, "u-1001");
        var user = BindUser(sp, "u-1001");
        var recording = Assert.IsType<RecordingTransactionManager>(sp.GetRequiredService<ITransactionManager>());
        var cmd = user.Use<IRedemptionCommandService>();
        var code = await cmd.CreateCodeAsync("精品课程 A", "edu-course", TimeSpan.FromDays(30), TestContext.Current.CancellationToken);
        var codeRow = await fsql.Select<RedemptionCodeEntity>()
            .Where(e => e.CodeHash == RedemptionCodeGenerator.Hash(code)).ToOneAsync(TestContext.Current.CancellationToken);

        var beginsBefore = recording.BeginCount;
        var commitsBefore = recording.CommitCount;
        await cmd.RedeemAsync("u-1001", code, TestContext.Current.CancellationToken);

        Assert.Equal(1, recording.BeginCount - beginsBefore);
        Assert.Equal(1, recording.CommitCount - commitsBefore);

        var row = Assert.Single(await fsql.Select<RedemptionAttemptEntity>().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal("u-1001", row.UserId);
        Assert.Equal(RedemptionCodeGenerator.HashPrefix(code), row.CodeHashPrefix);
        Assert.Equal(16, row.CodeHashPrefix.Length);
        Assert.Equal(codeRow!.Id, row.CodeId);
        Assert.Equal(RedemptionAttemptResults.Redeemed, row.Result);
        Assert.NotEqual(DateTime.MinValue, row.AttemptedAtUtc);
        // 只存前缀——不泄明文/完整哈希
        Assert.DoesNotContain(code, row.CodeHashPrefix);
        Assert.NotEqual(RedemptionCodeGenerator.Hash(code), row.CodeHashPrefix);
    }

    [Fact]
    public async Task Redeem_Success_AttemptLogWriteFails_AbortsBeforeCommit_RollsBack()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        await AuthSurfaceTestHost.SeedAccountAsync(fsql, "u-1001");
        var user = BindUser(sp, "u-1001");
        var recording = Assert.IsType<RecordingTransactionManager>(sp.GetRequiredService<ITransactionManager>());
        var cmd = user.Use<IRedemptionCommandService>();
        var code = await cmd.CreateCodeAsync("精品课程 A", "edu-course", TimeSpan.FromDays(30), TestContext.Current.CancellationToken);

        // 破坏尝试日志表——成功路径日志写入失败须中止事务（不 Commit + Rollback），不静默吞掉
        await fsql.Ado.ExecuteNonQueryAsync("DROP TABLE \"TKWF_RedemptionAttempt\"", cancellationToken: TestContext.Current.CancellationToken);
        var commitsBefore = recording.CommitCount;
        var rollbacksBefore = recording.RollbackCount;

        await Assert.ThrowsAnyAsync<Exception>(() =>
            cmd.RedeemAsync("u-1001", code, TestContext.Current.CancellationToken));

        Assert.Equal(0, recording.CommitCount - commitsBefore);
        Assert.Equal(1, recording.RollbackCount - rollbacksBefore);
    }

    [Fact]
    public async Task Redeem_InvalidCode_LogsInvalidAttempt_CodeIdNull()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp, "u-1001");
        const string code = "EDU-NOPE-0001-0001";

        var ex = await Assert.ThrowsAsync<AuthenticationException>(() =>
            user.Use<IRedemptionCommandService>().RedeemAsync("u-1001", code, TestContext.Current.CancellationToken));
        Assert.Equal(RedemptionErrorCodes.CodeInvalid, ex.Message);

        var row = Assert.Single(await fsql.Select<RedemptionAttemptEntity>().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal("u-1001", row.UserId);
        Assert.Equal(RedemptionCodeGenerator.HashPrefix(code), row.CodeHashPrefix);
        Assert.Null(row.CodeId);
        Assert.Equal(RedemptionAttemptResults.CodeInvalid, row.Result);
    }

    [Fact]
    public async Task Redeem_UsedExpiredRevoked_LogRespectiveResult()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp, "u-1001");
        var cmd = user.Use<IRedemptionCommandService>();

        // 已兑：连续兑换两次（第二次日志 = CODE_USED）
        var usedCode = await cmd.CreateCodeAsync("精品课程 A", "edu-course", null, TestContext.Current.CancellationToken);
        await cmd.RedeemAsync("u-1001", usedCode, TestContext.Current.CancellationToken);
        var usedRow = await fsql.Select<RedemptionCodeEntity>()
            .Where(e => e.CodeHash == RedemptionCodeGenerator.Hash(usedCode)).ToOneAsync(TestContext.Current.CancellationToken);
        var exUsed = await Assert.ThrowsAsync<AuthenticationException>(() =>
            cmd.RedeemAsync("u-1002", usedCode, TestContext.Current.CancellationToken));
        Assert.Equal(RedemptionErrorCodes.CodeUsed, exUsed.Message);

        // 过期
        var expiredCode = await cmd.CreateCodeAsync("精品课程 B", "edu-course", TimeSpan.FromHours(-1), TestContext.Current.CancellationToken);
        var expEx = await Assert.ThrowsAsync<AuthenticationException>(() =>
            cmd.RedeemAsync("u-1001", expiredCode, TestContext.Current.CancellationToken));
        Assert.Equal(RedemptionErrorCodes.CodeExpired, expEx.Message);
        var expiredRow = await fsql.Select<RedemptionCodeEntity>()
            .Where(e => e.CodeHash == RedemptionCodeGenerator.Hash(expiredCode)).ToOneAsync(TestContext.Current.CancellationToken);

        // 已吊销（直接造数 status=3）
        var revokedCode = await cmd.CreateCodeAsync("精品课程 C", "edu-course", null, TestContext.Current.CancellationToken);
        var revokedRow = await fsql.Select<RedemptionCodeEntity>()
            .Where(e => e.CodeHash == RedemptionCodeGenerator.Hash(revokedCode)).ToOneAsync(TestContext.Current.CancellationToken);
        await fsql.Update<RedemptionCodeEntity>().Where(e => e.Id == revokedRow!.Id).Set(e => e.Status, 3).ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
        var revEx = await Assert.ThrowsAsync<AuthenticationException>(() =>
            cmd.RedeemAsync("u-1001", revokedCode, TestContext.Current.CancellationToken));
        Assert.Equal(RedemptionErrorCodes.RedemptionCodeRevoked, revEx.Message);

        var rows = await fsql.Select<RedemptionAttemptEntity>().OrderBy(e => e.Id).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, rows.Count);
        Assert.Equal(RedemptionAttemptResults.Redeemed, rows[0].Result);
        Assert.Equal(usedRow!.Id, rows[0].CodeId);

        Assert.Equal(RedemptionAttemptResults.CodeUsed, rows[1].Result);
        Assert.Equal(usedRow.Id, rows[1].CodeId);

        Assert.Equal(RedemptionAttemptResults.CodeExpired, rows[2].Result);
        Assert.Equal(expiredRow!.Id, rows[2].CodeId);

        Assert.Equal(RedemptionAttemptResults.RedemptionCodeRevoked, rows[3].Result);
        Assert.Equal(revokedRow?.Id, rows[3].CodeId);
    }

    [Fact]
    public async Task Redeem_FrequencyBlocked_DoesNotLogAttempt()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql, services => services.Configure<AuthSurfaceOptions>(o =>
        {
            o.RedemptionAttemptMaxAttempts = 1;
            o.RedemptionAttemptWindowMinutes = 60;
        }));
        var user = BindUser(sp, "u-1001");
        var cmd = user.Use<IRedemptionCommandService>();

        await Assert.ThrowsAsync<AuthenticationException>(() =>
            cmd.RedeemAsync("u-1001", "EDU-NOPE-0001-0001", TestContext.Current.CancellationToken));   // 1 次失败记入窗口 + 日志
        var ex = await Assert.ThrowsAsync<RateLimitedException>(() =>
            cmd.RedeemAsync("u-1001", "EDU-NOPE-0002-0002", TestContext.Current.CancellationToken));   // 频控拒绝（429 口径）
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.InRange(ex.RetryAfterSeconds, 1, 3600);   // 窗口 60min
        Assert.Equal("redemption:redeem:u-1001", ex.Scope);

        // 频控拒绝不落日志行（防拒绝路径写入放大）
        var row = Assert.Single(await fsql.Select<RedemptionAttemptEntity>().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(RedemptionAttemptResults.CodeInvalid, row.Result);
    }

    [Fact]
    public async Task Redeem_Concurrent_LoserClassifiedAsUsed_LogsBothAttempts()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), "tkwf-authsurface-attempt-" + Guid.NewGuid().ToString("N") + ".db");
        var fsql = AuthSurfaceTestHost.CreateFileFreeSql(out dbPath);
        try
        {
            using var sp1 = CreateProvider(fsql);
            using var sp2 = CreateProvider(fsql);
            DomainUser<TestUserInfo>.BindScope(sp1);
            var seedUser = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("u-1001", "测试用户") };
            var code = await seedUser.Use<IRedemptionCommandService>().CreateCodeAsync("精品课程 A", "edu-course", null, TestContext.Current.CancellationToken);

            var results = await Task.WhenAll(
                Task.Run(() => AttemptRedeemInScope(sp1, "u-1001", code)),
                Task.Run(() => AttemptRedeemInScope(sp2, "u-1002", code)));
            Assert.Equal(1, results.Count(r => r.Success));
            Assert.Equal(1, results.Count(r => r.ErrorCode == RedemptionErrorCodes.CodeUsed));

            var rows = await fsql.Select<RedemptionAttemptEntity>().ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(2, rows.Count);
            Assert.Equal(1, rows.Count(r => r.Result == RedemptionAttemptResults.Redeemed));
            Assert.Equal(1, rows.Count(r => r.Result == RedemptionAttemptResults.CodeUsed));
            Assert.All(rows, r =>
            {
                Assert.Equal(RedemptionCodeGenerator.HashPrefix(code), r.CodeHashPrefix);
                Assert.NotNull(r.CodeId);
            });
        }
        finally
        {
            fsql.Dispose();
            if (File.Exists(dbPath))
            {
                try { File.Delete(dbPath); }
                catch (IOException) { /* 连接未完全释放时忽略 */ }
            }
        }
    }

    private static async Task<(bool Success, string? ErrorCode)> AttemptRedeemInScope(
        ServiceProvider sp, string userId, string code)
    {
        DomainUser<TestUserInfo>.BindScope(sp);
        try
        {
            var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo(userId, "测试用户") };
            try
            {
                await user.Use<IRedemptionCommandService>().RedeemAsync(userId, code, TestContext.Current.CancellationToken);
                return (true, null);
            }
            catch (AuthenticationException ex)
            {
                return (false, ex.Message);
            }
        }
        finally
        {
            DomainUser<TestUserInfo>.UnBindScope();
        }
    }

    [Fact]
    public async Task GetAttempts_FiltersAndPaging_CountAndOrder()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp, "u-1001");
        var cmd = user.Use<IRedemptionCommandService>();

        var code = await cmd.CreateCodeAsync("精品课程 A", "edu-course", null, TestContext.Current.CancellationToken);
        var codeId = (await fsql.Select<RedemptionCodeEntity>()
            .Where(e => e.CodeHash == RedemptionCodeGenerator.Hash(code)).ToOneAsync(TestContext.Current.CancellationToken))!.Id;
        await cmd.RedeemAsync("u-1001", code, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<AuthenticationException>(() =>
            cmd.RedeemAsync("u-1002", code, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<AuthenticationException>(() =>
            cmd.RedeemAsync("u-1001", "EDU-NOPE-0001-0001", TestContext.Current.CancellationToken));

        var log = user.Use<IRedemptionAttemptLogService>();
        var all = await log.GetAttemptsAsync(null, 1, 20, TestContext.Current.CancellationToken);
        Assert.Equal(3, all.Total);
        Assert.Equal(3, all.Items.Count);
        Assert.True(all.Items[0].Id > all.Items[1].Id);          // 倒序 Id（时间倒序兜底）
        Assert.True(all.Items[1].Id > all.Items[2].Id);

        var byUser = await log.GetAttemptsAsync(new RedemptionAttemptFilter(UserId: "u-1002"), 1, 20, TestContext.Current.CancellationToken);
        Assert.Equal(1, byUser.Total);
        Assert.Equal("u-1002", byUser.Items[0].UserId);
        Assert.Equal(RedemptionAttemptResults.CodeUsed, byUser.Items[0].Result);

        var byResult = await log.GetAttemptsAsync(new RedemptionAttemptFilter(Result: RedemptionAttemptResults.Redeemed), 1, 20, TestContext.Current.CancellationToken);
        Assert.Equal(1, byResult.Total);
        Assert.Equal(codeId, byResult.Items[0].CodeId);

        var byCode = await log.GetAttemptsAsync(new RedemptionAttemptFilter(CodeId: codeId), 1, 20, TestContext.Current.CancellationToken);
        Assert.Equal(2, byCode.Total);                           // REDEEMED + CODE_USED

        var prefix = RedemptionCodeGenerator.HashPrefix(code);
        var byPrefix = await log.GetAttemptsAsync(new RedemptionAttemptFilter(CodeHashPrefix: prefix), 1, 20, TestContext.Current.CancellationToken);
        Assert.Equal(2, byPrefix.Total);
        Assert.All(byPrefix.Items, r => Assert.Equal(prefix, r.CodeHashPrefix));

        var byTime = await log.GetAttemptsAsync(
            new RedemptionAttemptFilter(FromUtc: DateTime.UtcNow.AddDays(-1), ToUtc: DateTime.UtcNow.AddDays(1)),
            1, 20, TestContext.Current.CancellationToken);
        Assert.Equal(3, byTime.Total);

        var page = await log.GetAttemptsAsync(null, 2, 2, TestContext.Current.CancellationToken);
        Assert.Equal(3, page.Total);
        Assert.Single(page.Items);
        Assert.Equal(all.Items[2].Id, page.Items[0].Id);

        // 超大页码不溢出为负 skip——返回空页且 Total 正确
        var huge = await log.GetAttemptsAsync(null, int.MaxValue, 20, TestContext.Current.CancellationToken);
        Assert.Equal(3, huge.Total);
        Assert.Empty(huge.Items);
    }

    [Fact]
    public async Task PurgeExpiredAttempts_DeletesOnlyOlderThanRetention()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql, services => services.Configure<AuthSurfaceOptions>(o => o.RedemptionAttemptRetentionDays = 30));
        var user = BindUser(sp, "u-1001");
        await fsql.Insert(new RedemptionAttemptEntity
        {
            UserId = "u-old", CodeHashPrefix = "0000000000000000", Result = RedemptionAttemptResults.CodeInvalid,
            AttemptedAtUtc = DateTime.UtcNow.AddDays(-40),
        }).ExecuteAffrowsAsync(TestContext.Current.CancellationToken);
        await fsql.Insert(new RedemptionAttemptEntity
        {
            UserId = "u-new", CodeHashPrefix = "1111111111111111", Result = RedemptionAttemptResults.CodeInvalid,
            AttemptedAtUtc = DateTime.UtcNow,
        }).ExecuteAffrowsAsync(TestContext.Current.CancellationToken);

        var deleted = await user.Use<IRedemptionAttemptLogService>().PurgeExpiredAttemptsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, deleted);
        var remaining = Assert.Single(await fsql.Select<RedemptionAttemptEntity>().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal("u-new", remaining.UserId);
    }

    [Fact]
    public async Task PurgeExpiredAttempts_RetentionDisabled_ReturnsZero()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql, services => services.Configure<AuthSurfaceOptions>(o => o.RedemptionAttemptRetentionDays = 0));
        var user = BindUser(sp, "u-1001");
        await fsql.Insert(new RedemptionAttemptEntity
        {
            UserId = "u-old", CodeHashPrefix = "0000000000000000", Result = RedemptionAttemptResults.CodeInvalid,
            AttemptedAtUtc = DateTime.UtcNow.AddDays(-400),
        }).ExecuteAffrowsAsync(TestContext.Current.CancellationToken);

        var deleted = await user.Use<IRedemptionAttemptLogService>().PurgeExpiredAttemptsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, deleted);
        Assert.Equal(1, await fsql.Select<RedemptionAttemptEntity>().CountAsync(TestContext.Current.CancellationToken));
    }

    // ── 频控 DI 覆盖 + 常量一致性 ──

    [Fact]
    public async Task RateLimitCheck_CustomDICover_OverridesMemoryFallback()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        var stub = new BlockingRateLimitCheck();
        using var sp = CreateProvider(fsql, services => services.AddSingleton<IRateLimitCheck>(stub));
        Assert.Same(stub, sp.GetRequiredService<IRateLimitCheck>());
        var user = BindUser(sp, "u-1001");

        var ex = await Assert.ThrowsAsync<RateLimitedException>(() =>
            user.Use<IRedemptionCommandService>().RedeemAsync("u-1001", "EDU-NOPE-0001-0001", TestContext.Current.CancellationToken));

        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal(1, ex.RetryAfterSeconds);   // Fake GetRetryAfter=Zero → 共享 helper From 下限 1（fail-closed）
        Assert.Equal("redemption:redeem:u-1001", ex.Scope);
        Assert.True(stub.GetRemainingCalls >= 1);
        Assert.Equal(0, await fsql.Select<RedemptionAttemptEntity>().CountAsync(TestContext.Current.CancellationToken));   // 频控拒绝不落日志
    }

    [Fact]
    public void RedemptionAttemptResults_AlignWithErrorCodes()
    {
        Assert.Equal(RedemptionErrorCodes.CodeInvalid, RedemptionAttemptResults.CodeInvalid);
        Assert.Equal(RedemptionErrorCodes.CodeUsed, RedemptionAttemptResults.CodeUsed);
        Assert.Equal(RedemptionErrorCodes.CodeExpired, RedemptionAttemptResults.CodeExpired);
        Assert.Equal(RedemptionErrorCodes.RedemptionCodeRevoked, RedemptionAttemptResults.RedemptionCodeRevoked);
        Assert.Equal(2800, RedemptionPayloadLimits.MaxChars);
        Assert.Equal(2800, RedemptionPayloadLimits.MaxUtf8Bytes);
    }

    private sealed class BlockingRateLimitCheck : IRateLimitCheck
    {
        public int GetRemainingCalls { get; private set; }

        public bool TryAcquire(string key, int maxAttempts, TimeSpan window, out int remaining)
        {
            remaining = 0;
            return false;
        }

        public TimeSpan GetRetryAfter(string key, TimeSpan window) => TimeSpan.Zero;

        public int GetRemaining(string key, int maxAttempts, TimeSpan window)
        {
            GetRemainingCalls++;
            return 0;
        }
    }
}
