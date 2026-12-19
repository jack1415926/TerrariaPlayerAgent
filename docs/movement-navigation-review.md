# 第七批原生运动与局部寻路审查

审查基线为 `cc50eef`。原生依据为本机 Terraria 1.4.4.9、tModLoader 2026.10.3.1。此前首轮 Host & Play 和修复夹具覆盖了台阶、火把、平台上下行、反向跨台、错落重规划、拾取靠近和客户端脚部平滑。历史现场报告与本批候选包的验收分别记录。 [首轮定向复验](testing.md#首轮修复定向复验) · [验证记录](validation.md)

## 7A 现有链路与确认的问题

| 环节 | 运行路径和状态所有者 | 判断 |
| --- | --- | --- |
| 目标与控制权 | 服务端 `MultiplayerTasks.Behaviors` 仲裁当前指令、自卫、治疗和跟随。`MultiplayerCompanion` 管理跟随距离、转向和追赶路标。拾取、远近战站位、木材、施工、箱务和制作找站各持有自己的 `TerrainRoute`。 | 保留各任务的目标和期限。它们可共用运动边与执行失效规则。水平命令、跟随平地追速、部分木材进场仍直接用 `MoveTo`。 [仲裁](../Common/Multiplayer/MultiplayerTasks.Behaviors.cs) · [跟随](../Common/MultiplayerCompanion.cs) · [木材](../Common/WoodCollection.cs) |
| 地形与路线 | `LocalTerrain` 用角色尺寸查询净空、支撑和原生接触。旧 `TerrainRoute.Search` 用初始脚底为原点，以 16×8 像素枚举站位，用 BFS 加目标距离挑第一步。 | 有界局部绕台和找站适合本地格图。固定网格会漏掉细小支撑、坡面实际接触高度或偏移站位。旧 BFS 丢弃后续路径，每步重搜。边数最短与用时最短也可能不同。 [路线](../Common/TerrainRoute.cs) · [地形](../Common/LocalTerrain.cs) |
| 输入和原生物理 | `GroundNavigation` 给水平目标和停止距离，`DemoPlayerSystem.PreUpdatePlayers` 清除上帧输入并写当前方向、跳、下。引擎更新权威 `Player`，应用加减速、StepUp、平台碰撞、坡面和重力。 | 旧折线检查可接受正常跳不到的边，也可拒绝能通过的弧线。旧持键值和边的净空判断分开计算。旧路线的行走调用会进入恢复跳，路线无法跟踪这个未规划的动作。保留原生输入、落点证明、输入序列和未起跳的计时。 [水平控制](../Common/GroundNavigation.cs) · [输入](../Common/DemoPlayerSystem.cs) |
| 落点与显示 | 任务推进检查服务器脚底、接触和对象事实。网络状态由权威角色单独发出，镜像使用 `DisplaySync` 插值及贴地显示修正。 | 屏幕上的脚部穿土和停顿可来自贴图偏移或插值，服务器碰撞、速度和着地需要独立核实。跟随在平地依然使用站距与速度滞回，以免每个小路标都停步。 [显示](../Common/DisplaySync.cs) · [跟随滞回](../Common/FollowMovement.cs) |

本机程序集的 `Player.Update` 在角色效果更新后刷新跳跃参数，`JumpMovement` 消费静态 `jumpHeight`、`jumpSpeed`，原生重力和下落速度参与之后的运动。另一角色的更新可覆盖静态值，因此采样必须发生在权威角色自己的钩子中。安装程序集的落地伤害分支以角色顶部格坐标和 `fallStart` 计算距离，普通阈值为 `25 + extraFall`，并考虑防坠、装备翅膀、石化、坐骑及缓冲瓦片。项目默认策略只采用已确认支持的干燥站立状态，保守拒绝预计受伤的路线。原生跌落与伤害最终都由游戏执行。

### 固定参数分类

| 类别 | 旧限制或判断 | 7B 处理及其边界 |
| --- | --- | --- |
| A 原生 | 普通起跳依赖着地、释放和原生计数，平台通过 Down 处理，碰撞受真实身体尺寸、头顶净空、平台帧及世界边界影响。 | 保留并复核着地及原生起跳；使用平台原生碰撞寻找首个下落支撑。平台或坡面形态是否受支持仍取决于相应候选边。 |
| B 策略 | 跟随站距 40/64 px、转向确认 12 Tick、干燥普通运动的适用范围；不穿液体。旧三格步行下降同时影响选路和安全。 | 保留跟随行为；落差是否可执行由几何检查，是否采用由伤害风险决定。对齐平台可分段下降。未实现液体过渡、反重力、抓钩和坐骑规划。 |
| C 工程 | 96 px 水平路标、160 站位、旧 BFS ±8 列及上下深度、输入时限 12/105 Tick、落点重试一次、恢复最多两次、旧 75 Tick 等待地面。 | 局部 BFS 明示窗口和候选上限，保留有推进的路径前缀，后续边逐个核对。当前另限制 400 次跳跃候选检查、120 Tick 预测持键、240 Tick 空中估算和 12 个没有缩短目标距离的已完成路段。超预算和局部无进展分别报告。空中等待按持续下落刷新无进展计时，短按 Down 只负责离开当前平台。本批部署和物品任务外层期限仍有效。 |
| D 无原生依据 | 64 px 横跳、80 px 普通起跳、96 px 平台上跳、48 px 跳后下降、128 px 下穿和使用折线代表跳跃。底层恢复以 80 px 固定净空作为尝试上限。 | 有有效采样时用跳速、重力、最大持键、水平加速及当前反向速度筛选普通跳跃。尚未拿到采样时保留既有保守窗口。空间窗口、候选预算、净空近似和缺少回退动作仍会漏掉真实可达的地点。 |

## 源码对照

- **TerraBlind** 的 `StateSpacePlanner` 将位置、速度与着地纳入节点，用速度量化和支配关系控制多个状态；`PhysicsSimulator` 按输入帧推进，`ActionGraphPlanner.SimEdge` 持有可回放的帧。`ActionGraphPlanner` 本身仍有 `FallMax=25`，并读静态跳跃字段；较旧的 `PathPlanner` 使用模拟起跳和站位判定，注释记录了部分路径反复派发的成本。借鉴状态采样、执行偏差和有限前缀。 [StateSpacePlanner](https://github.com/Reisenbug/TerraBlind/blob/33a57a339b3990746e9272ef6afb1ed730a441ae/Nav/StateSpacePlanner.cs) · [ActionGraphPlanner](https://github.com/Reisenbug/TerraBlind/blob/33a57a339b3990746e9272ef6afb1ed730a441ae/Nav/ActionGraphPlanner.cs) · [PathPlanner](https://github.com/Reisenbug/TerraBlind/blob/33a57a339b3990746e9272ef6afb1ed730a441ae/Nav/PathPlanner.cs)
- **TerraBlind** 的 `FallSafety` 根据落点和状态判断伤害，按预测帧推进 `fallStart`。`NavigationGrapple` 对可用钩、锚点、发射、牵引、释放和防坠捕捉分别核实；`RecedingNav` 用短窗口向远处目标推进，以地形和运动特征作缓存键，实际执行不再推进时限制回退尝试。借鉴风险和可执行动作分别建模，以及特殊边的实际完成证据。 [FallSafety](https://github.com/Reisenbug/TerraBlind/blob/33a57a339b3990746e9272ef6afb1ed730a441ae/Nav/FallSafety.cs) · [NavigationGrapple](https://github.com/Reisenbug/TerraBlind/blob/33a57a339b3990746e9272ef6afb1ed730a441ae/Nav/NavigationGrapple.cs) · [RecedingNav](https://github.com/Reisenbug/TerraBlind/blob/33a57a339b3990746e9272ef6afb1ed730a441ae/Nav/RecedingNav.cs)
- **Surfacer** 的旧版公开镜像中，`PlatformGraph.calculate` 按角色类别读取运动参数、可抓附表面和碰撞探针，`_calculate_edges` 的表面边生成流程按可用计算器枚举跨表面动作，同表面移动按需生成，`find_path` 在所求角色图上找路。学习按运动方式构边及区分准备、跨越与落点。Terraria 地形和装备可随任务改变，本批保留实时局部探查。 [PlatformGraph 源码镜像](https://github.com/hychul/surfacer/blob/master/src/platform_graph/platform_graph.gd) · [作者的跳跃轨迹说明](https://devlog.levi.dev/2021/09/building-platformer-ai-part-3.html)
- **Mineflayer Pathfinder** 的 `AStar.compute` 保留开放集并区分每 Tick 的 `partial`、总超时和队列耗尽；`Movements` 将下跳、冲刺、液体及改地的许可、代价外置。`index.js` 使用实际位置裁掉已走路径，并对局部世界变化和目标变化重置搜索。项目采用有限前缀和明确失败原因，世界改动权限继续属于原工作任务。 [A*](https://github.com/PrismarineJS/mineflayer-pathfinder/blob/master/lib/astar.js) · [Movements](https://github.com/PrismarineJS/mineflayer-pathfinder/blob/master/lib/movements.js) · [执行](https://github.com/PrismarineJS/mineflayer-pathfinder/blob/master/index.js)
- **AICompanion** 的 `CoordinateMovement` 拥有保留路线和悬停锚点，由马达统一消费控制，`NavReplay` 从记录或固定地形验证偏航、绕阻和结束原因。它使用悬浮 NPC 的几何、推进与停留规则，本项目借鉴输入所有权和轨迹诊断。 [运动入口](https://github.com/Capataina/AICompanion/blob/9ce295362b7fc23680714eafbdb36127f2e24c7d/Companion/Brain/Infrastructure/Movement/CoordinateMovement.cs) · [导航回放](https://github.com/Capataina/AICompanion/blob/9ce295362b7fc23680714eafbdb36127f2e24c7d/Tools/NavReplay/Program.cs)

## 7B 设计选择

| 方案 | 收益 | 成本与取舍 |
| --- | --- | --- |
| 有界站位 BFS 加原生运动采样 | 复用现有任务入口、快速平地路径、取消和落点确认。可独立扩展站位探针及动作边。 | 位置离散化，水平、坡面与空中控制近似；计划承诺到下一次验证的落点。采用。 |
| 改用带代价 A* | 可按预计时间、掉落风险和起跳次数优先搜索目标方向。 | 同一套边产生的预测偏差仍在。等有稳定用时证据再调整搜索顺序。 |
| 状态空间搜索或预计算平台图 | 状态空间能比较反向起跳、短跳、带装备的连续动作，平台图可复用稳定地形。 | 需要处理装备、地形和速度变体、碰撞预测误差与游戏线程成本。本批先建立实测输入和落点验证，用于后续决定投入。 |

修改集中在 `DemoPlayerSystem` 的采样与输入、`NativeMotion` 的普通跳跃估计、`LocalTerrain` 的下落探测和风险、`TerrainRoute` 的边、前缀和失败归因，以及跟随对这些原因的反馈。战斗、拾取、采集、施工和制作继续经现有调用点共享结果。空中动作由当前序列维持到安全可评估的阶段，换令和停止仍即时撤销主动输入。高级运动应为同一条路线增加候选边及专用原生输入和完成证据，经过现有权限、身体状态、进度和期限检查。

[现行技术设计](technical-design.md#原生移动与局部寻路) · [第七批实机验收](testing.md#第七批原生运动定向验收)
