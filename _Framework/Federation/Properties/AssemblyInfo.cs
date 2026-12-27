using TKW.Framework.CodeGeneration;

// B1-c/F8（2026-10-24）+ v4.10.211 / ADR174（2026-12-27）：对外连接层模块前缀声明（DefaultPrefix 恒为 "feberation" 不含首尾斜杠）
// - FederationWebExtension.DeclareProtocolEndpoints 全部声明经 OnHostRoot() 挂宿主根 + 模块前缀 → /feberation/*
// - 固定宿主根、与 TKWF:Api:RestBasePath 解耦；Ordinal 推导挂载前缀与链接组装（EventReply:RoutePrefix）同源
[assembly: ExtensionModule("Federation", "feberation")]