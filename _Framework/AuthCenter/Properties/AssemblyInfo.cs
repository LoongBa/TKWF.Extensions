using TKW.Framework.CodeGeneration;

// B1-c/F8（2026-10-24）+ v4.10.211 / ADR174（2026-12-27）：模块前缀声明（DefaultPrefix "auth" 不含首尾斜杠）
// - MapGenerated 业务 REST 组 = TKWF:Api:RestBasePath（唯一全局根，默认 /api）+ "auth" → /api/auth
// - DeclareProtocolEndpoints 协议端点经 OnHostRoot() 挂宿主根 + "auth" → /auth/*（不受 RestBasePath 影响）
[assembly: ExtensionModule("AuthCenter", "auth")]