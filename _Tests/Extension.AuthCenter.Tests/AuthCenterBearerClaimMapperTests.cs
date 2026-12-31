using System;
using System.Collections.Generic;
using System.Security.Authentication;
using System.Threading.Tasks;
using TKW.Framework.Domain.Web.Authentication;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.31.0 C4 附带：公开 <see cref="AuthCenterTokenClaimKeys"/> 单源常量与 <see cref="AuthCenterBearerClaimMapper"/>
/// （A″ restorer 复用框架 Bearer 验签结果 → <see cref="TokenValidationResult"/>，缺键 fail-closed TOKEN_CLAIMS_INVALID）。
/// </summary>
public class AuthCenterBearerClaimMapperTests
{
    private static BearerTokenVerificationResult CreateVerification(Dictionary<string, string> claims)
        => new(
            UserId: "u-1",
            Jti: "jti-1",
            ExpiresAtUtc: new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
            Claims: claims);

    [Fact]
    public void ToTokenValidationResult_Maps_CanonicalClaims()
    {
        var claims = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AuthCenterTokenClaimKeys.UserId] = "u-1",
            [AuthCenterTokenClaimKeys.Jti] = "jti-1",
            [AuthCenterTokenClaimKeys.AuthType] = "sms",
            [AuthCenterTokenClaimKeys.AuthLevel] = "1",
            [AuthCenterTokenClaimKeys.ChannelType] = "wechat",
        };

        var result = AuthCenterBearerClaimMapper.ToTokenValidationResult(CreateVerification(claims));

        Assert.Equal("u-1", result.UserId);
        Assert.Equal("jti-1", result.Jti);
        Assert.Equal("sms", result.AuthType);
        Assert.Equal(1, result.AuthLevel);
        Assert.Equal("wechat", result.ChannelType);
        Assert.Equal("userId", AuthCenterTokenClaimKeys.UserId);
        Assert.Equal("TOKEN_CLAIMS_INVALID", AuthCenterTokenClaimKeys.InvalidClaimsCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-int")]
    public void ToTokenValidationResult_MissingOrInvalidAuthLevel_FailClosed(string? authLevel)
    {
        var claims = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AuthCenterTokenClaimKeys.AuthType] = "sms",
        };
        if (authLevel is not null) claims[AuthCenterTokenClaimKeys.AuthLevel] = authLevel;

        var ex = Assert.Throws<AuthenticationException>(() =>
            AuthCenterBearerClaimMapper.ToTokenValidationResult(CreateVerification(claims)));
        Assert.Equal(AuthCenterTokenClaimKeys.InvalidClaimsCode, ex.Message);
    }

    [Fact]
    public void ToTokenValidationResult_MissingAuthType_FailClosed()
    {
        var claims = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AuthCenterTokenClaimKeys.AuthLevel] = "1",
        };

        var ex = Assert.Throws<AuthenticationException>(() =>
            AuthCenterBearerClaimMapper.ToTokenValidationResult(CreateVerification(claims)));
        Assert.Equal(AuthCenterTokenClaimKeys.InvalidClaimsCode, ex.Message);
    }
}
