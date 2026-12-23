using System;
using System.Collections.Generic;

namespace TKWF.Ext.AuthCenter;

/// <summary>管理端账号列表项（V0.21.0——安全投影：无密文/凭据字段）。</summary>
public sealed record AdminAccountItemDto(
    string UId,
    bool IsEnabled,
    int TokenVersion,
    DateTime CreateTime,
    DateTime UpdateTime);

/// <summary>管理端账号分页结果（V0.21.0）。</summary>
public sealed record AdminAccountPageDto(long Total, IReadOnlyList<AdminAccountItemDto> Items);

/// <summary>管理端认证因素视图（V0.21.0——安全投影：**不含** SecretHash/Metadata；Identifier 供管理员识别渠道标识）。</summary>
public sealed record AdminFactorViewDto(
    long Id,
    int FactorType,
    string Identifier,
    int State,
    bool MustChange,
    DateTime? BoundAt,
    DateTime? VerifiedAt,
    DateTime? LastUsedAt,
    DateTime? SecretUpdatedAt);

/// <summary>管理端账号详情（V0.21.0——安全投影：账号态 + 档案 + 派生认证强度 + 因素视图；无密文）。</summary>
public sealed record AdminAccountDetailDto(
    string UId,
    bool IsEnabled,
    int TokenVersion,
    DateTime CreateTime,
    DateTime UpdateTime,
    int AuthLevel,
    string? Nickname,
    string? Avatar,
    string? Email,
    IReadOnlyList<AdminFactorViewDto> Factors);

/// <summary>管理端批量撤销令牌请求（V0.21.0——Reason 可选，落黑名单 Reason 列）。</summary>
public sealed record AdminRevokeTokensRequest(string? Reason = null);
