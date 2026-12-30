namespace TKWF.Ext.SecurityLog
{
    /// <summary>
    /// 安全日志事件字符串常量——收敛 25 事件类型 / 2 结果 / 2 事件分类字面量，
    /// 供采集过滤器（<c>SecurityLogFilterAttribute&lt;TUserInfo&gt;</c>）、聚合查询（<c>GetTopFailedByUserAsync</c>/
    /// <c>GetTopFailedByIpAsync</c> 的 <c>Result=="Failed"</c> 过滤）、扩展直写（AuthCenter 冻结/解冻/因素绑定/解绑——
    /// ADR-AuthCenter-密码策略与口令协议 决策 7、ADR-AuthCenter-认证因素模型与冻结解绑；v0.28.0 OAuth 标准协议面
    /// token/会话/客户端事件）与实体注释引用，避免魔法字符串散落。
    /// </summary>
    public static class SecurityLogEventTypes
    {
        // ── 事件类型（25）──

        /// <summary>登录（LoginByPasswordAsync / LoginByContextAsync）。</summary>
        public const string Login = "Login";

        /// <summary>登出（LogoutAsync）。</summary>
        public const string Logout = "Logout";

        /// <summary>修改密码（ChangePasswordSecureAsync）。</summary>
        public const string PasswordChange = "PasswordChange";

        /// <summary>重置密码（InitiateResetAsync / CompleteResetAsync）。</summary>
        public const string PasswordReset = "PasswordReset";

        /// <summary>账户锁定（LoginByContextAsync 锁定分支——异常消息含"锁定"关键字判定）。</summary>
        public const string Lockout = "Lockout";

        /// <summary>注册（RegisterSecureAsync）。</summary>
        public const string Register = "Register";

        /// <summary>挑战（RequestChallengeAsync）。</summary>
        public const string Challenge = "Challenge";

        /// <summary>账号冻结（V0.1.0+——AuthCenter 冻结门面直写 <c>ISecurityLogSink</c>，ADR-密码策略与口令协议 决策 3/7）。
        /// <para><c>UserName</c> 填被冻结账号（非操作者），操作者身份放 <c>Detail</c>；分类 <see cref="CategoryAuthentication"/>。</para></summary>
        public const string Freeze = "Freeze";

        /// <summary>账号解冻（同上——AuthCenter 解冻门面直写）。</summary>
        public const string Unfreeze = "Unfreeze";

        /// <summary>认证因素绑定（V0.11.0——AuthCenter <c>AuthFactorService</c> 直写 <c>ISecurityLogSink</c>；
        /// 领域事实源为 <c>AuthFactorEvent</c>，本条为安全审计副本）。</summary>
        public const string Bind = "Bind";

        /// <summary>认证因素解绑（同上——解绑六步之末直写审计副本）。</summary>
        public const string Unbind = "Unbind";

        // ── OAuth 标准协议面事件类型（v0.28.0 2a，加性；分类见 <see cref="CategoryAuthorization"/>）──

        /// <summary>令牌撤销（v0.28.0 2a——<c>/revoke</c> / 管理撤销；<c>Detail</c> 含 client_id/jti/原因，严禁记令牌明文）。</summary>
        public const string TokenRevoked = "TokenRevoked";

        /// <summary>会话终止（v0.28.0 2a——<c>/end_session</c> 与登出全量/管理撤销联动删除会话）。</summary>
        public const string SessionTerminated = "SessionTerminated";

        /// <summary>客户端认证失败（v0.28.0 2a——introspect/revoke 客户端凭据校验失败或 Public 客户端被拒；<c>Detail</c> 含 client_id/原因，严禁记 secret）。</summary>
        public const string ClientAuthFailed = "ClientAuthFailed";

        /// <summary>OAuth 客户端注册（v0.28.0 2a——管理面创建客户端；严禁记 secret 明文）。</summary>
        public const string ClientRegistered = "ClientRegistered";

        /// <summary>OAuth 客户端密钥轮换（v0.28.0 2a——管理面轮换；严禁记 secret 明文）。</summary>
        public const string ClientSecretRotated = "ClientSecretRotated";

        /// <summary>OAuth 客户端更新（v0.28.0 2a——管理面更新客户端配置）。</summary>
        public const string ClientUpdated = "ClientUpdated";

        /// <summary>OAuth 客户端删除（v0.28.0 2a——管理面删除客户端）。</summary>
        public const string ClientDeleted = "ClientDeleted";

        // ── 标准登录交互与因子编排事件类型（v0.26.0 WP-C，加性；分类见 <see cref="CategoryAuthorization"/> / <see cref="CategoryAuthentication"/>）──

        /// <summary>登录交互完成（v0.26.0 WP-C——<c>complete</c> 成功；分类 <see cref="CategoryAuthorization"/>；
        /// <c>Detail</c> 含 client_id/sid/acr/amr，严禁记句柄/cookie/授权码明文）。</summary>
        public const string LoginInteractionCompleted = "LoginInteractionCompleted";

        /// <summary>第二因素校验通过（v0.26.0 WP-C——分类 <see cref="CategoryAuthentication"/>；
        /// <c>Detail</c> 含 uid/acr/amr/verified，严禁记 proof 值）。</summary>
        public const string SecondFactorVerified = "SecondFactorVerified";

        /// <summary>口令哈希恢复（v0.26.0 WP-C——预哈希恢复写路径；分类 <see cref="CategoryAuthentication"/>；
        /// <c>Detail</c> 含 uid/source/mustChange/tokenVersionBumped，严禁记哈希/盐）。</summary>
        public const string PasswordRestored = "PasswordRestored";

        /// <summary>口令哈希升级（v0.26.0 WP-C——rehash-on-login；分类 <see cref="CategoryAuthentication"/>；
        /// <c>Detail</c> 含 uid/oldIterations/oldSaltBytes，严禁记哈希）。</summary>
        public const string PasswordHashUpgraded = "PasswordHashUpgraded";

        // ── OAuth 授权码登录流事件类型（v0.29.0 2b，加性；分类见 <see cref="CategoryAuthorization"/>）──

        /// <summary>授权码签发（v0.29.0 2b——<c>/authorize</c> SSO 直发码或 <c>IssueAsync</c>；<c>UserName</c>=sub；
        /// <c>Detail</c> 含 client_id/sid/scope/via，严禁记授权码明文）。</summary>
        public const string AuthorizationCodeIssued = "AuthorizationCodeIssued";

        /// <summary>令牌签发成功（v0.29.0 2b——<c>/token</c>；<c>UserName</c>=client_id；
        /// <c>Detail</c> 含 grant_type/client_id/scope/refresh/id_token 标志，严禁记 token 值）。</summary>
        public const string TokenIssued = "TokenIssued";

        /// <summary>Refresh Token 重用检测（v0.29.0 2b——整族已吊销；<c>UserName</c>=client_id；
        /// <c>Detail</c> 含 grant_type/client_id/family_revoked，严禁记 token 值）。</summary>
        public const string RefreshTokenReuseDetected = "RefreshTokenReuseDetected";

        // ── 账号生命周期（SCIM 供应）与迁移事件类型（v0.27.0 WP-D，加性；分类见 <see cref="CategoryAuthentication"/>）──

        /// <summary>账号供应（v0.27.0 WP-D——SCIM <c>POST /Users</c> 建号；分类 <see cref="CategoryAuthentication"/>；
        /// <c>UserName</c>=被供应 UId；<c>Detail</c> 含 client_id/动作，严禁记 token/secret/哈希/明文）。</summary>
        public const string Provision = "Provision";

        /// <summary>账号停用（v0.27.0 WP-D——SCIM <c>active:false</c> / PUT / DELETE；分类 <see cref="CategoryAuthentication"/>；
        /// <c>UserName</c>=被停用 UId；<c>Detail</c> 含 client_id/动作，严禁记 token/secret）。</summary>
        public const string Deprovision = "Deprovision";

        /// <summary>迁移包导出（v0.27.0 WP-D——<c>IAccountMigrationService.ExportAsync</c>；分类 <see cref="CategoryAuthentication"/>；
        /// <c>Detail</c> 含计数/includePasswordHashes/包 sha256，严禁记口令/密钥/哈希）。</summary>
        public const string MigrationExport = "MigrationExport";

        /// <summary>迁移包导入（v0.27.0 WP-D——<c>IAccountMigrationService.ImportAsync</c>；分类 <see cref="CategoryAuthentication"/>；
        /// <c>Detail</c> 含 imported/skipped/failed/issuerMismatch/包 sha256，严禁记口令/密钥/哈希）。</summary>
        public const string MigrationImport = "MigrationImport";

        // ── 结果（2）──

        /// <summary>结果：成功。</summary>
        public const string ResultSuccess = "Success";

        /// <summary>结果：失败。</summary>
        public const string ResultFailed = "Failed";

        // ── 事件分类（2）──

        /// <summary>事件分类：认证（v0.1.0 采集事件均为 Authentication）。</summary>
        public const string CategoryAuthentication = "Authentication";

        /// <summary>事件分类：授权（v0.28.0 起 OAuth 标准协议面 token/会话/客户端事件使用本分类：<see cref="TokenRevoked"/>/
        /// <see cref="SessionTerminated"/>/<see cref="ClientAuthFailed"/>/<see cref="ClientRegistered"/>/
        /// <see cref="ClientSecretRotated"/>/<see cref="ClientUpdated"/>/<see cref="ClientDeleted"/>；v0.1.0 采集事件不含）。</summary>
        public const string CategoryAuthorization = "Authorization";
    }
}