# 转告框架组（非阻塞复核）：SG1 未把方法级 `[RequirePermission]` 拷贝到生成的控制器/接口方法

> **状态**：🟠 适配后复核（2026-11-29，v4.10.151）｜ **发起方**：扩展模块组（转达项目组运行时发现）｜ **接收方**：框架组
> **阻塞级别**：T2 非阻塞复核（安全相关——生成端点缺方法级权限标注；消费方已有 fail-closed 兜底，不阻塞发布）｜ 可排期
> **关联**：`_TKWF/_Domain.SG/CodeGeneration/ControllerGenerator.cs`、`_TKWF/_Domain.SG/CodeGeneration/Core/ServiceMethodExtractor.cs`、`TKWF.Ext.Permissions.Abstractions/RequirePermissionAttribute.cs`、DMP-Lite `DmpPermissionFilterAttribute`

## T1【T2·非阻塞复核】SG1 生成方法丢失服务方法上的 `[RequirePermission]`

| 位置 | 现状 | 请改为 | 依据 |
|---|---|---|---|
| `_Domain.SG/CodeGeneration/ControllerGenerator.cs:94`、`:1319-1320`、`:4198-4201`、`:4355-4357`、`:4701-4752` + `_Domain.SG/CodeGeneration/Core/ServiceMethodExtractor.cs:341-379` | 设计意图明确写着"Service 方法上的 Attribute 原样拷贝到 Controller，SG 不新增 Filter"，`ExtractMethodAttributes` 也只对编译器内部属性/SG 指令属性做排除（`:352-358`），`:392` 还以 `[RequirePermission("role")]`（`params string[]`）→ 消费方控制器生成作为 V4.10.93 数组修复的实例；但项目组运行时反射确认：**生成的接口/控制器方法只带 `NullableContextAttribute` / `AsyncStateMachineAttribute`，没有 `RequirePermissionAttribute`** | 排查哪些 SG1b 生成路径（扩展门面生成控制器 / 消费方生成控制器 / 接口声明 PE 符号读取路径）漏掉方法级特性拷贝，使服务方法上的 `[RequirePermission]` 稳定出现在生成接口与控制器方法上；补一条"生成方法反射断言 `[RequirePermission]` 存在"的回归测试 | ① 框架源码：上述文件行的拷贝意图与格式化链路（`FormatAttribute` → `FormatLiteral` 支持 Primitive/Enum/Type/Array）；② 项目组运行时反射实测（复现步骤见下）；③ 消费方 `DmpPermissionFilterAttribute.CollectRequirePermission` 从调用目标方法直读 `[RequirePermission]`，标注缺失即 `CanWeGo=false` → 权限门控静默跳过 |

### 复现与证据边界（诚实登记）

- **项目组实测**：对生成接口/控制器方法做运行时反射，`GetCustomAttributes()` 仅得 `NullableContextAttribute`、`AsyncStateMachineAttribute`，无 `RequirePermissionAttribute`；服务源码侧方法级标注保留。
- **本仓核查范围**：已逐行核对上述框架生成器源码的“拷贝意图”（`ControllerGenerator.cs:94` / `ServiceMethodExtractor.cs:341-379,:392` / `FormatAttribute` 链路）；v4.10.151 适配后，本工作区已持有生成产物，**源码引用路径**的生成控制器/接口方法已见 `[RequirePermission]`（见下“适配后复核”）；**DLL 引用路径**（DMP-Lite 形态）仍未在本仓复现，请框架组/项目组按最小样例复现后定位。
- **兜底代码指向**：项目组报告已在审计方法内增加 fail-closed 复核（`User.Use<IPermissionChecker>().IsGrantedAsync(...)` 不通过即抛 `DomainException(Forbidden)`），并保留 `[RequirePermission]` 供 SG 修复后由 `DmpPermissionFilterAttribute` 接管，注释已说明来由防误删。本工作区全仓搜索 `AuthMigration` / `AuthMigration.Audit` **零命中**，无法给出具体 commit/文件锚点；请项目组补指向（不影响本转达主线：SG1 漏拷贝缺陷的复核）。

### 适配后复核（2026-11-29，v4.10.151）

> 框架组 v4.10.151 适配通知（`_TKWF/docs/02-迭代开发/V4/v4.10.151-全仓审核缺陷修复-适配通知.md`，提交 `521d8a9a`）已发布；扩展仓已完成 CPM lockstep（4.10.149 → 4.10.151，Analyzer `4.10.151-local`），`dotnet build TKWF.Extensions.slnx` **0 错误 / 0 警告**，全量测试 **0 失败**。

- **T1 新证据（本仓源码引用路径）**：v4.10.151 重建后，消费方生成控制器方法**已带** `[RequirePermission]`：
  - `_Tests/Extension.Permissions.Consumer/obj/GeneratedFiles/TKWF.CodeGeneration/TKW.Framework.CodeGeneration.ControllerGenerator/PermissionGrantEntityDataController.g.cs:58,68`
  - `_Tests/Extension.WeChatOperations.Consumer/obj/GeneratedFiles/TKWF.CodeGeneration/TKW.Framework.CodeGeneration.ControllerGenerator/ChannelConfigController.g.cs:32,40,48,55,62`（Menu/LogQuery/Material 等同类生成控制器同样存在）
  - 对应生成接口 `*.ExtI.g.cs` 亦带 `[RequirePermission]`；生成源码可直接 grep 复核。
