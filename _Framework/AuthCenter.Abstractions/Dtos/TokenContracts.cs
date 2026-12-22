using System;
using System.Collections.Generic;

namespace TKWF.Ext.AuthCenter;

/// <summary>签发请求——认证成功后由认证流程构造（v0.20.0 Phase 3：wire/领域 DTO 迁 Abstractions）。</summary>
public sealed record TokenIssueRequest(
    string UserId,
    string AuthType,
    int AuthLevel,
    string? DeviceInfo = null,
    string? ChannelType = null,
    bool IsLongLived = false);

/// <summary>签发结果。</summary>
public sealed record TokenIssueResult(string AccessToken, string RefreshToken, int ExpiresIn);

/// <summary>刷新结果（rotation：旧 refresh 置 revoked + 新对签发）。</summary>
public sealed record TokenRefreshResult(string AccessToken, string RefreshToken, int ExpiresIn);

/// <summary>令牌验证结果（验签 + kid + exp + 黑名单 → 载荷）。</summary>
public sealed record TokenValidationResult(
    string UserId,
    string AuthType,
    int AuthLevel,
    string Jti,
    DateTime ExpiresAtUtc,
    IReadOnlyDictionary<string, string> Claims,
    string? ChannelType = null);
