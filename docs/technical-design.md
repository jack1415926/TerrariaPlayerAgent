# 当前技术设计与实现

目标基线为 Terraria 1.4.4.9 / tModLoader 2026.10.3.1。本文按子系统维护现行架构、模块职责、通信协议、原生机制边界与扩展入口。长期开发规范见 [AGENTS.md](../AGENTS.md)，历史阶段审查与演进脉络归档于 [docs/archive](archive/README.md)。

---

## 一、架构总览与控制边界

C# 服务器是游戏事实与动作执行的**唯一权威**，直接处理明确的同行、战斗、采集、钓鱼、制作、仓储、施工、电路、液体、工程、商店、容器、传送与召唤。**内置 C# 宿主**（`BuiltInAgent`）在后台线程异步处理自然聊天、口语意图理解与有界规划，经线程安全队列与游戏线程交互。客户端镜像、UI 面板、施工魔杖预览与头顶气泡仅负责展示与向服务端发送受校验请求，绝不直接写入世界。

```mermaid
flowchart LR
    U[真人客户端 / 私聊 / 面板 / 魔杖] -->|受校验网络包| P[MultiplayerProbe]
    P --> T[MultiplayerTasks 服务端调度]
    B[MultiplayerAgentBridge 游戏线程每3tick派发] <-->|进程内队列| H[BuiltInAgent 内置宿主]
    H <-->|HTTPS| L[OpenAI 兼容 LLM API]
    B --> S[技能与计划校验 / 口语意图回执]
    S --> T
    T --> E[领域执行器 / WorldWorkOrder / TerrainRoute]
    E -->|原生输入与受限事务| A[服务端权威 AI Player]
    A <--> G[Terraria / tML 原生物理、战斗、配方与世界]
    A -->|StateKind / AppearanceSync / Speech| V[客户端镜像、面板与气泡]
```

### 游戏线程更新顺序与任务交接
每 3 tick `MultiplayerAgentBridge` 在服务端游戏线程依次执行：派发宿主队列请求 → 核对控制者与角色归属 → 处理紧急治疗、避险与自卫仲裁 → 检查模型对话 → 推进当前任务。每一帧角色更新前 `DemoPlayerSystem.PreUpdatePlayers` 清除上帧按键，按「治疗/消耗品 → 路线/移动 → 跳跃/冲刺/矿车 → 挖掘/钓鱼/攻击」顺序写入本帧原生控制输入，由原生 `Player.Update` 消费。路线的方向和跳跃保持到本次决策周期结束（`TaskInterval`），冲刺、钩和上下车只触发一次。停止、换令或生存接管清除旧输入。

| 事件 | 服务端权威行为 |
| --- | --- |
| 本地任务接单 | `QueueGoal` 校验控制者、世界与前置条件；写操作撤销旧任务、清除输入并递增 `stopRevision`；只读查询不打断当前任务。 |
| 模型待接管与口语提议 | `SubmitModelGoal` 与 `MultiplayerTasks.Intent` 共享唯一待接管槽（`pendingModel`）。待接管与只读查询期间不抢占正在进行的本地工作；普通闲聊或状态查询通过暂存 `PreviousPending` 保留未过期的待确认提议。 |
| 执行前复核 | 每次接管与提交均重验控制者、世界会话、`actorGeneration`、`stopRevision`、宿主租约与实时对象/库存/图格。 |
| 停止、换令与失权 | 玩家停止先令消耗品归还临时选槽，再清空运行与待接管状态、递增 `stopRevision` 并清理输入；普通停止保留服从禁攻与后勤约束的自卫。控制者断线或槽位被真人占用立即取消任务、捕获档案并收起 AI。 |
| 模型短动作 | 模型停止、超时和回包清理仅能释放仍由本次输入序号持有的动作。治疗接管先记录中断再清除输入。目标取消清空短动作状态，保留原有租约、停止版本和目标复核。 |
| 战斗目标交接 | `CombatTarget` 核对 NPC 实例、类型、出生标识及傀儡图格。转火沿用当前目标 ID 与同一个战斗截止 tick。结束当前战斗清空活动绑定，明确再次攻击须复查控制者、角色代次、目标身份及距离。切换后勤或退出世界时清除历史目标。 |
| 危险暂停与恢复 | 采集、箱务、施工、电路液体、工程、钓鱼、自主制作接入统一 `SafetyPause`：遇敌释放旧路线并让位给避险/治疗/自卫，连续安全 90 tick 且冷却空闲后重查权限/对象/材料续跑；总期限持续计时，已取消任务绝不复活。 |

---

## 模块职责与扩展入口

### 隔离实机测试

[Gameplay.LiveTest](../tools/Gameplay.LiveTest/LiveTest.cs) 通过共享增量暂存区 `.local/live-tests/.build-staging/` 编译并缓存测试 `.tmod`（普通项目和 `build.txt` 排除工具目录，`LiveTestCheck=true` 供编译与无头夹具预检使用）。测试构建定义 `TPA_LIVE`，激活需 `-tpatest`、`TPA_LIVE_DIR`、对应保存路径与场景清单。测试入口不属于协议或技能目录。生产代码仅通过条件编译提供收发包、意图、导航、战斗、面板及模型传输观察点。

[编排器](../tools/Gameplay.LiveTest/run.py) 用 Windows 文件锁串行运行，Job Object 只管理本次子进程。缓存写入对 Windows 杀软短锁做退避重试且失败降级为警告不中断执行。串行队列按场次引用原报告，校验候选与存档指纹后续跑；`-Pipeline` 在此基础上支持声明式多阶段进度链（`case:checkpoint` 或 JSON 编排），每步通过并重载核验后自动把新存档喂给下一步，支持 `-Resume` 跳过已哈希核验的已完成步骤并从失败节点续跑。若目标世界附带经 `.wld` SHA-256 核验的 `<world>.checkpoint.json` 旁路元数据，编排器在启动 tML 前即完成 0.01 秒本地进度预检（`-ListWorlds` 可总览全部隔离存档）；若全部选中用例在专服 `OnWorldLoad` 即因世界进度不符被判定 `BLOCKED`，专服同样直接落盘早停，不启动客户端。客户端连接前核对本机监听端口和专服 PID。服务端仅在真实本机控制者绑定有效时准备场地。通过配对档副本启动的双端在 `PostUpdateEverything` 推进，测试文件只传达发令安排。客户端调用命令处理器、面板 `SendDraft`、队友公共消息入口或原生聊天钩子。服务端核验控制者并经原有授权和任务推进器执行。移动目标场景使用测试客户端的方向输入。场地和控制者起点仅在发令前设置，AI 的实际移动由生产输入和物理推进。

每例发送停止，检查停止版本和待处理任务后经统一 `ResetWorldAndActors` 与 `VerifyCleanFixture` 重置临时状态、时间/事件、全图敌怪弹幕、授权、设施记忆、测试掉落、角色属性与地形，脏状态直接报 `BLOCKED (dirty_fixture)`；单会话多用例的大场地场景在布场前通过 `GetCaseTerrainBounds` / `CaptureCaseTerrain` 按实际脏矩形快照并在收尾还原，防止跨用例地形残留；支持同服 `-Repeat N` 复测（以 `RunKey` 区分轮次、沿用 `baseId` 领域路由）。状态清理用于隔离测试，不能作为生产取消通过的证据。任务中断、重发与恢复均在同例内先验收后清理。重启用例与 [存档推进检查点](../tools/Gameplay.LiveTest/Checkpoint.cs)（`-CheckpointWorld`）均进入 tML 2026.10.3.1 `DedServ_PostModLoad` 的原生退出保存分支；后者按用例真实脏矩形（覆盖 `boss-wof` 2800 格灰桥及四柱 72 格高空等全量场地）保存战场地形与角色档案检查点，单用例原生击杀 `PASS` 后还原并存盘重启，重载期以独立 `_checkpoint` 会话核对世界 `UniqueId`、进度旗标与角色检查点一致后按 SHA-256 原子导出不可变 `.wld`/`.twld` 及 `.checkpoint.json` 旁路元数据，避免跨重启 Tick 污染原用例。

[服务端与客户端证据](../tools/Gameplay.LiveTest/Session.cs) 记录发包序号、控制代次、阶段变化、生存与异常状态（`potionDelay`、`ctrlDead`、排除良性场地/装备光环后的真实战斗 `debuffs`、引导/开火占空比 `firingPct`、低血漏喝药计数 `missedHealTicks`）以及离散 `phase` / 数值 `progress`；收尾时由 C# 端按本次实测出现过的全部实体统一输出一份 `id-names` 动态名称字典（自动覆盖原版与第三方模组 NPC/弹幕/Debuff）。常规运行每 12 Tick 采样状态，每 6 Tick 采样位置及客户端镜像，长测降低频率。直接命中和弹射伤害由命令来源、攻击序号、武器和目标实例关联，受击事件同步附带原生 `npcType`、`npcName`、`projName`、`potionCd`、`ctrlDead`、`debuffs` 与完整按键输入（含 `controlDown`），满血 Boss 同步按帧分账非 AI 环境伤害（`envDamage`）并单列控制者死亡数。领域订单按请求时点、目标身份和收据核对实际变化。[汇总校验](../tools/Gameplay.LiveTest/evidence.py) 会隔离断链或重复记录，再按同步与声明式契约独立验证客户端与主输出占比。[报告分析](../tools/Gameplay.LiveTest/analysis_report.py) 负责时序、异常归组、Boss/事件/探索专项诊断视图（按 `npcType` 拆解目标伤害 Top-N、自适应时长桶宽分段 DPS、低血未喝药与 Debuff 告警、离散阶段连续耗时统计）、任意时间窗/受击点切片、跨场次历史账本与逐致伤源 Delta 对比。测试用 [HTTP 处理器](../tools/Gameplay.LiveTest/LiveHttp.cs) 在后台线程计数，不访问游戏对象。

[Boss 声明式规格与布场核验](../tools/Gameplay.LiveTest/BossFixture.cs) 用单一 `BossKitSpec` 数据表统一驱动布场与核验，同时在召唤前独立审计权威 Player、进度门禁、槽位合法性（无重复饰品、至多一对翅膀、肉前禁用恶魔之心槽）与按原生装备标志推导的合法被动增益，避免多处复制 `switch` 漂移；并由 [无头夹具自检](../tools/Gameplay.SelfCheck/Suites/LiveTestFixtureChecks.cs)（`--suite fixtures`，已集成进 `-Validate -CompileCheck`）在不开服前提下校验全部 Boss 夹具、昼夜被动增益、脏矩形地形包含关系、武器/词缀/门禁一致性及非 Boss 战斗夹具。套件将 19 项满血 Boss 攻坚独立划入 `boss-full`（与快速 `combat` 隔离），困难模式满血 Boss 复用合规非治疗观察者护甲与场地底石室降低站桩死亡噪声，同时由独立的 `combat-heal-ctrl-dead`（`survival` 套件）专门回归控制者阵亡复活期的战中喝药逻辑。正常收尾默认经 [日志读取与压缩](../tools/Gameplay.LiveTest/trace_io.py) 做 SHA-256 校验的无损 `.jsonl.gz` 归档，离线回放（[replay.html](../tools/Gameplay.LiveTest/replay.html)）支持场地边界与平台叠加、速度矢量、输入/药水 CD/开火/Debuff HUD、里程碑跳转与非 Boss 路线卡点热区标注。