- **与原报告的差异（不能据此关闭 T1）**：原报告是项目组在 DMP-Lite 以 **DLL 引用扩展** 后的运行时反射结果（生成方法仅 `NullableContext`/`AsyncStateMachine`）；本仓是 **ProjectReference 源码引用** 路径，两者 SG1 读取符号的路径不同。本仓证据只能证明源码引用路径已修复/本就可拷贝，不能证明 DLL 引用路径已修复。
- **请项目组在 v4.10.151 上复测**：用同一反射脚本检查生成控制器方法；若已出现 `[RequirePermission]`，可按回执要求移除审计方法的 fail-closed 兜底（需项目组确认）；若仍缺失，请补最小复现（扩展 DLL 引用 + 生成控制器 + 反射输出），框架组据此定位 metadata/DLL 路径。
- **与 v4.10.151 批次的关系**：§一~§九与 §十矩阵未把 T1 列为独立修复项；最相关的是 B3（SG 生成确定性/属性字面量按声明类型发射），但 B3 是否覆盖“metadata/DLL 引用路径”需框架组确认。
- **适配门禁命中（非 T1）**：v4.10.151 `TKWF_SG2a_REST001` 在本仓命中 `IReplyRuleService.SaveReplyRuleAsync`（`/channels/{channelId}/rules` 占位符缺同名参数），已按“占位符 ⊆ 参数名”改为 `/rules`（ChannelId 取 body），端点测试与使用指南同步；全量测试仍全绿。

### 消费方现状（供框架组评估影响面）

- DMP-Lite 侧 `DmpPermissionFilterAttribute`（Merchant/Platform 各一份）通过 `context.Invocation.Target.GetType()` + `MethodName` 反射直读 `[RequirePermission]`（方法级 + 类型级兜底），fail-closed：未定义/未授予拒绝、Admin.All 放行、未标注跳过。
- 生成控制器方法缺标注 ⇒ `CanWeGo=false` ⇒ 该过滤器对生成端点**恒短路**，权限键声明了却不生效。这与已转达的 `PopulateFlagsFromInterface` Async 匹配缺陷（`docs/转告/2026-11-20-...` 之外的另一条 DMP-Lite 转达）是**两个独立成因**，请勿合并。

## T2【测试限制·仅登记】测试宿主 AOP 会话作用域与 `DomainXunitTestBase.User` 登录态不共享

| 位置 | 现状 | 请改为 | 依据 |
|---|---|---|---|
| DMP-Lite 测试宿主（项目组报告，未落本仓） | 直调 `LoginAsUserAsync` 后 AOP 装饰器的帧内会话仍可能取访客会话；授权断言无法直接复用 `DomainXunitTestBase.User` 登录态 | 非框架缺陷，**不要求框架改动**；仅登记：授权断言改以领域门面直调覆盖匿名/会员/admin 三态，admin 放行另用独立新会话作用域验证；该环境限制已在测试注释中登记 | 项目组报告；本工作区无对应测试文件锚点，请项目组补指向 |

## 回执要求

- **T1**：请框架组①给出最小复现结果与漏拷贝的具体生成路径/代码行；②修复版本号或 ADR 编号；③补生成方法反射断言回归测试。我方据此移除审计方法的 fail-closed 兜底复核、回归 `DmpPermissionFilterAttribute` 单一路径（移除前保持双保险，不提前删兜底）。
- **T2**：无需回执动作，仅确认知悉该测试环境限制非框架行为缺陷。
- **排期**：T1 为安全相关但已有兜底，按 T2/T3 排期即可；若框架组判定为 T1 阻塞级别请回执说明。

## 边界（非本转达范围）

- **AuthCenter 批量 factor 查询缺口**：已按方案 D2 转**扩展组**，不在本仓实现；本转达不涉及该事项。
- **fail-closed 兜底代码本体**：属消费方（DMP-Lite）侧实现，本转达只记录其存在与来由，不在本仓新增/改动代码。

---

**变更记录**

| 日期 | 变更 |
|---|---|
| 2026-11-28 | 初版——登记项目组发现的 SG1 `[RequirePermission]` 漏拷贝缺陷（含框架源码拷贝意图锚点 + 反射实测现象 + 消费方 fail-closed 兜底 + 测试环境限制登记） |
| 2026-11-29 | 适配后复核（v4.10.151）：扩展仓 CPM lockstep 4.10.151 / 编译 0E0W / 全量测试 0 失败；源码引用路径生成控制器已带 `[RequirePermission]`（证据见上），但 DMP DLL 引用路径仍待复测，T1 保持待回执；同步登记 REST001 适配命中与修正 |
