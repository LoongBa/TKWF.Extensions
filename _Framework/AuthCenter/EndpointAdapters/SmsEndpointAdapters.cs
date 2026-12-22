using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>v0.20.0 Phase 3：端点切片适配器——每切片一个 [GenerateController] 类（B4 首接口唯一），经 User.Use 转发领域门面。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class SmsSendCodeEndpointAdapter : DomainServiceBase, ISmsSendCodeEndpoint
{
    private ISmsVerificationService? _service;
    private ISmsVerificationService Service => _service ??= User.Use<ISmsVerificationService>();

    public SmsSendCodeEndpointAdapter(IDomainUser user) : base(user) { }

    public Task SendCodeAsync(SendSmsCodeRequest request, CancellationToken ct = default)
        => Service.SendCodeAsync(request, ct);
}

/// <summary>短信独立校验端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class SmsVerifyCodeEndpointAdapter : DomainServiceBase, ISmsVerifyCodeEndpoint
{
    private ISmsVerificationService? _service;
    private ISmsVerificationService Service => _service ??= User.Use<ISmsVerificationService>();

    public SmsVerifyCodeEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<SmsVerifyResponse> VerifyCodeAsync(SmsVerifyRequest request, CancellationToken ct = default)
        => Service.VerifyCodeAsync(request, ct);
}
