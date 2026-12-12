# 当前技术设计与实现

更新于 2026-12-10。本文描述当前职责，验收见 [集中清单](acceptance-checklist.md)。

C# 服务器持有 AI 与游戏事实，直接处理明确的同行、战斗、拾取、交付、采集、配方查询和制作。Python 宿主处理模型对话、模型短任务及明确委托给模型的制作和木材采集。服务器校验模型动作的任务身份，客户端显示镜像和反馈。

```mermaid
flowchart LR
    U[真人客户端] -->|目标命令| T[服务端任务运行]
    B[Windows 命名管道桥] <-->|模型请求与回执| P[Python 宿主]
    P <-->|HTTPS| L[模型 API]
    B -->|已收到的模型请求| T
    T -->|配方查询与制作| C[共享制作接口]
    C -->|提交已验证的制作计划| A
    T -->|本地任务与授权输入| A[服务器 AI Player]
    A <--> G[原生物理与伤害]
    A -->|状态快照| V[客户端镜像与平滑]
    T -->|接单与结果反馈| U
```

`MultiplayerTasks` 分派本地与模型目标，持有任务状态，核对身份和停止版本。真人目标和原生事件直接进入任务运行。`MultiplayerAgentBridge` 负责 Windows 命名管道、协议和模型对话。每 3 tick 在同一个服务器更新钩子内依次派发可用的管道请求、校验任务归属并更新同行／自卫、检查对话、推进采集／拾取／战斗。启用本地行动后，管道初始化和宿主在线状态均不构成本地任务接单或推进的前提。宿主租约只约束模型目标和模型对话。`MultiplayerGoalAcceptance` 仅用于显式替换／停止验收。详见 [多人协议](multiplayer-probe.md)。

## 多人角色与显示

`Commands/MultiplayerProbeCommand.cs` 提供独立 `/tpamp` 命令，经 Mod.HandlePacket 转交 `Common/MultiplayerProbe.cs`。服务器执行生成、限时移动、队伍和清理，每 6 tick 向客户端发送位置／速度／方向／队伍／生命、当前持有物和物品动画；客户端创建显示镜像。服务器对虚拟槽位跳过无连接清理分支，不暂时切换 active；发往该空连接槽位的原生聊天消息被过滤。IL 分支按运行时 ILLabel 处理，模式变化则拒绝加载，需检查新 tML 版本。

虚拟 AI 由服务器直接更新，客户端依据镜像绘制。多人展现和扩展连接的验收状态见 [集中清单](acceptance-checklist.md)。

## 基座与职责

C# 12／.NET 8的独立tModLoader模组负责角色和原生连续控制；Python标准库Agent负责HTTPS模型请求与任务循环。global.json 指定兼容的.NET 8 SDK选择规则，本地配置为`.local/tModLoader`。不依赖第三方伙伴模组、数据库、完整寻路或Agent框架；Cheat Sheet／HERO's Mod 是默认测试辅助。

