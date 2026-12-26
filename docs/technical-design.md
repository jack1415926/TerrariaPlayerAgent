# 当前技术设计与实现

更新于 2026-12-26。本文维护当前模块归属和扩展入口。长期约束见 [开发规范](../AGENTS.md)，验收见 [集中清单](acceptance-checklist.md)。

C# 服务器持有 AI 与游戏事实，直接处理明确的同行、战斗、拾取、交付、采集、配方查询和制作。内置 C# 宿主异步处理口语理解、模型对话、受限短任务、显式技能委托和有界复合计划。开发模式仍可用 Python 宿主处理旧协议。计划接单、版本与预算校验、技能推进及写入由服务端处理。客户端显示镜像和反馈。

```mermaid
flowchart LR
    U[真人客户端] -->|目标命令| T[服务端任务运行]
    B[游戏线程的模型消息派发] <-->|模型请求与回执| P[内置 C# 宿主]
    P <-->|HTTPS| L[模型 API]
    B -->|游戏线程派发| M[技能校验与计划推进]
    B -->|兼容动作与控制| T
    M -->|按目标和步骤授权| T
    T -->|执行与复核| E[领域执行器及原生输入]
    E -->|输入与游戏事务| A[服务器 AI Player]
    A <--> G[原生物理与伤害]
    A -->|状态快照| V[客户端镜像与平滑]
    T -->|接单与结果反馈| U
```

`MultiplayerTasks` 分派本地与模型目标，持有任务状态，核对身份和停止版本。真人目标和原生事件直接进入任务运行。`MultiplayerAgentBridge` 负责 Windows 命名管道、协议和模型对话。每 3 tick 在同一个服务器更新钩子内依次派发可用的管道请求，核对任务归属并处理紧急恢复、避险及自卫，检查模型对话，最后推进任务。启用本地行动后，即使宿主离线，也可通过游戏内入口接单并推进。宿主租约只约束模型目标和模型对话。`MultiplayerGoalAcceptance` 用于替换和停止验收。 [多人协议](multiplayer-probe.md)

### 任务交接与控制顺序

| 事件 | 服务端行为 |
| --- | --- |
| 本地任务接单 | `QueueGoal` 确认真人身份和任务前置条件。产生写操作的替换撤销旧任务、清除输入并递增停止版本。查询继续使用只读路径。 |
| 模型任务提交和接单 | `SubmitModelGoal` 始终登记待接管单，普通状态显示当前正在执行的任务，目标专属状态向宿主展示待接管身份。现有本地工作继续，待命时仍可自卫。普通模型短令替换正在执行的模型短令时，立即撤销旧短令。使用消耗品期间留出原生动作时间。 |
| 模型开始执行 | 服务器再次核对控制者、世界、角色代次、停止版本、宿主租约、目标身份和技能参数。短移动在首个合法动作接管，木材与拾取在验证授权及执行条件后接管，配方只读查询不接管，制作在提交前复核并接管。复合计划还核对版本与观察时效，每个步骤提交前再核自己的实时条件。 |
| 停止、失败、超时 | 玩家停止先让消耗品在有效授权下还原选槽，随后清空执行和待接管状态并递增停止版本。待接管单超时或收到失败回执只结束该委托。已执行的模型目标租约失效时终止对应任务，独立治疗和仍有效的新委托可以继续。 |
| 危险及恢复 | 治疗在 `PreUpdatePlayers` 优先注入输入。专用任务按各自约束暂停或结束，采集和部分工作任务保留进度，等待安全窗口和原生冷却再推进。自卫由 `MultiplayerCompanion` 发起，已取消任务不会因危险解除而复活。玩家也可以显式下新的续采命令。 |

### MP1：多人联机架构、Mod 同步与实体复用安全

- **ModSide 与 tModLoader 原生同步实查（Terraria 1.4.4.9 / tModLoader 2026.10.3.1）**：
  - 本模组在 `build.txt` 中声明 `side = Both`，因为项目包含内容级注册（`ConstructionWand` 物品/配方/贴图）、自定义网络包（`Mod.HandlePacket` / `MultiplayerProbe`）、客户端 AI 显示镜像、控制面板（`MultiplayerControlPanel`）与角色外观编辑界面（`CompanionAppearanceUI`）。无法在保留上述功能的前提下改为 `ModSide.Server`。
  - 实查 `tModLoader.dll` 中 `ModNet.SyncMods` / `SyncClientMods` / `DownloadNextMod` / `SendMod`：服务端会在握手阶段将全部 `Side == Both` 模组的 `(Name, Version, TmodFile.Hash)` 及 `ServerConfig` 发给客户端；客户端用 `ModHeader.Matches(TmodFile)` 比对本地已加载或已安装模组。若客户端未安装或版本/哈希不匹配，tModLoader 自动将缺失或指定版本加入 `downloadQueue`（创意工坊/服务端传输）并在本地自动启用与重载，不需要客户端手动提前订阅；但客户端最终必须实际加载与服务端哈希一致的同版本模组才能进入世界。
  - 若客户端装了本模组但服务端未装，tModLoader 会按服务端 `SyncMods` 列表在客户端重载并禁用该模组以匹配服务端。
- **单 AI 权威实体与多真人槽位隔离**：
  - 当前阶段每个世界维护 1 个权威 AI 实体（`DemoPlayerSystem.Actor`）和 1 份世界档案（`MultiplayerProfile`，按世界 GUID 与 `WorldFileMetadata.Revision` 校验，移除旧版单人/仅本机硬限制后支持多真人 Host & Play 与独立专用服务器）。
  - 真人客户端连接由原生 `Netplay.FindNextOpenClientSlot()` 从 `0` 向上分配（上限 `Main.maxNetPlayers`）；权威 AI 由 `DemoPlayerSystem.Spawn` 从 `Main.maxPlayers - 1`（`254`）向下选取未占用槽位。`NativeCombat.IsVirtualSlotClaimed(slot)` 统一检查 `Netplay.Clients[slot].State != 0 || IsActive || Socket.IsConnected()`，一旦真实连接占用该槽，服务端立即保存档案、取消任务、让出槽位且不踢出真人。
- **晚加入与多端镜像同步修复**：
  - 实查 `NetMessage.SyncConnectedPlayer` → `NetMessage.SyncOnePlayer` 发现：当第二名真人加入时，原生循环对 `Main.player[aiSlot].active == true` 调用 `SyncOnePlayer(aiSlot, newClient, -1)`；因虚拟槽 `Netplay.Clients[aiSlot].State != 10`，原版会进入离线分支，向**全部客户端**广播 `PlayerActive(aiSlot, 0)`（把现有客户端镜像 `active` 清零导致 AI 隐身）并触发误报的 `Player.Hooks.PlayerDisconnect(aiSlot)`。
  - [MultiplayerProbe](../Common/MultiplayerProbe.cs) 挂载 `On_NetMessage.SyncOnePlayer` 仅拦截权威 AI 槽位，阻止错误的 `PlayerActive(0)` 与 `PlayerDisconnect`，改为向刚加入的客户端 `toWho` 直接发送 `AppearanceSyncKind` 与定点 `StateKind`（不干扰广播位移基线），并在客户端保持 `mirror.active = true`。`appearanceRevision` 在同一世界会话内单调递增，避免移除重招后与旧客户端版本号碰撞；`NativeGrapple.ObserveSpawn` 与 `DemoPlayerSystem.Remove` 宠物清理补齐射弹网络同步。
- **多人权限分层**：
  - [MultiplayerProbe](../Common/MultiplayerProbe.cs) 显式区分四类角色：`ServerAdmin`（房主/服务端本机连接，通过 `RemoteAddress.IsLocalHost()` 核对，对应 Steam `-localsteamid` 或 `127.0.0.1`）、`Controller`（当前绑定控制者，绑定 `slot + Player 引用 + ISocket + controllerToken`）、`DelegatedOperator`（保留扩展入口，默认关闭不改变单控制者规则）与 `Observer`（普通真人）。
  - Host & Play 房间内仅房主可创建/恢复 AI；独立专服无本机房主时允许首个连接真人创建/恢复并绑定控制权，之后其他玩家无法抢占或覆盖任务。`/tpamp llm` 与 `/tpamp llm reload` 严格限定 `ServerAdmin`，防止 `llm.json` 本机路径、模型信息或脱敏 Key 泄漏给远端非管理员客户端。
  - 普通真人可通过 `/tpamp status` 或 `/tpamp chat` 查询只读状态与战斗/后勤模式而不打断任务；普通聊天礼貌提示当前控制者且不消耗宿主模型额度或覆盖控制者对话槽；所有游戏写入入口（目标、私聊、外观/模式编辑、停止、队伍、移动、攻击、移除、背包面板）均在服务端强制校验 `CanControl(sender)`。控制者断线后 `PreUpdatePlayers` 立即取消任务、捕获档案、移除 AI 并调用 `ResetController()` 清理全部控制者引用，重连换槽后可凭新会话恢复原档案。
- **实体与槽位复用安全**：
  - [NativeFishing](../Common/NativeFishing.cs) 与 [FishingOrder](../Common/FishingOrder.cs)：挂载 `On_Projectile.SetDefaults` 在射弹槽位复用时立即清除旧 `TrackedBobber`；`CancelBobber` 与 `ClearActorBobbers` 仅清理通过 `TrackedBobber`、所属 `Player` 实例、代次、`identity` 与未占槽位四重校验的 AI 浮漂，杜绝误伤复用同一 `Projectile` 槽或 `Player` 槽的真人浮漂；`RefreshServerBiomes` 改为构造隔离临时 `SceneMetrics` 并在 `finally` 还原 `Main.SceneMetrics`，避免污染其他玩家或第三方模组共享状态；等咬钩阶段若水体被他人排干/填埋导致浮漂持续离水，主动复核并换点/收尾。
  - [NativeCombat](../Common/NativeCombat.cs) 为 `WeaponShot` 增加 `Identity` 绑定并在 `FindWeaponShot` 校验；[CombatHitProbe](../Common/CombatHitProbe.cs) 在默认构造、`SetDefaults` 与 `OnSpawn` 均轮换非空 `SpawnIdentity`；`DemoPlayerSystem.routeHook` 与 `NativeMining.LiveToolProjectile` 补齐数组引用、代次与权威槽校验。
