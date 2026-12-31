using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.Emailing
{
    /// <summary>
    /// 邮件发送扩展初始化器——经 [TKWFExtension] 被 SG1 发现，三钩子接线：
    /// <list type="bullet">
    /// <item><see cref="ConfigureServices"/>——注册 <see cref="IEmailSender"/>（TryAddScoped）；邮件记录经 SG1 自动注册的 <see cref="EmailRecordEntityDataService"/> 访问（无 Store 契约，A5 Store-debt cleanup 已删）</item>
    /// <item>ConfigureFilters——不调用（V0.1.0 无过滤器）</item>
    /// <item>InitializeAsync——不调用（V0.1.0 无种子）</item>
    /// </list>
    /// </summary>
    [TKWFExtension("Emailing")]
    public class EmailingExtensionInitializer<TUserInfo> : ExtensionInitializer<TUserInfo>
        where TUserInfo : class, IUserInfo, new()
    {
        /// <summary>扩展名称。</summary>
        public override string Name => "Emailing";

        /// <summary>扩展描述。</summary>
        public override string Description => "邮件发送扩展——SMTP 邮件发送与记录持久化";

        /// <summary>
        /// 注册邮件发送服务。
        /// <para>V4.10.53（领域自治根治，ADR90）+ V0.4.0（A5 Store-debt cleanup）：</para>
        /// <list type="bullet">
        /// <item><c>IEmailRecordStore</c>/<c>EmailRecordStore</c> 已删除（DataService 薄包装伪层）——邮件记录经 SG1 自动注册的
        ///     <see cref="EmailRecordEntityDataService"/> 访问（消费方 <c>User.Use&lt;EmailRecordEntityDataService&gt;()</c>）。</item>
        /// <item><see cref="IEmailSender"/>（Emailing.Abstractions 契约非 IDomainService）保持 <c>TryAddScoped</c>
        ///     普通 DI（接线型——SmtpEmailSender ctor(IServiceProvider)，内部 C1 延迟解析 DataService）。</item>
        /// </list>
        /// </summary>
        public override void ConfigureServices(IServiceCollection services)
        {
            // A5 Store-debt cleanup：IEmailRecordStore/EmailRecordStore（DataService 薄包装伪层）已删除。
            // v0.5.0 领域自治整改：SmtpEmailSender 写记录经域帧 ambient user（CurrentContext.DomainUser）→ User.Use<EmailRecordEntityDataService>()，禁直接 DI 解析。
            services.TryAddScoped<IEmailSender, SmtpEmailSender>();
        }
    }
}