| 文件 | 当前职责 |
| --- | --- |
| Common/DemoPlayerSystem.cs | 独立Player槽位、生命周期、输入、跨坎／恢复、库存与敌怪观察、战斗事件；同文件DemoUpdateProbe补接触伤害并计更新数 |
| Common/GroundNavigation.cs | 水平目标、home／活动边界、刹停判断、目标状态和sequence；不计算完整路径 |
| Common/LocalTerrain.cs、TerrainRoute.cs | 局部方块观察、可站立点和有界走／跳／下穿规划，执行时复查落点 |
| Common/NativeMining.cs、SurfaceMining.cs、WoodCollection.cs | 服务器原生斧／镐输入、浅层候选和注册掉落匹配、有限重试、地面归因及入包增量 |
| Commands/DemoCommand.cs | /tpa参数、单人限制、明确接受或拒绝；操作真人与受控AI分离；stop／remove清除主动输入 |
| Common/Multiplayer/WindowsAgentPipe.cs、AgentHostLease.cs | 同用户 Windows 命名管道传输、请求期限与宿主租约 |
| Common/MultiplayerProbe.cs、DisplaySync.cs | 真人 Player／Socket 控制归属，服务器命令／反馈包、客户端镜像、有界平滑和持有物显示；不复制怪物选敌逻辑 |
| Common/LocalCombat.cs、MultiplayerCompanion.cs、NativeCombat.cs | 明确战斗目标、实时站位与自卫、同行跟随，原生刺击、挥砍及木弓射弹的归属和命中 |
| Common/StartingInventory.cs、StartingKit.cs、HeldItemWire.cs、AvatarPoseWire.cs | 服务器按经典三件初始化一次，失败不发布 AI；客户端镜像选中物、挥砍姿势与死亡姿势，面板读取服务端生命和死亡状态 |
| Common/NativePlayerInteractions.cs | 只对服务器权威 AI 放行原生 Buff 倒计时、到期清理和掉落入包；使用原生物品包同步地面变化 |
| Common/Multiplayer/MultiplayerAgentBridge.cs | 命名管道及协议派发、宿主心跳及模型对话，协调同一服务器钩子内的任务更新 |
| Common/Multiplayer/MultiplayerTasks.cs | 目标分派、模型接管、任务归属与停止、原生进度、动作与结果处理 |
| Common/MultiplayerInventory.cs、MultiplayerPickup.cs | 库存查询和交付、指定掉落原生拾取 |
| Common/Crafting/CraftingRequest.cs、RegisteredRecipes.cs | 物品与产量解析、注册配方查询、材料组分配、成品入包规划和库存事务 |
| Common/MultiplayerProfile.cs | 世界档案、原生物品序列化、世界 GUID 与保存修订校验 |
| Common/MultiplayerGoalAcceptance.cs、agent/acceptance.py | 开发模式验证 A 实际右移后替换，B 发出左移输入后调用玩家停止并观察 60 tick。自卫干扰时需要换场复验 |
| Common/WorldSession.cs | 运行时世界会话标识，进世界生成、退出清空。持久化归属由世界档案核对 |
| Common/MultiplayerControlPanel.cs | 局内控制面板，沿用游戏联机包。设血、测试死亡和立即重生受服务端测试开关与生成者身份限制 |
| agent/run.py、agent/prompts/ | 模型工具白名单、顺序等待、实际结果判定、取消、有限预算、报告与能力／目标提示；常驻宿主的心跳线程与目标身份绑定 |
| scripts/ | 构建、独立启动、请求入口和相关检查；不负责给已加载程序集热更新 |

## 角色与更新

spawn在真人附近查找无实心碰撞位置，创建有独立生命／背包的Player并放入空闲槽位，保存槽位原对象。除生成／原生重生外不直接设置位置；引擎负责更新和绘制，不再调用第二次Player.Update，不切换Main.myPlayer。

PreUpdatePlayers先清除旧输入，再施加本次移动、跳跃、向下或物品使用意图。时长按60ticks/模拟秒换算，暂停不消耗模拟时间。普通手动新动作替换旧动作；普通jump保留水平移动，方向jump组合移动与跳跃。

低矮障碍检查上移1–5格的空间并自动施加跳跃；持续无进展时最多两次恢复跳跃，仍失败给明确blockedReason。原生重力／碰撞决定实际能否通过，不保证高墙、低顶、平台和洞穴通行。

停止清除旧任务输入并保留原生惯性及独立自卫。多人移除角色前捕获档案，世界保存写入 `.twld`。旧目标和运行时令牌随退出清除。软核死亡后原生倒计时重生，保留背包。档案保存剩余重生 tick 和最近自制装备所在槽，旧档缺少这些字段时按存活且无制作标记读取。单人手动演示角色随世界退出清理。

## 原生水平接近与活动边界

`GroundNavigation` 控制水平世界像素 X，误差 8 像素内、落地且低速才确认到达，按当前速度和原生减速提前释放方向。单人 `goto/home` 默认最多 10 秒。多人局部路线把水平导航与原生跳跃和平台下穿组合起来，复查实际落点。导航序号区分到达、受阻、超时和取消。

单人 `range 1–100` 以当前 AI 的 X 建立 home 和水平边界，`range off` 解除。设置会取消旧任务并递增停止版本；普通停止保留设定范围，移除和退出会清除。

这是主动输入边界，不是物理墙。击退／重生可能出界，outsideBounds反映实际状态，向内返回仍允许。到达后不持续守位；总结时世界还在变化，不能用历史arrived替代最新位置。

## 原生物品与结果

服务器对代表性武器放行原生路径。铜短剑走刺击射弹，木剑和铁阔剑走直接近战，木弓使用 AI 自有木箭。射弹绑定角色和攻击序号，命中由服务器结算。接触伤害与软核重生也沿用原生方法。武器门控见 [游戏机制](game-mechanics.md)。