- **专用服务器与长期运行**：
  - [BuiltInAgentSystem](../Common/BuiltInAgent/BuiltInAgentSystem.cs) 在 `EnqueueExchangeAsync` 正确释放 `CancellationTokenRegistration`，修复专服长时轮询下的回调泄漏；[BuiltInAgentCore](../Common/BuiltInAgent/BuiltInAgentCore.cs) 的对话上下文键纳入 `controllerToken`，避免控制者切换后沿用旧对话记忆。 [MP1 回归记录](validation.md#mp1-多人联机架构与兼容性回归)

### 第十四批口语理解与技能接入

`QueueGoal` 先走固定解析和既有领域入口。口语缺少可执行参数时，`MultiplayerTasks.Intent` 使用同一个待接管槽位保存原句、候选引用、澄清轮次和待确认提议。仅有当前内置宿主租约可领取解释请求，每单最多补充两次，从原单接收起 90 秒到期。每轮有独立轮次校验。世界、控制者、角色代次、存活、停止版本、租约和任务 ID 任一失效，服务端拒绝迟到结果。普通对话继续用独立的只读入口。

`intent-poll` 提供有界候选和结构化技能目录，`intent-result` 只接受技能参数或澄清原因。普通箱只提供候选位置和名称，真正的库存由原生箱务核对。掉落物绑定原实例、类型和堆量，NPC 绑定原实例及生成身份。施工只引用真人发送的魔杖位置或选区并在确认时对照。C# 生成提议文字，玩家用原目标入口确认，服务器消耗该提议并重新校验。确认后按本地订单生命周期推进，由已有收据报告实收、耗料、命中或失败。

`MultiplayerTasks.IntentSkills` 与显式委托目录共用服务端参数校验。口语目录的条目都需玩家确认。旧版 `skill-call` 和计划入口保留各自已有授权，不能用口语提议的身份调用。「向右走三秒」现在直接使用现有的本地限时移动执行器，测试模型接管时显式加「让模型」。就地整理、普通及魔法存储、批量成品与施工继续经过对应的世界工作或原生事务。近期装备交付仅接受最近一分钟内可追溯为同一非堆叠实例、仍在普通背包且可交付的成品。

口语暂缓开放任意寻路坐标、开路和范围扩大、扩容和新增取料授权、复杂多箱制作清单、魔法存储多网络及网络制作、拆除与住宅方案。它们分别依赖导航执行合同、独立破坏或取料许可、多来源预算及原生访问授权。受支持的本地命令继续使用对应领域规则。 [定向复验](testing.md#第十四批口语目标定向复验)

### 14.1P 三入口与施工魔杖显示

原生聊天栏只拦截控制者通过队友模式或精确 @ 队友发出的普通文字。控制面板的「记录」复用现有发言历史和通知。两者经同一个联机消息入口和序列去重，在服务端校验真人控制者后分流。固定命令继续进入现有目标或模型聊天接口。疑问、引用和普通聊天沿用只读对话路径。明确的同行、普通采集和指定拾取直接使用本地目标执行器。

本地与模型提议共用待接管槽和技能参数校验。本地箱务澄清绑定原箱实例和原数量。写入提议的完整确认令牌私发给控制者，输入自然确认词或点击确认时随包回送。服务端验证令牌、原目标、停止版本、期限及权限并一次性消费。界面文案和按钮本身没有执行权。模式和输入草稿随退出世界清理。

魔杖沿用原生物品栏及掉落绘制。渲染玩家持有物时，仅在原生持有物绘制调用期间为魔杖提供独立贴图，沿用原生手部、翻转和使用动画。四张原图经透明裁边、最近邻缩放和透明边缘清理，成品分别为 32×32 图标、36×36 手持、15×15 十字和 12×12 角点。十字贴图以图格中心为基准，四个 L 形角点从同一左上图翻转，对齐选区边界。选区数据、范围与施工授权继续走原有路径。 [定向复验](testing.md#141p-聊天面板与施工魔杖定向复验)

### 15.2P：AI 角色定位与原生多人难度缩放适配

- **原生多人难度机制实查（Terraria 1.4.4.9 / tModLoader 2026.10.3.1）**：
  - `Terraria.NPC.GetActivePlayerCount()` 在 `Main.netMode == Server` 下遍历 `Main.player[0..254]` 并统计 `player.active`，不依赖 `Netplay.Clients`；因 AI 是置于 `Main.player[]` 且 `active = true` 的服务端权威虚拟 `Player`，**原有实现中 AI 已自然进入原生人数统计**。
  - `Terraria.NPC.ScaleStats` 仅在 `NPCStrengthHelper.IsExpertMode` 为真（专家、大师、旅行难度滑块 ≥ 2.0× 或 FTW 提档）时调用 `GetActivePlayerCount()` 与 `GetStatScalingFactors(numPlayers, out balance, out boost)`，随后进入 `ScaleStats_ApplyMultiplayerStats`（仅对 Boss 及特定 Boss 部件/仆从按 `balance` 和大师 `bossAdjustment = 0.85` 缩放血量，普通怪物如蓝史莱姆无人数血量倍率），并在末尾调用 `NPCLoader.ApplyDifficultyAndPlayerScaling(npc, numPlayers, balance, bossAdjustment)` 分发给第三方 `ModNPC` / `GlobalNPC`。普通（经典）模式原生跳过整段多人缩放逻辑。
  - `Terraria.Main.StartInvasion` / `CanStartInvasion` 遍历 `Main.player[0..254]` 统计 `active && ConsumedLifeCrystals >= 5`（≥ 200 基础血量），决定哥布林（`80+40N`）、雪人军团（`80+40N`）、海盗（`120+60N`）与火星暴乱（`160+40N`）规模。
  - `DD2Event.Difficulty_{1,2,3}_SpawnMonsterFromGate` 与 `DropOneByOne.TryDroppingItem`（天界柱碎片每名玩家额外掉落）读取 `Main.CurrentFrameFlags.ActivePlayersCount`；全局 `ActivePlayersCount` 同时服务于 `Main.PlayerLoaded` 和睡觉加速，不应全局篡改。
- **身份与模式解耦**：[CompanionRole](../Common/CompanionRole.cs)（纯 C# 零游戏依赖）将 `Player.active`、战斗权限（`AllowCombat`）与多人难度人数统计（`CountInDifficultyScaling`）拆分为独立语义，并通过界面中的两种模式统一管理：`Combat`（**战斗队友**，老档默认）与 `Logistics`（**后勤助手**）。`DemoPlayerSystem` 为运行期唯一权威所有者；[MultiplayerProfile](../Common/MultiplayerProfile.cs) 在原 `Format = 1` 下新增可选 `role` 子块（使用 `byte` 标量满足 NBT 序列化），缺失 `role` 的旧档默认按战斗队友恢复；[MultiplayerProbe](../Common/MultiplayerProbe.cs) 在 `CreateCustomKind` / `EditAppearanceKind` / `AppearanceSyncKind` 后向兼容附带角色配置，并在每 6 tick `StateKind` 末尾追加 1 字节位标志（含角色与当前是否允许切换）。
- **最小作用域原生难度适配**：[CompanionDifficultyScaling](../Common/CompanionDifficultyScaling.cs) 挂载 `On_NPC.GetActivePlayerCount`、`IL_Main.StartInvasion`、`IL_Main.CanStartInvasion`、`IL_DD2Event.Difficulty_{1,2,3}_SpawnMonsterFromGate` 及 `IL_DropOneByOne.TryDroppingItem`。战斗队友模式不重复计算且不手动改血；后勤助手模式保持 `Player.active = true` 与完整角色生命周期，仅在以上战斗难度统计入口排除该 AI。第三方 Mod 只要走 `ModNPC`/`GlobalNPC.ApplyDifficultyAndPlayerScaling`、`NPC.GetActivePlayerCount()`、`NPC.GetBalance()`、`NPC.GetMyBalance()` 或 `NPC.statsAreScaledForThisManyPlayers` 即可自动继承该语义；绕过公共入口直接遍历 `Main.player[i].active` 或 `Netplay.Clients[i].IsActive` 的 Mod 属于兼容边界，不宣称全面覆盖。
- **统一战斗权限与模式切换**：`NativeCombat.CanActorFight` / `CanUseContinuousDamage`（17AB 接入仆从、哨兵与受控射弹）统一把关，覆盖 `DemoPlayerSystem.Attack`/`PreUpdatePlayers`、`NativeCombat.AuthorizedAttack`/`IsCurrentShot`、`LocalCombat.Advance`、`MultiplayerCompanion.ConsiderDefense`/`ExecuteDefense`、`MultiplayerTasks.Behaviors`、`MultiplayerTasks` 本地攻击与 `/tpa attack`/`/tpa approach`、`MultiplayerTasks.Intent`/`IntentSkills`（后勤模式下向模型隐藏并由服务端硬拒绝 `attack`）、以及 `/tpamp attack` 调试入口。后勤模式保留危险感知、预警、受限撤步避险（`ConsiderRetreat`）、原生受伤/治疗/死亡/重生、非战斗宠物与照明宠物，以及全部采集、制作、仓储、施工与交付能力。
- **模式切换门槛与清理**：仅控制者可在 [CompanionAppearanceUI](../Common/CompanionAppearanceUI.cs) 角色设置界面的 `ExtensionContainer` 中切换，模型与自然语言不能自动切换。`CompanionDifficultyScaling.GetModeSwitchBlockReason` 在活跃 Boss 战（含 `NPC.AnyDanger`/世界吞噬怪/克苏鲁之脑/月亮领主倒计时）、入侵/旧日军团/南瓜月/霜月/天界柱事件或未结束的持续攻击期间拒绝模式切换（仍允许仅编辑外观），永不修改已存在 Boss 的血量；切换仅对后续新生成的 Boss 与新开始的入侵生效。战斗→后勤切换时调用 `MultiplayerTasks.RevokeCombatForLogisticsSwitch` 与 `NativeCombat.ClearActiveCombatDamageSources`，精准清理未执行的战斗任务、攻击输入与 AI 持有的战斗射弹/仆从/哨兵，同时保留非战斗任务、跟随/等候、普通宠物与照明宠物。
- **自然语言交互**：[CompanionRoleQuery](../Common/CompanionRole.cs) 接入 14.1P 三入口（公共聊天 `@名称`/`@队友` 与私聊、面板「记录」、`/tpamp goal`）及 `/tpamp chat`，在不打断现有任务的前提下直接回复当前模式、是否主动打怪与是否计入 Boss/入侵人数缩放；后勤模式下的攻击指令明确拒绝且不自动切模式。 [定向复验](testing.md#152p-角色定位与多人难度缩放定向复验)

### 15.1P：原生角色创建功能复用与 AI 外观自定义

- **原生组件复用与边界（Terraria 1.4.4.9 / tModLoader 2026.10.3.1）**：实查 `UICharacterCreation` 后，未将其整页挂载到游戏内 UI，因为其 `FinishCreatingCharacter`、`Click_GoBack`、`Click_Naming` 与 `SetupPlayerStatsAndInventoryBasedOnDifficulty` 直接写入 `.plr` 真人存档并切换 `Main.menuMode` / `Main.MenuUI`。改为在 [CompanionAppearanceUI](../Common/CompanionAppearanceUI.cs) 中直接复用其独立原生组件与资产：`UICharacter`（`Main.CurrentPlayerOverride` 实时动画预览，不触碰 `Main.LocalPlayer`）、`UIClothStyleButton`（10 种合法性别/身体服装样式，排除 10/11 假人）、`UIHairStyleButton` + `UIList` + `UIScrollbar`（70 种原生创角发型及 `HairLoader.UpdateUnlocks(..., inCharacterCreation: true)` 模组发型，不修改 `Main.gameMenu`）、`UIColoredImageButton` + `Images/UI/CharCreation/*` 分类与模板图标、`UIColoredSlider` + `ScaledHslToRgb`/`RgbToScaledHsl` 滑块，以及兼容原生 JSON 模板的复制/粘贴和原版同源随机生成逻辑；游戏内命名复用控制面板已验证的 IME 输入路径，并在角色信息页预留 `ExtensionContainer` 供 15.2P 挂载模式与人数缩放配置。
- **数据模型与隔离**：[CompanionAppearance](../Common/CompanionAppearance.cs)（纯 C# 零游戏依赖）与 [CompanionAppearanceNative](../Common/CompanionAppearanceNative.cs) 管理名称（1–20 字，禁控制字符及 `/`、`@` 开头）、`skinVariant`、`hair` 与 7 项 RGB 颜色。创建与编辑阶段均操作独立临时 `Player`（`whoAmI = 255`，不写入 `Main.player[]`、不生成 `.plr`、不触碰真人对象）；取消直接释放临时对象且不发包。确认后服务端校验并写入权威角色：新建经 `DemoPlayerSystem.Spawn(..., customAppearance)` 保持原有初始装备与成长规则；编辑经 `DemoPlayerSystem.ApplyAppearance` 原地更新，保留原 `Player` 实例、`ActorId`、`ActorGeneration`、背包、装备、生命/魔力成长、Buff 及设施记忆。
- **档案持久化与旧档兼容**：[MultiplayerProfile](../Common/MultiplayerProfile.cs) 保持 `Format = 1` 与既有世界 GUID / 修订校验，在原 `profile` 复合标签下新增可选 `appearance`（`version = 1`）子块。缺少 `appearance` 的旧版档案恢复时自动沿用原默认名称（`Agent Demo`）与默认配色，完整保留旧版库存、装备、成长及自制槽位；模组发型卸载导致编号越界时安全回退为 0；首次编辑或保存后自动落盘新字段。
- **版本化联机同步与改名联动**：[MultiplayerProbe](../Common/MultiplayerProbe.cs) 新增协议版本化的 `AppearanceSyncKind (11)`、`CreateCustomKind (12)`、`EditAppearanceKind (13)` 及只读拉取 `Request("appearance_sync")`；每 6 tick 的 `StateKind` 仅追加 4 字节 `appearanceRevision`，不重复传输完整外观。AI 初次生成、恢复或编辑时服务端广播 `AppearanceSyncKind`；客户端重连、晚加入或收包乱序时，按 `appearanceRevision` 差值自动补拉或应用已缓存的 `pendingAppearance`，并与 `mirror.armor[0..9]` / `mirror.miscEquips[0..4]` 功能装备正常叠加显示。改名后实时更新控制面板标题、对话历史标签、聊天栏私聊提示、[CompanionSpeech](../Common/CompanionSpeech.cs) 聊天前缀、`AmbientReactions` 聊天上下文与 `@新名称` 私聊解析，同时保留 `@队友`、`@Agent Demo` 及固定命令兼容。 [定向复验](testing.md#151p-角色创建与外观自定义定向复验)

### 第十五批：NPC 商店、容器开启、原生传送与 14.1P 普通聊天保留修复

- **14.1P 普通聊天保留修复**：[MultiplayerTasks.CompanionInput](../Common/Multiplayer/MultiplayerTasks.CompanionInput.cs) 与 [MultiplayerTasks.Intent](../Common/Multiplayer/MultiplayerTasks.Intent.cs) 仍只保留唯一的 `pendingModel` 槽位。当已有待确认或待澄清任务而玩家发出无法本地识别的普通文字时，不再提前清空原任务；离线时原任务完整保留，在线时将原 `PendingModel` 暂存于自动分类单的 `PreviousPending`，若模型返回 `chat`、`no_action` 或异常且原任务经 `MatchesPending` 核对仍有效（未超时、未停止、未换世界/角色）则自动恢复。状态查询和只读 NPC/商店查询同样不清除当前任务；过期提议永不复活。
- **15A NPC 对话与商店交易**：[WorldNpcShop](../Common/WorldNpcShop.cs)、[NpcShopOrder](../Common/NpcShopOrder.cs) 与 [MultiplayerTasks.NpcShop](../Common/Multiplayer/MultiplayerTasks.NpcShop.cs) 复用 `WorldWorkOrder` 和 `TerrainRoute`。通过 `NPCLoader.CanChat`、`townNPC`/`isLikeATownNPC` 通用发现附近友好 NPC，通过 `NPCShopDatabase.AllShops` + `Chest.SetupShop(shopName, npc)` + `NPCLoader.ModifyActiveShop` 读取原版（含旅商 `Main.travelShop`、骷髅商人等）及第三方 Mod 注册商店。在游戏线程同步调用 `SetupShop`/`GetChat` 的受限窗口内临时将 `Main.player[255]`（专服哨兵槽，不修改 `Main.myPlayer`）指向权威 AI 并在 `finally` 还原，使读取 `Main.LocalPlayer` 的原版与 Mod `Condition` 生效；专服 `PlayerInput.CurrentProfile` 为空时安全初始化或回退避免对话空引用。购买走原生 `GetItemExpectedPrice`、`CanBuyItem`、`CanAfford`、`BuyItem`（真实钱币支付找零）与 `PostBuyItem`，提前校验普通背包容量；出售仅限普通背包未收藏非钱币物品，走原生 `CanSellItem`、`SellItem`（含 `DoCoins` 进位与满包回滚）与 `PostSellItem`。特殊货币（`shopSpecialCurrency != -1`）、自定义交易界面与复杂对话按钮明确拒单并说明原因。
- **15B 原生容器类物品开启**：[NativeContainer](../Common/NativeContainer.cs)、[ContainerOrder](../Common/ContainerOrder.cs) 与 [MultiplayerTasks.Container](../Common/Multiplayer/MultiplayerTasks.Container.cs) 复用 `WorldWorkOrder`。通过 `ItemID.Sets.BossBag`、`IsFishingCrate`、`OpenableBag`、`Main.ItemDropsDB.GetRulesForItemID` 与 `ItemLoader.CanRightClick` 通用识别容器，不硬编码容器列表，排除 Boss/事件召唤物与收藏品；金锁盒与暗影锁盒开启前预检对应钥匙。开启直接调用 `Player.OpenBossBag`/`OpenFishingCrate`/`OpenPresent`/`OpenGoodieBag`/`OpenHerbBag`/`OpenCanofWorms`/`OpenOyster`/`OpenLockBox`/`OpenShadowLockbox`/`DropFromItem`、`ItemLoader.RightClickCallHooks` 与 `ItemLoader.ConsumeItem`，跳过纯客户端音效与配方 UI 副作用；同步对比前后背包与 `Main.item` 快照，对生成掉落克隆调用原生 `Player.GetItem` 入包，装不下的部分原样留在地面并 `MessageID.SyncItem` 同步，以真实消耗、入包与地面溢出汇报结果。
- **15C 原生传送能力补全**：直接复用第十二批 [NativeSurvival](../Common/NativeSurvival.cs) 与 [MultiplayerTasks.Survival](../Common/Multiplayer/MultiplayerTasks.Survival.cs)。新增 `On_RemoteClient.CheckSection` 跳过虚拟 AI 空连接槽位、`On_Player.Teleport` 观测真实位移并在传送后清除旧移动与刷新环境感知（`UpdateBiomes` 与局部风险重估）；在 `On_Player.ItemCheck_Inner` 精确对齐单 Tick 时序触发原生 `MagicConch`、`DemonConch`、`Shellphone_Spawn`（`itemTime == useTime / 2`）与 `TeleportationPotion`（`itemTime == 2`，排除末尾重复扣量并在 `IL_Player.ItemCheck_Inner` 保护中途取消不扣药水）。贝壳电话经原生 `Item.ChangeItemType` 切换回家/出生点/海洋/地狱模式；虫洞药水核对同色非零队伍与未收藏药水（临时屏蔽收藏槽确保 `TakeUnityPotion` 不误耗收藏品），调用原生 `Teleport` 并广播 `MessageID.TeleportEntity`。
- **统一自然语言与技能接入**：[MultiplayerTasks.IntentSkills](../Common/Multiplayer/MultiplayerTasks.IntentSkills.cs) 新增 `query_npc_shop`、`buy_from_npc`、`sell_to_npc`、`open_container`、`teleport`，`intent-poll` 实时输出 `npcs`、`coins`、`containers`、`teleports` 事实。私聊/面板对低风险且授权明确的操作（NPC/商店只读查询、对话、明确商品与数量的常规购买、普通木匣/礼物、常规回城/海螺/贝壳电话切换/同队虫洞）直接执行；对出售物品、开启 Boss 宝藏袋、恶魔海螺、贝壳电话地狱模式与传送药水走确认提议。 [定向复验](testing.md#第十五批-npc-商店容器与传送定向复验)

指令来自 `/tpamp`、控制面板或施工魔杖时，先走联机包及 `MultiplayerProbe` 的真人身份检查。模型消息经 `WindowsAgentPipe` 异步入队，实际派发、检查和写入都发生在游戏线程。每个角色更新开始时 `DemoPlayerSystem.PreUpdatePlayers` 清除上帧按键，再按治疗、导航、跳跃、挖掘、攻击的运行状态填入本帧控制。原生 Player 更新消费这些输入。原生钩子记录命中、掉落、入包和用药，后续工作 Tick 依据这些事实推进。服务器另发角色显示快照，客户端镜像没有执行权限。

内置宿主在调用模型前比较 `host-poll` 返回的目标和该目标专属 `status`。目标在接单时保存权威角色槽位和代次，与快照中的 `actor.slot` 和 `actor.generation` 对应。世界、控制者、目标和停止版本仍必须匹配，技能提交时由服务端重新验证。

输入的持续状态由 `DemoPlayerSystem` 持有。同行、自卫、路线和任务执行器可以请求输入，`MultiplayerTasks` 决定当前工作、任务取消和安全让位。装备与背包以权威 Player 为准，世界物品、箱和图格以服务端 Terraria 状态为准。库存、施工和共享访问经各技能的复核及事务入口写入。任务进度、设施记忆、命中记录及客户端显示都是有特定生命周期的观察数据。设施记忆使用前重查世界及站点，箱授权另绑定控制者、角色和箱实例。

### 箱务、施工与指定拾取的公共生命周期

`MultiplayerTasks.WorldWork` 用一个前台槽位承载箱务、施工和指定拾取。接单绑定现有 Goal 和具体订单，校验当前引用、世界、控制者、角色代次及停止版本。三种任务分别有固定总期限。角色失效、超时或替换时释放该槽位。完成时先摘下旧实例，再记录终态和发布回执。过期实例无法再次推进或发布结果。

| 状态 | 进入和退出条件 |
| --- | --- |
| `accepted` | 玩家接单且前置条件成立，尚未推进实际执行。 |
| `running` | 服务器校验授权并开始寻找站位、等待原生冷却或执行。每次推进及提交前重查必要的权限和目标条件。 |
| `paused` | 支持暂停的订单遇近敌、环境危险或用药时由 `SafetyPause` 释放旧路线。危险期间刷新安全窗口。解除后等待 90 tick 且移动、物品动画和冷却均空闲，再复核原任务。总期限持续计时。 |
| `succeeded`、`failed`、`cancelled`、`partial`、`unknown` | 由实际效果、任务失效或异常确定。取消保留已发生的合法变化。未知结果须先核对库存和目标，不自动重放写入。 |

结构化结果包含目标 ID、任务类型、状态、原因码、描述、期限、执行时间和提交证据。`committed` 为 `null` 时效果未确认。箱务证据包含动作、目标和请求号及确认转移数量，沿用数值请求号和自然语言收据。施工证据保留图格变化、耗料、箱索引与掉落，仍由原生操作后核对。自主制作继续通过原有父子契约调用箱务和施工执行器，父任务有固定总期限，局部子步骤按已有规则补足避险时间。

指定拾取绑定地面对象、槽位和物品类型，480 tick 内最多接受三处实质不同的接近目标。遇到迫近敌人仍直接结束，显式重新下令才能再试。危险处理前已经确认的入包优先结算为成功或部分完成，即使取消发生在下一次推进前。原生拾取钩子核对当前权威订单、实际离开地面的数量和背包增量。真人先拾、槽位更换、任务已撤销后的自然入包，都不能替旧任务记数。

#### 施工遭遇两波危险

1. `QueueConstruction` 通过身份和施工前置检查后调用 `StartWorldWork`，新目标替换旧任务并进入 `accepted`。
2. `UpdateOwnershipAndCompanion` 先检查任务身份，再处理治疗和安全条件。发现近敌时 `SafetyPause` 标记 `hostile`、重置施工路线并清除旧移动。满足禁攻、范围和冷却条件时，`MultiplayerCompanion` 使用原生输入自卫。处于暂停的 `AdvanceWorldWork` 只处理失权和到期。
3. 第二波危险更新安全窗口，使用原来同一目标的施工期限。危险消失后，满 90 tick 且无动作占用，才重新寻路和校验图格、材料及授权。原生操作后发布实际结果。期间如果收到停止，新 Tick 只能继续独立自卫，旧施工实例已摘除。

### 模型动作与本地安全输入

`MultiplayerTasks.Behaviors` 使用互斥的粗粒度输入意图。治疗优先。处于暂停的世界工作和采集允许紧急防卫，普通同行仍用既有追随与自卫规则。普通单敌接近时，活跃模型短动作保有有界输入。射弹即将命中或多源夹击危及生命时，可在物品动画与使用时间结束后撤销旧输入并记录 modelActionInterrupted，等待新动作。模型等待阶段允许紧急防卫与避险。防卫拥有射击意图或原生动画、冷却时拒绝模型写动作。授权、禁攻及原生使用条件独立校验，输入归属本身无法授权物资转移或施工。

#### 实时候选行为与执行权

服务端每次桥接更新为权威 AI 观察一次局部 NPC、敌对射弹与环境危险。治疗、采集、施工、箱务和计划使用同一轮危险判断。仲裁和执行器检查生存品、攻击能力、敌怪身份、禁攻、可站位置、原生冷却及正在使用的控制输入。`LocalDecision` 只在通过硬约束的候选中选择，诊断仍可显示被排除的候选和原因。正在使用的消耗品和未完成的原生动画由硬约束保留控制权。

- 主要选择为继续任务、跟随、返回或保持位置。防卫在原地可命中时作为候选，追近受返队成本、距离、净空和路径限制。在远处跟随时，低威胁的可击中目标可以让位给返队需求。迫近且有可用武器的威胁可立即抢占普通行为。
- 跟随、返回、工作暂停和等待模型动作时可以避险。能立即应对单个近敌时优先自卫，射弹或多源夹击可抢占防卫。守位、原地不动和普通停止仍保留各自的移动约束。详见[战斗生存与任务协同](#16de-战斗生存与任务协同)。
- 普通候选在相近效用下保留已有选择。初始参数为 18 tick 保持窗口与 8 分门槛，迫近威胁不受门槛阻塞。距离成本、返队收益与保持参数是待实机校准的策略。旧防御优先选择只作为同一可用候选集上的只读对照。
- 对持续无法处置的环境危险，暂停或等待确认，超过 180 tick 以明确原因结束对应工作。环境危险检测仍由工作与行为层负责。特殊运动只有在所属路线持有输入、满足状态和安全条件时才执行。

当采集子任务遇敌，原路线先被撤下，同一计划与子任务保持身份。可能的自卫、撤步或治疗使用原生输入，期间不为该子任务重复提交。待危险消失，采集与世界工作分别遵循共用安全门槛和自己的恢复校验，复工前仍须满足当前计划与角色授权。玩家取消时输入序列变化且目标失效，安全窗口到期也无法恢复旧工作。

排查时从 [候选评分与持续选择](../Common/Multiplayer/LocalDecision.cs) 核对被允许的候选、得分及对照策略，再从 [行为仲裁](../Common/Multiplayer/MultiplayerTasks.Behaviors.cs) 查实际输入占用和暂停原因，最后到 [跟随及防卫执行器](../Common/MultiplayerCompanion.cs) 与原生钩子核对目标和出招。新增行为应先定义硬约束及实际完成证据，随后以少量可解释的候选规则接入，保留原生碰撞、攻击和物品流程。

#### 模型已接管后等待下一轮

1. 宿主下发合法短移动，服务端激活目标并记录模型确实占用输入。宿主等待这次短动作结束，下一次模型请求在网络线程运行。
2. 限时移动结束后，目标 ID 和宿主租约继续有效。若有迫近敌人，仲裁允许独立防卫，`modelInputActive` 为假，`inputOwner` 显示 `defense`。模型收到的等待状态以自己的动作占用为准。模型收尾的停止只释放自己拥有的输入。
3. 防卫原生动作结束后，同一模型任务可以发出下一条合法动作。玩家的新指令或停止仍可撤销全部旧意图。过期模型输入和回执按原目标与租约拒绝。若治疗中断仍在执行的模型移动，宿主收到 `modelActionInterrupted` 并记录动作受阻，不能把已经走过的一小段当成完成。

## 多人角色与显示

`Commands/MultiplayerProbeCommand.cs` 提供独立 `/tpamp` 命令，经 Mod.HandlePacket 转交 `Common/MultiplayerProbe.cs`。服务器执行生成、限时移动、队伍和清理，每 6 tick 向客户端发送位置、速度、方向、队伍、生命、魔力、手持物、功能装备和物品动画。客户端据此创建显示镜像。虚拟槽位走专用服务器清理保护，发往该空连接槽位的原生聊天消息被过滤。IL 分支按运行时 ILLabel 处理，模式变化则拒绝加载，需核对 tML 版本。

客户端平滑播放时保留参与采样的原始位置。按安装版游戏的实心图格和坡面坐标探查显示镜像，插值或短时预测与实心地形重叠时，优先保留平滑的横向位移并使用采样端点的较高位置，必要时回到有效端点。绘制偏移会导致重叠时清除本帧镜像的偏移。此检查只应用于客户端存活镜像。

采矿编辑已结束但原生挥镐尚未结束时，当前持有的同一把非引导镐可以继续提供剩余挥动姿势。采矿输入和世界编辑授权仍在编辑结束时释放。客户端在收到无挥动姿势的快照，或本地计时耗尽时，清除旧的挥动旋转与物品位置，再交给游戏的原生持物和角色帧处理。

虚拟 AI 由服务器直接更新，客户端依据镜像绘制。多人展现和扩展连接的验收状态见 [集中清单](acceptance-checklist.md)。

## 基座与职责

C# 12／.NET 8 模组负责角色、原生连续控制和内置模型宿主。开发用 Python 宿主仍可走旧模型协议。global.json 指定兼容的 .NET 8 SDK 选择规则，本地配置为 `.local/tModLoader`。默认测试辅助为 Cheat Sheet 和 HERO's Mod。

### 模块职责与扩展入口

| 领域与主要模块 | 状态所有者与实际入口 | 扩展边界 |
| --- | --- | --- |
| 角色与原生控制 · [DemoPlayerSystem](../Common/DemoPlayerSystem.cs)、[NativePlayerInteractions](../Common/NativePlayerInteractions.cs) | 前者持有 AI 槽位、角色代次、输入意图与序列。原生 Player 持有角色事实。`Spawn`、`RequestStop`、`PreUpdatePlayers` 接受生命周期或输入意图。原生钩子处理受限的归属适配。 | 新原生动作接入角色输入和权威检查。共享引擎字段只在必要的原生调用窗口内适配与恢复。 |
| 移动与导航 · [GroundNavigation](../Common/GroundNavigation.cs)、[TerrainRoute](../Common/TerrainRoute.cs) | 前者管理横向目标、边界、制动估算及进度。后者持有局部路线步骤和输入序列，`Advance` 通过 `DemoPlayerSystem` 调用已有输入。 | 扩展地形或运动边，在同一处检查可达性、实际落点和有界失败。 |
| 环境感知 · [LocalTerrain](../Common/LocalTerrain.cs)、[MultiplayerCompanion](../Common/MultiplayerCompanion.cs) | 地形查询读取实时图格和原生碰撞，`Observe` 产出局部视图。每轮桥接更新的危险判断由 `MultiplayerTasks.Behaviors` 持有，资源及设施仍由对应领域查询。 | 在相关层增加有界观察，注明对象与时效。目标引用用于重查，提交仍需实时对象。 |
| 本地决策 · [LocalDecision](../Common/Multiplayer/LocalDecision.cs) | `Choose` 比较仲裁层传入的候选，持有当前选择、保持窗口和诊断。 | 新候选先由执行器判断实际能力及合法性。评分只决定选择。 |
| 行为仲裁 · [MultiplayerTasks.Behaviors](../Common/Multiplayer/MultiplayerTasks.Behaviors.cs)、[MultiplayerCompanion](../Common/MultiplayerCompanion.cs) | 前者处理 `ArbitrateCompanion` 与工作暂停窗口，后者持有同行、防卫和撤步执行状态。实际输入由 `DemoPlayerSystem` 写入。 | 新抢占或恢复接现有输入序列、原生冷却和有效任务检查。 |
| 任务管理 · [MultiplayerTasks](../Common/Multiplayer/MultiplayerTasks.cs)、[WorldWorkOrder](../Common/Multiplayer/WorldWorkOrder.cs)、[WorldWork](../Common/Multiplayer/MultiplayerTasks.WorldWork.cs) | `QueueGoal`、`StopGoal` 和 `Advance` 负责前台与候选目标、身份及取消。共用工作槽推进箱务、施工、拾取。采集、战斗和组合制作保留领域状态与终态。 | 复用接管、父子绑定、取消和完成回调。订单终态按实例结算一次。 |
| 技能体系 · [MultiplayerTasks.Skills](../Common/Multiplayer/MultiplayerTasks.Skills.cs)、[PickupSkill](../Common/Multiplayer/MultiplayerTasks.PickupSkill.cs) | 服务端目录持有参数、读写模式、权限和执行绑定。`DispatchSkill` 处理发现和调用，领域任务或事务提供结果。 | 同一能力先共享本地执行器，再决定是否注册成已授权的模型技能。 |
| 计划管理 · [MultiplayerTasks.Plans](../Common/Multiplayer/MultiplayerTasks.Plans.cs) | 目标附带的 `PlanRun` 持有授权、版本、步骤、累计预算、绝对期限和收据。`DispatchPlan` 校验提交，`AdvancePlan` 调用既有技能的领域执行器。 | 新步骤需定义可继承权限、预算、实际证据与可重规划失败，受现有版本与寿命保护。 |
| 战斗 · [LocalCombat](../Common/LocalCombat.cs)、[NativeCombat](../Common/NativeCombat.cs)、[CombatHitProbe](../Common/CombatHitProbe.cs) | 明确战斗任务持有站位、武器、攻击序号和命中进度，同行自卫另在 `MultiplayerCompanion` 管理。两者共享武器能力、瞄准及原生输入。 | 复用 `LocalCombat.Advance`、受限防卫执行及原生攻击，保留目标实例和攻击归因。 |
| 生存 · [MultiplayerTasks.Survival](../Common/Multiplayer/MultiplayerTasks.Survival.cs)、[NativeSurvival](../Common/NativeSurvival.cs)、[SurvivalEquipment](../Common/SurvivalEquipment.cs) | 调度层持有用药、还槽、装备确认和检查时机。生命、Buff、装备与物品由原生 Player 持有。 | 新生存行为复用用药授权与原生冷却、装备检查及安全让位。 |
| 资源采集 · [WoodCollection](../Common/WoodCollection.cs)、[SurfaceMining](../Common/SurfaceMining.cs)、[NativeMining](../Common/NativeMining.cs) | `BeginCollection` 绑定目标或父任务。采集器持有区域、目标、期限、掉落归因和实收，`NativeMining` 持有工具输入与原生出招边界。 | 扩展候选规则、工具或资源证据，共用导航与掉落、混堆和入包核算。 |
| 库存与拾取 · [MultiplayerInventory](../Common/MultiplayerInventory.cs)、[MultiplayerPickup](../Common/MultiplayerPickup.cs)、[NativePlayerInteractions](../Common/NativePlayerInteractions.cs) | 背包及地面物品以原生对象为准。库存入口处理交付。指定拾取从 `StartPickup` 绑定对象，原生拾取回调确认增量。 | 区分物品丢出、实际入包和任务归因。共享现有槽位保护与结果确认。 |
| 制作 · [RegisteredRecipes](../Common/Crafting/RegisteredRecipes.cs)、[CraftPlan](../Common/Crafting/CraftPlan.cs)、[AutonomousCraft](../Common/Crafting/AutonomousCraft.cs)、[CraftAndEquip](../Common/Crafting/CraftAndEquip.cs) | 原生注册表和实时制作站、库存是事实来源。`TryCraft` 规划并提交库存事务，组合执行器持有材料缺口、子步骤和成品身份。 | 扩展受支持配方和组合步骤，所有来源共用提交前的材料、站点和成品验证。 |
| 世界交互 · [WorldChest](../Common/WorldChest.cs)、[ChestOrder](../Common/ChestOrder.cs)、[SharedChest](../Common/Crafting/SharedChest.cs)、[Construction](../Common/Construction/) | 箱子、门和图格使用世界实时对象。箱事务走 `WorldChest.Transfer`，施工走 `ConstructionOrder` 和 `WorldConstruction`，共享许可维护对象和消耗额度。 | 新动作复用站位、占用与范围确认、原生调用和变更证据。箱内容观察不能代替真实授权。 |
| 世界记忆 · [FacilityMemory](../Common/FacilityMemory.cs) | 持有已观察的设施位置、时间和受限库存快照。当前观察来自受限扫描，使用前复核世界及相应设施。 | 新记忆注明范围、时效与失效规则，和实际库存、权限分开。现有记忆重点是设施。 |
| Agent 宿主 · [BuiltInAgent](../Common/BuiltInAgent/)、[agent/run.py](../agent/run.py)、[提示词](../agent/prompts/) | 默认由 C# 内置异步运行时（`BuiltInAgentSystem` + 纯逻辑 `BuiltInAgentCore` / `LlmClient` / `LlmConfig`）在后台线程直连 OpenAI 兼容接口，经进程内线程安全队列接入 `MultiplayerAgentBridge.ProcessRequest`；保留外部 Python 宿主供开发测试。私有 `llm.json` 仅存服务端本机，不随联机同步。 | 后台线程严禁触碰游戏对象；所有权限、租约、停止版本与写入仍由服务端游戏线程校验。Prompt 支持 `TPA/prompts/*.md` 免编译热覆写，默认随 `.tmod` 打包。 |
| 通信与显示 · [WindowsAgentPipe](../Common/Multiplayer/WindowsAgentPipe.cs)、[MultiplayerAgentBridge](../Common/Multiplayer/MultiplayerAgentBridge.cs)、[AgentHostLease](../Common/Multiplayer/AgentHostLease.cs)、[MultiplayerProbe](../Common/MultiplayerProbe.cs)、[DisplaySync](../Common/DisplaySync.cs)、[AmbientReactions](../Common/AmbientReactions.cs)、[CompanionSpeech](../Common/CompanionSpeech.cs)、[MultiplayerControlPanel](../Common/MultiplayerControlPanel.cs) | 管道持有同用户传输队列，桥在游戏线程派发。租约持有宿主代次。多人探针持有真人 Player／Socket 绑定及联机消息，客户端持有显示镜像、头顶气泡与有界对话记录。环境反应由服务端只读观测并按冷却发往控制者；面板和施工魔杖通过已有包进入。 | 新协议复用作用域、超时与真实身份校验。UI、气泡与环境反应只呈现只读观察和结果，不取得世界写权限。 |
| 持久化 · [MultiplayerProfile](../Common/MultiplayerProfile.cs)、[WorldSession](../Common/WorldSession.cs) | 档案维护世界 GUID、保存修订、角色数据和持久设施记录。`SaveWorldData`、`LoadWorldData` 管理检查点。运行时世界会话另持有会话身份。 | 扩展格式时验证版本兼容、错配拒绝及配对存档恢复。会话内执行权不续存。 |
| 测试与诊断 · [tools](../tools/)、[scripts](../scripts/)、[MultiplayerGoalAcceptance](../Common/MultiplayerGoalAcceptance.cs) | 离线夹具、开发模式换令验收、隔离存档及按需诊断各自产出证据。正式客户端还使用原生游戏状态和镜像。 | 复用现有测试入口和诊断开关。开发指令保留服务端模式门槛，避免正式场景意外使用。 |

### 四个扩展示例

1. **抓钩运动。** 先核实安装版本对权威虚拟 Player 的抓钩注册、原生按键、射弹归属、留钩和释放。必要适配放在角色／原生输入层。把锚点与可达性加入 `TerrainRoute` 的动作选择，复用 `LocalTerrain` 的观察及既有序列、超时与失败路径。先验收无钩、无锚点、失权、换令释放和原生位移。保留跟随、战斗和探索共同使用该运动能力的路径。
2. **一种新资源采集技能。** 先从 `SurfaceMining`、`WoodCollection` 和 `NativeMining` 判断目标识别、注册掉落与原生工具输入是否可扩展。同类任务继续从 `BeginCollection` 接单，使用区域、工具、权限及实收证据。原生机制确实不同的资源可有独立执行器，仍须复用父子取消、危险让位和入包归因。向宿主开放前先让服务端技能入口验证资源类型、预算和作用范围。
3. **主动退避。** 先拓展 `MultiplayerCompanion.ConsiderRetreat` 和现有地面执行器，候选由 `MultiplayerTasks.Behaviors` 提交给 `LocalDecision`。检查原生运动能力、路线、守位／禁攻约束、危险和当前输入所有权。用实际落点及安全窗口确认结果，原步骤合法时才恢复。验证无可达退路、连续威胁、治疗占用和换令，旧退避不得清除新路线。当前通过 CombatRisk 提供站位和原地跳跃候选。
4. **材料准备与建筑施工计划。** 先使用现有库存、配方、设施观察和采集步骤确定缺口。当前 `PlanRun` 只支持有界木材补给及普通木材单材料装备制作。未来应另行定义经真人授权的施工区域、图格对象、材料与预算，复用 `ConstructionOrder`、`WorldConstruction`、`WorldWorkOrder` 和步骤回执。先验证缺料、越界、重复提交、取消后已落地的图格及材料仍可对账，再开放给模型。模型只提交授权步骤，服务端保有原生写入。

## 角色与更新

spawn在真人附近查找无实心碰撞位置，创建有独立生命／背包的Player并放入空闲槽位，保存槽位原对象。除生成／原生重生外不直接设置位置；引擎负责更新和绘制，不再调用第二次Player.Update，不切换Main.myPlayer。

PreUpdatePlayers先清除旧输入，再施加本次移动、跳跃、向下或物品使用意图。时长按60ticks/模拟秒换算，暂停不消耗模拟时间。普通手动新动作替换旧动作；普通jump保留水平移动，方向jump组合移动与跳跃。

低矮障碍检查上移1–5格的空间并自动施加跳跃；持续无进展时最多两次恢复跳跃，仍失败给明确blockedReason。原生重力／碰撞决定实际能否通过，不保证高墙、低顶、平台和洞穴通行。

停止清除旧任务输入并保留原生惯性及独立自卫。多人移除角色前捕获档案，世界保存写入 `.twld`。旧目标和运行时令牌随退出清除。软核死亡后原生倒计时重生，保留背包。档案保存剩余重生 tick 和最近自制装备所在槽，旧档缺少这些字段时按存活且无制作标记读取。单人手动演示角色随世界退出清理。

## 原生水平接近与活动边界

`GroundNavigation` 控制水平世界像素 X，误差 8 像素内、落地且低速才确认到达，按当前速度和原生减速提前释放方向。单人 `goto/home` 默认最多 10 秒。多人局部路线把水平导航与原生跳跃和平台下穿组合起来，复查实际落点。导航序号区分到达、受阻、超时和取消。

真人在同一高度的平地持续走远时，跟随每帧更新路点和真人水平速度。方向键按相对接近速度和原生减速决定，队形距离预留真人突然停下时所需的刹停空间。真人停步或离开可直行地面后，返回普通水平导航。

### 原生移动与局部寻路

- `DemoPlayerSystem.CaptureJumpMovement` 在权威 AI 原生起跳逻辑之前记录 `NativeMotion`。安装版 Terraria 1.4.4.9／tModLoader 2026.10.3.1 的 `Player.Update` 已在此之前应用装备和效果。取样随角色代次切换、超过一 Tick、液体、坐骑、重力方向或缓落标志变化而失效。当前脚底、实际速度、方向、着地及坠落保护始终从当前权威角色读取。样本和原生实时属性都在游戏线程使用。
- `TerrainRoute` 在平地、对齐平台及已知竖井保留直达快路。其他情形按 [统一运动图与动态搜索区域](#第-82-批动态搜索区域与连续空中状态) 增量规划。原生 `StepUp` 和 16×8 像素站位采样继续沿用。
- 普通跳跃按原生跳速、持键上限、重力及抬键后惯性计算上升量。横向候选结合实际初速、加速度、速度上限和方向，选满足上升余量且下落前能到达目标的最短持键时长。在最远可达边缘保留最大持键作为余量。更后面的虚拟站位从静止估计，身体净空用分段扫掠近似。横向控制继续用 `GroundNavigation` 的误差和原生减速判断刹车，实际起跳、碰撞及落地均取服务端人体证据。采样缺失或预测超出支持环境时，保守回退到短跳候选范围。
- 近距离从高平台到低平台时，路线优先用既有水平转向与刹车规则和原生图格碰撞，估算同步横移和下落能否落在与目标相连的平台上。这个试探使用最近的干燥运动采样，限 96 像素水平距离、48 像素落差和 96 次碰撞推进，沿用液体、下落风险和实际落点检查。
- 路线行走使用 `MoveTo` 的路线模式，避免底层自动跳与计划中的下一条边争用输入。平地追速、直接左右移动和其他原水平调用可沿用有界的障碍恢复。行走卡住或落错位置时，从实际状态有界重规划。换令和停止通过现有输入序列失效旧步骤。旧动作不会停掉较新的有效输入。开启 `TPA_MP_TIMING` 时记录搜索次数和最慢局部搜索耗时。
- `TerrainRoute.Modes` 为同一条路线提供绳索、额外跳跃、抓钩、飞行和普通水体候选。站位、地形探查及普通步行仍用原有模块。特殊步骤由路线保存目标和进度，`DemoPlayerSystem` 在当 Tick 消费输入。主动取消、抢占和换令沿用输入序列。原生 Player 决定实际卷入绳索、额外跳跃的消耗、抓钩状态、飞行资源与碰撞。输入层继续核对活动边界。

#### 第八批多运动模式

| 动作 | 条件与完成证据 |
| --- | --- |
| 绳索 | 使用原生 `WorldGen.IsRope`，按安装版 `FindPulley` 的头部采样位置查邻近绳索柱。先沿可走地面接近，再用 Up/Down 进入并沿柱运行。到高程后横向退出，后续路线重新查落脚。纵向规划分为局部段，卡顿、绳索失效、离开路线后分别处理。 |
| 额外跳跃 | 读取 `ExtraJumpLoader.OrderedJumps`、实例 `Available` 和原生开始条件。规划按当前普通跳跃样本和额外跳跃持续倍率估高度。空中先释放 Jump，再于可用状态下重新按下，由原生 `ProcessJumps` 消耗。着地恢复由 Terraria 处理。 |
| 抓钩 | 以原生快捷抓钩选择装备或背包物品。当前核对了普通 Grappling Hook 射弹的原生 300 像素行程。只选有视线、可拉向已知落点且留有脱钩净空的实心锚点。飞行中的钩撞到其他物体时会复核实际锚点。安装版 `QuickGrapple` 和 `AI_007_GrapplingHooks` 的本地身份比较仅对当前 AI 路线动作及对应射弹适配。原生处理读取本次路线瞄点，真人鼠标和 `Main.myPlayer` 仍归各自原有流程。完成以原生抓附、牵引与释放后的落地判断。 |
| 深井 | 沿列分 Tick 探查，保留扫描位置，站位或目标变化时重查。优先寻找可安全着陆的替代动作。已知的干燥落点可使用防摔属性或在接近落点时触发可用的原生额外跳跃。显式口令「跟随我，允许摔伤」将风险许可限定在本次真人跟随，普通跟随及模型任务使用默认策略。伤害与死亡仍由 Terraria 结算。 |
| 推进和普通水体 | 飞行候选读取实际剩余 `wingTime`、`rocketTime`，按原生火箭周期和当前速度估算可用行程。飞行或滑翔由原生 Jump 与方向控制；资源耗尽后继续观测实际落点。普通水体提供局部水平、上浮和下潜按键，是否可主动上浮取决于原生能力和所处状态。岩浆、蜂蜜、微光、坐骑及倒置重力保留明确的不可用结果。 |

普通水体候选按原生 `WetCollision` 查询角色碰撞盒，保留查询前的蜂蜜和微光全局标记。无脚蹼时，路线仅在实际有水底支撑、测得湿身跳跃能力且干岸落点合法的条件下，为短距离浅水出岸准备一次原生起跳。后续由原生速度和落地决定是否到达；自由上浮仍要求原生游泳能力，停止与换令继续撤销该路线输入。 [Terraria 原生游泳规则](https://terraria.wiki.gg/wiki/Swimming)

路线仍限于局部站位网格及有限运动候选。飞行和游泳对精确出水、窄道转向和横向距离的预测是近似；绳索交叉、斜向复杂锚点及其他抓钩未取得同等证据。新动作应沿现有输入和路线边扩展，并以安装版原生状态证明成功。 [运动基座审查](movement-navigation-review.md) · [第八批验收](testing.md#第八批多运动模式定向验收)

#### 第 8.1 批统一局部运动图

以下为第 8.1 批交付时的设计基线。区域预算、进展计时与连续空中动作以第 8.2 批为准。

| 方案 | 评估与取舍 |
| --- | --- |
| 增量 BFS | 可以保留旧队列并跨 Tick 运行，但步行一格、攀绳一段和抓钩一次会被视为等价扩展。 |
| 有代价 A* | 可以对预计时间、风险、资源及落点稳定性排序。本批用估价排序的增量搜索，并轮转长候选枚举。经过检验的完整路线可提前交付，允许采用较早发现的可行路线。 |
| 预构建局部运动图 | 能复用静态平台连通性；地形、液体和角色能力变化时需要维护图的失效范围。现行图按需生成，状态只服务当前任务。 |
| 逐帧有限状态搜索 | 可描述任意空中衔接，细分速度、冷却和资源会显著增加状态量。本批只保留有明确运动语义的接点，整段空中运动由原生执行。 |

- 搜索节点以脚底坐标与接触状态区分地面、绳索、普通水体和真实空中起点。根节点使用实际横向初速，后续地面边从静止估计。Walk、Jump、Drop、Fall、Rope、ExtraJump、Grapple、Flight、Swim 共同进入开放队列。绳索边可继续攀爬或脱离到相邻可落脚处，水体边可从岸进入、在水中推进和回岸。抓钩把发射、牵引、解钩和落地作为一条边。额外跳跃将普通起跳和原生再跳封装为同一条落地边；飞行边含起跳、资源驱动的推进以及支持时的滑翔。
- 跳跃次数与推进余量取自版本对应的原生角色状态。额外跳跃、抓钩和飞行通过整条边封装期间的空中动作，可以接续使用这些资源的节点是预计落地站位。只有执行达到站位并复查原生可用量后，才容许开始下一条边。已挂绳、在水中和无支撑的空中根节点沿相应的进入、退出或接触条件推进。进出水仍依赖实际原生湿润状态，精确入水和窄岸离水需后续实机确认。
- 上下 384、左右 256 像素的窗口按当前脚底建立。按估计动作时间及风险排序，额外动作和以预计摔伤为代价的授权边具有更高开销。搜索保留优先队列、每个接点的最小已知成本、父边、候选迭代位置和边界前缀。每次推进最多 192 个工作步，探测批次和锚点枚举也消耗步数，同时按 0.75 毫秒软切片让出游戏线程。原生单次调用和运行时调度可能超过软上限。局部搜索总限额是 48,000 工作步、640 个接点标签和 180 Tick，路线总限额为 3,600 Tick 或 256 个动作，领域任务自己的原有期限仍优先。
- 外部目标超出窗口时可从有方向性的边界执行分段前缀，并记录已经执行过的边界。窗口内允许先折返或绕行，搜索优先级使用估价，保留与目标距离暂时增大的候选。完整、部分计划分别在快照 `route.plan` 记录为 `complete`、`partial`。切片暂停保持公共调用的 `Moving` 并记录 `planning`，包括竖井及已选下穿的续探。终态分别用 `no_local_path`、`local_search_window`、`local_search_budget`、`route_time_limit`、`motion_capability_insufficient` 和 `fall_damage_risk`。能力不足和风险仅在有对应地形及候选证据时归因。
- 搜索归当前任务的 `TerrainRoute` 所有。小幅移动目标沿用开放集，偏移较大、起点位置或水平速度变化、装备或资源变化会重建局部搜索。局部图按切片复读图格状态，执行下一步前重新检验当前脚底、可达性、锚点、运动资源及范围。已开始的边持续核对接触、进度和真实落点。在大幅目标变化时优先完成已投入的空中动作，再从实际落点修正旧前缀。计划与输入分别受角色代次、停止版本和输入序号控制。
- 跟随、返回、战斗接近及防卫退避、拾取、木材采集、箱务、施工、组合制作和自主制作工作台接近沿用各自已有的路线实例。规划等待走原有推进分支，未获得移动输入，也未提交拾取、施工、物品或配方事务。主动停止、换令、死亡、世界卸载、治疗及独立自卫沿现有任务仲裁处理。

窗口取样可能遗漏不在网格上的落点，图格变化的扫描有延迟。规划发现的边仍是预测，特殊地形、长距离折返和首个局部窗口内无接续前缀的目标可报告有界失败。 [验证记录](validation.md#2026-12-19-第-81-批统一寻路离线回归)

#### 第 8.2 批动态搜索区域与连续空中状态

- 初始区域沿用左右 256 像素、上下 384 像素。到达区域边缘的地面、水体或绳索节点会登记可拓展方向。搜索暂时耗尽，或达到短暂的扩区间隔时，已有边界证据可触发对应方向的扩区。每次水平增加 128 像素、垂直增加 192 像素，最多扩区六次。开放队列、接触缓存、最小已知代价和父边继续使用。已检查边界节点可以恢复枚举新条带，两区共有的候选仍使用已保存结果。目标在初始区域内时也能扩大搜索。
- 目标方向仍影响扩展优先级。可执行前缀需要真实可站或可保持接触的边界，以及可继续通行的短段证据。跨高度但尚处初始垂直范围的目标先探索错层绕行，再接受前缀。已执行前缀按 64 像素区块记访问，允许回访并降低重复区块的优先级。区域回访有上限，长时间重复路线报明确失败；局部图内可以在任意方向上连接已知分支。规划总量有上限，特别长的死胡同和全局搜索仍可能失败。
- 站立、普通水体和绳索继续使用稳定接点。空中及抓附节点还带水平和垂直速度分档、当前可用额外跳跃数、推进余量与钩锚。普通起跳保留资源，空中额外跳跃边依赖当前状态的剩余量并扣减一次，抓钩边携带该时刻的余量。整段飞行和旧落地边仍按第八批规则执行。预测的地面接触是重新核对恢复条件的检查点，实际恢复来自 Terraria。架构不会在虚拟空中节点刷新跳跃或推进资源。
- 普通起跳到空中检查点、发钩并确认原生抓附、解钩后落地是图中的独立边。普通抓钩还能从满足瞄准与落点条件的真实下落状态发射；当前额外跳跃中间边用于可确认的下落起点，可提供后续空中发钩候选。发钩复用原版选择与射弹，安装版 `GrappleMovement` 决定牵引。解钩以实际钩点、身体净空、落点和风险策略为前置条件，只有原生接触目标站位才报告到达。预测有偏差时从当前事实重规划。旧的地面直达抓钩路线仍适用。
- 搜索在游戏线程每次推进最多 192 个工作步，并以 0.75 毫秒作为软切片预算。地形监视、候选、长下落分段和逐锚检查均有独立的有界工作量。一次规划最多 72,000 工作步、1,024 个唯一标签和 180 Tick。扩过区域的规划最多 360 Tick，总量和内存约束继续有效。阶段动作沿用水平导航、原生接触、落点核对和各动作超时。一次更新中的原生碰撞调用及运行时调度可能超过软预算。
- 持续跟随保留同一个 `TerrainRoute`，按已实际走过的格和完成的区段持续推进。连续 900 次活跃更新没有进入新的有效 16 像素单元时结束。重建开放集、目标抖动和最近位置往返均不续期。记忆有界，保留最近 256 个位置单元和 64 个区段；复杂大环仍依赖局部预算与领域期限。返回、战斗、拾取、采集、箱务、施工和制作沿用原有停止条件、授权及领域期限，搜索等待继续返回推进中。换令、治疗、自卫、死亡与世界切换仍走现有仲裁和输入序号。

路线快照用 `route.status=planning` 表示切片等待，`route.plan` 在产出后区分 `complete`、`partial`。无路、窗口和搜索预算分别记录 `no_local_path`、`local_search_window`、`local_search_budget`。连续无进展和反复返回旧区段分别记录 `route_no_progress` 和 `route_repeated_region`。空中预测以有限的检查点和近似碰撞判断为基础。连续推进与额外跳跃的任意组合、绳索离开后的额外跳跃链以及复杂锚点仍需独立设计和验证。 [第 8.2 批验证](validation.md#第-82-批动态搜索与连续空中运动离线回归)

##
## 第十批原生基础资源采集

- 真人采集仍通过 `QueueGoal → BeginCollection → WoodCollection`。`SurfaceMining` 记录接单坐标、资源、数量、方向、可选矩形、下挖深度和明确的开路额度。模型 `collect-wood` 和制作子任务继续使用已有普通木材授权、停止版本、回执和预算。矩形和开路只来自明确的真人采集指令。
- `ResourceTiles` 用原生树底、树种与栽培帧筛选普通、雪地、丛林及棕榈树，并识别成熟或正在开花的药草、蘑菇和原生仙人掌。矿物采用原生矿石集合、注册掉落、有限的自然方块类别及原有的 ModTile 掉落接口。候选只用于选点，真正产出取自原生图格破坏。副产物、自然超额和已经入包的资源按原规则保留。数量仍按源坐标、掉落实例、混堆下界、余堆与实际库存变化确认。
- `NativeMining` 识别有实际镐力或斧力的挥动、原生钻头、链锯和复合工具。选工具优先考虑当前原生触距及能否造成挖掘进度，再比较工具作用与时间。硬度资格检查对已批准的原版自然目标复用 `GetPickaxeDamage`，原生 `ItemCheck_UseMiningTools` 使用实际冷却、`pickSpeed`、tModLoader 钩子和 `PickTile` 产生破坏与掉落。原生工具射弹使用独立的当前工具、角色和坐标许可，在开关作用域内复用 `ItemCheck_Shoot`，不会获得战斗射弹命中归因。取消或节点完成时回收已登记的工具射弹。适配对照 tModLoader 2026.10.3.1／Terraria 1.4.4.9。
- 地下作业以接单点为锚，各轴最多 24 格，保持既有向下窄列和层数行为。矿脉优先续采相邻、露面且可达的资源。工具站位按目标周围多高度试探，先查可站立与视线，经 `TerrainRoute` 接近，在实际开工时复核角色和工具触距。伐木、挖掘和追拾共用路线层，追拾沿用指定掉落物的落脚点查询。路径失败、有危险或站位变化时按旧任务生命周期重新检查。任务预算与地理范围和世界海拔无关。
- `，允许开路1块` 至 `，允许开路4块` 只许可移除明确资源一格相邻且已有露面的简单遮盖层。通常要求天然背景墙；无背景墙时，只允许移除矿石正上方、顶部没有图格的完整裸露泥土。每次原生开工预留一个额度，停止或复工不补回。带线路、机关、油漆、液体、住房墙、设施、承重风险或可能掉下沙块的点排除。开工和持续挥镐前核对 AI 与活跃玩家脚下的支撑。开路方块不会成为矿物收据，施工、战斗、跟随、拾取和自动制作没有继承该额度。原生图格缺少完整的玩家放置历史，保护依赖现有材料、图格状态与邻接条件。
- `CritterCapture` 是已有 `WorldWorkOrder` 上的原生捕捉任务。接单从 AI 周围 24 格内选最近的合法个体，目标移动有额外 2 格余量，沿用订单期限。普通「兔子」和「兔兔」匹配原生捕捉结果为普通兔兔的原版个体，特殊品种仍可按原生名称或类型明确指定。目标绑定 NPC 实例及出生标记，使用实际捕虫网和原生挥网、`NPC.CheckCatchNPC`、`NPC.CatchNPC`。只在原生捕捉调用中认可带匹配 `EntitySource_Caught` 的产物，并由既有 `MultiplayerPickup` 确认入包。雕像产物、特殊转化和需要防熔岩网的生物暂不纳入代表性范围。接受目标时记录类型、掉落物和距离；找不到匹配项与找到但不可捕捉分别回报。

基础钓鱼另有多个本地所有者阶段。安装程序集的 `AI_061_FishingBobber` 对浮漂、咬钩与收线分别门控，`FishingCheck` 会处理渔获和可能的敌怪，`GiveItemToPlayer` 则直接调用原生入包。后续需要绑定浮漂及出入账、验证饵料和收线分支，并验证停止期间的浮漂回收。复杂隧道、大型洞穴施工和自动农场也保留在后续阶段。

## 18A 特殊移动能力与多运动模式统一寻路

依据本机 Terraria 1.4.4.9 / tModLoader 2026.10.3.1 的 IL（`Player.DashMovement`、`Player.GrappleMovement`、`Player.LaunchMinecartHook`、`Minecart.GetOnTrack` / `TrackCollision`、`Mount.Initialize` / `RunSpeed` / `DoesHoverIgnoresFatigue`）。所有新增能力均融入既有 `NativeMotion`、`LocalTerrain`、`TerrainRoute`、`DemoPlayerSystem` 与 `CombatRisk`，不另建独立寻路或假物理系统。

- **原生冲刺（[NativeDash](../Common/NativeDash.cs)）**：挂载 `On_Player.DashMovement`，按 `(ActorGeneration, dashType, EquipKey, SpeedKey)` 采样单次冲刺的真实峰值速度、主动冲刺帧数、冷却帧数、主动段位移与完整滑行位移，换装或跑速/减速参数变化时自动失效旧采样。通过 `EvaluateCapability` 分离物理能力（`EstimatedReach`，已采样按实测无固定上限、未采样按实时跑速/减速运动学估算并标明 `UnsampledEstimate`）、安全检测范围（`SafetyCorridorReach`，覆盖完整实测位移加安全余量或未采样保守包络）与寻路每帧预算（[TerrainRoute.Search](../Common/TerrainRoute.Search.cs) 的 `SliceWork`/`TotalWork`/分块 128px 通道扫查与比例候选生成）。通过 `DemoPlayerSystem.TryStartDash` 在 `PreUpdatePlayers` 注入 3-tick 原生双击方向键序列（`doubleTapCardinalTimer` 路径），从不直接改写 `player.position`；卸下饰品后 `dashType` 归零立即失能。接触伤害冲刺（克苏鲁护盾 `dashType=2`、日耀甲 `dashType=3`）执行覆盖全安全范围的走廊敌怪、障碍、落点与过冲检测，在 15.2P 后勤助手模式或禁攻状态下禁止朝敌怪方向冲刺；对无法确认机制的第三方自定义 `dashType` 或未覆盖完整范围的扫描显式输出 `UnverifiedMod`/`UncertainMechanism`/`UncertainUnverifiedRange`，绝不默认安全；[CombatRisk](../Common/CombatRisk.cs) 使用真实冲刺能力与安全评估计算弹幕闪避。
- **原生矿车与轨道移动（[NativeMinecart](../Common/NativeMinecart.cs)、[NativeGrapple](../Common/NativeGrapple.cs)）**：挂载 `IL_Player.GrappleMovement`（并扩展 `NativeGrapple` 接受 `ProjectileID.TrackHook (403)`），使权威 AI 调用原生 `Player.LaunchMinecartHook` 发射 403 轨道钩后，按真实 `Minecart.GetOnTrack` → `Mount.SetMount` 上车，并同步射弹。空 `miscEquips[2]` 时对齐原版默认 `MountID.MinecartWood`（`13`，并校验 `expertOnly`/`masterOnly`），速度与加速度读取 `Mount.mounts[cartType]` 与 `Player.UsingSuperCart`（`unlockedSuperCart && enabledSuperCart`），从真实 `TileID.MinecartTrack` 帧数据（`TileFrameX`/`TileFrameY`、末端缓冲器、坡道、岔路与净空）追踪拓扑与合法上下车点；`TerrainRoute` 扩展 `Contact.Track` 及 `Motion.MinecartBoard` / `MinecartRide` / `MinecartDismount`，在存在可行轨道时将矿车路线纳入统一寻路候选，到站调用原生 `mount.Dismount(actor)` 切回步行；后勤/禁攻模式下对轨道前方敌怪执行安全检测与减速/下车。暂不覆盖复杂接线轨道机关（压力板/变速轨联动机关）。
- **绳索攀爬与垂直寻路（[TerrainRoute.Modes](../Common/TerrainRoute.Modes.cs)）**：在原有 `Motion.Rope` 基础上扩大合法接触搜寻范围（`±3` 格），补齐沿崖边下方直接下抓竖井绳索与跳抓上方 1 格悬垂绳索的连接，允许经由现有跨窗口续搜沿长绳索竖井持续移动，仍严格依赖真实 `Main.tileRope` 图格与原生 `controlUp`/`controlDown`/`pulley` 状态。
- **飞行、火箭推进与飞行/普通坐骑（[NativeMotion](../Common/NativeMotion.cs)、[SurvivalEquipment](../Common/SurvivalEquipment.cs)、[LocalTerrain](../Common/LocalTerrain.cs)）**：移除 `NativeMotion.PropulsionTicks` 原本 240 tick 的人为上限，改为按实际 `wingTime`/`rocketTime` 计量；新增 `HasInfiniteFlight`（翱翔徽章 `empressBrooch` 及 `Mount.DoesHoverIgnoresFatigue` 无限悬停坐骑）、`CanFlyMount`、`CanHoverMount` 与 `CanBrakeFallInAir`。扩展 `SurvivalEquipment.Rideable` 支持全量原版与 `ModMount` 非矿车坐骑（含 UFO、女巫扫帚、蜂坐骑等），同时保持 `LocalTerrain.UnsupportedGroundMovement` 对普通纯地面检核的既有返回契约；`TerrainRoute` 新增 `Motion.MountMove`、补齐火箭靴松键续推（`rocketRelease`）与翅膀滑翔/缓降着陆制动（`BrakeBeforeLanding`）。
- **输入仲裁与停止清理**：[DemoPlayerSystem](../Common/DemoPlayerSystem.cs) 将 `dash`、`minecartTrack`、`dismountCart` 纳入统一 `routedInput` 与 `ClearMovementIntent`，确保停止、换令、死亡、失权或装备变化时立即撤销残余冲刺与矿车输入；[MultiplayerCompanion](../Common/MultiplayerCompanion.cs) 跟随复用 `TerrainRoute` 承载骑乘与轨道组合路线。

## 18B 原生 Boss 召唤物与事件触发物品

依据本机 Terraria 1.4.4.9 / tModLoader 2026.10.3.1 的 IL（`Player.ItemCheck_OwnerOnlyCode`、`Player.ItemCheck_CheckCanUse`、`Player.ItemCheck_UseEventItems`、`Player.ItemCheck_UseBossSpawners`、`MessageBuffer.GetData` case 61）。本批仅负责让 AI 像真实玩家一样通过原生物品链路触发 Boss/事件，不包含 Boss 专属战术或自动开荒进度规划。

- **服务端原生执行链适配（[NativeSummon](../Common/NativeSummon.cs)）**：
  1. 原生 `Player.ItemCheck_OwnerOnlyCode` 仅在 `whoAmI == Main.myPlayer` 时执行，导致专服（`netMode == 2`）下虚拟 AI 使用召唤物时跳过 `ItemCheck_UseEventItems` 与 `ItemCheck_UseBossSpawners`。挂载 `On_Player.ItemCheck_OwnerOnlyCode`，仅当权威 AI 处于已授权的 `SummonOrder` 激活窗口内时，精准调用上述两个方法（绝不运行 `PlaceThing`/挖矿/接线等其他分支）。
  2. 原生 `ItemCheck_UseEventItems` 中日耀碑牌（`2767`）、血泪（`4271`）与天界符（`3601`）以 `Main.netMode == 0` 分支，在专服 `netMode == 2` 下会改为发 61 号包而不落盘世界状态。挂载 `On_Player.ItemCheck_UseEventItems`，仅在 `orig` 通过原版条件并执行 `ApplyItemTime` 后，按 `MessageBuffer.GetData` case 61（`-6` / `-10` / `-8`）镜像设置 `Main.eclipse` / `Main.bloodMoon` / `WorldGen.StartImpendingDoom(720)` 并广播 `MessageID.WorldData`。
  3. [NativeSurvival](../Common/NativeSurvival.cs) 的物品消耗放行门控同步扩展至 `Tasks.UsingSummonItem`，确保原生消耗品扣减按真实 `Item.consumable` / `ItemLoader.ConsumeItem` 规则执行（非消耗型模组召唤物自然不扣减）。
- **分类、前置核验与 Mod 兼容**：覆盖 12 种原版手持 Boss 召唤物与 7 种原版事件触发物，并显式标注 4 种非手持特殊触发物（松露虫、向导巫毒娃娃、丛林蜥蜴电池、七彩草蛉）作为支持边界。第三方内容 Mod 物品（如 Calamity、Fargo）严格通过原生 `ItemID.Sets.SortingPriorityBossSpawns[type] != -1` + 可用物品统计 + `CombinedHooks.CanUseItem` 通用识别，并预留 `NativeSummon.RegisterAdapter` 扩展入口，**禁止仅凭名称或文本猜测任意物品行为**。使用前逐项核对库存/非收藏、控制权、时间（昼/夜）、群落（刷新隔离 `SceneMetrics`）、世界进度（含日耀碑牌困难模式 `Main.hardMode`、天界符石巨人后、天顶种子禁用机械召唤物）、已有 Boss/事件冲突及 `CombinedHooks.CanUseItem`。
- **防误触、授权与权限隔离**：[NativeContainer](../Common/NativeContainer.cs) 与 [NativeSurvival](../Common/NativeSurvival.cs) 显式拒绝 Boss/事件召唤物，防止自动生存、容器开启或普通采集意外触发。仅当前 MP1 控制者可通过明确自然语言、结构化 `summon` 指令或 `summon_boss_or_event` 技能授权触发；多目标歧义先澄清；15.2P 后勤助手模式与禁攻状态硬拒绝全部战斗 Boss/事件触发且不自动切换角色模式，并在 `intent-poll` 技能目录中对后勤模式隐藏 `summon_boss_or_event`。完整保留 15.2P 与 MP1 原生多人难度缩放体系，不改写 Boss 血量。
- **非阻塞等待与真实状态确认（[SummonPolicy](../Common/SummonPolicy.cs)、[SummonOrder](../Common/SummonOrder.cs)、[MultiplayerTasks.Summon](../Common/Multiplayer/MultiplayerTasks.Summon.cs)）**：复用 `WorldWorkOrder`，支持「等到晚上/白天/条件满足再使用」非阻塞等待，随时响应停止、换令、死亡与失权。触发阶段严格限制单次 `controlUseItem` 按下（防止未观察到结果时连耗多个召唤物），通过触发前后的真实世界快照（新增 Boss NPC 实例与生成标识、`invasionType`/`invasionSize`、`pumpkinMoon`/`snowMoon`/`eclipse`/`bloodMoon`/`MoonLordCountdown` 与实际堆叠变化）区分触发成功、消耗状态、条件不满足与触发失败。

## 18C 原生电路、机关与液体交互

依据本机 Terraria 1.4.4.9 / tModLoader 2026.10.3.1 的 IL（`Player.CanDoWireStuffHere`、`Player.ItemCheck_UseWiringTools`、`Player.ItemCheck_UseBuckets`、`Player.PutItemInInventoryFromItemUsage`、`Wiring.HitSwitch` / `HitSwitchAndSync` / `TripWire` / `Actuate` / `Teleport` / `XferWater`、`WorldGen.PlaceWire*` / `KillWire*` / `PlaceActuator` / `KillActuator`、`TileLoader.PreHitWire` / `HitWire` / `HitSwitch`）。所有能力复用 `ConstructionWand`、`WorldConstruction`、`TerrainRoute` 与 `WorldWorkOrder`，不建立虚假逻辑电路或独立施工引擎。

- **原生布线与制动器（[WiringPolicy](../Common/Construction/WiringPolicy.cs)、[NativeWiring](../Common/Construction/NativeWiring.cs)）**：
  - 区分普通方块、背景墙、红/蓝/绿/黄四色电线与制动器状态，自动跳过已有目标色电线或制动器的图格避免无意义重复消耗。
  - 工具与耗材严格按 AI 真实背包核对：支持四色扳手、`MulticolorWrench`（五彩扳手）、`WireKite`（宏伟蓝图）、`WireCutter`（钢丝钳）、`Actuator`（制动器）与 `ActuationRod`（致动魔杖）。布线前检查原生 `Player.CanDoWireStuffHere`（击杀石巨人前阻止丛林神庙 `WallID.LihzahrdBrickUnsafe` 布线）与 `ItemLoader.ConsumeItem`，调用原生 `WorldGen.PlaceWire`/`PlaceWire2`/`PlaceWire3`/`PlaceWire4` 与 `PlaceActuator` 并扣减真实 `ItemID.Wire` / `ItemID.Actuator`；拆线调用原生 `WorldGen.KillWire*` / `KillActuator`（原生掉落对应物品）并同步 `NetMessage.SendTileSquare`。
  - 普通 `WorldConstruction.CheckTarget` 对普通拆方块/拆墙/锤击仍默认拒绝带线或制动器的图格，防止普通施工擅自破坏原有电路。
- **机关交互与副作用授权**：
  - 扩展 `WorldConstruction.IsMechanismTile` 支持开关、拉杆、压力板、计时器、入/出水泵、传送机、各类灯具与活板门/高门的原生放置，并通过 `NativeWiring.AreConnectedByWire` / `WireConnectivitySession` 核验两点实际电线连通性（区分 `Connected`/`Disconnected`/`Incomplete`/`Invalidated`，预算耗尽不再返回虚假“不连通”）。
  - 触发开关/拉杆/压力板通过原生 `Wiring.SetCurrentUser(actor.whoAmI)` + `Wiring.HitSwitchAndSync(x, y)` 驱动真实 `Wiring.TripWire` 与 `TileLoader.HitWire`（不直接篡改灯具或门状态代替电路）。触发前由 `CircuitInspector` 沿真实电线按每帧有界切片（默认 256 状态/帧遍历、512 格/帧一致性复核）增量追踪全部相连装置并产出明确语义 `CircuitInspectionStatus`（`CompleteSafe`/`HazardFound`/`Incomplete`/`Invalidated`）：小电路单帧完成，超大电路跨帧推进且支持暂停、恢复、取消与改线自动失效重查；后勤/禁攻模式下绝不将未完检电路视为安全电路，完检无险的大型电路恢复正常触发。
- **原生液体容器与安全协调（[NativeLiquid](../Common/Construction/NativeLiquid.cs)、[WiringAndLiquidOrder](../Common/Construction/WiringAndLiquidOrder.cs)）**：
  - 按签名绑定私有原生 `Player.ItemCheck_UseBuckets`（并在 `Player.tileTargetX/Y` 受限窗口内调用），完整保留原版桶类与海绵规则：`EmptyBucket` 装取水/岩浆/蜂蜜并原生转化为对应满桶（原生禁止装取微光）；`WaterBucket`/`LavaBucket`/`HoneyBucket` 倒出液体并返还空桶；无底水/岩浆/蜂蜜/微光桶仅在 AI 实际持有时生效；微光仅允许由 `BottomlessShimmerBucket` 放置、由 `UltraAbsorbantSponge` 吸收。专服（`netMode == 2`）调用后补发 `NetMessage.sendWater` 与 `SendTileSquare`，流动与混液生成方块（黑曜石/蜂蜜块/松脆蜂蜜块/以太块）全交原版引擎。
  - 作业前由 `AssessSafety` 检查岩浆风险与 AI 实际防岩浆能力（`lavaImmune`、`ObsidianSkin`、`lavaMax`、`fireWalk`）、未封闭边界外溢风险及火把/容器淹没影响；多步注液/排水/蓄水池修筑注水/钓鱼点补水均分步执行并留出原生 `Liquid.UpdateLiquid` 流动沉降等待窗口，按实测液量推进。

## 18D 隧道、竖井、轨道及复杂工程施工

复用施工魔杖、`WorldConstruction`、`TerrainRoute`、`NativeMinecart`、`CraftBatchOrder`、`WorldWorkOrder` 与 16DE `SafetyPause`，以分段推进替代一次性大选区展开。

- **施工魔杖多点扩展（[ConstructionWand](../Common/Construction/ConstructionWand.cs)、[MultiplayerProbe](../Common/MultiplayerProbe.cs)）**：在原有「单点标记」与「24×12 选区」基础上右键循环增加「起止点/多点连线」模式（不限距离，最多 8 个路径点；单点模式连点两处也自动记录起止点），通过 `IntentSelection.Waypoints` 后向兼容附加到现有目标包末尾，不另造重复工具。
- **工程模型与分段执行（[EngineeringPolicy](../Common/Construction/EngineeringPolicy.cs)、[EngineeringOrder](../Common/Construction/EngineeringOrder.cs)）**：
  - 支持水平隧道/平整通道、长竖井、地狱直通车、矿车轨道线路与临时设施回收，沿用「，允许制作」「，取料 箱名」「，魔法存储取料」供料授权。
  - 严禁整块清空矩形：每一格开挖均核对保护规则（默认保护原有电线/制动器、宝箱、家具、图格实体、原生不可破坏格及其他玩家脚下支撑）、核对实际镐/钻头硬度资格（`HasEnoughPickPowerToHurtTile` 与 `NativeMining.PickDamage`），在合法站位与原生触距内调用 `Player.PickTile` 逐次推进。
  - **长竖井与地狱直通车无统一深度上限**：`Hellevator` 直接以世界实际 `Main.UnderworldLayer` 为目标，逐层维护前沿坐标与局部搜索，不把局部寻路窗口大小当作工程高度上限；遇到下方岩浆或无防摔能力的深空洞穴时安全暂停或使用背包内真实持有的绳索/平台（绝不凭空生成材料）。
  - **矿车轨道基础设施**：`EngineeringPolicy.PlanTrackPath` 严格校验原版 1:1（45°）最大坡度并生成连续轨道坐标；清障与放置走真实镐击与 `WorldConstruction.Place`（对 `MinecartTrack`/`Rope` 放行非实心穿行放置）+ 原生 `Minecart.FrameTrack`；完工后调用 `NativeMinecart.IsTrack`、`ClearCartBody` 与 `TraceTrack` 做端到端原生连通与净空复核，不只统计放轨数量。
- **临时施工设施追踪与安全回收（[TemporaryFacilities](../Common/Construction/TemporaryFacilities.cs)）**：仅记录本次工程在确认空格上由 AI 实际放置的临时平台/绳索/脚手架，绝不将原有玩家建筑纳入追踪；回收前逐格复核图格类型、未涂漆/未致动、未接线、无新增附着家具/火把/受重力方块且无其他玩家占用或踩踏，被修改或占用的设施自动跳过并汇报。
- **16DE 遇敌暂停恢复与 MP1 权限隔离**：`WiringAndLiquidOrder` 与 `EngineeringOrder` 均启用 `PauseForSafety = true` 接入统一安全暂停窗口，恢复后从前沿坐标重查真实图格与库存，避免重复扣料或重放已完成格；全链路遵守 MP1 `CanControl` 校验，并已接入三入口与模型口语技能 `wire_operation`、`liquid_operation`、`engineering_build`。 [18CD 回归记录](validation.md#18cd-电路液体与复杂工程施工回归) · [18CD 定向复验](testing.md#18cd-电路液体与复杂工程施工定向复验)

## 18.1P 冲刺能力解耦与电路检查完整性

针对 18AB 与 18CD 遗留的两处能力截断与预算语义耦合问题做定向架构修正，所有改动均落在既有 `NativeDash`、`TerrainRoute`、`CombatRisk`、`WiringPolicy`、`NativeWiring` 与 `WiringAndLiquidOrder` 内，不引入平行体系。

- **18.1P-A 原有固定限制的移除与重新定义**：
  - 移除 `NativeDash.EstimateReach` 对已采样冲刺的 `320px` 上限与未采样冲刺的 `224px` 上限，改为 `EvaluateCapability`：已采样时按实测无遮挡位移 `ObservedDisplacement`（及峰值 `MaxObservedDisplacement`）直接输出物理能力，未采样时由角色实时 `maxRunSpeed`/`accRunSpeed`/`runSlowdown` 运动学估算，并由 `DashConfidence`（`VerifiedSample`/`UnsampledEstimate`/`UnverifiedMod`）显式区分。缓存键扩展为 `(Generation, DashType, EquipKey, SpeedKey)`，饰品、护甲、坐骑或跑速/减速属性变化时立即失效旧采样；撞墙截断采样不再污染无遮挡位移估计。
  - 移除 `TerrainRoute.Modes.CanDash` 的 `240px` 单步硬上限、`CombatRisk.Choose` 的 `160px` 冲刺闪避截断，以及 `Motion.Dash` 执行中 `35 tick` 的过早硬中断。`TerrainRoute.Search` 新增 `DashEdgeCandidates`，依据实际 `DashReach` 生成直达目标（可跨出初始 `SearchHalfWidth`）与按比例分布的少量候选点，并以每 16 采样点（128px）让出一次控制权的分块通道扫查控制单帧开销。
  - 将安全检测范围（`SafetyCorridorReach`）与寻路预算解耦：`AssessDashSafety` 覆盖 `Math.Max(targetSpan, SafetyCorridorReach)` 完整范围的障碍、危险液体、落点与过冲、后勤/禁攻接触伤害目标检查；对未知第三方 `dashType` 或检测范围被截断的情况返回 `UncertainMechanism` / `UncertainUnverifiedRange`（`IsSafe = false`），不默认安全。
  - **保留的计算预算及合理性**：继续保留 `TerrainRoute.Search` 的 `SliceWork = 192`、`TotalWork = 72_000`、`MaxLabels = 1024`、`0.75ms` 单帧时间片、分块 128px 通道扫查与每节点有界比例探针（前进 4 档 + 反向 2 档 + 直达目标），约束的是**每帧和单次搜索的 CPU 资源**而非角色物理位移上限。
- **18.1P-B 电路风险检测完整性与增量遍历**：
  - 引入明确语义 `CircuitInspectionStatus`（`CompleteSafe`/`HazardFound`/`Incomplete`/`Invalidated`）与 `WireConnectivityStatus`（`Connected`/`Disconnected`/`Incomplete`/`Invalidated`），以及纯 C# 触发决策矩阵 `WiringPolicy.EvaluateMechanismTrigger`。单次调用 `InspectCircuit` / `AreConnectedByWire` 达到默认单次预算（`2,048`）且前沿未空时显式返回 `Incomplete`，绝不伪装成安全或已确认不连通。
  - 新增可暂停、恢复、取消的 `NativeWiring.CircuitInspector` 与 `WireConnectivitySession`：以 `(Point, WireColor)` 状态去重正确处理闭环、多分支与四色独立通道；记录已查图格的 `WireTileStamp` 与四邻域电线掩码 `NeighborWireMask` 并结合全局 `topologyVersion`，在增量步进中滚动抽检、遍历结束后执行分片全量一致性校验，并在 `Wiring.HitSwitchAndSync` 触发前做最终 `ValidateSnapshot` 复核，任何线路增删或装置替换都会触发 `Invalidated` 并自动重启检查（超过 `MaxInvalidationRestarts = 3` 次安全中止）。
  - `WiringAndLiquidOrder` 的机关触发、布线连通验证、布线后测试触发与水泵操作全部复用同一跨帧增量机制并接入 16DE `SafetyPause`；后勤/禁攻模式在未完检前绝不放行触发，完检确认无风险的大型电路恢复正常触发。
  - **保留的计算预算及合理性**：保留 `DefaultSliceBudget = 256` 状态/帧遍历、`DefaultVerifySliceBudget = 512` 格/帧校验、`MaxInvalidationRestarts = 3`、`WorldWorkOrder` 总期限（24,000 tick）与单次同步调用上限 `MaxCircuitTraceCells = 2048`，防止超大电路或持续被改动的电路阻塞游戏线程，同时不限制电路的合法总规模。 [18.1P 回归记录](validation.md#181p-冲刺能力解耦与电路检查完整性回归)

## 17C 原生钓鱼与持续钓鱼任务

依据本机 Terraria 1.4.4.9 / tModLoader 2026.10.3.1 stable 的 IL。复用现有 `WorldWorkOrder`、`TerrainRoute`、`ChestOrder`、16DE `SafetyPause`、空间选区与控制者输入架构，不建立第二套物品使用或任务体系。

- **原生机制与受限适配**。[NativeFishing](../Common/NativeFishing.cs) 针对本机程序集中依赖 `Main.myPlayer` 的五个核心钓鱼门控做最小作用域适配（不全局修改 `Main.myPlayer`）：
  1. 抛竿复用 `NativeCombat` 的 `ItemCheck_Inner`/`ItemCheck_Shoot` 门控与瞄点（`NativeFishing.ValidateCast`、`CastAim`、`ObserveBobberSpawn`），通过 `DemoPlayerSystem.PreUpdatePlayers` 的 `PrepareFishing` 触发原生物品按键，保留 `overrideFishingBobber`、模组鱼竿与 `ItemLoader.Shoot`，生成后同步 `MessageID.SyncProjectile`。
  2. 收线适配 `IL_Player.ItemCheck_CheckFishingBobbers`（`IL_0039`），完整保留原生 `PickAndConsumeBait`（`accTackleBox`、垃圾不耗饵、松露虫、瓢虫幸运及 `CombinedHooks.CanConsumeBait`）与 `PullBobber`（1/7 无防断线断线概率、敌怪钓出 `EntitySource_FishedOut` 与 `ai[1] = localAI[1]`），通过 `On_` 钩子观测真实耗饵、断线与钓出敌怪。
  3. 浮漂 AI 适配 `IL_Projectile.AI_061_FishingBobber` 的 4 处所有者检查（回收到体 `Kill`、微光减益 `BuffID.Shimmer`、松露虫提示与咬钩进度/`FishingCheck`）。在 `On_Projectile.FishingCheck` 调用前按服务端 AI 位置执行 `Main.SceneMetrics.ScanAndExportToMain` 与 `actor.UpdateBiomes()`，确保专服群落渔获准确，并在调用后观测 `GameUI.NotEnoughWater`。
  4. 结算适配 `IL_Projectile.Kill`（`IL_4bf6`）并在 `On_Projectile.AI_061_FishingBobber_GiveItemToPlayer` 中按 `ConditionalWeakTable<Projectile, TrackedBobber>` 强制单浮漂单次结算和订单/代次/取消校验；对比调用前后背包与地面物品快照，完整保留原生 `ModifyCaughtFish`、`CaughtFishStack`、`Player.GetItem` 与满包 `EntitySource_OverfullInventory` 地面溢出。
- **资源、能力与钓点识别**。[FishingInspector](../Common/FishingInspector.cs) 从真实库存与原生 `Player.GetFishingConditions()` 读取鱼竿（`item.fishingPole > 0`）、顺位鱼饵（54–57 弹药槽优先，其次 0–49 背包，拒绝首位松露虫用于常规钓鱼）、有效渔力、时间/天气/月相倍率、防断线/省饵/防熔岩钓钩/各类钓鱼 Buff 与黏性蠕虫，按 `ItemID.Sets.CanFishInLava` / `IsLavaBait` / `accLavaFishing` 判定岩浆资格，并对渔夫任务鱼、肉前/肉后宝匣、液态专属及明确群落专属目标做确定性预检。支持「钓鱼状态」「能钓鱼吗」只读查询。[FishingSpot](../Common/FishingSpot.cs) 仅在锚点（玩家、AI、魔杖标记/选区或坐标）±32×18 格本地范围内调用原生 `Projectile.GetFishingPondState` 与大气水体公式（≥ 75 格，蜂蜜原生 ×1.5，排除微光与无权限岩浆），筛选干燥可站立且视线畅通的岸边/平台站位。
- **持续任务、避险协同与交付**。[FishingPolicy](../Common/FishingPolicy.cs)（纯 C# 零游戏依赖）解析自然语言与 `fish` 指令，区分抛竿次数、成功收获次数、有效渔获数、鱼类数与指定物品数，支持单次、指定数量鱼/有效渔获/指定物品、持续直到停止与满包结束/返回。[FishingOrder](../Common/FishingOrder.cs)（继承 `WorldWorkOrder`，`PauseForSafety = true`）经 `MultiplayerTasks.Fishing` 接入三入口与模型口语技能 `fish`：遇敌或治疗进入 16DE `SafetyPause` 时安全回收等待中的浮漂并保留进度，后勤助手不因钓鱼或钓出敌怪获得攻击权，危险解除后返回钓点续钓；停止或换令立即清零 `ai[1]/localAI[1]` 并销毁浮漂，杜绝迟到或重复结算；支持完成后经 `ChestOrder` 仅存入本次实获物品（保护收藏品与无关库存）、返回控制者或交付控制者，并具备无咬钩/未入水看门狗防死循环。第三方特殊多浮漂或自定义小游戏模组按实际浮漂行为如实反馈，不误报完整支持。

## 17AB 原生召唤与特殊武器

依据本机 Terraria 1.4.4.9 / tModLoader 2026.10.3.1 stable 的 IL。扩展 [CombatWeapon](../Common/CombatWeapon.cs)、[NativeCombat](../Common/NativeCombat.cs) 及其[持续攻击适配](../Common/NativeCombat.Persistent.cs)。沿用明确攻击和同行自卫的选武、站位、使用前复核与原生伤害入口。未改难度人数统计。

- **召唤决策**。按召唤伤害类别、注册样本的 minion / sentry、Buff 和栏位识别。用同主活动实体的实际浮点占用与角色 maxMinions、maxTurrets 预检，以 StaffMinionSlotsRequired 和单体占用的较大值估计一次施法需求。可用时优先补仆从，对 Boss 或预计要多次攻击的目标提高哨兵优先级。满员保留已有实体，有召唤物时提高鞭子评分。扩展特殊占位或自定义生成应先核对 Form、SlotCost 和 TrackWeaponShot 的来源条件。
- **施法**。按目标附近净空和沿途地面选择光标。ItemCheck_Inner、ItemCheck_ApplyPetBuffs、FreeUpPetsAndMinions、SpawnMinionOnCursor 和 FindSentryRestingSpot 的所有者或光标读取只对权威动作适配。原生支付魔力后不再要求第二份魔力。仆从超限走 Projectile.Update，哨兵走 UpdateMaxTurrets，后者的 WipableTurret 原本比较全局 myPlayer，现局部核对实际拥有者及 TurretShouldPersist。AI_062 与 VanillaAI 的 53 分支补充原生开火所有者。保留原生 Buff、AI、索敌及命中逻辑。
- **命中和权限**。生成回执只确认施法，存续按活动实体查询。战斗设置 MinionAttackTargetNPC 并同步。命中时再次检查角色实例、代次、控制者、角色定位及禁攻。指定任务限制召唤伤害到绑定的 NPC 出生实例，子弹保留发射时的目标任务 ID。有效召唤命中逐次计入接受该来源的任务，其他攻击仍按序号确认。停止清除集火，保留可对敌怪自卫的召唤物。「解除召唤」清理战斗召唤物并保留禁攻设置。「停手」、后勤、死亡、移除、控制失效清退持续来源。按来源清 Buff 和实体，避免 Kill 触发额外载荷，重用射弹对象时清旧归属。
- **特殊输入**。普通与自动连用武器继续按原生冷却重新出招。AI_015_Flails 根据旋转进度和敌距放键，AI_009_MagicMissiles 在接近目标时放行，AI_075 的蓄能炮由原生 ai[0] 推进到 180 出激光，策略在 210 后放键。45、120、240 次输入是三者的看门上限。停止、换令或失去射界先撤受控实体再松键。沿用行进中攻击，受控引导可按危险预测原地起跳，危急时释放物品控制供生存任务接管。悠悠球沿用 AI_099_2，估距纳入线和攻速，AI_099_1 配重忽略真人鼠标位移。
- **替代使用和边界**。智慧之书 BookStaff 在较远、近水平且魔力充足时提交原生 altFunctionUse 请求，保留 ItemCheck 和 ItemLoader 使用、耗魔与射击钩子。未开放通用右键或第三方特殊事务。叶绿弹、回旋镖和水晶弹只做有限提前量估计，穿透、子弹与射线交原生处理。未适配旧日军团货币、分段龙、升阶型仆从、任意模组自定义光标或无来源实体。注册识别不能证明自定义 AI 在服务端可执行。

## 16DE 战斗生存与任务协同

- **观察与证据。** 安装版 tModLoader 2026.10.3.1 的 Projectile.Update 在 IL_0071 读取 extraUpdates，在 IL_0499、IL_1221、IL_1575 分别调用 AI、HandleMovement、Damage，随后扣减 timeLeft。Damage 使用 Colliding 和 Player.Hurt。AI_001 的 IL_960a–IL_964b 对敌方木箭从 ai[0] 达到 20 起每次子更新增加 0.07 向下速度。预测只读当前状态，不调用射弹 AI、更新、伤害或自定义碰撞钩子。
- **共同风险。** [CombatRisk](../Common/CombatRisk.cs) 由 MultiplayerCompanion 持有，每次服务器仲裁前重建，失权时清空。只在遍历实体槽时筛选 256 像素内的接触威胁和 384 像素内的敌对射弹。最多细查 16 发预计先靠近的射弹，走位评分最多用 24 个危险源。按相对速度、双方体积、地形遮挡和寿命估计交会。敌方干燥木箭、死亡激光和敌怪最多预测 14 tick，未知弹道仅按最近趋势看 4 tick。decision 的 overlapping 表示当前几何重叠，contacts 包括预计接触和贴身压力，incomingShot 表示射弹威胁，expectedLoss 只用于战术估算。附近普通目标仍可观察，不因此暂停工作。地形、液体、坠落和持续伤害沿用 LocalTerrain、TerrainRoute 与 NativeSurvival。
- **动作。** 比较保持速度、刹停、左右移动、原地起跳、平台下穿和不同高度的站位，惩罚过早进入碰撞范围。水平候选按跑速与威胁数量在 32–96 像素内取样，同行时避免进一步离队。原地跳跃要求近期权威 NativeMotion、落地、可重新按跳和足够净空，经 TerrainRoute.Evade 复用 StartStep 与 TryGroundJump。其余位置只提交给既有路线，二段跳、飞行、抓钩是否可用由运动图及实际资源决定。没有新增独立冲刺或弹幕物理。自动避险每次最多 36 tick，起步间隔至少 42 tick，一轮最多三次，连续安全 90 tick 重置。主动攻击保留自己的路线与 30 tick 调整间隔，可在持有移动输入时继续出招。以上数值为搜索或战术预算。
- **生存。** 用当前生命、缺口、预计威胁与防御估计治疗紧迫度。只从可用库存按有效恢复、溢出和风险选择，药水冷却、魔力与实际效果由原生使用流程核验。非紧急缺血且缺乏可用治疗品时仍可补魔。危重时限制追击并提示求援，持续 180 tick 危重可结束主动战斗。普通停止保留独立自卫。后勤模式共享风险、治疗和移动，不获得攻击权。
- **暂停与恢复。** 采集沿用 WoodCollection 的原身份、实收记录与安全窗口。施工、箱务、自主制作和组合制作使用 SafetyPause，暂停时释放旧路线，安全 90 tick 并等待输入及冷却结束后重新核对权限、材料、站点和成品。CraftAndEquip 已提交配方时仅重新定位原成品，禁止重放配方。模型与计划仍检查租约、版本、区域和步骤，总期限继续计时。未入包且遇险的独立拾取仍按原契约结束，需另行下令。面板显示治疗、闪避、暂停和恢复，聊天提示限频。复杂弹幕、特殊模组碰撞、装备专项和多人配合仍需实测。

## 16ABC 基础战斗决策

### 本机原生机制与取舍

在 tModLoader 2026.10.3.1 stable（Terraria 1.4.4.9，构建 34c42cd）用 Cecil 读取安装目录的 tModLoader.dll。下表来自 `NPCID.Sets` 静态初始化数据。距离为像素，AttackTime 是攻击阶段参数，冷却还要单独处理。

| 城镇 NPC | DangerDetectRange | AttackType | AttackTime |
| --- | ---: | --- | ---: |
| 商人 17 | 320 | 0 投掷 | 34 |
| 向导 22 | 700 | 1 射击 | 30 |
| 军火商 19 | 900 | 1 射击 | 40 |
| 巫师 108 | 700 | 2 魔法 | 30 |
| 染料商 207 | 60 | 3 挥击 | 15 |

- `NPC.AI_007_TownEntities` 在 IL_1105 起按警戒表、相对距离、左右方向、碰撞视线、NPCLoader.CanHitNPC 和 CanBeChasedBy 区分危险与可攻击对象。IL_57d1 之后有分方向的距离和视线比较，IL_6276 起还检查攻击类型、平均触发机会与时间。移动、停步、转向和出招取决于当前状态。危险消失后重新判断，攻击阶段仍有自己的时序。城镇居民的随机开火、回家和走动规则不适合执行玩家绑定的追击令。
- 投掷、射击、魔法和挥击分支分别在 IL_3540、IL_3de9、IL_44b4、IL_4ca6 一带调用 TownNPCAttack 系列钩子。各自计算强度与冷却，射击有发射速度与连续射击参数，魔法和近战另有光效与挥击范围。保留警戒与出手分离的思路，绝不借用 NPC 的伤害、发射或移动入口。`Projectile.Minion_FindTargetInRange` 优先检查主人的指定目标，再做局部可追击性与身体可命中判断。队友明确目标失效时结束任务，不继承仆从的自动改选。
- 直接使用 Player、Item 与 Projectile 的原生数据和方法。游戏线程上的 `QueueGoal → LocalCombat.Advance` 负责明确任务，`ObserveLocalRisk → MultiplayerCompanion → LocalDecision` 负责受限自卫。两者经 `SurvivalEquipment.WeaponSlot`、`CombatWeapon` 和 `LocalCombat.TryAim` 到 `DemoPlayerSystem`。原生 ItemCheck、击中回调和射弹归因沿用下节路径。没有第二个战斗执行器。旧模型短动作和手动调试协议仍有各自的武器与步长授权。

### 当前行为

- 过去接单按木弓 384、其他武器 240 像素分流，续攻又回到 240。现在明确指令、续攻和口语候选共用 AI 周围 480 像素的观察范围。用 CanBeChasedBy、生命及当前或基础伤害排除无效对象，傀儡单独处理。不扩大独立防卫的 160 像素警戒范围。现有任务保留 1200 tick 期限、相对起点水平 480 像素及目标跟踪 544 像素的脱离条件。这些是任务预算。
- 候选只读当前 NPC，按视线、可用武器是否能立即命中目标区域、距离、高差、相对靠近速度、伤害和对 AI 或附近控制者的注意方向评分。NPC.target 是威胁线索，无法确认出招意图。明确命令在符合描述的对象中选一次，绑定槽、实例和出生身份。自卫每 12 tick 重评，原目标加 40 分，失效、禁攻或更紧急的接触威胁可提前打断。每帧仍检查危急状态，评分不能授予攻击权。
- 站位按水平速度预测 6 tick，限制偏移不超过半个首选间距。最多检查目标两侧五个偏移及目标和自己两种高度。用 Standable 和从候选位置的瞄准检查筛选，仅将选中站位交给 TerrainRoute。没有合格站位时可试探靠近，站位受阻后 45 tick 内优先换点。几何通过不保证路线可达。跟随防卫仍受控制者距离和任务仲裁约束。
- 普通发射武器低于首选水平间距的 70% 时考虑后撤，高于 135% 时跟进，中间允许原地攻击。迫近碰撞与敌对射弹仍优先处理。只有路线拥有输入时才合并移动与攻击。动画中延迟规划，若地面行走方向已和新站位相反，仅释放本序列的移动。普通停止仍允许独立自卫，禁攻和后勤模式继续优先。
- `CombatWeapon.Form/TryResources/Cycle/Estimate` 是扩展入口。动画、使用时间、reuseDelay、CanAutoReuseItem、伤害、弹药与魔力用于选武。自动复用仅用于同分择优。真实出手仍等待原生动画、物品时间与重复延迟，普通武器逐次按下，悠悠球有界引导。未知蓄力不发起。射弹按 ProjectileLoader 注册上限和 ContentSamples 检查，缺少模组样本时拒绝。保留原有物品、全局和射弹钩子，无法从静态属性证明自定义钩子的全部行为。
- 发射尝试距离使用选中弹药后的速度、MaxUpdates 和样本寿命。预测时窗是战术估计，干燥普通木箭常规 28、扩展 43 tick，普通子弹 40，干燥宝石法杖扩展 72，未知轨迹 36。已知模型计算相对运动截获，木箭按 AI_001 的 IL_b807–IL_b841 从第 15 次更新起补偿 0.1 的下坠。路径约每 6 像素检查 4×4 实体碰撞，最多 128 段，仍要求基础视线。未知轨迹最多预瞄 4 tick，不假定追踪、分裂或自定义重力。风、水、特殊弹道和实际碰撞结果以原生结算为准。

## 第九批原生基础战斗

- 普通目标沿用 `QueueGoal → LocalCombat`，跟随、采集遇敌继续由 `MultiplayerTasks.Behaviors` 与 `MultiplayerCompanion` 仲裁。两者共用 `CombatWeapon` 的武器识别、资源判断、`LocalCombat.TryAim` 和 `DemoPlayerSystem` 的输入。明确指定的武器按背包中的实际物品绑定，通用选武先考虑有效站位和资源，再比较经实际属性调整的伤害、速度、耗魔和换装成本。调试与模型旧短动作仍按各自既有协议和权限运行。
- 武器根据原生伤害类别、挥砍／刺剑使用样式、`ItemID.Sets.Spears/Yoyo`、鞭子射弹标志以及射弹属性分类。常规发射支持箭、弹、镖、凝胶和木桩弹药族，弹药由原生 `ChooseAmmo/PickAmmo` 选择，收藏弹药或投掷物不消耗。验收覆盖挥砍、短剑、长矛、附魔剑、弓、连弩、枪械、手里剑、宝石法杖、太空枪、蜜蜂枪、皮鞭和木悠悠球。已识别的爆炸、地形写入、仆从和哨兵不进入普通攻击。16ABC 起按注册样本和行为分类普通模组物品。第三方全局钩子改变武器行为的组合尚未验证。
- 适用安装版本是 tModLoader 2026.10.3.1／Terraria 1.4.4.9。`NativeCombat` 在 `ItemCheck_Inner`、`ItemCheck_OwnerOnlyCode` 和 `ItemCheck_Shoot` 的必要读取点提供当前权威 AI 的所有者与光标，保留原生发射位置、轨迹修饰及 tModLoader 射击钩子。原生 `ItemCheck` 扣魔、计算动画及冷却，`PickAmmo` 扣弹和应用节省效果。投掷物复用 `NativeSurvival` 已定位的原生持有物扣除门，最后一件耗尽时隔离真人鼠标阻止状态。适配不修改全局玩家身份或鼠标坐标。
- 本地射击使用已解析弹药的速度和射弹更新率，并按目标当前位移估计提前量。木箭按原生下坠规律抬高瞄点并检查近似路径。未知复杂弹道使用有限提前量，追踪、穿透、碰撞和伤害继续由原生逻辑处理。站位范围从原生物品尺寸、攻速、射弹或武器族属性估算，也受任务追击范围和尝试预算约束。站位采样查实体大小、可站立性和视线，由 `TerrainRoute` 处理实际可达性及移动。
- 主动战斗使用短距离退位处理远程近身压力和明显迫近的敌对射弹，存在合法高处站位时可由同一路线调整高度。冷却与动画轮询原生状态，连续目标可以在前一发尚未命中的情况下出下一发。退位路线仍持有移动输入时，可以在同一更新提交攻击输入。停止、换令、治疗接管、失权与死亡按原路径释放输入。指定魔法武器缺魔时，有限等待原生恢复或既有用药系统，保持指定武器约束。
- 16ABC 将木弓控距推广至普通发射型武器，具体阈值、运动所有权与射程估算见[基础战斗决策](#16abc-基础战斗决策)。
- 真人本地战斗可明确指定 1–20 次命中，支持中文数量和数字。傀儡在省略次数时仍默认确认一次。指定次数的任务等待原生物品动画、冷却和上一招命中窗口，只有当前目标和攻击序号匹配的原生命中才推进。未达到指定次数时保留实际已命中的数量，停止撤销后续出招和归因，原生引擎可完成已发出的动作。
- `NativeYoyo` 只给有来源记录的权威悠悠球接入原生 `AI_099_2` 的寿命、瞄点和回收门。每次引导至多按住 90 次更新，提前失效或停止时放开输入，原生回收继续。正在回收的旧球不占用新动作的持物状态。
- 攻击记录绑定角色、代次、开始序号及物品，直接射弹取原生物品来源，有明确父射弹来源的后继射弹沿用现有记录。目标仍按 NPC 出生身份绑定。同一持续目标可收取多个尚在途的攻击记录，每个序号只确认一次；退役目标无权接收旧记录。释放攻击按键后，已经发射的普通射弹仍可按原生规则命中。

仆从、哨兵及特殊武器的后续实现和归因规则见 [17AB](#17ab-原生召唤与特殊武器)。

## 跟随穿门

Terraria 1.4.4.9／tModLoader 2026.10.3.1 的 `Player.Update` 只为本地玩家更新原生门助手。`DemoPlayerSystem` 为有有效控制者的服务端权威 AI 设置水平输入后，在恢复跳跃判断前，通过 `NativePlayerInteractions` 更新该角色已有的 `DoorOpeningHelper`。门助手检查开门方向、跟踪自动打开的门，并由原生关门检查保护仍由角色占用的门框。原生门状态包正常发送，门助手尝试发送的专用服务器本地玩家控制包由适配层过滤。地形搜索以当前门的实际图格为准，角色走到相邻位置时由门助手尝试开门。

客户端收到原生关门包后立即更新门的图格，AI 镜像则延时插值播放。如果插值的任一权威端点已经进入当前关闭的普通门格，该格在这段有记录的通行中不作为显示障碍。客户端只在本段插值内使用这项证据。没有通行端点的预测、其他地形的显示防穿模、实际图格与原生碰撞继续走各自的现有规则。

#### 指定拾取遇阻或被打断

`MultiplayerPickup` 优先选择距离掉落物实际下缘最近的可站位置，物品移位或支撑改变时有限地复查。已接单的同一掉落实例可使用接单位置周围额外两格的接近余量，发现范围和计划授权照常校验。找不到路径、库存已满或物品已被拾取时，记录对应失败原因。抵达只是等待取物，`NativePlayerInteractions` 的原生入包回调和库存差才构成结果。近敌或换令会关闭原订单。若此前已有一次原生转入，则保留确认数量。旧物品槽及旧订单的回调不能归给新任务。

单人 `range 1–100` 以当前 AI 的 X 建立 home 和水平边界，`range off` 解除。设置会取消旧任务并递增停止版本；普通停止保留设定范围，移除和退出会清除。

这是主动输入边界，不是物理墙。击退／重生可能出界，outsideBounds反映实际状态，向内返回仍允许。到达后不持续守位；总结时世界还在变化，不能用历史arrived替代最新位置。

## 原生物品与结果

服务器对代表性武器放行原生路径。铜短剑走刺击射弹，普通无射弹挥砍走直接近战。支持的直射弓使用原生选弹，宝石法杖由原生流程扣除魔力。射弹绑定角色和攻击序号，命中由服务器结算。接触伤害与软核重生也沿用原生方法。 [游戏机制与历史调查](game-mechanics.md)

挖掘走ItemCheck_Inner → ItemCheck_OwnerOnlyCode → ItemCheck_UseMiningTools → PickTile；仅在本AI挖掘激活时放行必要归属分支。tileTargetX/Y是共享字段，范围检查和挖掘调用内短暂替换、finally恢复；不动真人鼠标。复用原生冷却、强度与方块规则，CanKillTile=false的支撑等目标不推荐且立即拒绝。

单人原生 `PickTile` 前后记录坐标、工具、类型／存在性和 `broken`。多人起步装备使用 `StartingInventory`，已实测铜短剑、铜镐、铜斧各一件。拾取依赖原生物品预约与背包空间，地面剩余堆叠由原生网络包同步，服务器状态桥可核对入包。战斗换装只选择现有背包中符合任务要求的武器。

多人伐木、矿物和植物采集共用服务器控制权及停止链路。C# 搜索合格方块，使用原生工具并按本任务实际入包计量。本地任务校验世界、角色代次、控制者和停止版本。宿主心跳约束模型任务。制作和存档见 [资源成长设计](v1-growth-design.md)。

真人口令与模型工具共用 `RegisteredRecipes`。配方取自游戏注册表，制作先在临时库存规划全部扣料和入包，再复核权限及库存，提交 AI 的常规背包槽位。模型制作把物品 ID 与指定产量绑定到当前目标，每个目标最多提交一次。同一执行结果用于中文反馈和模型结构化结果。 [通用配方细节](v1-growth-design.md#通用配方与制作)

### 自主制作并装备

`CraftAndEquip` 作为本地目标运行，继承 `MultiplayerTasks` 的角色、控制者、世界和停止版本校验。采集子步骤拥有自己的结果 ID，仍由父目标授权。采集终态回传实际入包量和原因，父任务再读取可用库存。暂停时沿用采集的安全窗口和工具仲裁；即使最后一份材料在暂停中自然入包，父任务也要等安全后才开始下一步。

首个入口为「给你自己做一把木剑并换上」。`RegisteredRecipes` 从当前启用的注册配方中选择一件成品、单一可采材料、至多一种制作站的受支持配方，先比较未收藏的实际库存及允许的材料组。父任务最多启动一次补料采集。搜站只看附近可见站点及同单已见站点，经现有地表路线靠近，最终由 `Player.AdjTiles()` 确认。制作沿用同一库存事务并锁定所选配方。库存变化导致材料不足时可重新核算一次，提交成功后任务只进入装备与验证阶段。

装备阶段根据制作回执保存并查找实际物品实例，验证类型、前缀、选中槽和下一次服务器更新的手持物。取消或失败的终态带上已确认的采集和制作成果。整单共享最多 8,700 个游戏 tick，找站阶段最多 1,200 tick。首批支持普通木材补料和使用已有制作站；到站、制作或换装期间出现迫近威胁，会结束组合任务并让出控制权给自卫。 [实机验收步骤](testing.md#自主制作并装备实机验收)

### 普通世界宝箱

目标版本为本机 Terraria 1.4.4.9／tModLoader 2026.10.3.1。安装程序集的 `Chest.FindChest` 以左上角定位 `Main.chest` 中的 40 槽容器，锁状态取自原生 `Chest.IsLocked`，原生开箱以 `Chest.UsingChest` 判断占用。服务端在主线程处理开箱、槽位变更和 Mod 目标包。原生允许开箱时依次发送 40 个 `SyncChestItem`、开箱消息及其他客户端使用的占用通知。见 [Chest API](https://docs.tmodloader.net/docs/stable/class_chest.html) 和 [MessageID 文档](https://docs.tmodloader.net/docs/stable/class_message_i_d.html)。

`WorldChest` 验证原版 `Containers`／`Containers2` 的 2×2 瓦片与原生容器对象。扫描以 AI 当下位置为中心，最多左右各 24 格、上下各 12 格，经过视线检查后列出最多 16 箱。发现记录绑定控制者、角色代次和当前世界，60 秒游戏时间后过期。扫描只返回左上角坐标、名称、类型／样式、锁定和占用状态。取存与查询各由当前真人控制者以精确指令授权一单。模型宿主不参与授权。

`ChestOrder` 使用 `TerrainRoute` 前往可站立的候选点，期限为 1,200 tick。读取和提交需要角色存活、有效目标、原生交互距离和畅通视线。锁定、被占用或被替换的宝箱立即失败。停止、接入新任务、死亡、失去控制权和离开世界撤销在途授权。提交使用服务器现有更新阶段，AI 无需占用真人开箱 UI 或伪造客户端操作。

取存按指定 Item ID 和精确数量，按源槽位顺序处理，目标先尝试兼容堆叠再放入空槽。事务使用物品副本及 tModLoader 的拆分、堆叠接口。不同前缀或存档属性的物品分槽处理，收藏及未加载物品跳过，AI 只使用普通背包 0–49 槽。所有槽位拟定后再次核对授权、目标、范围、占用及原槽状态，并在同一更新调用内提交两边库存。数量不足、容量不足和提交前异常均放弃拟定结果。正常的原生开箱会从服务器重新下发最新槽位，无需向未开箱客户端广播内容。AI 背包以服务端库存和现有查询为准，沿用世界档案的保存流程。

本地中文入口解析明确的发现、查询和取存口令。箱名或列表序号映射到发现记录，物品名复用原有配方入口的注册物品解析，接受阿拉伯数字和常见中文数量。当前控制者原样重发最近一条普通取存口令只查询回执，显式「再」可在上一单结束后授权新单。结构化入口支持递增请求号和回执。第三方物品需要遵守 tModLoader 的克隆和堆叠契约，第三方钩子对库存副本以外的副作用无法由库存事务回滚。当前范围为可信本机 Host & Play、普通未锁宝箱和现有地表导航。玩家授权的自主制作和补给复用这个入口。个人储物、机关宝箱、模组容器、跨会话授权和模型自主取箱留待后续。客户端原生开箱、正常重进和异常退出恢复仍需实机。 [宝箱验收步骤](testing.md#普通世界宝箱实机验收) · [共享取料](#设施记忆共享授权与自主制作)

### 11A 智能仓储

[本地委托](../Common/Multiplayer/MultiplayerTasks.Warehouse.cs) 经控制者的 `QueueGoal` 进入同一个 `WorldWorkOrder` 槽。[WarehouseOrder](../Common/WarehouseOrder.cs) 只持有本单的箱实例列表、逐箱观察、待搬槽位、在途货物凭据及子步骤。沿用身份、停止版本、危险暂停、输入仲裁和唯一终态。模型没有新增写入技能。查询物品或类别也要逐箱到场，会接替旧任务。「仓库进度」只读当前任务。

- **范围与节奏**。接单固定 AI 附近 49×25 格的可见普通箱，可用已有施工矩形语法收窄到最多 24×12。箱体完整落入，单箱名称必须唯一。发现与扩容总数最多 16 箱，避免一次委托过大。父单 54000 游戏更新，访箱 1200，施工 1500，避险也计入时限。这些限制只约束委托。每步调用原 `ChestOrder` 的路线和到场检查，查询或写后更新 `FacilityMemory`。过期快照不授权。当前目标变化时刷新这一箱再分配，最多八次，防止持续争用。已携货时发现冲突直接中止并报告槽位。
- **分类与分配**。[WarehouseLayout](../Common/WarehouseLayout.cs) 按任务物品及原生特殊排序标记、钓鱼、工具、饰品、护甲、弹药、武器、矿石图格及金属锭、种植标记及药草、设施、建筑、消耗与材料属性判定。缺证据归未分类，怪物掉落按用途归类。模组物品同规则。分类入口可追加覆盖规则，尚无用户配置界面。规划只接收容量、类别、槽位标识、数量和保护状态。大类优先，先选能容纳整个类别的箱，同等容量条件下优先独立分箱，再看已有同类堆。单箱放不下时按可用容量分摊。按配额仅搬超出的堆。布局为确定性启发式，未求最短路径。
- **事务**。[WorldChest 仓储操作](../Common/WorldChest.Warehouse.cs) 到场后把记忆槽位投影与本单独立克隆配对。整理按类别、类型、前缀、数量排序，跳过收藏、未加载和筛选外物品。堆叠比较前缀、去数量的 ItemIO 存档及原生钩子，复用 Transfer 拆分与试堆。跨箱用一个 AI 普通空槽交换真实对象，满箱可带出下一堆。提交前复查箱实例、距离、视线、占用、授权、箱名和库存。避险用药跳过在途槽，携弹药或投掷消耗武器时暂停攻击候选，仍可避险。终止保留背包实物。显式存入材料只选接单时 AI 普通背包里有 material 标记的矿锭、建材、植物和制作材料。箱名按内容及同名序号写入 Chest.name，按原生 MessageID.ChestName 发送索引和坐标。物品沿用原生开箱同步。
- **扩容**。优先归并现有库存。按普通箱容量计算每类整箱数，余量至少占一箱五分之一才另算一箱，避免零散小类触发制作。缺口每次补一箱再观察，单次至多三箱，限制花费。只用现成普通箱或通过 AutonomousCraft、CraftPlan 和 RegisteredRecipes 制作，禁止额外砍树。仅「允许仓库取料」把本单可用库存数量作为临时 SharedChest 来源，不写入长期授权。取消、换令、撤销共享授权均终止。候选取原箱同排左右 2–4 格，避开门扇，用原生家具检查和 ConstructionOrder 复核支撑、占用、选区、站位、动画及消耗。复核新实体后才纳入本单。站点、材料或位置不足时按现有容量收尾，效果未知不重放。
- **后端范围**。11A 的整理和命名仅针对普通箱。11C 复用分类，集中网络无需搬出再分箱。

### 世界施工与设施操作

目标版本为 Terraria 1.4.4.9／tModLoader 2026.10.3.1。对照本机程序集的 `Player.PlaceThing`、镐墙锤击及容器消息路径。原生玩家放置依赖选中栏、`Player.tileTargetX/Y`、物品冷却、支撑和场景限制。本项目在服务器的任务更新阶段使用虚拟 Player 的普通背包、合法站位和现有停止版本。只在复用 `IsTargetTileInItemRange` 时临时替换并还原共享目标字段。真人鼠标、`Main.myPlayer` 和虚拟 Player 的坐标均不用于冒充本地放置输入。 [WorldGen API](https://docs.tmodloader.net/docs/1.4-stable/class_terraria_1_1_world_gen.html) · [TileObjectData API](https://docs.tmodloader.net/docs/stable/class_tile_object_data.html)

- `ConstructionRequest` 解析中文及 `build` 指令。单点施工开工前以 AI 当下位置为准，目标限于左右各 24 格、上下各 12 格。拆除多格对象和门使用原设施图格范围。任务依据已有角色、世界、控制者、停止版本和路径系统推进。工具更换、状态失效、目标改变及支撑变化都会在执行前重新检查。相邻施工指令也遵守前一材料或工具的使用间隔。
- `WorldConstruction` 用原生 `WorldGen.PlaceTile`（非强制）、`PlaceWall`、`TileObject.CanPlace/Place` 和 `PlaceChest` 写入世界。多格尺寸、原点、材质样式与锚定取自游戏注册。成功要求实际图格和必要容器注册相符，并确认扣除一件材料。先经过材料消耗及放置条件检查。遇到已发生的部分变化会报告部分结果，保留实际世界状态。
- 精确拆除调用虚拟 Player 的 `PickTile` 或 `PickWall`，按工具时间分次推进。锤击遵循 `CanPlayerSmashWall` 及原生墙体伤害，镐击遵守 `CanKillTile` 和镐力。限制可能导致相邻设施掉落的拆除，保护锁箱、非空箱和正在打开的箱。掉落由原生规则生成，记录同次执行观测到的目标掉落，不计作 AI 已拾取。
- 普通门使用非强制原生开关，并核对门图格类型实际转换。服务端提交后同步受影响图格及邻接帧。宝箱另外发送原生 `ChestUpdates` 注册或移除消息。快照 `state.construction` 区分已接单、是否调用原生操作、结果、材料与掉落。客户端展示与重进仍以实机为准。 [联机消息](https://docs.tmodloader.net/docs/stable/class_message_i_d.html)

放墙不再一律要求前景为空。拆墙仍需原生可拆、可见、可达，且不能破坏依赖墙面的带帧设施。魔杖预览显示选区几何，具体图格可施工性继续由原生规则和服务端订单复核。 [实机验收](testing.md#世界施工与门实机验收)

普通方块和背景墙的附着条件在接单及提交时检查。空目标格中心被挡住时，同样检查是否能看见目标的开放面，执行时仍需满足原生物品距离。完全封闭的区域不会因这条检查得到施工站位。

放置、镐击和锤击在选定实际材料或工具后，由施工订单按原生物品动画时长记录动作。现有角色状态包同步当前手持物和动画帧，客户端角色镜像交给 Terraria 的物品使用姿势绘制。服务端在动作结束时复核材料、站位、目标和授权，再走现有图格编辑路径。施工动作期间保持原生使用按键释放，叫停或避险会清除尚未提交的动作。授权部署工作台也走同一个施工订单。

独立宝箱任务和施工遇到迫近敌人时暂停，允许自卫。安全窗口结束后重查目标、站位和授权，再继续原单。独立任务的原总时限继续计时。

### 第十三批批量施工

建材补给沿用 `CraftBatchOrder` 的最低库存模式。施工命令分别授权取用成品和按配方制作，接单与缺料回执明确展示模式。最低库存的缺额按原生配方整批补齐，剩余成品留在 AI 背包。备料仍是同一施工订单的子阶段，成功后才继续原来的图格计划，实际制作会计入备料收据。

- 魔杖把两个角转为坐标命令，直接坐标使用同一服务端校验。[ConstructionBatch](../Common/Construction/ConstructionBatch.cs) 只持有有限计划、进度和回执，通过 StartWorldWork 取得已有目标的授权、避险与取消。固定期限 54000 Tick，单步 1500 Tick 且不超父期限。尺寸限制控制计划、复核与回执规模。普通单格工作保留附近窗口。批次在明确框内分步推进，候选站位纵向搜索放宽到 96 像素，提交仍检查原生距离和视线。
- 第一角确定后，魔杖在客户端读当前鼠标图格并使用与锁定相同的含端点矩形计算。边框按世界坐标绘制，尺寸标签在屏幕坐标下保持可读。超过 24×12 的预览变色并显示实际尺寸，无法锁定。只有锁定选区会用于生成施工命令。
- 先对照图格估算净需求。可选 CraftBatchOrder 补给模式复用箱访问、一次性配额、MagicNetwork.Take、AutonomousCraft 和 CraftPlan。先取现货，再按许可用现有站点加工，结构木材最后补足。无自动采集或回存。半途供料失败保留已取、已制物品。余料、掉落和实际入包分开处理。
- 每次推进至多一次施工动作。每步复用 ConstructionOrder 的选槽、动画间隔、TerrainRoute 和 WorldConstruction。独立铺设可把暂时缺支撑的步骤移到末尾，一轮没有进展就停止。存在依赖的替换按镐拆泥土、再放木材执行，拆前重查种类。当前步遇部分变化或异常立即结算。逐步更换路线实例，避险清理当前路线，恢复复查。终态按图格和前背景层核对最终状态。
- 魔杖的「搭桥」「搭平台」「搭平台桥」归入同一个单行木平台方案。平台放置在原生物件检查之外，按安装版玩家放置规则检查附近 3×3 图格或该格背景墙。已有屋顶或平台可作为后续格的连接，悬空格会等相连的一格落地再复查。重发按现有同材质平台复核净需求与实际扣料。
- 木屋利用已有完整地面或补齐地基，从右墙向屋顶及左墙施工。背景、工作台、座椅和光源之后最后放左门。使用注册原点和完整占地。结构成功后同步调用 WorldGen.StartRoomCheck、RoomNeeds 和 ScoreRoom，以向导作为普通 NPC 检查类型。读取原生失败原因、家具类别、邪恶环境、占用和可住点分数，绝不写入 NPC 住所。检查失败报告已完成结构及原因，不自动拆改周围建筑。
- 2026.10.3.1 用签名绑定私有 ItemCheck_UseMiningTools_TryPoundingTile，沿用 HitTile、锤击循环与坡面钩子。坐椅、睡床、活板门和开关分别走 SitDown、StartSleeping、ShiftTrapdoor、HitSwitchAndSync。对带线或致动器的开关、活板门、拆除和锤击拒绝授权。真实站位交互由原生方法判断。设施休息状态属于 Player，未改出生点。
- 标准实心块与墙按加载器注册范围检查。模组桌椅、光源仅接受注册在对应 RoomNeeds 类别、尺寸不超过 5×5、无专用放置钩子的非容器非告示牌家具。拆除拒绝独立 TileEntity。未证明任意第三方回调兼容。容器仍走原版箱的注册和保护。

### 设施记忆、共享授权与自主制作

`FacilityMemory` 以左上角图格、类型、样式和名称记设施，保存发现、确认及库存确认的 UTC 时间。普通箱发现只记录外观。合法开箱及取存完成后保存槽位、注册物品标识、堆叠、前缀和保护标记。施工确认的宝箱和工作台等进入记忆。局部可见调查、站点靠近和箱体身份检查提供新证据。历史库存允许过期，自动制作只用它选择访问目标。

版本化记忆嵌入现有 AI 档案标签，沿用世界 GUID、世界修订和角色 GUID 校验，旧档案从空记忆开始。最多保留 256 设施，库存快照上限是每箱 40 槽。原生宝箱对象只在当前世界运行中有可比较的实例身份。重进后，同坐标同样式的箱仍可能已被替换，因此只有一次新的合法访问才能确认里面的物品。

共享授权绑定控制者、角色代次、世界运行会话和当前宝箱实例。仅查询授权可复查箱。取料授权包含读取该箱及转移一个物品类型的数量上限，只有成功入包才扣额度。对同一箱体重复授权只查询现有额度。同一坐标重建后，可重新扫描并明确授权新箱。授权不落盘，死亡、退出、控制者变化或主动撤销清除。自动取料复用 `ChestOrder` 的站位、锁、真人占用、实际库存及事务检查。

`CraftPlan` 用普通背包余额、共享快照、现有原生采木和受支持配方模拟可执行步骤。按配方组分配真实物品种类，跨依赖共用模拟余额。逐层防环，按搜索计数、执行栈余量、重规划次数和总期限限制工作量。成品要求精确数量，中间件允许按原批次向上取整。优先用现有库存，缺料先查授权来源，采木成本更高。只执行当前计划的首个动作，随后用真实余额重规划。计划中的每个宝箱先实际复查，单次提交仍重新校验。精准配方与材料分配传入既有库存事务。

通用自主制作支持多个同时邻接的制作站及下述可安全执行的注册配方。已邻接的制作站可直接使用。记忆站点和授权箱在接单位置或当前位置的水平 48 格、垂直 20 格内可成为目标，仍受局部寻路限制。自主自然采集限普通木材，矿石可从背包或授权箱获得。部署支持玩家明确指定图格的工作台，完成后重新检查邻接。换装可手持本次制作的一件武器或工具，也可穿戴一件成品护甲或饰品，并核验实际成品及原生角色更新结果。

父任务共享停止版本，推进采集子任务并记录已成功的取料、采集、冶炼或施工。近敌时暂停，允许现有自卫并在安全窗口后继续。访箱和工作台部署的子任务时限随避险延长，父任务总时限继续计时。停止、换令、死亡或撤权结束旧单，已入包与已施工成果保留。状态桥的 `autonomousCraft` 带动作记录与终态。 [实机验收](testing.md#合作开荒与基础能力集中验收)

### 11B 通用自主制作与装备清单

**原生边界**。对照安装的 Terraria 1.4.4.9／tModLoader 2026.10.3.1 程序集。`Main.CraftItem` 克隆注册模板、应用随机前缀、执行 `Recipe.Create`、调用 `RecipeLoader.OnCraft` 并处理鼠标物品。直接调用 Create 会读 `Main.myPlayer` 的背包、开启容器及本地玩家的模组材料，还使用静态已消耗列表。这些状态不属于服务端 AI。旧的条件、ModItem 和回调统拒用于避免身份串用及不可回滚副作用。单站限制来自旧接近器，六层、32 步、32 个配方及 16 个组成员来自旧搜索策略。配方的实际数量、组关系、全部邻接要求和条件以当前注册表为准。

**注册及条件**。[CraftingRequest](../Common/Crafting/CraftingRequest.cs) 解析显示名、原版中文、内部名、稳定注册名及本次会话的数字 ID。重名返回候选标识。设施记忆仍按注册键保存库存，模组站另存完整注册名，缺失时放弃该历史记录。配方要求的图格加入已知制作站类型。实际路线沿用 CraftingStationApproach 与 TerrainRoute。多站候选合并查找，提交前用 AI 的 Player.AdjTiles 核对每一个邻接位。可见或记得各站不保证存在共同站位。

[上下文适配](../Common/Crafting/RegisteredRecipes.Context.cs) 按条件实例区分原生昼夜、困难模式、已核对的 Boss 和事件进度。原生四种液体条件读取 LocalPlayer，故改取 AI 的 adjWater、adjLava、adjHoney、adjShimmer，水还接受原生水槽。条件需在规划和实际执行时达成，不会主动搜索远处的液体或群系。只直接读取 Main 或 NPC 静态布尔字段的简单第三方条件也可评估。未知玩家、界面、群系或任意委托保留查询和限制码，不试运行。

**事务**。[RegisteredRecipes](../Common/Crafting/RegisteredRecipes.cs) 用同一最大流预留完整注册需求，记录材料组匹配到的实际槽位。逐次制作按分配生成真实消耗副本。原生炼药桌回调依赖 LocalPlayer，改用 AI 的 alchemyTable 和相同的逐件三分之一节约规则。其余准入消耗回调走 RecipeLoader.ConsumeIngredient，不能增加扣料。产物沿用注册模板克隆和原生前缀，再用显式消耗列表及独立空物品调用四参数 RecipeLoader.OnCraft，按原生顺序进入配方回调和 Item.OnCreated。核对堆叠、数量、配方、库存属性、角色和授权再发布 AI 背包，既有同步路径不变。没有切换全局玩家或鼠标物品。

本版只接受常规模组模板和极窄的附加回调。只识别完整方法体为一次常量赋值的受限形式，包括消耗数量、成品 damage／rare／value、ModItem 自身整数状态。无法识别的方法体、会执行的未知前缀和外部全局创建回调等返回限制码。11C 对可避开的堆叠回调改用独立空槽。该检查针对本机编译形态，不能证明任意第三方代码安全，仍依赖正常克隆、存档和加载契约。制作准备异常时清单以未知结果终止，禁止自动重试。

**清单和预算**。[本地入口](../Common/Multiplayer/MultiplayerTasks.CraftBatch.cs) 经 QueueGoal 绑定 [CraftBatchOrder](../Common/Crafting/CraftBatchOrder.cs)，复用 WorldWorkOrder 的停止、换令、危险让位及终态。上限 12 项、54000 次游戏更新。先由 ChestOrder 实访最多 16 个材料箱，一次性 SharedChest 额度只在本单内生效。各项共用余额及已完成成品槽保护。每项交给 AutonomousCraft，最多 128 次决策和原有 12600 更新期限。每次只执行计划首步，按实际库存和额度再算。默认不采集。「只用备料」禁止递归制作中间件。

[CraftPlan](../Common/Crafting/CraftPlan.cs) 对当前注册表做本次决策的临时分组，使用同一份模拟库存、来源余额和分支副本。每次决策共用 1100 个搜索计数，递归路径防环并检查剩余执行栈。对根配方扣留本项目标产物后按清单顺序前瞻，优先让更多后续项可制，再比较取料和制作成本。剩余预算低于一半时不再启动新的前瞻项。该策略不保证全局最优。无解时区分条件、站点、材料、循环及搜索预算，成功决策不代替实际容量检查。

**交付**。按产出收据锁定槽、数量和属性。入箱复用 11A 到场访问和精确单槽存入。交给玩家时最多接近 1200 更新，在 96 像素内确认领取人有普通空槽，再由 MultiplayerInventory 原生丢出并广播，记录 partial／handoff_pending，未证明真人拾取。换装由 AutonomousCraft 和 EquipmentCheck 验证。只在授权时回存本单可追踪的余料，优先记录来源箱，新制中间件余额使用首个材料箱。冲突或目标满则保留实物并报告。11C 允许显式授权的网络作为材料来源或交付目的地。

指定普通箱的清单只在精确存入成功后计入成品数量，回执记录箱名、坐标和每种实际入箱的成品。成功时由制作订单在聊天回执和队友消息中发布同一份交付结果。部分交付只确认已提交的实物，继续提示未完成的交付。

### 11C 魔法存储

**适配版本**。本机创意工坊 2563309347 的 2025.7 包为 Magic Storage 0.7.0.11，Info 声明 SerousCommonLib@1.0.6.2，本轮加载 1.0.7。核对本机 DLL 与 [上游标签 027bd63](https://github.com/blushiemagic/MagicStorage/tree/v0.7.0.11)。[MagicNetwork](../Common/MagicNetwork.cs) 按版本运行时绑定。项目没有模组引用或捆绑 DLL，缺失或其他版本拒绝专项操作。普通箱和背包保留原路径。

**发现与权限**。[本地入口](../Common/Multiplayer/MultiplayerTasks.MagicStorage.cs) 扫描 AI 当下 49×25 格内可见的 TEStorageHeart、TEStorageAccess、TECraftingAccess，用 GetHeart 的实体去重。多个核心必须给坐标，单个网络选择最近的适用访问点。FacilityMemory 记录可见设施标签，不缓存网络写权限或把网络库存逐点持久化。沿用普通箱的 2×2 可见性、原生距离、候选站位及 TerrainRoute。订单绑定访问点、核心、普通单元、控制者和 AI。复查图格、实体、连通性、assignedNetwork 和 [SecuritySystem](https://github.com/blushiemagic/MagicStorage/blob/v0.7.0.11/Common/Systems/SecuritySystem.cs) 对两者的即时权限。网络正在被真人使用、权限变化或拓扑改变时中止。未提供密码代理、无限单元、便携或远程端点。

**网络存取**。通过 [TEStorageHeart](https://github.com/blushiemagic/MagicStorage/blob/v0.7.0.11/Components/TEStorageHeart.cs) 的 GetStoredItems 和 GetStorageUnits 观察集中库存及启用单元空槽。保护收藏和未加载物品。原生按类型及前缀定位，故同键混有受保护物品或不同存档数据时整组拒绝自动取用。普通存取用带 Player 参数的 TryDeposit 和 TryWithdraw，按返回量与实际增减核对，再走 NetHelper.SendRefreshNetworkItems。槽位同步由原生单元负责。一次处理一堆，订单 3600 更新，指定数量上限 99999，记录最后 64 笔网络变化。容量不足时报告已转移数量。

**制作**。[上游界面](https://github.com/blushiemagic/MagicStorage/blob/v0.7.0.11/UI/GUIs/CraftingGUI.Crafting.cs) 使用本地玩家、选中配方、全局界面缓存和可选递归模拟。[服务端](https://github.com/blushiemagic/MagicStorage/blob/v0.7.0.11/NetHelper.cs) 接受材料与产物列表。这里由原有 CraftPlan 做唯一一次依赖决策，每步取得真实库存，普通箱仍须到场取料。网络制作只用选定制作访问点的实际 stations、核实的原版站点替代、液体来源、雪地模拟器、墓碑及 Biome Globe。通过 Mod.Call("Get Campfire Condition") 核对篝火条件实例。未调用客户端区域改写逻辑，不改 Main.myPlayer、鼠标或 AI 邻接位。第三方环境模块、无限材料、客户端筛选及专属配方模拟不在支持范围。

[事务绑定](../Common/MagicNetwork.Crafting.cs) 将本步相关的网络材料投影追加到 RegisteredRecipes 的预留输入，最多 100 堆以限制流图规模。成品仅在真实 AI 背包内预排容量。SecuritySystem 的 AccessContext 是不可装箱的 ref struct，用一个短动态方法绑定创建、调用及 finally 释放。以 AI 槽进入上下文，调用与上游收包相同的 [HandleCraftWithdrawAndDeposit](https://github.com/blushiemagic/MagicStorage/blob/v0.7.0.11/CraftingGUI.cs) 提交网络消耗。成品由统一事务在 AI 背包确认。清单完成后按需单独回存，避免混淆已有物品或被下一项提前消费。完整扣料但返回异常时按逐键实测扣量结算一次。部分扣料按实测缺口核对原生退料和保留材料，停止并记 unknown，不重放。外部模组任意写入、进程崩溃及回滚本身失败没有跨模组原子性保证。

**钩子**。沿用 tModLoader 的逐物品 GlobalHookList 枚举。安装程序集的 Item.Prefix(-1) 对不可附魔或可堆叠成品在前缀回调之前返回，故只在能实际掷前缀时检查相关回调。有未验证的堆叠处理器时保留既有堆并另用空槽。继续走 RecipeLoader.OnCraft 和原生消耗路径。没有扩大旧方法体指令白名单。无法核实的外部创建、实际前缀、消耗及任意玩家谓词仍受限。后续专项适配应按实际注册条件或已核实的模组接口扩展。[验证](validation.md#11c-魔法存储专项验证)

### 第十二批原生物品和功能装备

按安装的 tModLoader 2026.10.3.1 与 Terraria 1.4.4.9 核对。以下入口均从控制者的 QueueGoal 进入 QueueSurvival，沿用已有控制者、角色、停止版本和世界校验。服务器游戏线程上即时交换物品或调用快捷操作，跨帧使用由 SurvivalUse 持有，装备观察由 EquipmentCheck 持有。模型没有新增写权限。

- 单击由 DemoPlayerSystem 清理旧输入后选实际背包槽并按一次。ItemCheck_Inner 按 useStyle、useTime、useAnimation、ItemLoader 及原生冷却执行。明确使用可尝试满血、满魔或已有增益的合法物品，可能耗费物品。自主恢复仍要有收益。仅确认消耗而无可测效果时报告部分结果。Buff 免疫、限时增益、成长上限和工具、武器分流保留。右键替代、自动重复、未知蓄力释放均未纳入单击。魔力、弹药和射击仍经 NativeCombat。悠悠球按已有武器实例与攻击序号引导，结束或停止时撤销自己的 channel，原生 AI 回收。钻头由 NativeMining 管理。
- 魔镜、冰镜、手机、回家模式贝壳电话和回忆药水在动画内走 RecallFromItem。原生逻辑对远端槽也会执行，故在两段动画判断复核当前持有物和授权，禁止客户端镜像重放。使用前核对出生点。跟踪同次 Player.Spawn 前后坐标和原槽差额，回忆药水期望消耗一瓶，其余期望零。停止可撤销未提交的返回，已经发生的位移和扣量保留。原生位置通过现有 DisplaySync 距离阈值处理。
- 普通背包坐骑走 ItemCheck 的 CanMount 和 SetMount，装备槽走 QuickMount，过滤意外回退到背包中其他坐骑。启用兔子和史莱姆。移动输入和旧路线在接单时清除。NativeMotion 在 JumpMovement 记录实际速度、加速度、跳跃、重力、下落上限、湿身和坐骑类型，换型后旧采样无效。骑乘中不预测步行跳跃，TerrainRoute 在特殊运动续行前检查骑乘。碰撞高度、浮力和坐骑物理由原生处理，未规划骑乘路线或飞行。
- 五个固定 miscEquips 槽按原生宠物表、Cart、mountType 和 projHook 分类，原物品实例对换。原版固定槽没有饰品扩展槽的解锁逻辑。沿用 ItemIO 存档并保存 hideMisc，旧档默认隐藏两个宠物。客户端从状态包读取五件功能装备、坐骑类型和一个宠物标志字节。原三位用于狗哨、暗影珠和瓶中精灵，新增三位表示铃铛实际选中的蓝、粉、绿仙灵增益。第三方标准槽分类可用，独有装备槽及特殊效果未验证。
- Player.Update 对远端槽略过 UpdatePet 和 UpdatePetLight，故在装备刷新时为已启用的指定物品调用原生入口。UpdateBuffs 保留 Puppy、ShadowOrb、Wisp 的所有者适配，并为三色仙灵共用的生成分支补齐所有者判断。仙灵铃铛由原生 UpdatePetLight 选色，服务端沿用同族的增益、实体和权限核对，NativeCombat 的既有发射物入口广播同主实体。实际照明走原生射弹和客户端光照系统。召唤和解除最多观察 120 Tick。换装或解除清对应增益，实体按原生机制退场。离场清理仍归权威槽的已支持宠物。

### 角色成长与生存整备

- `NativeSurvival` 接收已有服务器任务授予的一次物品输入，为该虚拟 Player 补上 `ItemCheck` 的增益、库存扣除、坐骑及代表性永久成长所需的所有者分支。恢复量、饱食、Buff、药水冷却和成长限制由原生代码及适用的 tModLoader 钩子处理。每次核对实际消耗、恢复量、Buff 或成长计数。原有 `NativePlayerInteractions` 负责虚拟角色限时 Buff 的原生计时与清理。 [tModLoader Player API](https://docs.tmodloader.net/docs/stable/class_player.html)
- `SurvivalEquipment` 负责功能护甲及原版饰品槽的校验、物品实例交换和适装判断。槽位解锁、专家／大师模式、饰品互斥和 tModLoader 装备钩子均参与检查。卸装需要普通背包空位。服务器走原生装备与套装更新后核对目标实例和防御。客户端状态包附带十个护甲饰品槽、五个功能装备槽的显示数据与魔力。 [tModLoader 装备钩子](https://docs.tmodloader.net/docs/stable/class_item_loader.html)
- 近敌或有明显环境伤害且生命显著不足时优先考虑治疗，安全时提高用药门槛。候选按有效恢复、溢出与紧迫度选择。战斗中的受支持法杖按需补魔，特殊种子的饥饿应急可选择食物。自动恢复保留原任务授权，重新核对状态、库存和冷却后发出一次输入。停止、换令、死亡或换控制者会使待执行的使用授权失效。
- 近战支持无发射物的普通原版挥砍与已有铜短剑路径。远程支持直射普通弓及木箭、烈焰箭（`FlamingArrow`）、霜冻箭（`FrostburnArrow`），魔法支持宝石法杖。原生弹药入口决定顺序及消耗，魔力用只读检查判断可用性，实际支付由原生攻击处理。明确指定武器的当次命令锁定类型。自主选择以是否够得到目标、能否消耗资源、现持武器、出手速度及距离综合判断。
- 指定补给复用 `AutonomousCraft` 的共享授权、实时箱内复查和注册配方规划。原版恢复用品及箭矢以最低库存为目标。固定产量配方允许按一批向上取整。装备整备每条命令只执行一次明确升级，保留已有套装，并按探索或战斗需求考虑适合空槽的代表性饰品。旧木剑组合保留原有指定材料、命令和采集行为。新版自主制作使用通用装备技能穿戴其实际成品。
- 同一世界档案延续 `ItemIO` 保存功能装备、前缀、自身库存及成长计数，也保存当前可持久化的原版限时 Buff 和治疗冷却。旧档缺少这两个字段时按无记录恢复。共享授权、手上的旧使用任务和补给委托均以本次运行会话为界。

当前范围是原版功能装备槽和代表性武器。特殊召唤、持续引导、爆炸弹药、自动脱离危险液体和模组自定义装备槽留待后续。具有标准自身恢复或限时 Buff 属性的模组消耗品可按明确指令进入原生使用。每种模组的额外行为以其钩子及游戏实测为准。

## Agent与开发入口

### 技能目录、授权和执行

真人指令产生 **Goal**，它确定可以尝试达成的目标及权限。`MultiplayerTasks.Skills` 定义 **Skill** 的标识、参数、读写模式、授权判断和实际调用。服务端接单才创建 **Task**，并绑定当前世界、角色代次、控制者、停止版本及宿主租约。路径、按键及物品使用属于执行器内的 **Action**。**Result** 由实际库存、物品入包或世界事实确认。接单可查询，终态与提交证据单独返回。

| 类型 | 已开放技能及约束 |
| --- | --- |
| 只读 | `query_state` 给出 AI 状态、装备、手持和活动。`query_inventory` 给出槽位、总量、可用量与收藏保护。`query_facilities` 分开即时观测和历史记忆，沿用视距和设施范围。`query_nearby_items` 提供有期限的附近掉落引用。`query_recipe` 使用注册配方、材料组和原生邻接检查。 |
| 持续写入 | `pickup_item` 只允许真人明确授权类型的一堆掉落物。`collect_wood` 只接受真人委托的准确数量，使用原生工具、原生掉落及实际入包。 |
| 单次事务 | `craft_item` 必须匹配已授权的物品和产量。仍由 `RegisteredRecipes.TryCraft` 检查材料、设施、收藏保护和提交时的库存状态。 |

Python 先读取当前绑定目标的 **服务端目录**，将授权项及参数提供给模型。输入信封的目标、角色与宿主身份由宿主填入。服务端再校验版本、数据类型、参数范围、当前租约、安全动作占用和领域前置条件。目录中的 `ready` 只给出调用前能廉价确认的状态，依赖具体参数的条件在请求时验证。设施接口只返回箱的识别信息，现有共享箱授权继续属于本地任务。

宿主按服务端目录的读写模式处理每一轮工具调用，最多收四个调用。只读调用按顺序发往服务器，每个回包关联各自的调用 ID。随后最多执行一项写操作。遇到多项写操作会在派发前拒绝这些写操作，已确认目标终态时也不再写入。

#### 本地与 Agent 共用拾取

真人聊天或面板指令在服务器定位一个现存对象，调用 `StartPickup`。结构化 `pickup_item` 先核对真人许可和观测引用，再调用同一个入口。前者直接接管，后者在首个合法写入时接管待委托。接下来都由 `MultiplayerPickup` 和 `WorldWorkOrder` 驱动地面导航、终态和原生入包归因。模型宿主离线时，本地入口照常可用。

本地拾取接受带物品名和左右方向的口语目标。仍有歧义时，服务端列出最多四个候选的名称、数量和相对 AI 的位置，等玩家在目标输入中答序号。备选只是一份观测，最多有效 1800 Tick，绑定控制者、世界、角色代次及停止版本。选择时复核原地面对象、类型、数量、范围和背包空间。随后走已有指定拾取入口。

#### 查询、选择与持续执行

1. 真人下达「让模型拾取木材」，目标仅许可木材一堆。Python 读取目录。模型用 `query_nearby_items` 比较观测结果，选择授权匹配且有空间的对象。服务端对完整的附近搜索结果检查授权类型，返回给模型的掉落物引用最多十二个。确认没有授权物品时，宿主直接回报未找到并结束待执行委托。
2. `pickup_item` 核实服务器引用仍在同一目标和观测窗口内，实际槽位、对象及类型仍匹配，才返回接单。下一轮按键和导航由游戏线程推进。宿主通过 `skill-status` 询证。
3. 原生入包后，服务器返回带真实数量的终态。同目标重复提交同一引用返回已有请求状态，换引用不能开启第二次拾取。启动回包丢失时，宿主查同目标收据。证据不足时记录未知。成功或停止后的最近收据在当时的角色、控制者和宿主租约内短期可读，旧收据只用于对账。

#### 自主制作的采集子任务

父任务按当前注册配方和实际库存确定缺口。`BeginCollection` 为子采集分配独立 ID，绑定父 Goal、原父执行器的结果回调和不晚于父任务的期限。遇险时沿用原来的采集暂停与复工，掉落实例归因保留。恢复前复核当前授权和工具。子任务结束只把实际入包交还绑定的父执行器，由父任务检查新库存并选择下一步。玩家取消会撤销父任务和子任务，终结时清除旧掉落实例的归因表，已入包物资保留。

自主制作的访箱与部署也包含父子 ID。子步骤提交前重新检查父授权、当前步骤身份及箱许可。避险延时受父期限约束。采集、访箱和部署仍保有各自的领域证据与回调，组合任务由既有本地逻辑推进。

#### 维护入口

先读 [服务端注册与校验](../Common/Multiplayer/MultiplayerTasks.Skills.cs)，再读 [拾取接管及询证](../Common/Multiplayer/MultiplayerTasks.PickupSkill.cs) 和 [共用持续任务](../Common/Multiplayer/MultiplayerTasks.WorldWork.cs)。加入技能时，先确定可观察的完成事实和授权来源，再定义最小参数与期限，优先接现有执行器。最后对照 [宿主技能工具](../agent/run.py) 的目录消费、结果查询和模型报告。新增写技能时，先验证未授权、重复提交、停止和响应丢失，再提供给模型。

### 有界异步复合计划

`最多砍十个木材，然后做一把木剑` 由服务器从同一句话提取明确的采木上限和一件成品，安装现有 `PlanRun` 的采木、制作两步。先使用已有木材，原生采集只补配方缺口，超出缺口的掉落量留在地面。制作沿用已有的靠站、邻接检查和扣料事务。此类固定顺序可在宿主离线时执行。停止或换令仍通过共用计划身份及子步骤结束路径。

`plan craft 24 1 8` 委托制作一把木剑，可授权至多八份采木请求。此批只接纳一件能用普通木材通过受支持单材料配方制作的装备。`plan wood 10 10` 把现有可用木材补至十个，可拾取附近木材或进行有界采集。参数由服务端解析，模型选择步骤，普通聊天无法获得复合写权限。计划不能取箱、施工、制作其他物品或替换授权。

- 目标持有原身份、授权、绝对期限及一个 `PlanRun`。计划从 0 开始版本，每次获准提交只替换尚未执行的后续步骤。单版本最多六步，整个目标最多三次提交版本。总期限为 12,000 个游戏 Tick 和 210 秒墙钟，两者取先到。每个持续步骤另有现有领域超时。
- `plan-status` 给出计划 ID、版本、当前步骤、实际收据和用于下一次推理的观察 Tick。Python 将提出计划时的版本和观察 Tick 带入 `plan-submit`。服务器校验两者、计划授权和预算。旧版本不得替换仍在执行的步骤。重复提交同一 ID 和内容只返回当前记录。
- 各步骤发放独立的任务 ID。游戏线程顺序推进原生采集、拾取及配方事务，完成步骤保留父目标。进入下一步前重验角色、权限、物品对象、库存、配方与设施。地理范围锚定接单位置。资源预算在子步骤开动时扣留，失败和重新规划不会归还已分配额度。若原生树木掉落形成实际超额入包，超额继续抵扣余量并保留证据。计划拾取入口检查整堆上限。
- 版本、步骤和任务 ID 与耗时、状态、原因码、是否提交及证据一起保存在有界内存收据中。最近一单计划的终态可由原角色、世界、控制者和宿主租约在 90 秒内重新读取。主机重启后的未知操作需要核对原生库存或日志。

玩家发出模型复合委托后，原本地任务在模型观察期间继续。模型查库存与配方，在材料充足时可只提交制作，缺料时可提交采木与制作。服务器接管后连续推进步骤。单站制作步骤在材料充足且站点已知时可先沿共用制作站路线走近，最后由原生邻接和制作事务核验。自然语言「让模型制作一把木剑」的单次制作同样使用这个订单，宿主轮询技能收据直到执行结束。采集遇险沿用治疗让位、危险暂停和安全窗口，同一子任务恢复时继续原计数。掉落已消失、配方材料不足或制作站变化时，模型计划保留之前的回执并进入有限重规划。不可确认的原生事务终止本次计划。提交回包超时只查询同一提交号。玩家停止或租约失效立即撤下原子任务，已提交成果仍可对账。随后抵达的旧模型响应失去写权限。

从 [计划接单、版本与步骤驱动](../Common/Multiplayer/MultiplayerTasks.Plans.cs) 查 `DispatchPlan`、`AdvancePlan` 和 `CompletePlanStep`，再看 [宿主观察与提交](../agent/run.py) 的 `read_plan`、`execute_plan` 及异步模型循环。增加一类步骤时，先定义可继承的授权与累计预算，再复用领域执行器，明确提交证据、失败分类与哪些失败允许重规划。计划的原生写入仍只发生在游戏线程。

### 兼容协议与本地入口

背包查询由服务器读取当前 AI 库存。物品交付按槽计划数量，对副本走原生拆分和地面生成，验证各堆后才写回库存并广播。指定拾取绑定地面槽位和物品对象，核对同一次原生拾取的地面剩余及背包增量。

普通对话使用独立请求和回复 ID，绑定世界、角色代次、控制者及宿主，独立于目标和停止版本。默认由内置 C# 运行时 [BuiltInAgentCore](../Common/BuiltInAgent/BuiltInAgentCore.cs)（兼容外部 Python 宿主）读取 [chat.md](../agent/prompts/chat.md) 并接收服务端 `chat-poll` 附带的只读环境观察（含世界天气事件、玩家血量/存活/相对距离、AI 背包空位及附近可见发现），维护按世界与角色代次隔离的短期多轮对话记忆，且不提供游戏工具；状态类问答由服务器直接回复。每次只接受一条聊天请求。默认开启正常队友行为（`MultiplayerTasks.ActionsEnabled` 不再依赖专用启动脚本），测试控制开关（`TestControlsEnabled`）默认关闭。服务端 [AmbientReactions](../Common/AmbientReactions.cs) 与纯逻辑 [AmbientDialogue](../Common/AmbientDialogue.cs) 统一负责 59 类情境（439 句无重复台词）的离线反应与分级冷却：地表天气与昼夜按深度门控，群系切换带 2.5 秒停留迟滞，Boss 击杀通过 `AmbientBossKillObserver`（`GlobalNPC.OnKill`）与脱战区分，低血与背包空位带迟滞，玩家状态（残血/阵亡/复活/溺水/负面状态/走散）直接读取控制者权威对象，周边发现严格限制在可视线段范围内并按坐标/实体去重，木屋/仓库整理/制作完工触发后勤里程碑；消息经 `MultiplayerProbe` 的 `SpeechKind` 发给控制者，在客户端 [CompanionSpeech](../Common/CompanionSpeech.cs) 绘制头顶气泡并写入 [MultiplayerControlPanel](../Common/MultiplayerControlPanel.cs)「记录」页，高优预警与在线聊天同步进入原生聊天栏。

Python 与游戏线程之间的命名管道和身份字段见 [多人协议](multiplayer-probe.md)。真人停止在服务器直接生效，宿主收尾通过原目标身份申请清除输入。

API请求在网络线程运行，游戏请求由宿主串行处理。等待API时仍检查取消；迟到响应不继续动作，但不承诺服务端请求被取消或不计费。工具仅开放受限命令，不接受任意shell或代码。

模型短任务每轮选一个工具动作，宿主等待结果后提供最新观察。模型结束只记录流程状态，报告保留观察、动作和实际证据。服务器本地战斗直接按物理动作和原生命中推进。

模型木材采集由同一个 `WoodCollection` 持续运行。真人委托绑定目标木材数量，模型用授权目标身份提交一次 `collect-wood`。宿主在心跳线程继续续租的同时，每 0.5 秒读取状态，等待服务端在 7,200 tick 内给出终态，另设 180 秒宿主等待上限。成功以匹配任务的实际入包数量为准。成功或部分失败的终态保留到宿主回报或归属失效，停止、换令和租约失效会撤销执行权并保留已拾资源。 [木材采集协议](multiplayer-probe.md#木材采集目标)

单人历史实测失焦时入口／世界可能停止响应；不能直接套到多人服务器。宿主区分暂停、tick冻结、请求未执行、结果未知与取消，恢复先对账、不盲目重放；未获stop确认保留stop_error。完整失焦恢复仍待实机，短目标成功不代表长期后台游玩已支持。

## 观察与边界

### 核心源码阅读顺序

1. 先读 [MultiplayerProbe](../Common/MultiplayerProbe.cs) 的命令分派、控制者校验和镜像，再读 [DemoPlayerSystem](../Common/DemoPlayerSystem.cs) 的生成、`PreUpdatePlayers` 和 `Stop`。这里能定位命令是否到达服务端、角色是否有权执行，以及是否发出了原生输入。
2. 读 [MultiplayerAgentBridge](../Common/Multiplayer/MultiplayerAgentBridge.cs) 的更新顺序，然后跟读 [MultiplayerTasks](../Common/Multiplayer/MultiplayerTasks.cs) 的 `QueueGoal`、`SubmitModelGoal`、`ExecuteAction`、`UpdateOwnershipAndCompanion` 与 `Advance`。新入口应复用这里的身份检查和取消语义。定位任务问题时先对照当前与待接管身份，再查具体任务的状态。
   箱务与施工顺着 [WorldWork](../Common/Multiplayer/MultiplayerTasks.WorldWork.cs) 读接单、推进和终态，再对照 [订单契约](../Common/Multiplayer/WorldWorkOrder.cs)。接入同类任务时实现领域执行、路线重置和证据，登记一个完成回调；期限、暂停和清理复用公共流程。若目标仍有效但没动，先看 [行为协调](../Common/Multiplayer/MultiplayerTasks.Behaviors.cs) 的 `inputOwner`、暂停原因、冷却和安全窗口，再查具体执行器与原生钩子。后续结构化技能可以从此取任务身份、取消以及结果语义，原生写入仍应走对应执行器。
3. 读 [MultiplayerCompanion](../Common/MultiplayerCompanion.cs)、[GroundNavigation](../Common/GroundNavigation.cs)、[LocalTerrain](../Common/LocalTerrain.cs) 和 [TerrainRoute](../Common/TerrainRoute.cs)。站位与绕行放在路线层，具体按键由输入层控制。战斗、拾取、采集和施工应先复用现有站位及结果反馈。
   排查时先看目标脚底位置和 `route.reason`，然后对照 `navigation` 的输入次数、耗时、位移及停止版本。需要新动作时，从 `DemoPlayerSystem.CaptureJumpMovement` 和原生输入边界确认能读取哪些能力、有哪些不可用状态，再为 `TerrainRoute` 加相应的站位、动作完成条件及测试。已有目标选择器可以沿用同一原生输入执行层。
4. 按技能读 [NativeCombat](../Common/NativeCombat.cs)、[NativeMining](../Common/NativeMining.cs)、[NativeSurvival](../Common/NativeSurvival.cs)、[RegisteredRecipes](../Common/Crafting/RegisteredRecipes.cs)、[WorldChest](../Common/WorldChest.cs) 或 [WorldConstruction](../Common/Construction/WorldConstruction.cs)。执行层负责原生动作、权限和结果确认。组合任务放在其上，使用前置条件及执行后的实际库存、图格或命中推进。
5. 最后读 [Python 宿主](../agent/run.py) 的 `host_tick`、`chat_interruptibly`、`execute_actions`，以及 [MultiplayerProfile](../Common/MultiplayerProfile.cs)。前者解释模型等待、身份校验和回执重查，后者解释哪些角色事实可以跨世界离开恢复。原生复用证据和问题分级见 [本轮架构审查](review-fixes.md#基础架构审查)。

服务器快照保留位置、生命、输入、库存、导航、地形、附近敌怪和有界事件。模型任务接收与当前动作相关的观察字段；本地战斗直接读取服务器 NPC 与库存。控制者和宿主令牌留在本地协议。

地表同行由服务器处理。`TerrainRoute` 在动态局部运动图中选择受支持的运动边，用原生输入执行并重新检查实际接触、装备和落点。`LocalCombat` 基于服务器最新目标位置处理明确的攻防和站位要求；命中需匹配目标出生身份、武器和攻击序号。同行、战斗和模型短目标共用停止与替换入口。

交付范围为一名真人＋一个 AI。已验证场景见 [集中清单](acceptance-checklist.md)，后续开发见 [TODO](../TODO.md)。本机程序集调查存于被忽略的 `.local/research`。