新增场景在 [工具目录](../tools/Gameplay.LiveTest) 的 JSON 数组定义输入、预期、入口、布置与 Tick 上限，在相应领域文件实现。可用 `requires` 引用更早的场景，依赖未通过时跳过。切勿用历史描述替代收据。运行说明见[专服实机自动化](testing.md#专服实机自动化)。

### 领域模块

> 源码阅读推荐顺序：`MultiplayerProbe` → `DemoPlayerSystem` → `MultiplayerAgentBridge` & `MultiplayerTasks`（含 `Behaviors`、`WorldWork`）→ `TerrainRoute` & `LocalTerrain` → 具体领域执行器 → `BuiltInAgent` & `MultiplayerProfile`。

| 领域与核心模块 | 权威状态所有者与公共入口 | 扩展边界 |
| --- | --- | --- |
| **多人入口、权限与显示**<br>[MultiplayerProbe](../Common/MultiplayerProbe.cs)、[DisplaySync](../Common/DisplaySync.cs)、[MultiplayerControlPanel](../Common/MultiplayerControlPanel.cs)、[CompanionSpeech](../Common/CompanionSpeech.cs) | `MultiplayerProbe` 持有控制者绑定、四类权限校验、联机包与 `SyncOnePlayer` 保护；客户端持有镜像、`DisplaySync` 插值、面板与头顶气泡。 | 新协议沿用版本化包、控制者校验与序列去重；客户端永不取得世界写权限。 |
| **角色生命周期与原生输入**<br>[DemoPlayerSystem](../Common/DemoPlayerSystem.cs)、[NativePlayerInteractions](../Common/NativePlayerInteractions.cs) | `DemoPlayerSystem` 持有权威 `Actor`、槽位、代次、输入序列与当前定位；原生 `Player` 持有实体事实；`PreUpdatePlayers` 统一写输入。 | 新原生动作接入 `DemoPlayerSystem` 输入序列，共享引擎静态字段仅在窄调用窗口内暂存并 `finally` 还原。 |
| **外观与角色定位**<br>[CompanionAppearance](../Common/CompanionAppearance.cs)、[CompanionAppearanceUI](../Common/CompanionAppearanceUI.cs)、[CompanionRole](../Common/CompanionRole.cs)、[CompanionDifficultyScaling](../Common/CompanionDifficultyScaling.cs) | `DemoPlayerSystem` 持有运行期外观与模式（战斗/后勤）；`CompanionDifficultyScaling` 负责最小作用域多人难度缩放排除。 | 新增角色配置挂入 `CompanionAppearanceUI.ExtensionContainer` 与 `MultiplayerProfile` 版本化子块。 |
| **移动与多模式寻路**<br>[GroundNavigation](../Common/GroundNavigation.cs)、[LocalTerrain](../Common/LocalTerrain.cs)、[NativeMotion](../Common/NativeMotion.cs)、[NativeDash](../Common/NativeDash.cs)、[NativeGrapple](../Common/NativeGrapple.cs)、[NativeMinecart](../Common/NativeMinecart.cs)、[TerrainRoute](../Common/TerrainRoute.cs) | `TerrainRoute` 持有增量运动图、动态扩区与步骤执行；各 `Native*` 在权威角色更新内采样真实能力与钩子适配。 | 新运动方式作为 `TerrainRoute` 边接入，分离物理能力、安全走廊与搜索预算，并纳入 `ClearMovementIntent`。 |
| **任务调度与行为仲裁**<br>[MultiplayerTasks](../Common/Multiplayer/MultiplayerTasks.cs)、[WorldWorkOrder](../Common/Multiplayer/WorldWorkOrder.cs)、[MultiplayerTasks.Behaviors](../Common/Multiplayer/MultiplayerTasks.Behaviors.cs)、[ModelInputSession](../Common/Multiplayer/ModelInputSession.cs)、[LocalDecision](../Common/Multiplayer/LocalDecision.cs)、[MultiplayerCompanion](../Common/MultiplayerCompanion.cs) | `MultiplayerTasks` 持有前台目标、待接管槽与 `WorldWork` 槽；`Behaviors` + `LocalDecision` 仲裁治疗、避险、自卫与同行。`ModelInputSession` 仅在服务端验权后执行模型短动作，记录实际发出的输入序号、攻击次数、命中和中断。 | 新持续工作继承 `WorldWorkOrder` 复用期限、暂停、取消与收据；约束与权限始终先于评分。 |
| **战斗、生存与召唤**<br>[CombatSession](../Common/Multiplayer/CombatSession.cs)、[LocalCombat](../Common/LocalCombat.cs)、[CombatWeapon](../Common/CombatWeapon.cs)、[CombatRisk](../Common/CombatRisk.cs)、[NativeCombat](../Common/NativeCombat.cs)、[NativeCombat.Persistent](../Common/NativeCombat.Persistent.cs)、[NativeYoyo](../Common/NativeYoyo.cs)、[NativeSurvival](../Common/NativeSurvival.cs)、[SurvivalEquipment](../Common/SurvivalEquipment.cs)、[NativeSummon](../Common/NativeSummon.cs)、[SummonOrder](../Common/SummonOrder.cs) | `CombatSession` 维护当前目标绑定、上一次可复核的攻击对象与本地战斗实例。`LocalCombat` 推进明确战斗，`CombatRisk` 负责弹幕/接触风险预测，`NativeCombat` 校验攻击权限、归因与持续召唤/受控射弹，`SummonOrder` 负责 Boss/事件召唤。 | 所有武器与召唤物必须经 `NativeCombat.CanActorFight` 与后勤/禁攻检查，第三方武器按注册样本与 `CombinedHooks` 接入。 |
| **采集、捕捉与钓鱼**<br>[WoodCollection](../Common/WoodCollection.cs)、[SurfaceMining](../Common/SurfaceMining.cs)、[ResourceTiles](../Common/ResourceTiles.cs)、[NativeMining](../Common/NativeMining.cs)、[CritterCapture](../Common/CritterCapture.cs)、[NativeFishing](../Common/NativeFishing.cs)、[FishingOrder](../Common/FishingOrder.cs)、[FishingInspector](../Common/FishingInspector.cs)、[FishingSpot](../Common/FishingSpot.cs) | `WoodCollection` 推进采木/采矿/采药，`CritterCapture` 与 `FishingOrder` 走 `WorldWorkOrder`；入包归因以来源与真实库存差为准。 | 扩展资源或渔具复用原生挖掘/浮漂归属校验，禁止以挥动动画替代实际入包。 |
| **制作、仓储与 Magic Storage**<br>[Crafting/](../Common/Crafting/)、[WorldChest](../Common/WorldChest.cs)、[ChestOrder](../Common/ChestOrder.cs)、[WarehouseOrder](../Common/WarehouseOrder.cs)、[WarehouseLayout](../Common/WarehouseLayout.cs)、[FacilityMemory](../Common/FacilityMemory.cs)、[MagicNetwork](../Common/MagicNetwork.cs) | `RegisteredRecipes` 持有注册配方查询与库存事务，`CraftPlan` / `AutonomousCraft` / `CraftBatchOrder` 推进规划；`WorldChest` 与 `MagicNetwork` 处理箱与可选存储网络事务。 | 所有配方与箱务共用提交前重验与收藏保护；`FacilityMemory` 仅作候选提示，永不代替实时权限或库存。 |
| **施工、电路、液体与工程**<br>[Construction/](../Common/Construction/)（`ConstructionWand`、`WorldConstruction`、`ConstructionBatch`、`NativeWiring`、`WiringPolicy`、`NativeLiquid`、`WiringAndLiquidOrder`、`EngineeringOrder`、`EngineeringPolicy`、`TemporaryFacilities`） | 统一经 `WorldWorkOrder` 推进；单格/批量施工复用 `ConstructionOrder`，电路/液体走 `WiringAndLiquidOrder`，长工程走 `EngineeringOrder`。 | 新工程保持逐格原生破坏/放置、硬度与保护核验；电路检测不得将超预算未完检当成安全。 |
| **NPC 商店、容器与传送**<br>[WorldNpcShop](../Common/WorldNpcShop.cs)、[NpcShopOrder](../Common/NpcShopOrder.cs)、[NativeContainer](../Common/NativeContainer.cs)、[ContainerOrder](../Common/ContainerOrder.cs)、[NativeSurvival](../Common/NativeSurvival.cs) | `NpcShopOrder` 与 `ContainerOrder` 走 `WorldWorkOrder`，传送复用 `NativeSurvival` 与 `MultiplayerTasks.Survival`。 | 依赖 `Main.LocalPlayer` 的原生钩子仅在游戏线程窄窗口映射哨兵槽并还原；严禁将 Boss 召唤物当容器开启。 |
| **AI 宿主、技能、计划与环境反应**<br>[BuiltInAgent/](../Common/BuiltInAgent/)、[MultiplayerAgentBridge](../Common/Multiplayer/MultiplayerAgentBridge.cs)、[MultiplayerTasks.Skills](../Common/Multiplayer/MultiplayerTasks.Skills.cs)、[MultiplayerTasks.IntentSkills](../Common/Multiplayer/MultiplayerTasks.IntentSkills.cs)、[MultiplayerTasks.Plans](../Common/Multiplayer/MultiplayerTasks.Plans.cs)、[AmbientReactions](../Common/AmbientReactions.cs) | `BuiltInAgentSystem` 通过进程内队列异步收发，租约由 `AgentHostLease` 管理；服务端目录掌握全部技能与计划权限。 | 后台线程严禁触碰游戏对象；新技能先复用本地执行器，再注册服务端参数与权限校验。 |
| **持久化与会话**<br>[MultiplayerProfile](../Common/MultiplayerProfile.cs)、[WorldSession](../Common/WorldSession.cs) | `MultiplayerProfile` 绑定世界 GUID 与 `WorldFileMetadata.Revision`，使用 `ItemIO` / `TagCompound` 存取角色数据、设施记忆与第三方扩展饰品栏（含卸载防丢溢出槽）。 | 扩展格式保持旧档兼容；运行时连接令牌、租约与共享箱授权永不落盘。 |
| **第三方 MOD 生态兼容**<br>[Compat/](../Common/Compat/)（`ModCompatRegistry`、`ModAccessorySlots`、`ModProgressionCatalog`、`ModCompatLogic`） | `ModCompatRegistry` 在 `PostSetupContent`/`PostAddRecipes` 统一探测已加载生态 MOD 与接口签名；`ModAccessorySlots` 经 tML `AccessorySlotLoader` 通用适配第三方饰品栏；`ModProgressionCatalog` 经 `BossChecklist`/`FargowiltasSouls` 官方 `Mod.Call` 接入动态 Boss 进度与召唤物注册。 | 零编译期强依赖与 fail-closed 降级；优先复用 `SurvivalEquipment`、`GrowthAdvisor`、`NativeSummon`、`MagicNetwork` 与 `MultiplayerProfile`，不新建平行执行器。 |

### 扩展示例

1. **新增一种特殊运动能力**：在 `Native*` 钩子中按 `(ActorGeneration, EquipKey, SpeedKey)` 采样真实物理能力并定义失效条件 → 在 `TerrainRoute` 新增边类型，显式分离物理行程、安全走廊与每帧 CPU 预算 → 将输入清理接入 `DemoPlayerSystem.ClearMovementIntent` → 回归普通移动、跟随、战斗及停止换令。
2. **新增一种带世界写入的领域任务**：定义纯 C# 策略解析与单测（接入 `Unit.SelfCheck`）→ 实现继承 `WorldWorkOrder` 的订单执行器（支持 `PauseForSafety`、逐格/单次提交前重验与幂等收据）→ 经 `MultiplayerTasks` 接入三入口，再按风险决定是否开放给 `IntentSkills` 确认提议 → 补齐 `Gameplay.SelfCheck` 正常/失败/取消/后勤与 MP1 权限用例。

---

## 二、多人权威角色、MP1 权限与同步

- **ModSide 与 tModLoader 自动同步**：模组声明 `side = Both`（包含 `ConstructionWand` 内容物品、自定义联机包、镜像与 UI）。实查 `ModNet.SyncMods` 确认：服务端在握手阶段下发全部 `Both` 模组的 `(Name, Version, Hash)`，未安装或版本不一致的客户端自动下载启用并重载进服；服务端未装本模组时客户端自动禁用。
- **槽位分配与让位**：真人由原生 `Netplay.FindNextOpenClientSlot()` 从 `0` 向上分配；权威 AI 由 `DemoPlayerSystem.Spawn` 从 `254` 向下选取空闲槽位。`NativeCombat.IsVirtualSlotClaimed` 统一检查连接状态，真人占槽时服务端立即保存档案、取消任务并让位。
- **晚加入与多端镜像修复**：原生 `NetMessage.SyncOnePlayer` 会把虚拟 AI 槽误判为离线并广播 `PlayerActive(aiSlot, 0)` 及 `PlayerDisconnect`。`MultiplayerProbe` 挂载 `On_NetMessage.SyncOnePlayer` 仅拦截权威 AI 槽位，改为向新客户端直发 `AppearanceSyncKind` 与定点 `StateKind`。客户端 `DisplaySync` 保留 12 条快照（120 ms 播放延迟、最多 150 ms 外推、0.5 s 判 stale、96 px 瞬移重置），并结合实心/坡面与穿门记录做显示防穿模。
- **MP1 四类权限角色**：`ServerAdmin`（本机房主 `RemoteAddress.IsLocalHost()`）、`Controller`（绑定 `slot + Player + ISocket + controllerToken`）、`DelegatedOperator`（预留入口，默认关闭）、`Observer`（其他真人）。Host & Play 仅房主可建档/恢复及执行 `/tpamp llm`；独立专服由首个建档/恢复者绑定控制权，远端非管理员严禁查看 `llm.json` 路径或配置。控制者断线后 `PreUpdatePlayers` 立即撤单存盘并 `ResetController()`，重连换槽可恢复。
- **实体与槽位复用安全**：
  - 钓鱼浮漂通过 `On_Projectile.SetDefaults` 清理旧 `TrackedBobber`，回收前核对 `TrackedBobber`、所属 `Player`、代次、`identity` 与未占槽位；钓鱼、召唤、回城、电路传送以及 `MultiplayerTasks` 服务端常规循环（每 60 tick 一次，且在启动 Boss 战斗时立即执行）复用 `NativeFishing.RefreshServerBiomes`，在临时 `SceneMetrics` 上扫描和更新，并在 `finally` 恢复原对象，避免专服虚拟角色在地下丛林等群系因 `Zone*` 未刷新而触发世纪之花等群系首领狂暴。Terraria 1.4.4.9 / tML 2026.10.3.1 的 `Player.UpdateBiomes` 在计算纯净区前会访问专服缺失的 Stardust 滤镜。仅专服权威 AI 在原版区域更新后跳过视觉段，执行原生 `BiomeLoader.UpdateBiomes` 和 `InZonePurity`。版本升级须复核 IL 定位、群系结果和全局恢复，再核查专服日志。
  - 战斗射弹 `WeaponShot` 绑定 `Identity`，`CombatHitProbe` 在默认构造、`SetDefaults`、`OnSpawn` 轮换非空 `SpawnIdentity`；`NativeCombat` 另挂窄作用域 `IL_Projectile.Kill`（Terraria 1.4.4.9 / tML 2026.10.3.1），仅对当前权威 AI 已归因且不破坏地形的友好战斗射弹（`ProjectileID.CrystalBullet` 89 生成 `CrystalShard` 90、`ProjectileID.HolyArrow` 91 生成 `HallowStar` 92）放行 `owner == Main.myPlayer` 门控并继承战斗归因，其余掉落与破坏分支保持原样，升级版本须复核 IL 定位及 `combat` 套件中的衍生射弹用例。`BuiltInAgentSystem` 正确释放 `CancellationTokenRegistration`，对话上下文按 `controllerToken` 隔离。

---

## 三、移动与多模式统一寻路

- **核心链路**：`DemoPlayerSystem.CaptureJumpMovement` 在权威 AI 原生起跳前采集 `NativeMotion`（换代、过帧、液体、坐骑、重力/缓落变化即失效）。返回目标以 `SettleDistance - GroundNavigation.Tolerance` 预留水平收尾距离，保持原到达判据。远距离跟随具备可用冲刺或附近轨道时进入路线比较，冲刺启动以原生负 `dashDelay` 为据，滑行结束偏离预测落点时从实际位置重规划。平地直线跟随采用 `FollowMovement` 滞回与 `GroundNavigation` 减速刹停；穿门经 `NativePlayerInteractions` 驱动原生 `DoorOpeningHelper`。
- **短时等路**。仅普通手动跟随在局部搜索预算用尽或无局部路线时，若双方落地、水平相距不超过 32 格、脚底高差不超过 2 px 且干燥直路不通，`MultiplayerCompanion` 保留原指令 300 tick。每 15 tick 最多复查 64 个半格样点，不重开搜索，通路恢复后沿用原跟随移动。返回、自主跟随、事件协防、允许摔伤的跟随及危险落差拒绝不进入等待。换令、停止和身份失效沿用原清理。避险期间 `SafetyPause` 记录是否发出暂停提示，冷却期间略过的提示不会触发孤立的复工消息，实际恢复计时不变。
- **地面移动衔接**。对照本机 Terraria 1.4.4.9 / tModLoader 2026.10.3.1 的程序集 IL，城镇 `AI_007_TownEntities` 使用行走预测、`StepDown` / `StepUp`、前方净空和转向分支，地面敌怪 `AI_003_Fighters` 的部分分支比较旧位置、累计受阻、逐层检查前方实块再选择跳跃或转向。队友只借鉴提前观察与分级处理。单格台阶交给 `Player.Update`，跟随仍用 64/40 px 滞回与 12 tick 反向确认，返程不延迟转向。普通水平输入连续受阻 6 tick 后，`AdjustMovement` 按前方逐格净空与当前跳跃采样选择短按时长，最多尝试两次。未采样时沿用保守高度和默认按键时间。
  - 路线边由 `TerrainRoute` 独占恢复。一次失败只重规划一次，步行卡住时可反向找站位或验证同向跳跃。其他动作若仍在起手点一格内，首步避开同动作、同锚点、终点相差一格以内的失败候选。落到另一层后重新计算；普通跳跃或绳索候选被排除时继续比较其他可用动作。坐骑改变时由原特殊动作的条件检查结束不兼容输入。沿用每片 192 个工作单元与 0.75 ms 软预算，单次搜索最多 72,000 单元、1,024 个标签。
  - 跟随或返程持有普通水平输入、双方同高且站稳时，`TerrainRoute.RunningJumpPress` 只在接近采样跑速（85%–110%，每帧不超过半格）时按当前横速估算。前探 48 px 检查超过一级台阶的墙，墙跳按四格净高选按键时长，跨沟要求前方 16、32 px 都缺支撑并短按。最多检查 60 帧的身体碰撞、液体、跌落风险、落点左右一格及刹停余量。阈值限定预测适用范围，拒绝时保留原有走法。按键经 `TryGroundJump` 和原生起跳前复核，落地以实际接触为准。
  - 对远处同层或一格内高差的目标，未骑乘、无脚蹼且余气至少一半时，在浅水底站稳后每 8 px 验证支撑、水体和身体净空，最多探 96 px。连续可走至少 48 px 才直接涉水，64 px 内的一格岸沿可尝试原生出水跳。两者均复用 `CanReuse` 和 `TrySwim`，首步失败或条件不满足时回到原有运动图。
  - 共享路线仅对直接生成的 96 px 同高直行段，在剩余不超过半段、目标不变且前方连续可走时用 `ExtendMoveTo` 续接。保留冲刺和轨道比较、计划起跳点、门前接近、最终刹停和输入代次检查。跟随末段若旧路点短缺超过到达容差，及时更新，避免先停再补走。
- **增量运动图与动态扩区（`TerrainRoute`）**：
  - 初始窗口左右 256 px、上下 384 px，按边界证据可扩区最多 6 次（每次水平 +128 px、垂直 +192 px）；单帧软预算 192 工作步 / 0.75 ms，总预算 72,000 工作步 / 1,024 标签 / 180–360 tick；持续跟随按 900 次活跃更新无新 16 px 单元判 `route_no_progress`。
  - 统一融合 `Walk`、`Jump`、`Drop`、`Fall`、`Rope`（`±3` 格含崖边下抓竖井与跳抓悬垂绳）、`ExtraJump`（读取 `ExtraJumpLoader.OrderedJumps`）、`Grapple`（含地面与空中接力，适配 `QuickGrapple`/`AI_007` 与 403 轨道钩）、`Flight`（按实际 `wingTime`/`rocketTime` 与 `empressBrooch` 无限飞行、着陆制动）、`MountMove`（全量原版与 `ModMount` 坐骑及无限悬停）、`Swim`（含浅水有底支撑起跳出岸）、`Dash`、`MinecartBoard`/`Ride`/`Dismount`。
- **原生矿车与轨道（`NativeMinecart`）**：挂载 `IL_Player.GrappleMovement` 放行 403 `TrackHook` 原生上车，空矿车槽对齐默认木矿车（校验专家/大师限制），支持 `UsingSuperCart`，按 `TileID.MinecartTrack` 帧数据追踪坡道/岔路拓扑并到站下车。
- **冲刺能力解耦与安全走廊（18.1P `NativeDash`）**：
  - 挂载 `On_Player.DashMovement` 按 `(ActorGeneration, DashType, EquipKey, SpeedKey)` 采样真实位移；撞墙截断不污染无遮挡位移。
  - `EvaluateCapability` 严格区分物理行程（`EstimatedReach`，已采样无固定上限，未采样由实时跑速/减速运动学估算）、安全走廊（`SafetyCorridorReach`）与搜索每帧 CPU 预算（分块 128 px 通道扫查 + 比例候选点）。
  - 通过 3-tick 原生双击序列触发，不改 `player.position`；克苏鲁护盾（`dashType=2`）与日耀甲（`dashType=3`）执行全走廊敌怪/落点/过冲检查，后勤/禁攻禁止朝敌怪方向冲刺；未知第三方 `dashType` 或未完整扫描标为 `UnverifiedMod`/`Uncertain*`（`IsSafe=false`）。

---

### 自主行为与效用仲裁

[自主设置与候选](../Common/Multiplayer/MultiplayerTasks.Assistance.cs)只保存当前世界、控制者及角色代次下的权限、冷却和观察结果。指令模式不建立运行状态。设置通过原面板目标包和队友消息入口进入服务端。缺少箱名时复用 `IntentRun`、`AskLocalChest` 和原箱实例校验。需要确认的权限绑定提议时的模式会话，撤销后再切回也不能使用旧答复。宿主技能目录不包含授权操作。

- 原生动作、生存输入、攻击权限和前台所有权先于效用比较。空闲时通常每 60 tick 从装备、弹药、生命、治疗物品、位置、玩家活动、可见掉落、事件、群系和探索记录生成可行候选，授权变化可提前复核。仅对获准且当前可访问的箱子评估物资。补箭用 `CraftPlan` 对实际库存与邻近制作站做只读预检。环境发现沿用 `AmbientReactions`。
- `LocalDecision.Choose` 同时比较原有基线、防御、撤退和新增候选，保留紧急抢占、短时保持和切换差值。跟随效用随距离增长，拾取扣除距离与出行风险，补箭按缺口和取料成本计分，探矿考虑已有矿点。相同需求未解除时只提醒一次，提醒间至少相隔 1,800 tick。决策不轮询模型。
- 跟随归 `MultiplayerCompanion` 持有。其他许可在启动前扣除并绑定到 `Goal`，经原拾取、仓储、准备计划或探索计划推进，提交时复验身份和绑定。工作中不重复发令，玩家战斗会触发自主任务的安全让位。完成后同类任务冷却 600 tick，失败或取消冷却 1,800 tick。诊断快照保留当前仲裁和最近一次空闲评估，两者采样时机不同。模式与许可不写入存档。

## 四、战斗、生存、角色定位与 Boss 召唤

- **角色定位与多人难度缩放（15.2P `CompanionRole` / `CompanionDifficultyScaling`）**：
  - 解耦 `Player.active`、`AllowCombat` 与 `CountInDifficultyScaling`，提供「战斗队友」（老档默认）与「后勤助手」两种模式。
  - 实查 `NPC.ScaleStats` 仅在专家/大师（及旅行 ≥ 2.0×/FTW）按 `GetActivePlayerCount()` 缩放 Boss 血量并透传 `NPCLoader.ApplyDifficultyAndPlayerScaling`。后勤模式保持 `Player.active=true`，仅在 `On_NPC.GetActivePlayerCount`、`IL_Main.StartInvasion`/`CanStartInvasion`、`IL_DD2Event` 与 `IL_DropOneByOne` 中排除该 AI；Boss 战、入侵或持续攻击期间锁定模式切换，永不篡改已存在 Boss 血量。
- **战斗决策与全武器原生适配（`LocalCombat` / `CombatWeapon` / `NativeCombat`）**：
  - 观察范围统一 480 px；普通自卫警戒 160 px、守位 112 px、跟随牵引 144 px、禁移 0 px 严格隔离；仅在玩家明确下达事件协防（如血月、南瓜月、霜月）且事件进行中时，`MultiplayerCompanion.CanEngage` 允许在不扩大移动范围的前提下对 480 px 内可见事件敌人主动还击。明确任务绑定 NPC 实例与 `SpawnIdentity`（及多节首领共享的 `npc.realLife`），普通怪不自动换同类；支持 1–20 次指定命中；自卫每 12 tick 重评且原目标加权防抖。月亮事件协防时，320 px 机动范围内对可攻击的波次敌人的防卫优先于常规跟随，紧急避险仍由原仲裁决定。距控制者 144 px 内的安全地面可以守位；控制者在下方掩体内时优先由原路线执行器返回可站立的屋顶。
  - 原版木箭遇水时，`CombatWeapon.Estimate` 按半速、最长 40 次更新估算短弧射程，`LocalCombat.TryAim` 对瞄点和沿途碰撞采样使用同一估算。超过尝试射程时沿用原有站位选择。该估算用于避免远射反复落空，实际命中和弹药消耗按原生结果确认。
  - 玩家明确下达的事件协防由 `MultiplayerCompanion` 持有。控制者倒下时记录队友所在位置作为临时防守中心，复活后清理旧路线并重新会合。寻路受阻后间隔 60 tick 再试。仅在同一权威 Player、控制者、停止版本、持续事件下，已观察到的 AI 死亡允许自然重生后接续相邻代次的协防，原有按键、目标、防卫与路线不复用。死亡期间仍检查事件结束。停止、换令、角色替换、权限失效及退出世界清除协防。普通跟随、其他任务及模型授权不跨死亡恢复。
  - 月亮事件协防沿用 `MultiplayerCompanion` 选敌和 `CombatRisk.TryEvaluateKite`。可攻击的事件首领在 360 px 内获得额外优先级，紧迫威胁仍先处理。事件首领和 224 px 内的波次敌人可提前触发机动，队友站在封闭掩体上方平台且处在 320 px 协防范围内时可就地守卫。原有禁攻、存活、目标有效性和输入所有权检查继续生效。
  - [BossTactics](../Common/BossTactics.cs) 是无状态的战术观察。按本机 Terraria 1.4.4.9 `NPC.VanillaAI_Inner` 校对原版类型和 AI 样式，覆盖一阶段全部 11 个肉前/困难模式 Boss（史莱姆王、克苏鲁之眼、世界吞噬怪、克苏鲁之脑、蜂王、骷髅王、血肉墙、毁灭者、双子魔眼、机械骷髅王、世纪之花）及高阶首领（石巨人、猪龙鱼公爵、光之女皇 `AI_120_HallowBoss`、拜月教邪教徒、四座天界柱 `LunarTower*`、月球领主与月亮事件小首领等）。每次决策读取当前 NPC，无跨帧阶段缓存；`LocalCombat.IsBossEncounterActive` 在史莱姆王传送、克脑一阶段无敌、公爵三阶段隐身传送、天界柱护盾期及月总零接触伤开核期保持绑定不中断，`CombatSession.Includes` 按高阶首领部位与天界柱小怪扩展（排除邪教徒分身）。克眼样式 4 的 `ai[0]` 为 0、1/2、3 时分别处于初形、变身和二形，悬停时留出最后 48 tick 走位准备期，专家/大师二形低血识别连冲状态；克脑一阶段按 `dontTakeDamage` 识别变身/清飞眼期、二阶段转追击。
  - 骷髅王样式 11 与机械骷髅王样式 32 复用 `ai[1]` 区分悬停（800/600 tick 前留 48 tick 准备期）、旋转追击、白昼追击与退场；样式 12 的手与机械臂按 `ai[1]` 校验所属头部。大师/专家「击败机械骷髅王」未点名头部时优先击杀激光臂消除高频激光，「击败骷髅王」优先清双臂，点名头部时严格锁头。持续原版 Boss 战在 `CombatRisk.TryEvaluateKite` 中结合原生平台/沥青跑道、起跳/翅膀升空、下按+跳原生悬停翼高速巡航（`Player.GetWingStats().HasDownHoverStats`，适用于悬浮板、贝特西之翼等）、快速落台回燃料（`VerticalMode=-2`）、平台下穿与空中/地面冲刺（`NativeDash.AssessAirborneDashSafety`）执行连续拉扯与边沿折返，并由 `DemoPlayerSystem` 在路由输入后执行 6 帧双击冲刺窗口、`TerrainRoute.PreserveCombat` 与 `DemoPlayerSystem.ContinueAttack`（覆盖持续 Boss 战全部远程射击武器含非连发弓/枪）保持移动与输出不互锁。若手臂或障碍位于射击连线上，`LocalCombat.ClearInterveningAppendage` 选择最大净空瞄点；目标暂离等待期仅做垂直或原地避险，不横向冲出场地。
  - 普通战斗上限 1,200 tick，沿用横向 480 px 活动边界与 544 px 交战半径。玩家明确以「击败」开头且不指定次数的原版 Boss 持续战独立放宽活动窗口：普通平台跑道风筝半径 1,600 px（硬边界 1,920 px）、非沥青追踪半径严格保持 960 px；脚下检测到原生 `TileID.Asphalt` 跑道或宽平台空桥（`LocalCombat.HasWideSkybridge`，检测起点两侧 `±120`/`±180` 格平台）时自动启用长程拉扯模式（风筝半径 3,200 px、硬边界 3,680 px）；光之女皇、公爵、邪教徒与月球领主等宽场首领追踪半径为 2,200 px，沥青跑道下贴地保速并按相对接近速度短跳跨过迎面 Boss/弹幕；血肉墙沿地狱长桥单向推进（追踪半径 2,400 px，按间距 440–620 px 控距防跑超）。持续战按难度和首领设置无有效命中保护窗口（大师 10,800–18,000 tick）。`CombatSession.Includes` 筛选本次战斗目标，`LocalCombat.RecordDamage` 只在本地截止点前收到已归因的正伤害时刷新窗口。普通攻击仍用 1,200 tick 上限，外层订单、租约与权限不续期。目标暂离追踪半径时撤销旧输入，通常最多 120 tick 内仅避险。明确击败毁灭者时允许全部体节离开范围最多 480 tick，原实例返回才可继续；等待不续期，离场、取消和换令沿用原终态。
  - 双子魔眼样式 30、31 按 `ai[0]` 区分初形、变身和二形，同场时 `BossTactics.Priority` 优先集火已变身的一只，否则优先集火魔焰眼以避免双双进二阶段；明确「击败双子魔眼」击杀首只后，在同一订单、剩余无命中窗口与授权内经 [CombatSession.TryTransfer](../Common/Multiplayer/CombatSession.cs)（2,400 px 内定位存活兄弟）与 `LocalCombat.TransferSibling`（保留原跑道中心 `origin` 与沥青/宽空桥标志）无缝转火；世界吞噬怪分裂亦沿同入口接力存活体节。毁灭者样式 37（头/身/尾共享 `realLife`）独立追踪致命头部规避（当前或按相对速度预测 16 tick 后逼近 340 px 时提前转向，头部避险优先于常规折返和摆动。头部从下方上升时将巡航上限由 25 格暂扩到 40 格，允许动用通常保留的 24 tick 翼力，近垂直交会时保留侧向速度。仍检查净空和剩余飞行能力），`ResolveAimTarget` 生命至少 75% 时优先清理 176 px 内探测怪，受伤低于该线时扩大至 260 px（自由订单自动换直射副武，对本体回归风暴弓 `2.8×` 评分）并瞄准风暴弓多节密集竖列。世纪之花样式 51 按半血区分阶段 1 弹幕与阶段 2 追击。一阶段横穿场地中部时利用平台下落或起跳打断直线路径，角落保留原有绕行，来弹时优先按碰撞代价避险。有翅膀时两阶段均利用高处净空。二阶段提前升降、接近另一层再折返，本体迎面逼近时尝试换层，低顶或侧墙仍可触发提前转向。瞄准优先拦截按相对速度预测 16 tick 内会接触的触手，其次清理 192 px 内的近身触手，`AllowsStation` 限制站位保持在地表以下防狂暴。血肉墙优先清近身饿鬼、次选 0 防眼睛再打嘴部；世吞优先清近身魔唾液。石巨人一阶段直击头部并在高位悬停走廊沿侧墙回燃料；猪龙鱼公爵按本机 `AI_069_DukeFishron` 识别阶段并保持海洋带，优先清理迎面爆炸泡泡与近身鲨鱼龙；光之女皇按 `AI_120_HallowBoss` 识别 `ai[1] >= 37` 水平高速冲锋前摇与射线/光枪/彩虹拖尾；邪教徒清近身召唤物且不打分身；天界四柱护盾期清柱属小怪（优先残血、蜂王与漩涡枪手，跳过不计盾的幼虫/小星细胞/日耀泥及正在旋风反伤 `reflectsProjectiles` 的火月怪），破盾后集火本体，空中三柱沿 36 格顺时针大椭圆（`Y-40 / Y-4`）高速悬停并在异星扭曲（`vortexDebuff` 零重力）期间禁用无效下俯，日耀柱按原版 `AI_006_Worms` 15 格实心块判定保持离地 7–11.5 格低空悬停（上限 12 格）避开千足蜈蚣仇恨；月球领主拦截 360 px 内吸血凝块，三眼阶段优先集火睁开的额眼并避免额眼仍高血时过早打爆单手引出双真眼，面对 `PhantasmalDeathray (455)` 按射线角速度切向与内收矢量贴近额眼绕顶并在安全期回落天桥高度。未知状态及 ModNPC 沿用通用评估。
  - `LocalCombat.TargetScore` 在原候选内考虑正在接近控制者的威胁与可命中的手，自卫保留紧急覆盖与短时锁定。点名按实例绑定，禁止手部请求回退到头部。自由选武先判断射程和视线（标准箭矢 `Wooden`/`Flaming`/`Unholy`/`Hellfire`/`Holy`/`Frostburn` 统一纳入重力落点补偿），再用原生 `PickAmmo(dontConsume: true)` 或武器伤害、职业修正、穿甲与目标防御估算单周期收益。连发按使用间隔、动画时长、每动画上限、首末发耗弹规则及当前资源估算，额外最多三发、每发折半计分。保留当前武器的 15% 偏好，低魔力、余量不足及危险期长引导降权。反弹状态避用射弹。自由战斗有立即可用的无魔耗替代时暂缓补魔，指定武器仍等原生补给。以上不修改实际伤害、原生攻击周期或物品消耗。变身期有射线时减少往返，冲锋期避免追赶远离的目标。预警和射程均不扩大写权限。
  - 武器按原生伤害类别与注册样本统一识别：覆盖近战挥砍/刺剑/长矛、弓弩（箭/弹/镖/凝胶/木桩弹药族）、枪械、投掷、魔法、鞭子、悠悠球（`NativeYoyo` 适配 `AI_099_2`）、持续引导耗弹远程武器（`AttackForm.ChannelShot`，适配 `ItemID.VortexBeater` 星旋机枪与 `ItemID.Phantasm` 幻影弓的 `AI_075` 持续引导发射、次生火箭/幻影箭伤害归因、弹药耗尽自动松手与停止清场）、仆从/哨兵（`NativeCombat.Persistent` 适配 `FreeUpPetsAndMinions`、`UpdateMaxTurrets`、`AI_062` 等，校验实际浮点栏位与 `MinionAttackTargetNPC` 集火）、以及链球/魔法飞弹/蓄能炮/智慧之书右键等代表性特殊武器。爆炸与地形破坏武器默认拒绝。
- **危险预测、生存仲裁与专服大师原生适配（16DE `CombatRisk` / `NativeCombat` / `NativeSurvival` / `SurvivalEquipment`）**：
  - **专服大师战斗与场地光环原生适配（Terraria 1.4.4.9 / tML 2026.10.3.1）**：
    - [NativeCombat](../Common/NativeCombat.cs) 挂载 `IL_Projectile.Damage`（`ServerProjectileDamage`，专服下仅对存活权威 AI 结算敌对弹幕真实伤害，含 `EyeFire` +30 px 碰撞箱膨胀、`DamageVar * 2`、`Player.Hurt`、`StatusPlayer` 与穿透消亡）、`IL_Player.Hurt` + `BrainOfConfusionDodge` + `NinjaDodge`（`ServerActorDodges`/`ServerActorDodgeOwner`，专服启用神圣甲暗影闪避、混乱之脑、黑带/忍者大师装备与消耗品闪避）、`IL_Player.DashMovement`（`ServerDashCollision`，受 `CanActorFight && !Tasks.HoldFire` 门控启用克盾/日耀冲刺碰撞）；
    - [NativeFishing.RefreshServerBiomes](../Common/NativeFishing.cs) 每 60 tick 与开战前经临时 `SceneMetrics` 刷新群落并镜像原生场地站台光环（篝火 `87`、红心灯笼 `89`、巴斯特雕像 `215`、向日葵 `146`、瓶中星 `158`，75 tick 持续，绕过专服 `Player.UpdateEquips` 的 `Main.myPlayer` 限制）；
    - `SurvivalEquipment` 按大师/专家规则识别默认第 6 饰品槽（`armor[9]`）与恶魔之心第 7 槽（`extraAccessory` + `armor[8]`）。
  - **不打断机动的战中生存与自动 Buff（`NativeSurvival` / `MultiplayerTasks.Survival`）**：
    - `NativeSurvival.TryQuickConsume` + `ForcedQuickHeal`/`ForcedQuickMana` 在持续战斗中以 3 tick 节拍按大师分级阈值（`68%/62%/55%`，保留线 `48%/40%`）执行原生快捷治疗/补魔，并经 `IsCombatBuffItem` 自动饮用背包中未收藏的战斗药水与食物（跳过非战斗与收藏药水），全程零 `Demo.Stop()`、零 `selectedItem` 切换、不打断移动/飞行/冲刺/连发；当 AI 自身仍处于活跃战斗时，即使人类控制者暂时阵亡等待重生仍保留快捷自救喝药（非战斗日常消耗仍受存活控制者门控）。
  - `CombatRisk` 按大师 2× 敌弹伤害、1.0× 防御（经典 0.5× / 专家 0.75×）与 `endurance` 估值，在 384 px 接触威胁（天界柱小怪 360 px）与 760 px（多更新高速弹 `MaxUpdates >= 2` 扩至 1,150 px）敌对射弹中细查最多 24 发（高速弹幕 `ShotHorizon = 30–36` tick，`Cost()` 采用逐帧连续扫掠线段最近距防 36–52 px/tick 高速射弹跨帧穿透并按 `h.Ticks + 1 - t` 保持正值），补齐 `VortexAcid (581)` 原版 `+0.1f/tick` 重力抛物线（`ai[0] >= 15`），另独立追踪最多 64 条线碰撞扫射/预警射线（太阳舞 `923`、以太长枪 `919`、幻影死亡射线 `455`、零伤害星旋闪电传送门 `578`）、最多 128 段持久拖尾（永恒彩虹 `872`、邪教徒闪电弧 `466`、星旋闪电 `580` `oldPos[]` 轨迹）以及合并后的龙卷风竖柱（`384`/`386`）和爆炸泡泡地雷（`371`）；在空中按真实翅膀升速对比重力下坠（仅对具原生悬停翼支持 `dy=0` 悬停巡航），着地 `!releaseJump` 时自动输出 1 帧松跳脉冲避免跳键锁死，对克盾（`dashType == 2`）近距全威胁（含副目标/机械臂）禁用迎面冲刺防弹反卡死。紧急撤退不再因累计三次而停止响应，并开启 `retreatRoute.PreserveCombat` 使明确事件协防在后撤时保持攻击输出。
  - 预筛射弹时按剩余寿命和预测窗口排序，直击优先于擦过。敌人身体占用余下的危险槽，满时按预计碰撞、伤害与距离替换较低优先级项，保留射弹。水中有支撑的横移仍须通过运动图。岗位在冲锋或弹幕威胁下可借原撤退仲裁短移或原地跳，目标限制在水平 112 px、纵向 16 px 内，禁用冲刺和平台下穿。站定禁移不启用岗位撤退。
  - 头骨弹（`ProjectileID.Skull`）会转向，以当前方向和每刻更新数近似未来 8 tick，逐刻重算。冲锋本体须与当前短期轨迹相交才提高避险优先级。射击前用 `CombatRisk.Strafe` 比较直行与横移风险，通过地面、液体、活动边界检查后由 `TerrainRoute` 持有路线，再经 `AttackWhileMoving` 保留移动。守位射击的横向目标距岗位至多 112 px，受击击退可超出。短战对激光眼二阶段弹幕和机骷按相对速度预判超距，限制主动爬升并在回转时抑制冲刺。激光眼仍瞄准 AI 且处于原版二阶段弹幕时，不限次数、无射前撤退要求的普通攻击允许超出 544 px 后停火等原目标返回，连续超距 120 tick 即终止；不向外追击、不续期，横向硬边界不变。对机骷未点名头部且不限次数的普通整王攻击，仅在头部超距时改打 544 px 内的原头部关联机械臂，逐次复核本体、机械臂实例与距离。守位避险已取得输入且近身首领符合自卫射击条件时，可在原撤退路线上开火；不追击、不重选移动目标，开火前仍复核射界、实例和权限。原地跳须有有效原生跳跃采样、净空和当前输入所有权。复杂地形沿用既有路线和冲刺检查，不强制启用飞行、抓钩或冲刺。
  - 明确战斗、采集、箱务、施工、电路液体、工程、钓鱼、自主制作遇险均经统一仲裁暂停或避险；后勤模式共享避险与治疗，永不获攻击权。
- **Boss 与事件召唤（`NativeSummon` / `SummonOrder`）**：
  - 挂载 `On_Player.ItemCheck_OwnerOnlyCode`（仅激活窗口放行事件/Boss 召唤分支）与 `On_Player.ItemCheck_UseEventItems`（补齐专服 `netMode == 2` 下日耀碑牌/血泪/天界符的世界状态同步）。
  - 覆盖 12 种原版手持 Boss 召唤物、7 种事件触发物及 `ItemID.Sets.SortingPriorityBossSpawns != -1` 的 Mod 召唤物（禁止按名称猜测），四种特殊触发物不进入手持使用路径；`NativeContainer` 与 `NativeSurvival` 双重防误触；支持等夜/等条件非阻塞等待与单次按键防连耗；后勤与禁攻硬拒绝。
  - [特殊入口](../Common/Multiplayer/MultiplayerTasks.Special.cs) 将[场景绑定](../Common/SpecialTrigger.cs)交给原有提议、`PlanRun` 和子工作订单。准备和查询只读，执行前复核控制者、角色、停止版本、权限、物品与现场。仅显式接战时追加交接步骤，绑定新 NPC 的实例和出生身份，在原计划剩余期限内等待至多 300 tick，目标可攻击且进入观察范围后交给 `LocalCombat`。失效、超时或新命令不会恢复旧目标。
  - [特殊召唤执行](../Common/SummonOrder.Special.cs) 按本机 Terraria 1.4.4.9 程序集适配。投放按一件原生拆分，限制可见安全站位及岩浆表面，实际燃烧和向导死亡归 `Item.CheckLavaDeath`。祭坛、日晷与月晷复核多格设施及原生交互距离，仅在 AI 上调用 `Player.TileInteractionsUse`，恢复交互输入。前者核对新石巨人，后两者核对快进方向和冷却。手持订单传给 `WorldWorkOrder` 的是相对预算，避免再次加上世界已运行时间。
  - 草蛉由 `CritterCapture` 取证。释放使用 `NPC.ReleaseNPC` 和物品消耗钩子，避开客户端鼠标。仅对本次绑定的草蛉及挥砍序列，在实际命中回调补上普通客户端通过网络提供的 `NPC.PlayerInteraction`。死亡与召唤由原生 `DoDeathEvents` 处理。AI 的其他挥砍或已登记射弹不能借此触发。
  - 公爵沿用 `FishingOrder` 的站位、浮漂身份和原生判咬。收线时原生先把浮漂切到回收态，再选饵。按当前浮漂中心复测海水、咬钩与松露虫槽，先锁定一次收线，再由原生 `PullBobber` 触发。普通钓鱼即使途中切换到松露虫也不得触发。
  - [世界事件](../Common/WorldEvents.cs) 从原生标志、入侵归属集合、进度和波次读取协作条件。服务端读取 `NPC.waveNumber`，客户端显示读 `Main.invasionProgressWave`。按 `NPC.GetNPCInvasionGroup` 与旧日军团集合判定成员，月亮事件小首领（哀木、南瓜王、常绿尖叫怪、圣诞坦克、冰雪女王）与精英及第五波起的高伤害加权仅赋予当前波次事件成员。事件跟随归 `MultiplayerCompanion`，在自卫仲裁前核对事件终止和波次上升。换波只清短时自卫锁定并报告准备状态，保留指定目标、原权限、范围和危险优先级。入侵补给由准备计划持有一次等待条件，沿用现有制作、交接和终态。自主候选继续经 `LocalDecision`，紧急治疗与避险优先。
  - 召唤结算核对物品消耗（非消耗品核对使用动画），只匹配描述符指定的新 NPC 实例或事件转换。无目标映射的模组物品仅报告使用情况，其他玩家同时召唤同一目标时不能唯一归因。

---

## 五、采集、钓鱼、制作、仓储与交易

- **[探索订单](../Common/ExplorationOrder.cs)与[空间记忆](../Common/ExplorationMemory.cs)**。玩家和模型入口见[探索计划](../Common/Multiplayer/MultiplayerTasks.Exploration.cs)。`PlanRun` 管理身份、起点、范围、总期限与步骤，`WorldWorkOrder` 绑定探索子步，订单独占本次观察、路线栈、采矿和开路额度。玩家直接探索半径不超过 160 格、时限不超过 180 秒。订单与其观察采矿共用同一半径，局部工具范围和逐格可见性复核保留。普通计划仍为 48 格，组合制作和模型探索不超过 40 格。模型 `explore` 仅可提议观察与返回，确认后交给服务端，不能附带挖掘、开箱或传送。铁甲组合按注册配方估算缺口，确认后只缩减原额度，完成返程后交由准备清单复核实际材料和制作站。
  - 以权威角色中心为准，站稳后在横向 ±9、纵向 ±7 格内每 Tick 最多检查 24 个格子，通过现场可见性检查才标记。移动换格或避险会废弃未完成的候选集。走动中另查前方三格危险。一次观察按 2×2 网格去重并分层保留同层/上层/下层候选（最多 24+12+12 个站位）、每类 12 个采集候选；单次探索的前进段数预算随授权半径按 `Clamp(Radius × 3 / 4, 48, 96)` 伸缩（64 格以内保持 48 段，128–160 格放宽至 96 段）。已访落点独立于返程栈，回溯后仍排除本单已访邻域。方向连续性只参与评分。以实测跳高与额外跳跃筛选往返落差，未采样按三格初筛；无脚蹼/鱼鳃/潜水装备时主动避开 3 格及以上深水区（`DeepWaterHazard`）；可见绳索、抓钩、无限或剩余飞行或水中接触可放宽初筛，仍须通过 `TerrainRoute` 的接触、轨迹和落点检查。单段限 240 tick（返程绕路按实际距离在 240–480 tick 间放宽）。受阻后换候选，连续两次受阻退回实际路标或结束外探。每轮重置矿点方向，采集后重新观察。
  - 生命不超过三分之一、半血以下缺药、手持法器魔力不足、采矿背包满、失去所需镐、水中余气低于一半或前路危险时提前返回，持续环境危险仍受行为层终止保护。正常预留四成探索时间，每段未回溯路标另按 90 tick 估算，取较早的折返时点，不续期。返程时若原路标支撑已损毁则立即失效对应路段并尝试跳向更早有效路标，失败后可依托空间记忆（`StepsToTarget` / `TrySelectMemoryReturnHop`）择一替代中继点重规划绕路；仍无法脱困时仅在明确许可下交接给现有 `SurvivalUse`，使用和传送结果独立核验。探索按起点限制，越界取消。允许开路时与矿物分别预扣格数，`SurfaceMining.Observed` 只允许本次重新观察到的一个目标，沿用工具、保护、掉落归因和入包检查。采矿和开路均不扫描其他候选矿格。
  - 探索受威胁时，生命危急或暂停至少 45 tick 后复查无自卫条件，订单只标记返程，避险仲裁优先比较能靠近已走路标的安全落点。治疗和原生输入仍由原所有者处理，安全窗结束后才沿路返回。
  - 可选 `links` 保存最近 256 条已落地的有向短路段，24 小时过期，空支撑、危险或失败使关联路段失效。中断清掉尚未确认的起点。仅在有历史目标且本轮未直接看到它时，或返程受阻寻找替代中继点时，从目标附近反向遍历当前范围内的记录（`StepsToTarget`），给当前可见、步数更少的站位加分。没有反向通行保证，不保存装备能力或执行权限。
  - `FacilityMemory` 复用设施记录和配对存档，附带独立版本 1 的探索区段。按坐标保存最多 512 条来自队友观察的通道、边界、洞口、竖井、矿物、水域、危险、设施、路标或失败提示。按 UTC 时间淘汰受阻提示（5 分钟）、未走边界（1 小时）及其他静态线索（含门，7 天）。重新看见支撑消失时废弃旧路标，路线失败不覆盖矿点、设施和危险。每轮末仅对同一窗口内有视线的城镇 NPC 记录最近位置，按 NPC 槽更新，仅在本会话 1,800 tick 内展示，不参与寻路。无区段的旧档可读，跨会话不保存运行中路线、额度、授权或任务。重新发现位置变化时更新提示，历史记录不能作为提交证据。
- **资源采集与捕捉（`WoodCollection` / `SurfaceMining` / `NativeMining` / `CritterCapture`）**：
  - `ResourceTiles` 识别常见树种、成熟药草、蘑菇、仙人掌、原版矿石与 ModTile 掉落；`NativeMining` 统一支持挥动镐/斧、钻头、链锯与复合工具（工具射弹独立许可、取消即回收），通过 `GetPickaxeDamage` 预检硬度。
  - 支持接单点 ±24 格内作业、矩形区域、向下多层与明确授权的 1–4 格露面开路（保护线路/机关/油漆/液体/建筑墙/玩家脚下支撑）；以 `EntitySource_TileBreak` 掉落追踪与真实入包计数。`CritterCapture` 经 `WorldWorkOrder` 调用原生 `CheckCatchNPC`/`CatchNPC` 并按 `EntitySource_Caught` 归因。
- **原生钓鱼（17C `NativeFishing` / `FishingOrder` / `FishingInspector` / `FishingSpot`）**：
  - 最小作用域适配抛竿（`ItemCheck_Shoot`）、收线与概率耗饵（`IL_Player.ItemCheck_CheckFishingBobbers`）、浮漂 AI 与群落刷新（`IL_Projectile.AI_061_FishingBobber`）及单浮漂单次结算（`IL_Projectile.Kill` + `GiveItemToPlayer`）。
  - 自动在锚点 ±32×18 格内用原生 `GetFishingPondState` 找合规水体（≥ 75 格，蜂蜜 ×1.5，排除微光与无权限岩浆），保护首位松露虫，支持持续钓鱼、遇敌回收浮漂并在安全后续钓、以及完工经 `ChestOrder` 仅存入本次渔获。
- **通用制作与装备整备（`Common/Crafting/`）**：
  - `RegisteredRecipes` 绕过依赖 `Main.myPlayer` 与客户端鼠标槽的 `Recipe.Create()`，使用最大流预留背包/授权箱/网络材料，按 AI 自身 `AdjTiles`、液体邻接、炼药桌与受限原生/模组钩子提交事务。
  - `CraftPlan` / `AutonomousCraft` / `CraftBatchOrder`（上限 12 项）支持递归中间件制作、多站接近、最多 16 个材料箱一次性授权、成品穿戴/入箱/地面丢出交接（记 `handoff_pending`）与余料归还。按配方实际落槽保留数量与物品快照，提交前复核。近距丢出后 `MultiplayerInventory.Drop` 同步 `SyncItem` 与领取人的 `ItemOwner`，避免原生就近分配给虚拟角色后等待 300 tick。保留原生拾取与合堆，不写真人背包，不因缺少领取证据重发。
- **背包管理**。[BackpackOrder](../Common/BackpackOrder.cs) 在现有世界工作槽推进，玩家经 [QueueBackpack](../Common/Multiplayer/MultiplayerTasks.Backpack.cs) 接单，自主候选走同一启动函数。活动任务和复合计划独占物资，暂停期间继续保留。采集或探索结束后，空闲评估直接读取当时的库存，不保存可复活的后勤队列。
  - 本机 Terraria 1.4.4.9 的 `ItemSorting.SortInventory`、排序优先级和 `ChestUI.QuickStack` 依赖本地玩家或 UI。[WorldChest.Backpack](../Common/WorldChest.Backpack.cs) 使用 AI 自己的伤害修正排列四个武器层，在临时物品数组调用原生分类委托，验证排列完整、原槽和授权再一次提交。版本变动先跑 `backpack` 和专服分类用例。保留原生快捷栏和收藏保护，额外固定手持槽，跳过原生钱币兑换与弹药重排。合堆依次核对前缀、去数量的存档数据、模组堆叠规则和实际转移数量。
  - 手动存入许可沿用 `SharedChest` 的会话和撤销机制，按实例和箱名限定，不参加共享查询和制作取料。单次确认只绑定当次箱集合与来源快照。每箱复用 `ChestOrder` 接近，交互范围内匹配同类、计算空位及余量，每刻最多通过 `WorldChest.Deposit` 提交一笔。只续存该笔余量，不追加新拾取。总预算 3,600 tick，停止保留已提交成果。
  - 自主整理与存入沿用驻留、安全门槛、一次许可和冷却。背包剩余至多 4 格时允许少量存入，平时须同类占至少 3 格或候选总量至少 20 件，且可匹配的来源至少 10 件。只在授权箱交互范围内启动，避免为少量材料反复往返。
- **普通宝箱、智能仓库与 Magic Storage**：
  - `WorldChest` + `ChestOrder` 在 AI 周围 49×25 格（最多 16 箱）提供视线、距离、锁定与 `Chest.UsingChest` 占用保护，事务全在副本当场验证后原子切换。
  - `WarehouseOrder` + `WarehouseLayout` 提供确定性分类、合堆（比较前缀与去数量 `ItemIO`）、改名（同步 `MessageID.ChestName`）、材料入库与授权扩容（至多 3 箱）。
  - `MagicNetwork` 经 `ModCompatRegistry.TryGetMagicStorage` 按最低版本（`>= 0.7.0.0`）与一次性反射签名核验绑定 **Magic Storage**（无硬 DLL 依赖，签名变更即安全降级），校验 `SecuritySystem` 与网络拓扑，支持观察、存取、网络工作台环境与 `HandleCraftWithdrawAndDeposit` 扣料。
- **NPC 商店、容器与传送（15A / 15B / 15C / 第十二批）**：
  - `WorldNpcShop` / `NpcShopOrder` 在窄窗口将专服哨兵 `Main.player[255]` 映射给 AI 以运行 `SetupShop`/`GetChat`/`ModifyActiveShop`，走原生价格/找零/满包回滚，拒特殊货币与自定义 UI。
  - `NativeContainer` / `ContainerOrder` 接受 `BossBag`、`IsFishingCrate`、`OpenableBag` 或旧版礼物。其他物品须同时有 `ItemDropsDB` 规则和 `CanRightClick` 许可。旧礼物直接调用公开的 `Player.OpenLegacyPresent`。开启前核对完整右键回调与锁盒钥匙，克隆掉落经 `Player.GetItem` 入包、溢出留在地面并同步。
  - 传送与回城复用 `NativeSurvival`：适配 `On_RemoteClient.CheckSection`、`On_Player.Teleport`（清旧路线并刷新群落与风险）、精确单 Tick 触发海螺/贝壳电话/传送药水（中途取消不扣药水），虫洞药水核对同色非零队伍并保护收藏槽；另支持 5 个 `miscEquips` 槽（宠物/照明宠物/矿车/坐骑/抓钩）与 `UpdatePet`/`UpdatePetLight` 适配。

---

## 六、施工、电路、液体与复杂工程

- **公共工作生命周期（`WorldWorkOrder`）**：箱务、施工、电路液体、工程、钓鱼、商店、容器、召唤与指定拾取共用唯一 `WorldWork` 槽，经历 `accepted → running ⇄ paused → succeeded / failed / cancelled / partial / unknown`；结果未知先对账绝不盲目重放。
- **订单站位**。[WorkApproach](../Common/Multiplayer/WorkApproach.cs) 按订单保存候选、当前索引、单站超时和 `TerrainRoute`。宝箱与商店每站 300 tick，NPC 移动超过 48 px 后按商店规则重新选点。单点施工、电路液体和工程每站 240 tick，分别最多选 8、10、12 处。候选耗尽由订单决定失败或使用已获准的临时设施。调用方负责复核交互范围和提交权限，暂停清理路线时保留总期限。
- **施工接单与回执**。[StartConstructionWork](../Common/Multiplayer/MultiplayerTasks.Construction.cs) 统一处理单点、批量、电路、液体和工程订单。提议期间保留原回执，接管完成后清除旧施工快照，终态再写入本单证据。布线和拆线可以展开魔杖路径，制动器只使用区域或单点。
- **施工魔杖与单格/批量施工**：
  - `ConstructionWand` 支持单格（青蓝十字）、24×12 选区（L 形角点 + 实时尺寸预览）与起止点/多点连线（最多 8 点）；持握绘制仅在原生持有物渲染期间替换独立贴图。
  - `WorldConstruction` 调用原生 `PlaceTile`/`PlaceWall`/`TileObject.Place`/`PlaceChest`/`PickTile`/`PickWall`/锤击与门/椅/床/活板门交互，提交前按原生物品动画时长表现挥动并在动作结束重验授权；普通拆改默认保护非空/锁定/被占宝箱与带线/制动器方块。
  - `ConstructionBatch` 支持坐标批次（最大 80×16 且 ≤ 320 格）、屋顶平台桥续建、12×6–18×7 基础木屋（完工调用 `WorldGen.StartRoomCheck`/`RoomNeeds`/`ScoreRoom` 只读核验住房）及前置 `CraftBatchOrder` 备料。
- **原生电路与跨帧增量风险检测（18C / 18.1P `NativeWiring` / `WiringPolicy`）**：
  - 核对四色扳手/五彩扳手/宏伟蓝图/钢丝钳/制动器/致动魔杖与 `Player.CanDoWireStuffHere`（石巨人前禁神庙墙布线），调用原生 `PlaceWire*`/`KillWire*`/`PlaceActuator` 并跳过已有同色线。
  - 触发机关经 `Wiring.SetCurrentUser` + `Wiring.HitSwitchAndSync` 驱动真实 `TripWire`。触发前由 `CircuitInspector`（及 `WireConnectivitySession`）按 `(Point, WireColor)` 跨帧增量遍历（默认 256 状态/帧、512 格/帧复核），产出 `CompleteSafe`/`HazardFound`/`Incomplete`/`Invalidated`；任何拓扑改线触发 `Invalidated` 自动重启（至多 3 次）；后勤/禁攻绝不将未完检电路当作安全。
  - 魔杖输入在服务器检查持有、范围和完整选区，拒绝校验后发生变化的标记。模型提议的通电测试、危险触发和液体风险权限受玩家原文限制，并在提议中列明。
- **原生液体（18C `NativeLiquid`）**：绑定私有 `Player.ItemCheck_UseBuckets`（专服补发 `NetMessage.sendWater`），完整遵守空桶拒收微光、微光仅限无底微光桶与终极吸收绵、以及岩浆防护（`lavaImmune`/`ObsidianSkin`/`lavaMax`/`fireWalk`）与防外溢边界。
  - 桶装转移按源类型、满桶增量、槽位、实例与堆数绑定，倒入前复核目标。抽水同步比较进出水泵占地内的液量，只有入口减少量与出口增加量相等且大于零才确认转移。
- **复杂工程与临时设施回收（18D `EngineeringOrder` / `TemporaryFacilities`）**：
  - 分段推进水平隧道、无深度硬上限的长竖井与地狱直通车（目标 `Main.UnderworldLayer`）、以及 45° 坡度校验 + `NativeMinecart.VerifyTrackFrames` 逐格连通复核的矿车轨道；逐格走原生 `PickTile` 与硬度/保护检查，不整块清空。
  - 工程验收在当前安装版本读取原生矿车帧连接表 `_leftSideConnection`、`_rightSideConnection`，要求同一轨道帧能连接计划路径的前后格。连接表不可用则无法确认通行。工程套件用真实坡轨和断开的坡轨帧核对。回收临时设施保留主体工程的验收状态。
  - `TemporaryFacilities` 仅记录 AI 在确认空格放置的临时平台/绳索，回收前逐格核对未被改色/接线/附着家具或踩踏，被改动格安全跳过。

---

## 七、外观自定义、环境反应与三入口交互

- **原生角色创建复用（15.1P `CompanionAppearanceUI`）**：不挂载整页 `UICharacterCreation`（防误写 `.plr`），而是直接复用 `UICharacter`（`Main.CurrentPlayerOverride`）、`UIClothStyleButton`（10 种合法体型，排除 10/11 假人）、`UIHairStyleButton`（70 原生 + 模组发型）、`UIColoredSlider` 与原生 JSON 模板随机/粘贴。面板使用原生 IME 组合串与候选绘制，草稿只提交已选字。装备镜像合并原有 10 个护甲饰品槽和 5 个功能槽，不扩展卸下权限。编辑过程在临时 `Player`（`whoAmI=255`）上进行，只有该预览的 `ModifyDrawInfo` 使用不受世界光照影响的发色，取消即释放；确认后原地 `ApplyAppearance` 保留全部进度，`appearanceRevision` 单调递增并在改名后联动面板、气泡与 `@新名称` 路由。
- **14.1P 三入口与确认令牌**：原生私聊/`@` 路由与面板「记录」共用 `CompanionMessageKind` 与序列去重。敏感写入提议由服务端生成一次性确认令牌私发给控制者。确认和拒绝共用现有令牌字段，服务端校验提议身份、停止版本、期限与权限。匹配的拒绝只清待处理槽，迟到的拒绝不能转成全停。明确停止仍清理待处理和前台。
- **消息路由**。[CompanionInput](../Common/Multiplayer/CompanionInput.cs) 统一识别确认、拒绝提议、取消和停止。客户端据此附带令牌，服务端重新解析并核对。[RouteCompanionMessage](../Common/Multiplayer/MultiplayerTasks.CompanionInput.cs) 按控制消息、会话状态、特殊触发与成长设置、现场查询、闲聊与补答、写入限制、领域指令、模型理解的顺序分发。固定目标保留编号确认和独立的拒绝反馈。两入口共用特殊触发与成长设置、商店与容器、钓鱼与召唤及工程等处理顺序。领域处理器返回 `null` 才继续，明确拒绝时保留其原因，固定目标仅在领域标记歧义且无需保留旧询问时转入模型。制作和施工进度直接读取，配方查询即使物品名解析失败也保留原提议。
- **交互决策**：[MultiplayerTasks.Interaction](../Common/Multiplayer/MultiplayerTasks.Interaction.cs) 集中判断查询上下文、前台占用、批量制作影响与模型查询特例。先区分能直接读取的状态与需要启动世界订单的查询，后者不能隐式接管已有工作。近处箱读取复核实例、距离和可用性。自然语言转移按启动目标 ID 回填回执，网络序列去重独立。批量制作和补答共用领域解析，按实际来源、成品去向决定是否提议，确认时重验原绑定的箱名、实例及网络。模型写入仍走原提议校验。单箱整理限定原箱并保留箱名，跨箱整理绑定已展示的箱集合。普通仓库和魔法存储共用 `WorldChest.MaterialSnapshot`，批量存入只处理提议时记录的槽位与物品，逐笔沿用领域校验。模型提议引用普通箱时，取用、整理和套装取料均复核初始箱名与实例。标记拆除在确认与施工时核对现场快照。商店、容器与传送按领域解析后的动作、物品和去向决定是否需要提议。新增入口应复用同一领域判断，覆盖直达、澄清、拒绝、旧回复和交互次数。
- **补答和改口**：[Clarification](../Common/Multiplayer/MultiplayerTasks.Clarification.cs) 在现有 `IntentRun` 上解析箱子、数量与存取方向。候选实例、显示名、相对方位取自首次提问，补答不刷新授权和期限。一次答复有冲突时不提交部分字段，选定后复验名称、实例和可用性。普通查询可重显当前问题，不消耗轮次。队友消息的采木缺量沿用同一待答对象，补齐数量后经 `QueueGoalWithSelection` 提交标准采木指令。口语进度查询与「你先忙你的」只读当前活动，不接管任务。自主授权的完整指令和选项补答共用 `ParseGrant`。只有等待授权选项时，「跟随」作为补答优先于移动命令。撤销或完成授权时同时清除暂存在 `PreviousPending` 的旧授权问题。模型核对期间仍能回答或取消暂存的询问。有效补答沿用原问题身份和期限，取消只清除待答请求，两者都使被取代的模型回包失效。制作、探索和授权补答共用原有两轮上限，失败后仅在同一问题仍有效时允许更正。重复补答命中运行中的同一制作或探索订单时只返回进度并结束询问。模型判定为新提议或新澄清时解除旧提议关联，普通闲聊仍可恢复原有效问题。
- **离线环境反应**。[AmbientDialogue](../Common/AmbientDialogue.cs) 保存观测结构与台词，[AmbientReactionEngine](../Common/AmbientReactionEngine.cs) 管理事件、冷却与上下文摘要，[CompanionWorldQuery](../Common/CompanionWorldQuery.cs) 处理只读世界问答。服务端只读观测 59 类情境（439 句中文台词），含昼夜/天气/群系（2.5 s 迟滞）、Boss 击杀（`AmbientBossKillObserver` 区分击杀与脱战）、入侵、双方残血/溺水/阵亡/走散、严格视线内去重发现（生命水晶/被绑 NPC/旅商/稀有怪/野外探险箱）及木屋/仓储/制作里程碑。日常反应仅发头顶气泡与面板「记录」，高优预警与在线聊天同步进入原版聊天栏。

---

## 八、AI 宿主运行时、技能目录、计划与通信协议

### 1. 内置 C# 宿主与进程内队列
- **内置 C# 运行时**：`BuiltInAgentSystem` 在后台线程运行 `BuiltInAgentCore` 与 `LlmClient`，通过进程内线程安全队列接入 `MultiplayerAgentBridge.ProcessRequest`；读取服务器本机 `Main.SavePath/TPA/llm.json`（不联机同步），对话记忆按 `(worldSession, actorGeneration, controllerToken)` 隔离。`IntentContext` 只压缩内置宿主发给模型的意图 JSON。把服务器筛选后的技能放在动态事实前，参数按名称标明类型、范围和可选性。目标 ID 留在宿主关联回包。服务端协议、权限、提议确认与参数校验保持原样。
- **租约（`AgentHostLease`）**：心跳约每 5 秒一次，15 秒断档即失效并递增服务器租约代次；即使同进程复用原 `hostSession` 字符串也无法续回旧任务或旧对话。

### 世界进度与角色成长

- [GrowthAdvisor](../Common/GrowthAdvisor.cs) 在游戏线程按需读取 `Main.hardMode`、`NPC.downed*`、权威 Player 实际属性、功能装备和库存。共享进度位不推断具体击杀者或两种邪恶首领各自的记录。世界阶段用于提出并列路线，不据此伪造已获得资源或绕开配方条件。战前装备准备比较护甲防御净增益并保留已有套装，饰品只填合法空槽，Boss 准备优先防击退盾和适配手持法器的魔力再生饰品。准备状态显示手持弹药或魔力、药剂冷却以及两侧均缺四格直行空间的提示。有可见 Boss 时复用战斗选武，否则按可用武器的伤害与使用周期给出参考。仓储提示只计可交互原箱的当前可用量与共享取用额度的较小值。
- [GrowthUpgrade](../Common/GrowthUpgrade.cs) 比较现成护甲和机动、生存饰品、基础木甲空槽、木弓与箭、铁镐及铅镐。复用 `SurvivalEquipment`、注册样本与 `CraftPlan.Build` 的普通材料、配方组、可用站及库存约束。镐力增益至少 5 个百分点才投入。优先现成品，按净原料件数和外出补矿成本扣分。探索记忆只影响排序。铁矿预演最多虚拟补足 6 块，预演来源不进入真实取料授权。找矿仍需一次确认，绑定起点、原目标和额度，半径 24 格、60 秒、不开路、不回城。
- [成长入口](../Common/Multiplayer/MultiplayerTasks.Growth.cs) 把不可变目标和比较基线附到原 `PlanRun`。按需使用探索、采集、准备清单、装备刷新及计划收据。执行前重算缺口，已有更合适装备时跳过，原成品丢失不擅自转为制作。子任务沿用安全暂停，手动暂停位仅由原计划持有，不延长期限。核验实际手持与镐力、功能槽或可用弹药，结果不符保留部分成果。玩家交付复用清单补答和原交付权限。
- 建议模式沿用现有冷却和去重。自主采矿升级许可绑定具体备料方案，在安全驻留时复核，启动一次后消耗。未新增持久化任务或权限。内置宿主通过 `facts.growth` 获取只读世界和能力摘要，沿用 `prepare_supplies` 等既有提议及服务端校验。

### 按目标库存准备物资

[准备计划](../Common/Multiplayer/MultiplayerTasks.Preparation.cs)沿用 `QueueCraftBatch` 和 `IntentRun` 的提议、补答与前台交接。完整的背包备料留用沿用 `NeedsBatchConfirmation` 直接执行。模型通过 `prepare_supplies` 提议一至两种目标、至多一个观测箱、木材上限及去向，单件目标可装备。确认前无写入，确认时重验原箱，随后由本地计划接管。模型不能提交任意清单命令、追加采购或向该计划插入步骤。原有 `plan-submit` 的木材和单件装备授权不变。

- `PlanRun` 持有本次目标、绑定、期限、累计木材分配和步骤收据。可选采购、整堆拾取及清单通过 `BindChild` / `AttachWorldWork` 推进。采购到店再次核对缺口。拾取或补采开始时扣额度，失败不返还。普通箱名称与实例贯穿执行，访问时再验锁定和占用。危险沿用行为仲裁和工作暂停，停止先收束正在采集的子任务，再结算清单。
- `CraftBatchOrder` 复用补足模式，持有一次性取料额度、物品保留槽、交付队列。背包留用时优先准备非材料目标。每次提交后 `AutonomousCraft` 从实际库存重算，`CraftPlan` 只为普通材料分配配方投入。明确只用备料时仅允许最终配方。制作站、取料、NPC 和交付站位沿用各领域导航。弹药栏只计入留用目标。
- 部分采购或拾取未完成可改用剩余合法来源。配方重算不重置订单、取料额度或已交付项。无可用替代时报告阻碍，未知结果停止并留证，丢出待拾取保留部分完成状态。面板和进度查询复用 `Activity`，终态沿用计划收据和上次结果。

### 2. 核心协议命令一览

| 协议族 | 命令与语义 |
| --- | --- |
| **宿主与状态** | `host-heartbeat` / `host-disconnect` / `host-poll` / `goal-ack` / `status` / `goal-result` / `chat-poll` / `chat-result`（只读状态无需活动目标；写操作必须携带完整身份与 `expectedStopRevision`） |
| **口语意图（14 / 14.1P）** | `intent-poll`（领取原句、轮次、`answers`、上次追问 `lastQuestion`、候选事实如 `npcs`/`coins`/`containers`/`teleports`/`summons`/`wiring`/`liquids`/`waypoints` 与技能目录）→ `intent-result`（返回结构化提议、澄清或结束，`chest_quantity` 合问箱子与数量。每单最多补充 2 轮、90 秒到期） |
| **结构化技能 v1** | `skill-list` / `skill-call`（`version: 1`） / `skill-status` / `skill-cancel`。每轮最多 4 次调用且至多 1 次写操作；掉落物引用最多 12 个、有效 1,800 tick；终态收据在同身份/租约下保留 90 秒供询证 |
| **有界复合计划** | `plan-status` / `plan-submit`（带 `submission_id`、`expected_version`、`observation_tick`、`steps`）。单版最多 6 步、全单最多 3 版、总限 12,000 tick 或 210 秒；重规划不归还已分配或消耗额度，每步在游戏线程顺序校验并推进 |
| **兼容旧请求** | `recipe-query` / `recipe-craft` / `collect-wood` 与受限短移动动作继续保留兼容 |

---

## 九、持久化与存档校验

`MultiplayerProfile` 在 `SaveWorldData` 捕获运行中或已收起的 AI 档案并写入 `.twld`（`Format = 1`），`LoadWorldData` 严格校验：
- 版本号、`Main.ActiveWorldFileData.UniqueId`（世界 GUID）与 `Main.WorldFileMetadata.Revision`（防 `.wld`/`.twld` 错配；`WorldFile.SaveFileFormatHeader` 先递增修订再写 `.twld`）。错配或损坏档案拒绝恢复，不自动覆写。
- 持久化内容：稳定 `ActorId`（GUID）、生命/魔力/成长计数、背包与 10 功能装备 + 5 杂项槽 + 弹药槽（`ItemIO`）、手持与近期自制装备槽、剩余重生 tick、可持久化原版 Buff 与治疗冷却、设施记忆（最多 256 处、每箱 40 槽快照）及其[探索记录](../Common/ExplorationMemory.cs)、可选 `appearance`（版本化外观）与 `role`（`byte` 标量角色定位，缺失默认战斗队友）。
- **永不持久化**：运行时控制者 Socket/令牌、共享箱临时授权、自主模式及其许可和冷却、宿主租约、进行中的任务与待确认提议。

---

## 十、原生引擎机制与兼容边界速查

以下为本机 Terraria 1.4.4.9 / tModLoader 2026.10.3.1 已实查且仍在指导实现的引擎规律：

- **`Main.myPlayer` 客户端门控**：`Player.ItemCheck_Inner`、`ItemCheck_OwnerOnlyCode`、`ItemCheck_Shoot`、`ItemCheck_CheckFishingBobbers`、`ItemCheck_UseEventItems`/`UseBossSpawners`、`Projectile.Damage`（专服权威 AI 敌对弹幕真实结算）、`Player.Hurt`/`BrainOfConfusionDodge`/`NinjaDodge`/`DashMovement`（专服原生闪避与冲刺碰撞）、`Player.UpdateEquips`（场地站台光环经 `RefreshServerBiomes` 镜像）、`Projectile.Kill`（仅限已归因无地形破坏衍生射弹 `CrystalBullet`→`CrystalShard` 与 `HolyArrow`→`HallowStar`）、`UpdateDead` 重生、`UpdatePet`/`UpdatePetLight`、`DoorOpeningHelper` 等均在专服对非本地槽跳过。本模组严格按“当前权威 AI + 激活的已授权动作窗口”做最小作用域 IL/On 放行，**永不全局篡改 `Main.myPlayer` 或真人鼠标**。
- **共享静态字段隔离**：`Player.tileTargetX/Y`（挖掘/施工/液体）与 `Main.SceneMetrics`（群落刷新）均为全局共享状态，必须在游戏线程窄窗口内暂存并在 `finally` 恢复；`Player.UpdateJumpHeight` 写静态 `jumpHeight`/`jumpSpeed`，因此跳跃采样只能在权威角色自身更新钩子内进行。
- **方块与工具规则**：树干下方支撑方块 `WorldGen.CanKillTile` 返回 `false`；草地挖掘先转为泥土再真正移除，必须以最终移除与入包确认进度；`Player.CanDoWireStuffHere` 在击杀石巨人前阻止丛林神庙墙布线。
- **专服视觉与近战框差异**：`Main.dedServ` 下跳过部分使用样式旋转，近战命中框基于 `itemLocation`，且部分物品事件包在 `netMode == 2` 下需服务端直接落盘状态并广播 `WorldData`/`SendTileSquare`/`sendWater`/`SyncProjectile`。
- **可选原生接口**。矿车挂钩、悬浮续航、召唤物与容器使用 [NativeMethods](../Common/NativeMethods.cs) 核对方法名、实例或静态范围、参数与返回类型。接口缺失时分别排除上轨候选、不推断坐骑无限续航、拒绝直接召唤或拒绝开箱。召唤物识别仍保留，防止绕道开箱。核心 IL 校验仍在匹配失败时中止加载。已进入写入阶段的异常沿用工作订单的结果未知处理，不能自动重放。
- **扩展饰品与进度**。换装前复核背包来源与目标槽原物品，读取失败不允许覆盖。恢复只写空槽，无法解析或无法安置的记录沿用档案的溢出列表。第三方进度目录解析成功后统一加入，击败或可用性查询抛错时不推荐该目标，卸载时移除目录注册的召唤适配。
- **第三方 Mod 兼容原则**：优先走 tModLoader 原生注册表与钩子（`Main.recipe`、`ItemDropsDB`、`NPCShopDatabase`、`ItemID.Sets`、`CombinedHooks`、`NPCLoader.ApplyDifficultyAndPlayerScaling`）。直接硬编码遍历 `Main.player[i].active`、绕过 `Player.DashMovement` 的自定义速度位移、自定义交易 UI、自定义钓鱼小游戏或带任意全局副作用的配方回调，属于明确兼容边界，按实测逐项适配，不宣称无条件覆盖。
