using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.BlobStoring
{
    /// <summary>
    /// 二进制存储扩展初始化器——经 [TKWFExtension] 被 SG1 发现，三钩子接线：
    /// <list type="bullet">
    /// <item><see cref="ConfigureServices"/>——绑定 Options（<see cref="BlobStoringOptions"/>）
    ///       + 注册 <see cref="IBlobStorageService"/>（TryAddScoped 接线型）</item>
    /// <item>ConfigureFilters——不调用（无过滤器）</item>
    /// <item>InitializeAsync——不调用（无种子）</item>
    /// </list>
    /// <para>A5 Store-debt cleanup：旧 <c>IBlobRecordStore</c>/<c>BlobRecordStore</c>（SG1 DataService 薄包装伪层）已删除——
    /// Blob 元数据 CRUD 由消费方经 <c>User.Use&lt;BlobRecordEntityDataService&gt;()</c> 直接完成（SG1 自动注册，不手动注册）。</para>
    /// </summary>
    [TKWFExtension("BlobStoring")]
    public class BlobStoringExtensionInitializer<TUserInfo> : ExtensionInitializer<TUserInfo>
        where TUserInfo : class, IUserInfo, new()
    {
        /// <summary>扩展名称。</summary>
        public override string Name => "BlobStoring";

        /// <summary>扩展描述。</summary>
        public override string Description => "二进制存储扩展——本地文件系统 Blob 存储与记录持久化";

        /// <summary>
        /// 注册 Blob 存储服务（接线型基础设施）。
        /// <para>Options 绑定（C2 评审修复）：<see cref="BlobStoringOptions"/> 经
        /// <c>AddOptions&lt;BlobStoringOptions&gt;().BindConfiguration("TKWF:BlobStoring")</c>
        /// 从配置节绑定（仅 <see cref="BlobStoringOptions.RootPath"/>；不提供启用开关——
        /// 扩展启用由消费方白名单 + <c>registry.Enable("BlobStoring")</c> 决定）。</para>
        /// <para>注册形态：<see cref="IBlobStorageService"/>（<c>BlobStoring.Abstractions</c> 契约非 IDomainService——
        /// 勿改契约；<c>LocalStorageService</c> 纯文件系统实现、无 IDomainUser/DataService 依赖）为
        /// <strong>接线型基础设施</strong>：保持 <c>TryAddScoped</c> 普通 DI（无 User 依赖，不走 AddConstructibleService）；
        /// 消费方可自定义实现优先，扩展默认实现不覆盖消费方。</para>
        /// <para>元数据（<c>BlobRecordEntityDataService</c>）由 SG1 自动注册，本初始化器不手动注册。</para>
        /// </summary>
        public override void ConfigureServices(IServiceCollection services)
        {
            // Options 绑定（C2 评审修复）：TKWF:BlobStoring 配置节 → BlobStoringOptions（仅 RootPath）
            services.AddOptions<BlobStoringOptions>().BindConfiguration("TKWF:BlobStoring");

            // 接线型基础设施（Abstractions 契约非 IDomainService、无用户上下文依赖）：TryAddScoped 普通 DI
            services.TryAddScoped<IBlobStorageService, LocalStorageService>();
        }
    }
}