挖掘走ItemCheck_Inner → ItemCheck_OwnerOnlyCode → ItemCheck_UseMiningTools → PickTile；仅在本AI挖掘激活时放行必要归属分支。tileTargetX/Y是共享字段，范围检查和挖掘调用内短暂替换、finally恢复；不动真人鼠标。复用原生冷却、强度与方块规则，CanKillTile=false的支撑等目标不推荐且立即拒绝。

单人原生 `PickTile` 前后记录坐标、工具、类型／存在性和 `broken`。多人起步装备使用 `StartingInventory`，已实测铜短剑、铜镐、铜斧各一件。拾取依赖原生物品预约与背包空间，地面剩余堆叠由原生网络包同步，服务器状态桥可核对入包。战斗换装只选择现有背包中符合任务要求的武器。

多人木材和浅层采集共用服务器控制权及停止链路。C# 搜索合格方块，使用原生工具并按本任务实际入包计量。本地任务校验世界、角色代次、控制者和停止版本。宿主心跳约束模型任务。制作和存档见 [资源成长设计](v1-growth-design.md)。

真人口令与模型工具共用 `RegisteredRecipes`。配方取自游戏注册表，制作先在临时库存规划全部扣料和入包，再复核权限及库存，提交 AI 的常规背包槽位。模型制作把物品 ID 与指定产量绑定到当前目标，每个目标最多提交一次。同一执行结果用于中文反馈和模型结构化结果。 [通用配方细节](v1-growth-design.md#通用配方与制作)

## Agent与开发入口

背包查询由服务器读取当前 AI 库存。物品交付按槽计划数量，对副本走原生拆分和地面生成，验证各堆后才写回库存并广播。指定拾取绑定地面槽位和物品对象，核对同一次原生拾取的地面剩余及背包增量。

普通对话使用独立请求和回复 ID，绑定世界、角色代次、控制者及宿主，独立于目标和停止版本。Python 的普通对话调用没有游戏工具，状态类问答由服务器直接回复。每次只接受一条聊天请求。低生命提示读取服务端血量，每段低血量状态只报一次。

Python 与游戏线程之间的命名管道和身份字段见 [多人协议](multiplayer-probe.md)。真人停止在服务器直接生效，宿主收尾通过原目标身份申请清除输入。

API请求在网络线程运行，游戏请求由宿主串行处理。等待API时仍检查取消；迟到响应不继续动作，但不承诺服务端请求被取消或不计费。工具仅开放受限命令，不接受任意shell或代码。

模型短任务每轮选一个工具动作，宿主等待结果后提供最新观察。模型结束只记录流程状态，报告保留观察、动作和实际证据。服务器本地战斗直接按物理动作和原生命中推进。

模型木材采集由同一个 `WoodCollection` 持续运行。真人委托绑定目标木材数量，模型用授权目标身份提交一次 `collect-wood`。宿主在心跳线程继续续租的同时，每 0.5 秒读取状态，等待服务端在 7,200 tick 内给出终态，另设 180 秒宿主等待上限。成功以匹配任务的实际入包数量为准。成功或部分失败的终态保留到宿主回报或归属失效，停止、换令和租约失效会撤销执行权并保留已拾资源。 [木材采集协议](multiplayer-probe.md#木材采集目标)

单人历史实测失焦时入口／世界可能停止响应；不能直接套到多人服务器。宿主区分暂停、tick冻结、请求未执行、结果未知与取消，恢复先对账、不盲目重放；未获stop确认保留stop_error。完整失焦恢复仍待实机，短目标成功不代表长期后台游玩已支持。

## 观察与边界

服务器快照保留位置、生命、输入、库存、导航、地形、附近敌怪和有界事件。模型任务接收与当前动作相关的观察字段；本地战斗直接读取服务器 NPC 与库存。控制者和宿主令牌留在本地协议。

地表同行由服务器处理。`TerrainRoute` 根据附近碰撞和可站立落点选择走、跳或下穿，用原生输入执行并重新检查实际落点。`LocalCombat` 基于服务器最新目标位置处理明确的攻防和站位要求；命中需匹配目标出生身份、武器和攻击序号。同行、战斗和模型短目标共用停止与替换入口。

交付范围为一名真人＋一个 AI。已验证场景见 [集中清单](acceptance-checklist.md)，后续开发见 [TODO](../TODO.md)。本机程序集调查存于被忽略的 `.local/research`。
