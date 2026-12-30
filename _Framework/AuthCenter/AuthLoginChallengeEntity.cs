using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter
{
    /// <summary>
    /// 一次性挑战/证明状态实体（表 <c>TKWF_AuthLoginChallenge</c>，v0.26.0 WP-C §2.2）——Email OTP 挑战 + 第二因素 proof 去重。
    /// <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>
    /// <para>Email OTP：<c>ChallengeHash = SHA-256 hex(challengeId)</c>、<c>CodeHash = SHA-256 hex(6 位码)</c>；
    /// 第二因素 proof 去重：<c>ChallengeHash = SHA-256 hex(secondFactorProof)</c>、<c>Method = "second_factor_proof"</c>、
    /// <c>CodeHash = null</c>（唯一索引冲突 = 并发重放）。两者均绑定 <c>AuthRequest.RequestHash</c>，一次性消费经
    /// <c>ConsumedAt</c> 条件更新 CAS；过期清理复用 2a 周期作业（按 <c>ExpiresAt &lt;= now</c> 分批删除）。</para>
    /// <para>时间列全部 UTC 存储。</para>
    /// </summary>
    [Table("TKWF_AuthLoginChallenge")]
    [FreeSql.DataAnnotations.Index("TKWFIX_AuthLoginChallenge_ChallengeHash", nameof(ChallengeHash), IsUnique = true)]
    [FreeSql.DataAnnotations.Index("TKWFIX_AuthLoginChallenge_RequestHash", nameof(RequestHash))]
    [FreeSql.DataAnnotations.Index("TKWFIX_AuthLoginChallenge_ExpiresAt", nameof(ExpiresAt))]
    [DomainGenerateCode(DefaultPageSize = 50)]
    public partial class AuthLoginChallengeEntity
    {
        /// <summary>主键（自增）。</summary>
        [FreeSql.DataAnnotations.Column(IsPrimary = true, IsIdentity = true, Position = 1)]
        public long Id { get; set; }

        /// <summary>挑战/证明散列（<c>SHA-256 hex(challengeId)</c> 或 <c>SHA-256 hex(secondFactorProof)</c>）；唯一索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 2)]
        [MaxLength(64)]
        public string ChallengeHash { get; set; } = "";

        /// <summary>绑定的 <c>AuthRequest.RequestHash</c>（同交互）；索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 3)]
        [MaxLength(64)]
        public string RequestHash { get; set; } = "";

        /// <summary>类型标识：<c>challenge:&lt;method&gt;</c> 或 <c>second_factor_proof</c>。</summary>
        [FreeSql.DataAnnotations.Column(Position = 4)]
        [MaxLength(32)]
        public string Method { get; set; } = "";

        /// <summary>规范化账号标识（Email OTP = 小写 trim 邮箱；不记日志明文；可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 5)]
        [MaxLength(256)]
        public string? Identifier { get; set; }

        /// <summary>Email OTP：<c>SHA-256 hex(6 位码)</c>；proof 记录为 null。</summary>
        [FreeSql.DataAnnotations.Column(Position = 6)]
        [MaxLength(64)]
        public string? CodeHash { get; set; }

        /// <summary>过期时间（UTC；Email OTP = 创建 + <c>EmailOtp.TtlSeconds</c>；proof = 首次提交 + <c>SecondFactorProofTtlSeconds</c>，硬上限 120s）；索引支持清理查询。</summary>
        [FreeSql.DataAnnotations.Column(Position = 7)]
        public DateTime ExpiresAt { get; set; }

        /// <summary>单次消费 CAS 时间（UTC；<c>WHERE Id = ? AND ConsumedAt IS NULL AND ExpiresAt &gt; now</c>）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 8)]
        public DateTime? ConsumedAt { get; set; }

        /// <summary>Email OTP 尝试计数（默认 0；达 <c>EmailOtp.MaxAttempts</c> 默认 5 → 该挑战作废，后续一律统一失败）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 9)]
        public int FailedAttempts { get; set; }

        /// <summary>创建时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 10)]
        public DateTime CreateTime { get; set; } = DateTime.UtcNow;

        /// <summary>更新时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 11)]
        public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    }
}
