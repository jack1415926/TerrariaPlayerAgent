# 项目验证记录

2026-12-12 的构建、程序集测试、故障注入与待实机项目汇总在 [审查修复与回归](review-fixes.md)。

本页按时间保留实测、失败和修复证据。各节中的状态和测试数量以当批构建为准。当前验收结论与操作分别见 [集中清单](acceptance-checklist.md) 和 [测试说明](testing.md)。

## 角色成长与生存整备离线回归

2026-12-13。候选包以 `1bb2991` 和当时本地工作区的审查修复及角色整备改动构建，复验用下表包哈希核对来源。使用 Terraria 1.4.4.9／tModLoader 2026.10.3.1、.NET 8.0.428。对照安装程序集的物品使用与拥有者分支、原生 Buff 更新、药水冷却计时、功能装备刷新、武器弹药与魔力检查。

| 检查 | 本轮结果 |
| --- | --- |
| 构建与打包 | `scripts/build.ps1` 通过，0 警告、0 错误。测试包的 SHA-256 为 `58678C36590E48002B7785A81D32341E2AD45653BB44E750AC68F68424C5971B`。 |
| 原生用药与成长 | `Gameplay.SelfCheck` 共 186 项通过。实际调用 `ItemCheck` 检查治疗、魔力、饱食和铁皮，确认实际消耗、Buff 计时、药水冷却及水晶计数。覆盖少量缺血、收藏药水、紧急治疗后恢复施工、低魔力法杖的自动补魔、停止和控制者更换。 |
| 功能装备与战斗资源 | 通过原生装备更新验证护甲防御、饰品前缀、防御刷新、脱装保留和满包拒绝，以及现做护甲后确认同一实例。火箭和宝石法杖用原生路径发射，检查库存／魔力、发射物类型和服务器归属。 |
| 补给与档案 | 配方制作箭矢、药水箱授权前拒绝、按缺口取料、重复达到目标后无消费，以及成长、装备、弹药、原版 Buff、冷却与死亡倒计时的 TagIO 往返均通过。 |
| 其余回归 | 战斗 93、库存 37、显示 102、Python 55 项通过。Windows Python/.NET 命名管道独立测试仍复现此前的 `WinError 2` 连接失败。 |

本轮夹具运行实际游戏程序集及相关钩子，部分走位由夹具设置。实际联机弹道命中、客户端装备与用药呈现、持续战斗、完整游戏重生和磁盘成对存档重进待同场 Host & Play 取证。真实模型 API 留待其既有专项。 [合作开荒与实机步骤](testing.md#角色成长与生存整备)

## 2026-12-13 设施记忆、共享物资与自主制作

基于 `5aad623`。本机 tModLoader 2026.10.3.1／Terraria 1.4.4.9。复用已安装程序集的注册配方、邻接、箱转移及施工入口。

| 检查 | 结果 |
| --- | --- |
| `./scripts/build.ps1` | 编译与打包成功，0 警告、0 错误。包 SHA-256 为 `57DD250934541F7C1E9F032212271EAF6B105A2560AD53940D64343F743F9DE1`。 |
| `Gameplay.SelfCheck` | 125 项通过，其中 17 项本批新增。覆盖发现不披露库存、档案标签往返、跨世界拒绝、无权限拒绝与陈旧库存复查、双箱和自有材料、配方组混用、额度、撤权和循环终止。 |
| 组合执行 | 验证铁锭与铁阔剑实做及新成品选中，玩家指定格工作台部署后检查实际邻接，再制作木墙。木材子任务取得夹具提供的掉落，经原生拾取确认入包后完成木剑。 |
| 实机边界 | 本批未启动 Host & Play。内存地图、原生方法和标签序列化已有证据。完整砍伐、实际路径、客户端状态及磁盘 .wld／.twld 成对保存重进留待实机。 |

[合作开荒与基础能力集中验收](testing.md#合作开荒与基础能力集中验收)

## 2026-12-12 世界施工与门

基于 `5bb4166`。对照本机 Terraria 1.4.4.9／tModLoader 2026.10.3.1 的玩家放置、墙连接及锤击、镐击、门和宝箱同步路径。通过现有多人接单入口演练中文及结构化单目标施工。 [技术设计](technical-design.md#世界施工与设施操作)

| 检查 | 结果 |
| --- | --- |
| `./scripts/build.ps1` | 编译与打包成功，0 警告、0 错误。测试包 SHA-256 为 `EBE351D189DE73AD2FA0A36792E901DFD0D76CA58DA93EAB434D19E4266B011A`。 |
| `Gameplay.SelfCheck` | 108 项通过，含 29 项本批检查。验证木材、石块、泥土和平台；墙体施工与用锤拆除；工作台、桌、椅、熔炉、铁砧、火把、门和宝箱的原生图格；单次扣料及工具不符、支撑不足、门受阻、非空箱／开箱占用拒绝。 |
| 一致性、生命周期及同步 | 核对原生木材掉落、宝箱容器槽及注册、匹配索引的建箱和拆箱消息、施工图格同步矩形。覆盖重复放置、移动中取消、换令、接单后目标格变成已占用、自身挡位让开和跨订单物品使用间隔。 |
| 实机证据 | 本批未启动 Host & Play。移动离线用例核对服务端输入，用夹具设置站位后验证原生范围及世界变化。实际地形路线、客户端收包后的界面、真实掉落拾取和保存重进仍待集中验收。 |

[Host & Play 实机验收步骤](testing.md#世界施工与门实机验收)

## 2026-12-12 宝箱中文口令

基于 `c73c325`。用真人现有 `/tpamp goal` 入口验了中文发现、整箱查询、按物品名查询、中文数量取存和按箱序号指定。同名宝箱和疑问句拒绝转移，原样重发普通取存口令返回原回执，显式「再」可开始新单。原背包查询及结构化宝箱命令通过回归。

- `./scripts/build.ps1` 编译与打包成功，0 警告、0 错误。包 SHA-256 为 `DADC3C416F4887A2E1EFC88810F36C04A771CF3526561FD6FBB732347BC3EF74`。
- `Gameplay.SelfCheck` 79 项通过，本批新增 6 项。未启动 Host & Play。 [中文实机验收步骤](testing.md#普通世界宝箱实机验收)

## 2026-12-12 普通世界宝箱

基于 `1674394`。对照本机 tModLoader 2026.10.3.1／Terraria 1.4.4.9 程序集查看原生容器定位、锁与占用检查、开箱快照、服务端包处理线程及物品拆分和堆叠。实现沿用服务器虚拟 Player、本地任务授权和现有地表路线。 [宝箱技术设计](technical-design.md#普通世界宝箱)

| 检查 | 结果 |
| --- | --- |
| `./scripts/build.ps1` | 编译与打包成功，0 警告、0 错误。包 SHA-256 为 `2414E67A2B653570F91BB258809CA4621D69B533B4DC314D52AB1C302C96715A`。 |
| `Gameplay.SelfCheck` | 73 项通过，其中 13 项为本批新增。真实程序集内存夹具覆盖多箱发现、远处接单产生移动输入、合法站位查询和锁箱拒绝，以及跨槽取存、前缀往返、收藏保护、容量失败、原生占用、重复及冲突请求号、停止、目标替换和提交前授权撤销。 |
| 游戏端证据 | 本轮未启动游戏。移动用例在观察到方向输入后由夹具设置合法站位。实际路线、原生客户端开箱刷新、模组物品的具体钩子及世界落盘重进仍待取证。 |

[Host & Play 验收步骤](testing.md#普通世界宝箱实机验收)

## 2026-12-12 C1 自主制作并装备

基于 `7d84582`。本地指令「给你自己做一把木剑并换上」拥有一个父任务授权。已用注册配方、库存事务、原生站点检查和现有选槽实现组合执行。 [技术设计](technical-design.md#自主制作并装备)

| 检查 | 结果 |
| --- | --- |
| `./scripts/build.ps1` | 编译和打包成功，0 警告、0 错误。测试包 SHA-256 为 `76F78A342AA9612C1494CE3634CEBA1BB6B768F774295024F96C6CA2B85A79AB`。 |
| `Gameplay.SelfCheck` | 60 项通过。夹具从实际游戏程序集加载 2,940 条注册配方。材料足时观测向远处工作台移动的输入，并手动设置站位以验证原生邻接、单次库存提交及新剑验证。缺 4 个木材的对照在避险中调用原生拾取，危险解除后用当前库存完成组合任务。 |
| `Gameplay.SelfCheck` 异常对照 | 不可达站点、满包失败均保留材料。换令后保留已经提交的成品，物品身份无法确认时报告部分完成。停止和死亡均结束整个组合任务。旧单独制作、采集、跟随、战斗和档案用例通过。 |
| `Combat.SelfCheck` 与 `InventorySync.SelfCheck` | 战斗 93 项、库存 37 项通过。 |

本轮未启动 Host & Play。测试中的物理移动输入、站点与威胁来自受控夹具，仍需用真实站点路线、敌怪接近、原生掉落和客户端画面走通同一任务。 [实机验收步骤](testing.md#自主制作并装备实机验收)

## 2026-12-12 采集避险暂停与恢复

基于 `469f9ed`，本批覆盖本地砍树、浅层挖掘和已获授权的模型采木。服务器先校验当前任务归属，再以现有的可见近敌判定决定是否暂停。暂停清除工具和移动输入，保留原任务 ID、控制者、停止版本、模型租约、目标范围、进度、已尝试目标和已追踪掉落。暂停时仅对迫近威胁交给现有自卫判定，尊重禁攻与原生物品冷却。

连续 90 个游戏 tick 未检测到迫近威胁且输入与物品占用清空后，采集检查工具、容量和作业限制，再沿原有选点、寻路和工具射程检查推进。危险重现会重新等待安全窗口。原本的 7,200 tick 任务总时限和模型授权时限持续计时。已进入追拾阶段时保留其剩余追拾时间。暂停中原生拾取的已追踪掉落仍计入原单，旧库存和仅落地的资源不会增加任务实收。停止、换令接管、死亡、退出世界或授权失效取消旧单。模型宿主将 `paused` 视为同一任务的等待状态，继续核对原截止 tick 和服务器终态。

| 检查 | 结果 |
| --- | --- |
| `./scripts/build.ps1` | 编译和打包成功，0 警告、0 错误。测试包 SHA-256 为 `E1495E5D8E3AB57024219E77F73086BA46D8B5F4C049AB9BBCBCCF7F78DA464B`。 |
| `Gameplay.SelfCheck` | 47 项通过。在内存地图构造近敌、地形和原单掉落，调用原生拾取及任务更新，核对 4 个木材只计入一次，复工沿用原 ID 和时限。也覆盖再次遇敌、持续危险超时、缺斧、停止后自卫、换为跟随及同宿主失效重连。 |
| `Combat.SelfCheck` | 93 项通过，覆盖现有战斗、跟随、拾取计量和租约策略。 |
| `python -B -m unittest discover -s agent -p test_run.py -k model_collection` | 1 项定向用例通过，模拟暂停后继续、部分失败、取消及错误成功回报，验证宿主每单只发送一次采集动作。 |

尚未运行 Host & Play 或真实模型 API。夹具驱动原生拾取钩子，敌怪接近、原生伤害时序、真实地形复工和客户端表现仍需实测。 [采集避险实机验收](testing.md#采集避险实机验收)

## 0.1.0 单人原型验收（2026-10-21）

当时环境为 Windows、tModLoader 2026.08.3.0、Terraria 1.4.4.9、.NET SDK 8.0.426。

### 构建和启动

- 从 F 盘仓库调用 build.ps1：编译和 tModLoader 打包成功，0 警告、0 错误。
- 生成 `.local/tModLoader/Mods/TerrariaPlayerAgent.tmod`。
- play.ps1 成功启动独立开发配置，模组加载完成。
- 新建本地测试角色与普通小世界并进入；加载阶段没有发现本项目异常。

### 用户人工验证

用户按第一组命令测试后反馈：“角色出现，移动和跳跃正常”。因此已有人工作为依据的生成、移动、跳跃基本演示。运行日志也记录生成 AI slot=1、human=0。

第二组测试中，用户确认提前停止、连续移除、重新生成及保存退出重进后的清理行为均正常。本批最小演示已有人工作为依据的核心验收结果。

### 当批剩余未测细项

重复生成、状态计数的具体数值、反方向与墙体碰撞、禁用模组后重载等细项尚未逐项取得记录，不据此推定通过；不阻止本轮已确认的最小演示交付。

自动桌面操作能够点击菜单，但进入世界后无法可靠触发聊天热键，已停止适配这一辅助工具，改由用户手动验证现有命令。没有为工具限制新增调试服务或测试框架。

### 当批功能边界

单人、单角色、无存档、无装备交互、无战斗、无自主跟随、无 Agent。Player 原生代码中本地玩家专属路径尚未适配，后续机制需要分批验证。

## 0.1.1 本地测试入口验收（2026-10-21）

最终构建：0 警告、0 错误。使用原有独立本地角色和世界，未启用作弊辅助模组，未改变伤害、刷怪或资源规则。

- 自动测试 10 项通过：单人世界、前台运行、独立槽位、重复生成、每次游戏更新仅一次角色更新、移动超时、提前停止、地面起跳前置条件、原生跳跃位移、重复移除。
- SDL 原生 Enter 测试通过，按住采样为 6，聊天框打开。测试结束关闭聊天并关闭追踪。
- 本轮最终报告：.local/test-results/smoke-20261021-004544.json 和 enter-20261021-004545.json；这两个脚本执行合计约 4.2 秒，不包含启动游戏和进入世界。
- 自动测试结束清理角色；没有进一步增加装备、战斗或多人功能。
- 复现并修复共用响应文件的 Windows 占用竞争，改用唯一响应文件。单人失焦会原生暂停；后台回调尝试未形成稳定通路，已撤回，当前明确要求前台测试。
- Computer Use 的 Return、普通字母和 KP_Enter 均未产生可见 SDL 键盘事件；人工 Enter 与游戏本地 SDL Enter 可以产生事件并打开聊天。工具内部发送方式仍未确证，未声称工具本身已修好。详细证据及参考资料见 testing.md。

历史命令回填小模组已加入 TODO.md，尚未实现。

## 原生聊天链路替代路径（2026-10-21 晚间）

脚本 test-chat.ps1 已通过：11 个字符经游戏窗口 WM_CHAR 到达 IME，提交前未执行；提交后由原生 ChatCommandCaller 执行 /tpa status 恰好一次。报告 .local/test-results/chat-20261021-213338.json。仅固定只读命令，未修复或扩大 Computer Use 的系统输入能力。

## 双向战斗验收（2026-10-21 21:51）

环境仍为 tML 2026.08.3.0 / Terraria 1.4.4.9，仅启用本项目；专用角色 t 和普通世界“放松苔原”。本批直接发测试武器、生成原生敌人；未安装辅助模组，没有修改 NPC 属性、伤害、时间、刷怪或暂停规则。

- 构建打包成功，0 警告、0 错误。首次打包因旧游戏占用 tmod 失败，关闭旧窗口后正常打包，新版已加载实测。
- `scripts/smoke-test.ps1 -FocusDelaySeconds 0 -Combat`：25/25 通过，包括原有 10 项移动回归、三种敌人命中、停止攻击、接触伤害致死、死后动作拒绝、交错动作后重建。报告 `.local/test-results/smoke-20261021-215122.json`。
- 铁阔剑（item=4）由 AI slot=1 命中蓝史莱姆（NPC type=1），单次伤害 12，25 → 13；命中僵尸（type=3）伤害 8，45 → 37。木剑（item=24）命中恶魔眼（type=2）伤害 6，60 → 54。均来自原生 OnHitNPCWithItem 钩子，不以动画代替命中。
- 死亡场景中僵尸原生接触伤害依次为 15、13、15、13、12、12、14、13，AI 生命 100 → 85 → 72 → 57 → 44 → 32 → 20 → 6 → 0。最后一击后原生 Kill 钩子记录 dead=True，deathCount=1；没有直接扣血或注入 Hurt/KillMe。
- 同一场补充实测：NPC slot=2 蓝史莱姆先被 AI 铁阔剑造成 12 伤害（25 → 13），随后在 tick=8864、8967 分别造成 8 伤害，AI 100 → 92 → 84。记录 `.local/test-results/combat-slime.json`；稍后还有自然怪物干扰及生命恢复，因此不将最终生命差全归给这只史莱姆。画面观察到持剑挥动及伤害数字；本条不是用户完整体验验收。
- 初轮战斗脚本误取了自然怪物的第一条命中，已改为按生成目标的 NPC 槽位筛选；这是测试断言问题，日志当时已有真正的史莱姆命中。另有一次失焦超时，不算角色失败。最终通过后未继续扩建检查或测试设施。
- 测试结束已移除 AI 并清理测试入口生成的敌人；自然怪物和测试世界保持原生规则。

当前边界：只适配木剑和铁阔剑，无自主追敌或自动复活。用户已观察到死后不自动重生；当前需要 remove → spawn，这与本批既定范围一致。投射物、环境／陷阱伤害、装备效果、存档和多人未在本批验收。IL 适配依赖上述版本，升级后需重新定位三个归属检查。

## 自动重生验收（2026-10-21 22:15）

本批完成普通／软核 AI 的自动重生，以上历史条目的“不会自动重生”已被本条取代。继续使用同一专用角色、普通世界和原生 NPC 接触伤害；只运行本批重生场景，没有重跑三类怪物完整战斗回归。

- 构建打包成功，0 警告、0 错误。原生 UpdateDead 继续负责倒计时，本项目只在到零后补调原生出生点查找和 Spawn(ReviveFromDeath)；没有重新创建 Player、直接恢复生命、重新发武器或改 Main.myPlayer。
- `smoke-test.ps1 -Respawn` 主报告 `.local/test-results/smoke-20261021-221354.json`：前 11 项通过，涵盖自然死亡计时、死后动作拒绝、自动重生、记录延续、铁阔剑保留、旧动作清空、计时长度、恢复移动与挥剑、第二次死亡。最后一项的状态请求因游戏失焦暂停而超时，脚本整体未正常退出，不能写成整轮全绿。
- 具体原生记录：AI slot=1 在 tick=9178 死亡，respawnTimer=600；tick=9778 自动重生，间隔恰好 600 ticks。生命恢复为 100，item 仍为 4（测试铁阔剑），deathCount=1、respawnCount=1；重生位置 (33582, 4662)，世界出生点 tile=(2099,294)，即脚下位于该出生点。重生后移动和原生挥剑均通过。
- 第二次死亡 tick=10489，计时 600；client.log 在 22:13:35 记录移除。仅补查最后一项：tick=14631 时 actor=null，已超过原应重生的 tick=11089，确认没有自行出现。补充报告 `.local/test-results/respawn-cancellation-20261021.json`。本批 12 项行为由主报告与该补充共同覆盖，没有再重跑前 11 项；脚本末项也改为等模拟 tick，避免将暂停中的墙钟等待当作计时已经经过。
- 首轮白天僵尸走开，未形成死亡，改为测试中的 AI 主动走向敌人保持接触；未改 NPC 行为。另修复脚本局部变量与 Respawn 开关参数的 PowerShell 大小写冲突。这两项属于测试脚本问题，不是自动重生产品缺陷。

当前支持普通／软核 AI；保留同一对象背包，未实现 AI 初始装备、铜短剑攻击、床设置、存档或中核／硬核策略。退出世界继续复用已有 Remove 清理，没有独立待重生队列，本批未另外做退出重进实测。测试角色及测试生成的敌人已清理。（2026-11-16 批次3已在多人服务器接入初始装备，见本页末；本段保持当时单人结论。）

## 移动跨坎反馈修复（2026-10-21 22:21）

用户报告 AI 遇到稍高台阶不会主动跳跃。原因已确认：控制层原来只在独立 jump 命令时写入跳跃输入，left/right 没有障碍检测；不是原生跳跃被关闭。现增加着地、前方障碍及头顶空间检测，在移动中自动尝试原生跳跃，不改坐标或碰撞规则。

构建打包成功，0 警告、0 错误。使用原有 invoke-test.ps1 和现有自然地形，只跑本次相关场景：AI 从 (33502,4662) 连续左移 6 秒到 (32470.92,4630)，autoJumpCount 由 0 增至 2，deathCount 保持 0，结束 moveTicks=0。日志两次触发点为 tick=857 的 (33294.855,4662) 与 tick=938 的 (33053.46,4646)；位移穿过两处触发位置，最终地面高度上升 32 像素，确认不是只记录了跳跃意图而仍卡在原处。前后状态：`.local/test-results/obstacle-20261021.json`。

自动重生代码和默认状态未改动，仍默认开启且不依赖测试启动参数；旧测试脚本末尾移除的是测试对象，不是关闭复活功能。本次结束后重新在真人附近生成一个角色并保留，方便继续观察。未重跑已通过的死亡、战斗检查；高墙、低顶、平台及各种坡面未穷举，不将局部跨坎描述为完整寻路。

## API Agent 首轮（2026-10-21 22:40）

用户授权执行一次真实测试。新增外部标准库 Python Agent 与 PowerShell 环境启动器，使用已有提示词、目标和 JSON 控制入口；没有修改游戏程序集，也没有重启游戏。环境凭据由进程变量传入，测试报告不含凭据。

- 连通调用：官方 api.deepseek.com、model=deepseek-flash、thinking=disabled，回复 OK。报告 `.local/test-results/agent-20261021-223850-051ebd.json`。
- 首轮任务：木剑和铁阔剑各对史莱姆取得一次真实命中。模型实际进行了 7 次请求、6 批工具调用，自行选择发装备、攻击方向、生成／清理敌人、尝试移动等动作，不是宿主预写固定动作序列。API 返回的 total_tokens 累计 39505（包含多轮重复上下文，不作为金额估算）。原始报告 `.local/test-results/agent-20261021-224015-302248.json`。
- 已确认：木剑 item=24，在 tick=21915 由 AI slot=1 命中 NPC slot=2、type=1，damage=5、targetLifeAfter=20（蓝史莱姆初始 25）。另一次木剑击中 type=302 的自然怪物，不计入指定史莱姆结果。
- 未完成：铁阔剑没有对应 item=4 的 item-hit；全轮 hitCount 停留在 2，client.log 也只有上述两条木剑命中。模型却根据史莱姆 25 → 18 的生命变化声称铁阔剑成功，还解释为事件被截断。这一归属没有证据，不能通过；具体其他伤害来源未确认。
- 发现的衔接问题：模型曾将 `/tpa right 1` 和 `/tpa attack right 2` 放在同批；宿主快速依次下发，攻击会替换尚未完成的移动，不等于先走满 1 秒再攻击。已在工具说明与系统提示词中写清。不是要求逐把适配武器，也未因此重测原生伤害机制。
- 本轮之后加了默认武器任务的实际事件判定，并用原始报告离线复查：wood 有证据、iron 无证据、passed=False。补充报告 `.local/test-results/agent-20261021-224015-review.json`。以后这种情况标记 task_incomplete 并失败退出；历史原始报告中的 model_finished 只代表模型结束说话，不能代表目标完成。
- 模型最后执行 stop 和 clear-enemies；宿主也执行 stop 收尾。AI 保留，life=41，自动重生默认状态未改。原有战斗／死亡测试没有重跑；修正后的提示词和判定未追加在线重测。

结论：API 与模型驱动动作闭环已实际接通；自主测试目标部分完成，暴露了模型结果误判和动作时间语义问题。下轮先针对这两个具体问题及重复上下文开销继续，不声称已有完整自主战斗能力。

## 短动作顺序执行与停止（2026-10-22，代码完成，游戏待测）

- 实现：外部 Agent 逐条等待短动作输入结束和挥剑动画结束，按模拟 tick 等待；返回实际位移、命中与拒绝状态。游戏侧记录停止版本，并在执行前拒绝过期任务；独立停止邮箱避免与 Agent 查询相互阻塞。游戏内 `/tpa stop` 和脚本 `-Stop` 取消整轮任务，迟到 API 响应不执行，旧任务收尾不覆盖新版操作。无新增框架依赖。
- 已验证：`scripts/build.ps1` 构建打包成功，0 警告、0 错误。11 项离线 unittest 通过，覆盖移动完成后再攻击、受阻／拒绝停止该批、无命中与归属过滤、完整事件缓冲中的命中保留、死亡中断、暂停标记未知、动作中停止、下发前停止的竞争、API 等待中取消及旧任务收尾保护。没有调用真实 API，也没有重跑历史武器和重生测试。
- 游戏启动失败：tModLoader 明确报告 `Please ensure Steam is logged in and running.`；Computer Use 启动已有 Steam 返回 `Computer Use was not approved to use Steam`。未进入世界，不能认定新模组加载或游戏场景通过。
- 用户随后决定“先完成代码，暂缓游戏实测”。本批不继续处理 Steam 或扩建测试设施；待补仅为 Agent 的移动后攻击与中途停止两个小场景，入口见 agent-setup.md。现有真实模型测试仍以 2026-10-21 记录为准，持续跟随和自主战斗未实现。

## 短动作与停止实测（2026-10-22 18:22–18:25）

用户随后授权“开启测试”。Steam 已运行，使用本项目独立配置、角色 t 和原有普通世界；本次构建已加载，status 返回 stopRevision。未改游戏规则，没有生成测试敌人、重跑武器／死亡整套检查或新增测试平台。

- **顺序动作通过**：真实 DeepSeek Agent 一批选择 spawn → equip wood → right 2 → attack right 1。移动从 tick=1982 到 2111，x=34017.992 → 34253.668，deltaX=235.676；移动结束 moveTicks=0，攻击随后在 tick=2114 开始，tick=2180 结束。tick=2138 的原生命中事件为 attacker=1、item=24、npc=3、npcType=317、damage=4、targetLifeAfter=71。目标是自然怪物，不是指定史莱姆；模型如实使用命中事件。报告 `.local/test-results/agent-20261022-182201-3d8222.json`，两次模型请求。
- **动作中途停止通过**：真实模型提交 right 10 → attack right 1。移动在 tick=6737 开始；stop 在 tick=7031 确认，早于十秒输入结束，stopRevision=4 → 5。Agent 在 tick=7034 观察到取消，outcome=interrupted，唯一执行的动作 right 10 标记 interrupted，后续攻击未下发。最终 tick=7037，AI 仍存活、life=35、deathCount=0，moveTicks=attackTicks=0。任务报告 `.local/test-results/agent-20261022-182341-221b6e.json`；停止确认 `.local/test-results/agent-20261022-182341-cca221.json`。外层临时测试脚本误报 WaitForExit 超时，但之后读取上述完整报告与实际状态证实通过，没有重跑该项。
- **等待 API 时停止通过**：真实 API 请求发起后，通过独立停止邮箱取消；约 0.422 秒结束，outcome=interrupted，接受的模型响应为 0，没有下发游戏动作，stopRevision=6，移动／攻击输入为 0。报告 `.local/test-results/api-wait-stop-20261022.json`。网络请求本身可能继续在服务端完成，未将本地任务取消描述为取消 API 计费。
- 环境过程：首次沙箱 API 调用被 WinError 10013 拒绝，授权的外部网络调用随后正常；一轮停止测试在初始状态请求阶段因失焦超时，没有发模型请求或动作，只补了未完成的停止场景。没有将这些环境或临时测试脚本错误记为角色功能失败。

本批验收完成，未修改功能代码或重复编译。AI 保留在世界内，主动输入已停止，自动重生默认开启；期间自然怪物可继续造成伤害或死亡。本批不证明跟随、完整寻路、长期运行或自主战斗已完成，下一批推进地表持续跟随。

## 跑跳、地形观察与受阻调整（2026-10-22 18:37–18:41）

用户将后续路线调整为先补基础操作和观察，再给教程让模型自主尝试；持续跟随后移。本批增加方向跑跳、普通跳跃保留水平移动、向下输入、17×11 局部碰撞地形观察和本地跳跃恢复；未扩展挖掘、寻路或测试平台。

- 构建编译成功；首次打包因旧游戏占用 tmod 失败。尝试原生菜单的键盘入口没有响应，未继续修通用输入；关闭测试窗口后打包成功，0 警告、0 错误，再启动并加载新版。原生禁用／重载释放包的流程仍未验证通过。启动期间 Steam Workshop 不可用的提示不影响使用本地模组。
- 13 项离线检查通过。只增加新命令时长校验，以及“前半段有位移、后半段受阻仍须报告 blocked 并跳过攻击”两项，复用已有测试模块，没有重跑战斗／死亡整套检查。
- **方向跑跳实测**：初始 AI=(33662,4678)，grounded=true；执行 `/tpa jump left 1`，采样确认 dx=-133.715，最小 y 相对起点为 -85.7983，水平输入和跳跃同时生效，deathCount=0。原生跨坎另触发一次。原始位置、地形和时序采样见 `.local/test-results/run-jump-20261022.json`。
- **真实模型体验**：DeepSeek 读取 terrain 后自行选择两批 `/tpa left 2` 和 `/tpa left 3`。第一批 tick=4314–4443，动作期间 dx=-54.114，recoveryJumps=1；第二批 tick=4605–4788，dx=-480.340，autoJumpCount 从 1 增至 3。两批均 completed，blockedReason 为空；全轮初始 x=33527.594，最终 x=32924.445，包含 API 等待中的惯性／外部受击等位移，不能全部算成主动移动输入。life=93 → 73，deathCount=0；最终 moveTicks=jumpTicks=dropTicks=0。报告 `.local/test-results/agent-20261022-184015-2ab8b4.json`，共三次模型请求，不生成敌人或装备。
- 模型在该轮把 jumpClearance=false 解释为头顶空间不足，实际上无障碍时该字段也为 false；已补清工具和提示词说明，头顶空间应看 headClear。模型对具体坡向及位移原因的解释不是验收证据；本条仅采用游戏位置、动作和计数。说明修正未追加在线调用。
- **边界**：已验证现有自然地形中的跑跳、一次恢复跳跃触发及后续跨坎；没有复现用户先前所指的确切那个坎，不声称所有障碍均可通过。down 已接入原生向下输入，但本场景没有合适的平台，站在平台上的正向下落未测。高墙／低顶停止分支未单独做游戏场景；部分进展后仍受阻的宿主处理有离线覆盖。没有持续跟随、悬崖避让、挖掘或持续自主游玩。

结束保留 AI、停止主动输入，自动重生默认开启；下一批补面向目标的武器／工具使用与基本挖掘，再安排有范围的自主探索。

## 基本工具选择与原生挖掘（2026-10-22 18:53）

本批交付普通挥动镐的原生使用、库存观察与选择、附近方块候选和实际结果。仍使用独立测试角色 t／普通世界，未改挖掘强度、工具冷却、方块规则或直接调用 KillTile 模拟成功；未扩展斧、锤、钻头或合成。

- **实现依据与构建**：检查本机 ItemCheck_Inner、ItemCheck_OwnerOnlyCode 和 ItemCheck_UseMiningTools，确认原生范围、toolTime、动画与 PickTile 调用。新增一处外层归属适配，已有物品起手与内层归属适配仅在AI挖掘激活时放行。共享tileTargetX/Y只在范围检查／原生挖掘调用内临时替换，finally恢复，不改Main.myPlayer或真人鼠标。首次打包受旧游戏占用阻止；关闭旧测试实例后构建0警告、0错误，新版成功加载。
- **离线检查**：原有模块共15项通过。本批仅增加命令范围／时长校验和“必须有本次同目标同工具原生broken事件，才允许完成并执行后续动作”的两项，不新增测试平台。
- **真实模型原生挖掘通过**：模型自行spawn、equip pick、读取候选、select 1，选择侧前方世界格(2106,295)，提交mine。工具为铜镐item=3509、pick=35。tick2974，原生PickTile将草地type2变泥土type0，broken=false；tick2989再次调用后HasTile=false、broken=true，间隔15ticks。动作tick2971–3001，mining.sequence=1、attempts=2、status=broken、reason=native_pick_removed_target。日志记录actor=1及目标、工具和前后状态，不用挥镐动画代替成功。报告 `.local/test-results/agent-20261022-185339-d9cb4b.json`。
- **模型预算与结果边界**：测试设MaxTurns=4，模型前三轮完成生成、装备和挖掘，第四轮选择stop，未留出最终无工具总结，所以宿主outcome=budget_exhausted并失败退出。物理挖掘有充分证据通过；整轮模型“正常结束”没有通过，不把两者混淆。没有为补一段总结而重跑。最后AI life=100、dead=false、mineTicks=moveTicks=attackTicks=0；背包只有铜镐，没有泥土入包证据。
- **拒绝与取消通过**：沿用同一JSON入口，越界目标(99999,99999)返回accepted=false。随后对既有草地(2102,295)开始挖掘后立即stop：第一次PickTile后停止，status=cancelled、attempts=1；再等0.6秒仍为1，目标仍存在，mineTicks=0、usingItem=false，证明旧动画期间没有继续挖。报告 `.local/test-results/mining-stop-range-20261022.json`。该取消检查可能将该块草地变成泥土，没有移除该方块或构建测试地图。

AI保留，主动输入已停止，自动重生仍默认开启。通用矿石强度、多人、拾取入包和完整自主生存未验收；下一步给简明教程与有限探索／挖掘目标，依据实际表现补缺口，不继续遍历装备或重复底层测试。

## 带教程的自主探索体验（2026-10-22 19:55）

新增explore.md教程／目标，复用当前游戏与现有接口，不修改程序集或重跑底层测试。宿主检查现有AI库存，保留铜镐并补发缺失的木剑，一次性选木剑开始；没有重建AI、改时间／生命／刷怪或生成测试敌人。起始准备记录 `.local/test-results/explore-start-20261022.json`。规则为起点左右各25格内自行探索、挖1–3块土、尝试返程，危险时允许结束。

- **启动环境**：第一次在API等待中因游戏失焦超时，报告 `.local/test-results/agent-20261022-195409-884b39.json`，没有执行模型动作；重新聚焦并查询状态后只补本次体验。
- **实际执行**：`.\scripts\run-agent.ps1 -GoalFile agent/prompts/explore.md -MaxTurns 12`，真实模型共5次请求，返回model_finished及文字总结，未耗尽预算。累计API total_tokens=67236，不作金额推断。原始报告 `.local/test-results/agent-20261022-195528-b3e55e.json`。
- **自主移动通过**：初始AI=(33339.96,4662)、life=100，deathCount=respawnCount=2（历史记录）。模型自行选择两次right 1，动作位移分别124.270与124.268像素；随后选择工具时x=33626.016，离初始约286像素／18格，y=4678。动作间惯性和外部因素不计入纯输入位移；没有发现超过左右400像素范围的已记录位置。
- **挖掘目标未完成**：模型select 1后选择mine (2103,295) 3秒。此目标初始type2草地，实际进行了10次原生PickTile调用，方块没有发生变化；快照只保留最近8条事件，不能将8条缓冲记录误说成总计8次。之后状态为blocked，reason=out_of_range_or_building_disabled；AI被NPC type188攻击并推离。模型又选择mine (2096,294)，游戏拒绝，没有移除任何目标方块。第一次多次调用无变化的确切原因未知，不能把全部失败都归因于击退；当前候选未包含WorldGen.CanKillTile等可破坏条件，留下一批定位。
- **结束与反馈**：第二次挖掘被拒时life=47，模型认为风险过高，主动结束并报告挖掘0块、没有物品入包、接近起点是被击退而非主动返回。总结发出及宿主收尾时生命继续降到33，最终位置(33276.9,4646)，距起点约63像素，在5格内，但主动返程目标未通过。deathCount／respawnCount仍为2，本轮无死亡／重生。最终moveTicks=mineTicks=attackTicks=0，AI保留、自动重生仍开启。

本轮交付的是可复用教程和一次真实自主体验；探索与诚实结束有证据，挖掘／主动返程未完成，不能描述为自主生存已通过。当前最直接的观察缺口是没有自然敌怪的位置／距离、候选方块缺少当前可破坏条件；下一批补这两项，并定位实际无变化的目标，不扩建测试设施或反复重跑本轮。

## 反复空挖定位、修复与自主复测（2026-10-22）

用户要求分析原因并继续推进。本批只针对原失败目标、自然敌怪观察和后续一次体验，不重跑武器、重生或全地形检查。

- **修复前复现**：在同一世界、同坐标(2103,295)，用既有铜镐执行mine 1秒。tick227722、227737、227752、227767共4次原生PickTile，均为Grass type2→type2，broken=false，结束为time_limit_without_confirmed_break。检测“至少3次调用均无变化”的断言确实失败，未因击退提前结束。报告 `.local/test-results/mining-no-progress-before-20261022.json`。
- **根因已确认**：只读tile检查显示目标是Grass，正上方Trees type5、isTreeTrunk=true、frameX=0、frameY=132，WorldGen.CanKillTile=false。本机IL的树干支撑分支在该frame返回false，Player.PickTile将伤害设0。前提遗漏是推荐候选仅检查实心／范围，没有原生保护条件；原来十次无变化不是铜镐强度不足或工具冷却失效。敌怪击退是后续范围失败的另一个因素，不能解释此前静止空挖。
- **修复与对照通过**：mineCandidates排除CanKillTile=false目标，Start立即拒绝，执行期间条件变化也提前结束并给出native_cannot_kill_tile；原生PickTile事件附带canKillBefore。复测原目标返回rejected及above=Trees，无重复PickTile，目标不再出现在候选中。报告 `.local/test-results/mining-protected-after-20261022.json`。接近目标时一次短移动未取得进展，未把它算作根因；依据新状态用一次向左跑跳接近后完成对照。没有改变保护规则或挖掉树来制造通过。
- **自然敌怪观察已验证**：nearbyHostiles实际返回两只自然史莱姆，包含名称、坐标、相对偏移、约460像素距离和生命／伤害。范围480像素、最近8个，只读当前状态，不等于完整敌人／弹幕感知。构建0警告／0错误，既有15项离线检查通过，未新增镜像实现的测试。
- **第一次自主复测**：报告 `.local/test-results/agent-20261022-201032-fc95bb.json`。模型先省略/tpa前缀而被工具拒绝，随后自行改正；移动期间状态请求失焦超时，任务unknown，收尾stop确认。工具说明和教程已明确完整前缀；只补未完成的体验。
- **补充自主体验取得部分进展**：报告 `.local/test-results/agent-20261022-201257-41e124.json`。模型依据敌怪方位先朝左短攻击，未确认命中；之后观察左上近敌并向右退避，四条right 1的动作位移约131.588、62.072、131.590、167.235像素。它选择新的允许破坏候选(2143,297)、(2144,298)，均取得canKillBefore=true和本次原生broken事件，分别3次和2次调用后移除。未重试树下受保护目标。
- **未通过与环境边界**：补充体验初始x=33713.727、life=88，挖掘时x=34265.53、life=81，超出约定左右400像素范围；模型承认越界，但没有在越界前控制住。第6次API等待又因失焦暂停超时，outcome=unknown，没有完成主动返程。日志保留5次已返回模型响应，不推断尚未返回请求的用量。重复失焦后不再从头重跑或建设焦点保持设施；恢复焦点单独确认stop，收尾 `.local/test-results/explore-retest-stop-20261022.json`，moveTicks=mineTicks=attackTicks=0，AI保留，自动重生开启。后续生命恢复是正常游戏经过时间，不作测试期间无伤结论。

本批可确认空挖根因已修、敌怪方位已可供模型决策、两个新目标实际挖掘成功。不能宣称完整探索任务、自主战斗或活动范围约束已通过。下一步优先让本地控制按目标位置／范围执行移动，减少模型靠时长猜距离；后台运行问题与角色功能分开处理。

## 目标移动、活动边界与阶段性验收（2026-10-22 20:32）

本批新增GroundNavigation，模型用goto／home选目的地，本地每帧根据实际位置和速度释放方向输入、利用原生摩擦减速，继续复用跳跃和受阻恢复；不改坐标／速度或调用第二次Player.Update。range由真人／宿主设置，模型无该工具权限；目标越界拒绝，旧定时输入也有本地刹车边界。范围外的击退／重生如实显示，不冒充主动输入受限就绝不出界。

- 构建打包0警告／0错误；首次打包受旧游戏占用阻止，关闭旧测试实例后加载新版。17项离线检查通过，本批仅增加目标命令校验和本次到达证据／失败跳过后续动作的两项。
- 本地现场10项检查通过（含运行环境），原始报告 `.local/test-results/navigation-acceptance-20261022.json`。目标X33758实际33755.31、速度0；home33662实际33665.633。范围[33470,33854]中，right 10提前停在33850.098，left 10停在33470.418，采样均在范围内；越界目标拒绝、中途stop、0.05秒超时不误报到达、之后再次home均通过。现场无死亡。末尾额外stop因失焦超时，报告保留stop_error，不能将这次清理算成已确认；后续模型任务range初始化与最终stop有实际响应，补足当前收尾。
- 真实模型只补一轮探索教程，自动建立左右25格范围，8次请求正常model_finished。报告 `.local/test-results/agent-20261022-203223-7d9522.json`。起点X33824.57，自选goto33624，实际33627.668（误差3.668）；原生移除(2102,295)、(2096,294)、(2095,294)三块。一次受击后超范围的挖掘被拒，模型换目标继续；木剑短攻击未确认命中，未当作战斗成功。
- 主动home从33555.867到33821.332（误差3.238），本次有131帧方向输入，deathCount=respawnCount=0。全部已记录位置最大偏移268.703像素，无outsideBounds标记。到达后模型生成总结期间又受击，宿主最终快照X33771.934、life81，moveTicks=jumpTicks=mineTicks=attackTicks=0。因此验证的是主动返程到达，不是持续守位；背包仍仅木剑／铜镐，没有泥土入包证据。

阶段结论和使用方式集中在 [阶段性验收报告](milestone-acceptance.md)：单人前台基础闭环通过，后台运行、完整自主战斗、复杂寻路、拾取／合成／保存及多人不在通过范围。既有双向战斗、自动重生和树下保护沿用历史证据，未重刷整套测试。

## 2026-11-10 多人虚拟 Player 探针开发

新增独立 /tpamp 命令与服务器状态同步探针，覆盖生成、队伍、限时左右移动、停止、状态和移除；既有 /tpa、JSON 入口、原生战斗与挖掘保持单人范围。C# 初次编译成功，但普通目录打包因运行中 tmod 占用失败；改为 .local/mp-build 隔离输出后编译打包成功（0 警告 0 错误）。没有操作游戏界面、退出游戏或启动多人服务器；所有联机行为待验。详见 multiplayer-probe.md。

## 2026-11-10 多人探针首次实机

独立测试多人世界，服务器加载三项模组；HERO 登录为 Admin，辅助设置关闭刷怪并设为中午。`/tpamp spawn` 在服务器创建 AI slot 254，真人 slot 0，客户端能看到角色；`/tpamp team 1` 收到确认，队伍 UI 效果未确认。两次 `/tpamp right 1` 均返回接收，但状态位置始终 (32888.4, 4630.0)、速度为零，updates/tick=0、total=1；用户观察角色没有移动。动作测试失败，命令接收不等于移动完成。服务器是否对额外虚拟 Player 持续执行原生更新仍需定位；不以直接改坐标冒充玩家移动。未验证 stop、移除、第二客户端或联机战斗。

同轮补充：真人加入队伍 1 后，用户确认 AI 头像与信息以红色出现在地图和队伍信息中；这验证了当前客户端的队伍显示，尚未验证第二客户端同步。`/tpamp remove` 后用户确认角色消失。停止命令测试时角色本来静止，无法证明中断动作，停止功能未通过验收，待移动修复后重测。
服务器日志另在 20:52:06 记录一次向已断开客户端发送数据的异常，发生于探针存在期间；目前尚不能证明与虚拟槽位有关，需排查，不计为已确认根因。

## 2026-11-10 多人移动修复（待实机复验）

检查本机 tML 2026.9.3.1 的 IL：Main.DoUpdateInWorld 对所有 active Player 调用一次 Player.Update；Netplay.UpdateConnectedClients 对未连接且非活动网络槽位把 Player.active 清为 false，并在此前 active 时调用 PlayerDisconnect。这与探针只累计一次更新的实测吻合。新增连接维护钩子，仅在该维护调用期间隐藏探针 active，finally 恢复原 active 状态，且要求 Actor 对象和槽位仍匹配、网络 State 仍为 0；不重复调用 Player.Update，不更改 Main.myPlayer，不伪造连接或位移。另过滤发往无连接探针槽位的 ChatHelper.SendChatMessageToClient，针对之前日志的聊天发送到空连接路径；是否完全解决异常仍待运行确认。

隔离目录编译打包通过，0 警告 0 错误；未重启当前客户端或服务器。需要加载新包后复查 updates/tick=1、total 持续增加、right 1 位置变化，并在执行 right 3 中途 stop 验证取消；随后复查队伍与 remove，以及服务器日志有无相同异常。单人循环保持原样。

2026-11-10 第二轮手工验收：用户确认更新计数、红队显示、移除、重新生成正常；right/left 1 只造成极小挪动或转向，后续同方向命令可能无可见效果；停止未测。移动仍失败，不能记为修复完成。已补移动期间每 10 tick 一次的有界日志，含 remaining、输入、active、更新数、位置、速度、frozen/stoned/webbed、加速度与阻塞原因，持续到动作预算加 30 tick，移除时清除。隔离编译打包通过（0 警告 0 错误），尚需加载后单次移动复现。先前直接补连接维护保护只修复了持续更新，没有解决移动本身。

## 2026-11-10 移动诊断与第二次修复

3 秒移动日志：start ticks=180，首个采样已 remaining=0、位移约 0.08；后续采样多次 active=False / updates=0，frozen/stoned/webbed 均 false。前一版围绕连接维护暂时切换 active 的方式存在并发可见窗口，与 PreUpdatePlayers 在 inactive 时 Stop 的路径吻合。已撤下该包装，改为 IL 精确跳过本 AI 槽位的无连接清理分支，不切换 active、不重复更新玩家；真实连接 state 非 0 时不跳过。补充命令接收／回复摘要与 inactive/dead 导致的移动取消原因日志。原生分支、退出目标及循环变量检查通过；隔离编译打包 0 警告 0 错误。新钩子的实际加载和移动效果待实机，不能提前标为修好。保留上一版失败证据。

## 2026-11-10 钩子加载失败与修正

用户启动时报告模组加载失败；client.log 明确为 PreserveVirtualSlot 的 cleanup exit 检查抛异常。原因是 MonoMod 在 Manipulator 中将分支操作数包装为 ILLabel，原实现按 Cecil Instruction 检查，编译和静态原始 IL 检查未覆盖运行时表示。已改为 ILLabel，并保留模式／分支校验。隔离编译打包通过后，实际运行独立空存档配置服务器，日志确认 UpdateConnectedClients ILHook 注册成功，Mod Load Completed in 616ms，进入 Choose World 菜单；没有进入任何世界，已结束验证进程。只证明加载恢复，移动仍待验。

验证工具前两次启动分别因工作目录导致 ReLogic 找不到、受限进程无法写安装目录服务器日志而失败；后者产生用户看到的 Failed to init logging 弹窗。使用游戏目录为工作目录、允许日志写入后通过，未修改目录权限或游戏设置。后续新增 IL 钩子应补实际模组加载检查，不能仅凭构建／原始 IL 检查交给用户启动。

## 2026-11-10 多人移动复验通过范围

用户确认按输入时长持续移动及遇坎自动跳跃可用。服务器日志：right 3 的 deltaX=433.79297，有两次 AutoJump；left 9 执行约 4.2 秒后收到 stop，之后采样 remaining=0、左右输入 false、速度为零且位置 (33881.586,4678) 连续不变，说明本次中途停止已生效。前述移动失败记录保留。视觉卡顿为用户观察，已列入 TODO，根因未确认。本轮尚缺新版移除／重新生成清理复验及第二观察客户端的晚加入、跨端一致性、权限与生成者离线验证；不能声明完整多人兼容。

2026-11-10 本轮收尾：用户确认新版 remove/status、再次 spawn、最终 remove 全部成功，服务器日志 21:28:45–21:29:08 对应成功回包。最终 AI 已移除，无主动输入；没有改变单人默认自动重生配置，多人复活不在本批范围。一名真人多人世界的最小动作与清理回归本轮完成；跨客户端、生成者断线和槽位冲突保护仍待验。视觉卡顿保留 TODO。

## 2026-11-13 个人电脑实机接续（进行中）

- 第一版需求已补入 TODO：包含战斗、听令执行短任务、及时反馈，装备资源与成长遵守真人玩家规则；这是产品目标，不是当前已完成声明。
- 本机 tML 2026.9.3.1 / Terraria 1.4.4.9；当前源码重新构建并打包，0 警告、0 错误。首次因用户目录 .dotnet sentinel 无写权限失败；进程级 DOTNET_CLI_HOME、NUGET_PACKAGES、APPDATA 指向项目 .local 后构建通过，未修改系统权限。
- 启动独立测试配置，仅启用 TerrariaPlayerAgent；客户端加载后，日志确认角色 t 进入测试世界“放松苔原”的多人会话，服务器已加载模组。客户端初次连接 7777 时拒绝，随后服务器启动并连接成功，保留原日志，不算最终连接失败。
- 服务器只读桥的启动缺口已确认：客户端参数有 -tpatest，但 Host&Play 创建的服务器参数没有该项，服务器日志无邮箱启用记录。MultiplayerAgentBridge.Enabled 依赖此参数，因此当前会话未启用服务器邮箱；没有发送注定无响应的 Probe，不将只读桥实机标为通过。需后续解决服务器显式启用方式，不直接取消开发入口保护。
- 已交给用户一批 /tpamp spawn/status、right 3、left 9 中途 stop、diag 操作；本轮未调用真实模型，未验证战斗或正常成长。
- 用户随后确认移动平滑、停止及时。服务器日志实际记录 right 3、left 9，以及额外 right 4 中途 stop；left 9 已自然执行结束，不将其算中途取消。right 4 于 18:37:21.060 开始，18:37:24.377 仍 remaining=40、right=True；18:37:24.426 收到 stop，18:37:24.543 remaining=0、左右输入 false，18:37:24.711 速度为零，后续采样位置保持 (33159.94,4646)。用户体验与日志共同支持本轮移动平滑及运动中停止通过，未测量端到端延迟。移除重建、退出重进、断流恢复及瞬移显示仍待验。
- 后续清理复验：用户确认移除重建符合预期；保留 AI 后退出服务器和游戏，再以开服并游玩重进同一测试世界，status 无 AI、spawn 和 remove 正常。重启后的 server.log 于 18:39:52.206 返回 No demo，18:39:54.774 生成 slot 254，18:39:57.590 移除成功。清理与房主关服重进通过；不证明服务器存活时控制者离线清理。
- 同轮新问题：用户观察怪物与多人 AI 接触不掉血，怀疑怪物不选 AI 为目标。记录为多人战斗待修，未将其写成完整根因已确认。源码中 DemoUpdateProbe.IsActor 只允许 SinglePlayer，PostUpdate 的 Update_NPCCollision 补调用及 OnHurt/Kill 记录因此不覆盖多人；NativeCombat 的攻击归属、致死归属及重生适配也限单人。原保护防止扩展到客户端镜像或其他网络玩家，不应直接全局放宽。当前 AI 已移除，服务器桥又未启用，尚无可自动复现接触现场的入口；本轮未修改伤害逻辑、未构造假伤害或把代码门控当成实机根因证明。下一次需分别取得服务器侧实际接触/生命变化和 NPC 目标证据，再决定有限适配。

## 2026-11-13 多人接触伤害修复与选敌诊断（待实机复验）

- 用户追加换位对照：真人先站在 AI 前面，再走到后面，怪物仍追真人并穿过 AI，AI 不受接触伤害。按明确复现的问题处理，不再把用户观察写成仅凭猜测。
- 原设计保护：DemoUpdateProbe 的接触伤害补调用与 NativeCombat 的致死/复活适配仅限单人，防止客户端镜像或真人被重复更新；多人最小移动探针未迁移该链路。修复只允许当前权威 Actor（单人或服务器、槽位对象匹配；服务器槽位仍无真实连接）结算原生接触伤害并记录受伤/死亡。攻击和挖掘入口仍未开放多人。
- 服务器致死归属与软核原生复活接入同一权威检查；Spawn 若已同步触发 OnRespawn 则不重复记事件，未触发才补记录。未修改伤害公式、无敌时间、仇恨值或直接扣血，不设置 Main.myPlayer，不重复 Player.Update。
- 新增 /tpamp combat：仅控制者可启用 20 秒诊断，每 30 tick 一次、最多附近 8 个敌怪，记录实际 target、距离、接触，以及 Actor active/dead/ghost/aggro/immune/life。移除后下一次诊断更新结束，退世界立即清计时。不是强制选敌命令。
- 本机真实程序集隔离检查（.local/research/CombatCheck）：原生 TargetClosest 能选中较近的 slot 254，不能把高槽位本身认定为选敌根因；原生接触 100→91；加载本次模组 DLL 并调用实际 DemoUpdateProbe.PostUpdate 后 100→92。检查真实连接占槽、客户端镜像、真人、过期 Actor 均被排除，单人 Actor 资格保留。隔离检查不证明实际场景选敌、死亡复活或完整单人画面回归。
- 辅助隔离检查初次缺少 SavePath、SceneMetrics 等游戏静态初始化导致失败，补最小必需初始化后服务器路径通过；单人完整碰撞检查因未初始化字体而失败，未继续搭图形环境，仅验证单人资格检查。保留工具失败边界，不称全量测试通过。
- 首次普通打包因运行中 tmod 占用失败；用户保存退出并关闭后重新构建打包通过，0 警告 0 错误。新版客户端实际加载成功，Hurt ILHook 正常，Mod Load Completed；已重新启动，等待用户开服后进行换位/接触对照和 status。选敌真实根因尚待该诊断，不宣称整体修复完成。

本批现场追加：新版 server.log 于 18:54:05–18:54:09 记录 NPC slot 9/type 490 对 Actor 254 连续造成 31/27/25/24 点原生接触伤害，随后 death，respawnTimer=600；18:54:19 触发一次 respawn 记录（该回调在原生 Spawn 清 dead 和设置最终位置之前触发，不能用回调中的 dead=true 或旧坐标认定重生失败）。18:54:47 起同一 Actor 又从 life=100 开始受到自然怪物伤害，来源含 type 490、2、489；支持受伤/死亡/重生后再次受伤链路在当前多人场景生效。尚未收到 combat 诊断命令或用户选敌复验结论，选敌缺陷仍保持未解决状态；多人主动攻击、完整重生位置/库存及旧移动回归未验。

本批用户复验反馈：用户表示选敌测试“应该没什么问题”，并明确要求复用游戏原有选敌逻辑、将 AI 按真实玩家对待。记录为本轮场景的人工正向反馈，不作为全怪物覆盖或此前选敌现象独立根因已定位的证据。本批没有新增选敌算法、调整 aggro 或改写 NPC.target；/tpamp combat 仅诊断，非攻击或行为切换。18:57:57.790 服务器 status 为 life=100/100、dead=False、hurts=40、deaths=7、respawns=7、updates/tick=1，支持多轮自然受伤/死亡/重生；完整主动战斗及资源成长仍未验收。本次反馈后不扩大测试或为日志要求重复游戏操作。

## 2026-11-13 服务器只读桥显式启用与 Host & Play 验收通过

- 原设计：-tpatest 显式启用本地开发邮箱，LocalTestBridge 仅 SinglePlayer 消费，MultiplayerAgentBridge 仅 Server(2) 消费且仅接受 status。前轮确认 Host & Play 不转发客户端 -tpatest，导致服务器未启用桥。
- 修改：MultiplayerAgentBridge 额外接受精确环境值 TPA_MP_READONLY_BRIDGE=1；play.ps1 新增 -MultiplayerBridge，用 Start-Process -Environment 仅设置新游戏进程的环境，服务器继承。不改用户/系统环境，不启用单人桥，不开放目标或动作，不改角色/世界身份协议。未使用开关且无 -tpatest 时仍关闭，旧参数继续有效。
- 构建打包通过，0 警告 0 错误。使用真实本机游戏程序集及本次模组 DLL 的 .local/research/BridgeCheck 执行 13 项检查通过：缺省/0/true 不启用、1 启用、旧参数有效、关闭不消费、netMode 0/1 不消费、动作/目标等非 status 请求拒绝、服务器状态与世界身份有效。原始文件证据位于 .local/test-mailbox/bridge-422e50102fb74318ac2be47452585283。
- 启动脚本语法与子进程环境转发检查通过：新开关传递环境、默认不主动设置、旧单人参数保留、父进程环境不变。首次模拟启动检查因测试函数写入了被调用脚本自己的 script scope、观察方未读到捕获值而失败；改用唯一测试捕获变量后通过。这是辅助检查作用域错误，不改产品代码绕过。模拟检查的 enabled.json 写入在 finally 原字节恢复，本轮真实启动仍沿用仅启用项目模组的配置。
- 真实启动沿用脚本相同的 Start-Process -Environment 机制；服务器日志 19:03:07.975 明确记录项目邮箱，即使服务器参数仍无 -tpatest。Python Probe 19:03:34 成功：netMode=2、agentMode=multiplayer_server、player=null、actor.slot=254、generation=1、life=100，worldSession=1406576306-153d0a076c044be391b09bfde8005ccf。报告 .local/test-results/agent-20261113-190334-e54d2d.json。
- 真实服务器拒绝 /tpamp right 1 与 goal test，返回只读错误；这类主动负向检查会被 tML 第一机会异常日志记录，不是服务器崩溃。随后继续正常应答。用户 remove/spawn 配合只读观察，捕获 actor=null 及同一 worldSession 下 generation 1→3。报告 .local/test-results/bridge-lifecycle-20261113-190415-3b5313.json，outcome=passed。
- 重开世界后只读观察成功：worldSession=1406576306-af63d15e7fa74119a541aede1e69500b，actor=null。报告 .local/test-results/bridge-world-20261113-190634-731951.json，outcome=passed。前一次观察脚本在退主菜单时断言 netMode 必为 2，读到单人桥的主菜单快照后失败；失败报告 .local/test-results/bridge-world-20261113-190548-b9ba90.json 保留。仅修正观察脚本等待服务器就绪，未改产品的模式校验；Probe 对非服务器快照仍明确拒绝，不能把主菜单状态冒充服务器。
- 本批验收完成。未修改 Python、未重跑未受影响的历史全量测试、未调用模型 API；远程客户端/独立服务器、多人 HostMode/目标/动作及完整战斗仍另批。测试观察程序均已结束，最后读数无 AI。

本批验收中用户明确要求默认通过 scripts/play.ps1 启动，保留 Cheat Sheet 与 HERO's Mod；此前仅项目模组的测试世界正遇血月，不适合短任务时序验证。用户已保存关闭后，按 play.ps1 -MultiplayerAgent 重启，enabled.json 为 TerrariaPlayerAgent/CheatSheet/HEROsMod。不再绕过该脚本改成仅加载项目模组；辅助模组的实际白天/刷怪设置待用户现场确认，不把只启用模组当设置已生效，也不将后续结果作为正常战斗环境验收。

## 2026-11-13 多人中文短目标、替换与停止交付

- 本批范围：一名真人＋一个 AI，生成者在游戏聊天输入 /tpamp goal；显式 play.ps1 -MultiplayerAgent 开放短移动，-MultiplayerBridge 仍仅只读。仅左右移动（单次 >0 且 <=3秒）与停止，未开放测试发物资、多人攻击、挖掘、goto 或跟随。
- 原保护与修改：保留单人命令与暂停/恢复路径；多人请求新增 agentMode 路由，主菜单单人桥不消费多人请求或回执。真人控制绑定当前 Player 和 Socket，对应 connection token；目标与每次动作同时绑定 worldSession、actorGeneration、controllerToken、hostSession、goal id、stopRevision。新目标先 RequestStop 再替换目标文件，旧回执仅按 id 过滤，不冒充新任务结果，旧收尾不持有新身份。手动移动会取消目标；stop/remove/死亡重生/世界或连接变化/宿主过期均使旧任务失效。
- 常驻宿主新增 OS 文件锁（Windows msvcrt，其他平台 fcntl），第二宿主拒绝；启动时先丢弃已有目标，再发布带模式及随机 session 的 ready 心跳。模型调用采用单个在途槽位，取消旧目标不会无限启动后台请求；已发送请求仍可能计费，新目标可能等待其返回。仅在本机 Windows 实测，不宣称其他平台已测。
- 第一轮历史61项检查有1项 Probe mock 签名错误和1项已知遗留目标偶发失败，保留记录。前者补齐请求 context 参数；后者发现原先以 mtime<started 判断依赖时间戳边界，改为 ready 发布前消费遗留目标。补了“遗留文件时间在未来仍丢弃”的确定性检查；后续71项 Python 全通过，遗留目标两项针对性复查也通过。新增多人用例初次揭示 observation 压缩丢失 controller/goal/host 字段，导致有效目标被误判 stale；修复字段保留后通过。未把这些初次失败改写成历史全绿。
- 真实 DLL 检查最终43项通过：原13项只读/角色保护、目标归属与缺宿主拒绝、旧连接复用、心跳过期/宿主重启、所有身份字段过期、服务器白名单、替换与旧清理、主菜单路由，以及自动验收协调器复用真实 QueueGoal/StopGoal 的3项。报告目录 .local/test-mailbox/bridge-2b9e3faa19aa41299e653462df7a741c。最终 C# 构建打包0警告0错误，新版客户端与服务器实际加载通过。
- 首轮真实体验：用户通过原生聊天提交中文右移1秒和左移2秒目标，确认提交/接单/行动/结束提示以及实际移动停止正常。宿主右移动作窗口 deltaX=133.555；服务器后续采样含自然减速整体 deltaX=153.0586，不能混用两个采样窗口。左移动作窗口 deltaX=-316.204；服务器整体约-322.605。均由模型自主选择现有工具，非脚本直接移动。首两轮当时仅加载项目模组，有自然敌怪干扰，不作为战斗验收。
- 用户表示手工输入替换/stop的时序太紧，要求自动化。新增 scripts/test-multiplayer-goals.ps1 + agent/acceptance.py，驱动显式开发模式的 test-goals 入口；服务器 MultiplayerGoalAcceptance 使用同一 QueueGoal/StopGoal，根据真实接单与输入事件安排 A→B→stop，最长60秒，驱动最长70秒。启动前校验控制者、世界、AI及停止版本；不伪造模型响应、坐标或伤害。失败输出报告，不自动重放。脚本本身不调用模型，两个目标使用现有宿主额度。
- 游戏中遇血月后，按用户要求改为现有 play.ps1 -MultiplayerAgent 默认加载项目模组、Cheat Sheet、HERO's Mod。服务器确认三模组加载。用户反馈已准备好；具体白天/禁刷怪开关未说明，不推断已生效。本轮自动化结果仅证明目标协议/动作取消，不能冒充正常战斗/成长规则验证。
- 自动实机通过：.local/test-results/acceptance-85ea8609a8c1425ba919cce4601b81f6.json。A 在tick4182提交、4191接单，随即B在同tick以revision3替换；A在4203回报interrupted；B在4206接单，4282实际出现左移输入并在同tick以revision4停止，4299回报interrupted；此后连续60tick输入保持清空，服务器19:35:51.802记录passed=True。旧A未执行移动，B的移动中断而非计时结束。服务器移动摘要位移约-0.078像素，符合开始后立即停止，不能写成完成3秒移动。
- 同一宿主共服务4个目标：两个finished、两个interrupted，outcome=host_stopped，正常退出并删除host-ready。完整报告 .local/test-results/agent-20261113-193551-17a6e7.json；A的迟到网络请求不保证服务端取消，不能从报告turns=0推断没有发出或不计费。
- 收尾只读状态确认 .local/test-results/goal-closeout-1364583f.json：AI life=100、dead=False，goalId=null，移动/跳跃/攻击/挖掘与主动输入均清零；宿主ready不存在。AI保留在世界内，不关闭默认重生，不再额外调用模型或重跑无关测试。PowerShell启动/验收脚本语法与git diff --check通过。
- 本批完成。第二真人/远程控制、真实断线重连、长时间运行，以及正常初始装备/拾取、多人主动攻击、挖掘仍未验收；只把当前真实场景和离线覆盖范围写为通过。

## 2026-11-13 本轮文档收尾、反思与下一批规划

- 本次仅整理Markdown，不改C#／Python／PowerShell，不启动游戏、调用模型或重跑全量检查。状态依据前述实际源码与已有报告复核；收尾快照描述验收时点，不当作实时服务状态。
- README改为当前能力与多人默认入口，TODO改为未完成事项和一个明确的下一小批；当前摘要不再保留“宿主未接入／下一批做移动平滑”等旧指令。按日期的历史与失败仍留在本记录、多人历史段及单人阶段报告，未把历史失败改成成功。
- 同步技术设计、Agent说明、验收清单、多人运行说明、测试入口、新机接续和调试范围；明确默认沿用含Cheat Sheet／HERO's Mod的play.ps1。区分单人与多人命令、只读与动作开关、正常成长与开发物资，以及71项仓库Python检查和43项本机临时DLL检查的可复现边界。
- 开发反思增加本轮实际绕路：真人抢时序导致自动验收后补及重载；绕过既定启动器遇血月干扰后再恢复辅助模组；Host & Play参数不继承；观察压缩丢失身份；时间戳遗留判断不稳定；主菜单过渡与辅助工具失败误判；把索敌与接触伤害混为一谈；只追加状态造成文档冲突。分别记录证据、影响和下一次做法，不编造独立选敌根因。
- 下一小批规划为“正常新角色起步装备与可观察同步”，先核原生物品来源／扩展入口，验证任务切换和死亡重生不重复发放，再安排正常装备下的多人原生攻击。规划未实施，不将铜短剑或背包同步提前标为已支持。第一版仍必须包含战斗、遵守正常成长，暂不扩全武器／拾取合成／第二真人／框架迁移。
- 文档检查只核本地链接、围栏闭合、旧当前状态冲突与git diff --check；本次文档检查结果见本轮交付，不新增游戏或API验收结论。

## 2026-11-16 批次3初始装备与持有物同步（离线）

- 程序集核对（tML 2026.08.3.0）：`new Player()` 构造函数不发放初始物品；普通新角色在 `UICharacterCreation.SetupPlayerStatsAndInventoryBasedOnDifficulty` 中按难度写入，普通经典三件为 CopperShortsword／CopperPickaxe／CopperAxe（3507／3509／3506），均调用 `Prefix(-1)`；公开的 `PlayerLoader.GetStartingItems` 是 `ModPlayer.AddStartingItems`／`ModifyStartingInventory` 的扩展入口。`Player.DropItems_GetDefaults` 只给 mediumcore 铜制三件，本批未用。本产品只发放这三件。
- 实现：新增 `Common/StartingInventory.cs`，仅多人服务器 `DemoPlayerSystem.Spawn` 成功后调用一次，清空库存、按经典顺序写入并 `selectedItem=0`；Stop、目标替换、status、死亡与原生重生不复用该路径。`Snapshot()` 库存项新增 `prefix`。（后改为发布前调用并在失败时拒绝生成，见下。）
- 客户端：`HeldItemWire`（slot／type／prefix／stack）追加在 StateKind 包尾；镜像只更新选中槽显示物品，换槽清旧槽，收到相同值不重复 `SetDefaults`；不改真人背包，不复制完整背包同步。
- 检查：`tools/InventorySync.SelfCheck` 14项通过；71项 Python 通过；DisplaySync 108项回归通过；C# 构建0警告0错误，`.tmod` 130.0 KB。未启动游戏、未调用真实模型／API。（后修正为37项／110项，见下。）
- 未验收：普通经典新角色与 AI 初始物品逐项对照、客户端实际手持显示、Stop／替换／一次原生重生后不重复发放、镜像重建、其他模组 `AddStartingItems` 的影响。单人历史流程未改，仍用 `equip wood/pick` 开发物资。

### 2026-11-16 批次3修正：初始清单、失败处理与修饰词

- 重新核对 tML 2026.08.3.0 `UICharacterCreation.SetupPlayerStatsAndInventoryBasedOnDifficulty` IL：`difficulty != 3` 时依次写入 3507／3509／3506 并各调用 `Item.Prefix(-1)`；`PlayerLoader.SetStartInventory` 是同一方法末尾使用的公开放置入口。初始清单只保留这三件。
- 修正：`StartingKit.ClassicItemTypes` 只保留普通三件；`StartingInventory.TryApply` 在发布 actor 前运行，失败时返回异常（actor 尚未发布，无需恢复旧库存）；`Spawn` 失败返回错误文本，不写 `Main.player[slot]`、`previousSlot`、`Actor`、`ActorGeneration`，控制器保持原状。客户端 `ApplyHeldItem` 改用 `Item.Prefix(int)`，不再直接赋值 `item.prefix`。
- 客户端显示同步：`DisplaySync` 只依据服务器包里的显式 `Teleported` 标记重置缓冲，不使用距离猜测；删除未知标记回退后，生产端不再存在 `TeleportKnown=false` 的构造路径。离线显示回放 110 项通过。
- 检查：`tools/InventorySync.SelfCheck` 37项通过（原14项＋6字节顺序／追加兼容、三件清单、`GetStartingItems` 扩展、失败处理与单一调用点）；71项 Python 通过；C# 构建0警告0错误，`.tmod` 打包成功。失败测试是异常注入，`Spawn` 发布顺序由源码契约检查覆盖；自检使用本地 Terraria shim，只证明清单、失败返回和调用顺序，不证明真实发放或绘制，也不能称为真实游戏已验证。
- 仍待实机：普通经典新角色对照（三件）、客户端手持与修饰词显示、stop／替换／一次原生重生不重复初始化、目标环境（记录为 tML 2026.9.3.1）中 `SetStartInventory` 的实际表现。

## 2026-11-18 批次4多人原生短攻击（离线）

- 程序集核对（tML 2026.08.3.0）：`ItemID.CopperShortsword = 3507` 在 `Item.SetDefaults4` 中先调用 `SetDefaults1(6)`，再覆盖为 `useStyle = 13`（`ItemUseStyleID.Rapier`）、`shoot = 938`（`ProjectileID.CopperShortswordStab`）、`noMelee = 1`、`noUseGraphic = 1`；因此它走原生刺击 projectile，不是木剑／铁阔剑的直接近战命中。
- 归属分支：`ItemCheck_Inner` 的第一个 `Main.myPlayer` 门控会跳过非本地槽；`ItemCheck_OwnerOnlyCode` 在射弹之后用 `whoAmI == Main.myPlayer` 门控；`ItemCheck_Shoot` 在非本地时只 `ApplyItemTime` 并返回。服务器 AI 需要保持对象归属并放行 `ItemCheck_Inner` 与 `ItemCheck_Shoot`；`ItemCheck_OwnerOnlyCode` 的射弹调用在前、直接近战门控在后，保持单人规则即可。`NativeCombat` 只对 `IsAuthoritativeActor` 且持有铜短剑的服务器 Actor 放行，客户端镜像、真人 Player、被真实连接占用的槽位都不放行；单人木剑／铁阔剑和挖掘规则保持原样。
- 实现：新增 `Common/MultiplayerAttackPolicy.cs`（命令解析、方向、控制者／存活／权威／物品／1秒上限校验）和 `Common/CombatHitProbe.cs`（服务端 `GlobalNPC.OnHitByProjectile` 按 projectile owner 记录 AI 命中）；`MultiplayerProbe` 增加 `attack_left`／`attack_right` 请求处理，接受前取消目标、`RequestStop`、清除旧输入，再调用 `DemoPlayerSystem.Attack` 并记录 `attack-input`；`DemoPlayerSystem` 增加 `RecordProjectileHit`。命令为 `/tpamp attack left/right [1]`，请求包布局未改，`StateKind` 布局未改。
- 观察：`Snapshot()` 的 `attackTicks`／`itemAnimation`／`usingItem` 表示输入与动画状态；`combatEvents` 记录 `attack-input` 与 `projectile-hit`（projectileOwner、projectile、heldItemAtHit、npc、npcType、damage、targetLifeAfter）。`heldItemAtHit` 是命中瞬间持有物，不是 projectile 来源武器。不修改 `NPC.life`，不伪造命中。`ModPlayer.OnHitNPCWithProj` 文档标注客户端命中调用，因此不使用它作为服务器权威记录来源。
- 生命周期：`Attack` 先 `Stop`；`Stop` 清攻击输入；`RequestStop`、`Remove`、死亡、重生、手动移动、新目标、控制者失效、真实连接占槽和世界退出都复用既有清除路径；已经开始的单次原生动画允许自然完成。
- 检查：`tools/Combat.SelfCheck` 60项通过（命令范围／方向、控制者／存活／权威／物品校验、`DemoPlayerSystem` 清理与目标替换、`NativeCombat` 射弹门控的源码契约）；InventorySync 37项、DisplaySync 110项、71项 Python 通过；C# 构建0警告0错误，`.tmod` 打包成功。未启动游戏、未调用真实模型。
- 未验收：原生命中事件是否在服务器触发、铜短剑刺击 projectile 是否实际生成并造成伤害、客户端是否看到攻击动画、真人 Player 与客户端镜像是否完全不受影响。阶段结论只能是“已编译、离线契约通过”，不能写成“AI 已在游戏中攻击成功”。
- 额外限制：tML 2026.08.3.0 的 `Player.ItemCheck_ApplyUseStyle_Inner` 开头有 `Main.dedServ` 早退，专用服务器不会执行使用样式的视觉旋转；服务器仍可设置 `direction` 并进入 `ItemCheck_Shoot`，但刺击 projectile 的实际朝向／动画只能在实机确认。本批没有为此强行写 `itemRotation` 或改原生动画。

## 2026-11-18 批次5普通近战与原生武器研究（离线）

- 研究主流程：`Player.Update → ItemCheckWrapped → Player.ItemCheck → PlayerLoader.PreItemCheck → ItemCheck_Inner`；`ItemCheck_Inner` 第一处 `Main.myPlayer` 门控、`ItemCheck_OwnerOnlyCode` 的 `whoAmI == Main.myPlayer` 门控、`ItemCheck_Shoot` 的非本地早退是虚拟槽需要处理的客户端身份条件。`ItemCheck_ApplyUseStyle_Inner` 有 `Main.dedServ` 早退；`ItemCheck_GetMeleeHitbox` 在专用服务器跳过手持物品帧重算，改用 `itemLocation` 的简化命中框。
- 普通挥砍：Iron Broadsword（4）为 `useStyle=1`（Swing）、`noMelee=0`、`shoot=0`，走 `ItemCheck_OwnerOnlyCode → ItemCheck_MeleeHitNPCs → ProcessHitAgainstNPC → NPC.StrikeNPC`。`ProcessHitAgainstNPC` 调用 `CombinedHooks.OnPlayerHitNPCWithItem`，其中包含 `ItemLoader.OnHitNPC`／`NPCLoader.OnHitByItem`／`PlayerLoader.OnHitNPCWithItem`；IL 未显示额外 `netMode` 早退，但服务器实机触发仍需确认。
- 研究对照：Wooden Bow（39）走 `ItemCheck_Shoot` + `useAmmo`／`PickAmmo` 消耗箭；Wand of Sparking（3069）走魔法 projectile 与魔力路径；Slime Staff（1309）走召唤／minion 特殊分支；Bone Whip（5074）是鞭击特殊路径。四类均只研究，不实现；详见 `game-mechanics.md`。
- 实现：`NativeCombat` 增加 `IsServerSwing`，只对服务器权威 AI、实际持有 Iron Broadsword 且字段符合 Swing 的物品放行 `ItemCheck_Inner`／`ItemCheck_OwnerOnlyCode`；铜短剑的 `ItemCheck_Shoot` 门控不变。`MultiplayerAttackPolicy` 只允许 CopperShortsword（3507）与 IronBroadsword（4），没有 WeaponAdapter／Registry。新增 `/tpamp equip iron` 隔离测试夹具，服务器先检查 `TPA_MP_TEST_EQUIP=1`（默认关闭；Host & Play 通过 `play.ps1 -MultiplayerTestEquip` 设置），再校验控制者／存活／权威槽位后调用既有 `Demo.Equip`，回包标记为测试物资；不是正常成长。
- 复用：`IsAuthoritativeActor`、`DemoPlayerSystem.Attack` 的时长输入、Stop／Remove／死亡／重生／目标替换清理、`Snapshot`、`attack-input`／`item-hit`／`projectile-hit` 有界事件。普通近战命中共用 `DemoUpdateProbe.OnHitNPCWithItem`，短剑仍由 `CombatHitProbe.OnHitByProjectile` 记录，事件来源可区分。
- 检查：`tools/Combat.SelfCheck` 60项通过（策略与源码契约、Iron Broadsword 规则、equip 夹具、客户端不放行、单人规则保留）；InventorySync 37项、DisplaySync 110项、71项 Python 通过；C# 构建0警告0错误，`.tmod` 打包成功。未启动游戏、未调用真实模型。
- 未验收：专用服务器近战命中框是否落在 AI 前方、`ProcessHitAgainstNPC` 的 ModLoader 命中 Hook 是否在服务器实际触发、NPC 是否实际掉血、射弹与近战事件是否不重复；Iron Broadsword 测试物资不得当作正常成长。第三批初始装备、第四批铜短剑、第五批普通挥砍应在同一次 Host & Play 中一起复验。

### 2026-11-18 批次5补充：测试装备门控与 Projectile 命中归属

- `/tpamp equip iron` 现在要求服务端环境 `TPA_MP_TEST_EQUIP=1`（默认关闭）。Host & Play 通过 `play.ps1 -MultiplayerAgent -MultiplayerTestEquip` 显式设置；普通 `-MultiplayerAgent` 不设置该变量，客户端请求不能开启。服务器在 equip 分支最先检查该开关，关闭时只回错误，不取消目标、不改 StopRevision、不碰背包；开启后仍校验控制者、存活和 `IsAuthoritativeActor`，成功路径仍先取消目标并 `RequestStop`。
- `RecordProjectileHit` 不再把命中时 `HeldItem` 写成 `item`：改为 `heldItemAtHit`，并保留 `projectileOwner`、`projectile`、NPC、damage、targetLifeAfter。`item-hit` 的 `item` 仍来自原生命中 Hook，`attack-input` 的 `item` 仍表示发起时武器；三类事件语义不再混淆。检查 `agent/run.py` 只消费 `item-hit`，没有消费者读取 `projectile-hit` 的旧 `item` 字段。
- 检查：`tools/Combat.SelfCheck` 60项通过（新增默认开关、开关先于副作用、`play.ps1` 独立开关、projectile 字段语义检查）；InventorySync 37项、DisplaySync 110项、71项 Python 通过；C# 构建0警告0错误。未实机。


## 2026-11-26 至 11-27 多人攻击与原生交互验收

环境为 tML 2026.9.3.1／Terraria 1.4.4.9、.NET SDK 8.0.428，在独立测试配置中由一名真人 Host & Play，与服务器 AI 同场。铁阔剑启用显式测试装备开关。本轮手动武器与掉落拾取未调用模型 API。

### 失败、定位与修复

- 初次实测只能看到转向或短剑方向抽动。铜短剑的原生射弹曾被服务器鼠标改变方向，且虚拟槽位在伤害结算和初次射弹广播处被本地玩家门控跳过。修复使用指令方向、原生刺击射弹、当前 AI 对象归属校验及一次显式 `SyncProjectile` 广播。实机曾看到刺击动作但无剑身，发放日志确认当时已选中铜短剑。
- 铁阔剑装备后原生 `ItemCheck_PlayInstruments` 出现空引用。专用服务器还跳过原生挥砍位置计算，命中框随之偏离角色。权威 AI 的铁阔剑分支避开客户端乐器逻辑，复用原生挥砍位置和直接近战。客户端镜像同步选中物品、物品动画与最大帧数，忽略过期快照。
- 初次挥砍已对史莱姆造成 10 点伤害并击杀。后来固定傀儡测试首轮命中两个傀儡，每个目标随后持续无法再被同一 AI 命中。实际程序集复现 `UpdateMeleeHitCooldowns` 的本地玩家门控。放行 AI 原生递减后，同一目标三次挥砍均在本机重测命中，未重置目标对象。
- `NativePlayerInteractions` 限服务器权威 AI 接入原生 Buff 倒计时／到期清理，以及 `GrabItems`／`PickupItem`。保留拾取预约、容量、原生堆叠与模组钩子，并发送服务器地面物品变更。

### 通过项与证据

- 11-27 生成日志与起步快照显示铜短剑、铜镐、铜斧各一，选中铜短剑。玩家确认客户端刺击剑身和伤害数字可见；向右四条攻击指令分别对同一傀儡（NPC slot 103、type 488）得到 5 条原生 `projectile-hit`，全部为射弹 938、攻击者与 owner 均为 AI slot 254。独立左向命令没有命中事件；当轮命中场景以右侧固定靶为准。
- 11-27 铁阔剑两轮右向攻击分别在 tick 11945 与 12476 开始，各获得 3 条针对同一傀儡的 `item-hit`，每次 11–14 点记录伤害。傀儡生命仍为 1000。两条独立命令均能再次命中，因此复验了原先的首轮后失效。11-26 测试中的史莱姆击杀独立支持真实敌怪掉血和击杀。
- 11-27 拾取前快照无墓碑；同一 AI 在用户丢下墓碑后快照出现 type 1176 的一叠墓碑，数量 11。快照证明墓碑进入 AI 背包，不能分辨逐件拾取次数。收尾采样时生命 100，攻击输入已自然清零。
- 11-26 修复版另有一次自然史莱姆接触死亡和软核重生记录。重生后服务器快照保留铁阔剑、铜镐、铜斧及其数量，攻击输入为零。
- 本机实际程序集验证铜短剑左右刺击伤害与广播、旧射弹归属隔离、铁阔剑同靶连续三轮、客户端动画快照、Buff 从 3 tick 到 0 并清除、物品预约保护、满包与部分堆叠。仓库 71 项 Python 与 207 项 C# 自检具有通过记录，实测构建 0 警告、0 错误。本机动态夹具与原始报告位于被忽略的 `.local/`，不作为可移植 CI 用例。
- Buff 到期的 Host & Play 实测、真人初始背包逐项对照、目标替换后背包保持和攻击中主动取消仍待补。第二真人及远程独立服务器另外验收。固定傀儡用于日常命中回归，普通一秒攻击自然结束，无需每轮输入 `stop`。

本地原始证据留存于 `.local/test-results/` 的 `mp-weapon-live-20261126.txt`、`mp-dummy-repeated-hit-20261126.txt`、`mp-dummy-acceptance-20261127.txt`、`mp-acceptance-20261127-001002.json`、`mp-acceptance-20261127-001327.json` 和 `mp-iron-after-respawn-20261126-232911.json`。

## 2026-11-27 DeepSeek 联机固定傀儡目标

- 邮箱领取改用原子重命名；离线复现旧目标读取期间发布新目标，验证新文件保留。多人每次模型请求使用最新结构化观察，每轮执行一个动作，逐目标报告即时落盘。输出截断或没有任务匹配的原生命中时保留未确认结论。
- 首次真实模型回合命中并停手（目标 `ce22f5`，5 点，攻击输入归零），游戏却提示取消。定位为单目标宿主退出后，服务器在读到终态报告前检查到心跳不存在。修复让同一目标优先消费已发布的结果，本机实际程序集回归通过。
- 真实目标 `bb1a0a` 起步离傀儡约 83.0 像素。DeepSeek 自行选择右移 0.3 秒、右移 0.5 秒、向右刺击。第三轮取得当前攻击序号生成的铜短剑射弹命中，4 点伤害，移动／攻击输入归零，服务端发送成功反馈。真人观察到两段移动和停顿。
- 增加仅限固定靶任务的同层 `approach`，复用原生水平移动与减速停步，避免模型为一次靠近拆多段。目标 `c068ae` 在约 24 像素起步，模型选择 `approach`，原生导航判断已到位，位移为 0，随后刺中傀儡 5 点。该轮覆盖新动作的到位返回、刺击、成功收尾。
- 真实目标 `0b6365` 起步离傀儡 280.4 像素。DeepSeek 在第一轮选择一次 `approach`，原生水平移动从 tick 3945 到 4065，向左移动 256.27 像素。期间 tick 3982 触发一次本地自动跨坎跳跃，用户也看到了跳跃。第二轮选择向左刺击，tick 4114 命中绑定傀儡（5 点），最后距离约 23.7 像素，移动和攻击输入均归零。服务器确认发送成功反馈。这一轮靠近与出招之间约 0.8 秒，仍包含下一次模型决策。
- 实测宿主用 `-MaxGoals 1` 控制一次运行。它正常退出后，继续下单会收到启动宿主的提示。连续游玩省略该参数，宿主会回到待机。
- 仓库 Python 共 77 项通过，包含首次空挥后复试、旧射弹过滤、中途取消、预算上限以及靠近到位与受阻判定。游戏内成功项使用真实 DeepSeek；空挥和攻击中取消的重复回归使用受控模拟。原始报告为本地忽略目录下的 `goal-<完整目标ID>.json`。

- 真机首次提交时，「必须恰好有一个有效靶」的旧条件拒绝了用户目标，旧提示无法区分没有目标与有多个目标。改为绑定最近的已激活靶并记录距离，两个靶的选择通过隔离回归，随后在游戏中接单成功。
- 真机目标 `6340a9` 要求「切换铁阔剑，然后攻击傀儡」。参考背包没有铁阔剑，AI 仍用铜短剑命中并曾被错误标为成功。新增前置校验拒绝已识别的换武器或阔剑目标；仓库战斗自检增至 63 项，实际程序集确认相同文本在派发前被拒绝。该最后一项修复尚未重载做 Host & Play 验证。
- 目标 `0b6365` 的服务端接单约 0.14 秒，开始移动约在提交 0.8 秒后，移动结束到出招约 0.8 秒。首动作时间由同一轮游戏 tick 与服务器日志粗略对齐。本轮未分测模型请求、网络和派发开销，后续测量见 [TODO](../TODO.md)。

## V1.0 资源成长批次离线验证

- 归档总体规格、V1.0 规格并保留 V0.1 历史需求。木材任务使用同一多人目标身份和停止保护，在服务器内运行。
- 对照本机 tModLoader 2026.9.3.1 程序集核实原生工具、掉落和拾取调用路径。内存瓦片图中，铜斧在第 13 次有效原生工具调用移除树干并产生新木材；夹具为该真实掉落补标来源，再调用原生 `PickupItem`，证实 AI 背包增加、真人背包保持及拾取钩子账目同步。另有受控模拟验证旧木材排除、混合叠堆保守归因、自然超额和停止保留进度。未运行完整游戏循环或客户端同步。
- 隔离构建为 0 警告、0 错误。Python 78 项，C# 战斗与采集策略 71 项、持有物 37 项、显示同步 110 项通过。原生实验与日志为本机隔离证据。
- 木剑配方和扣料入口已调查。木剑制作、多人木剑装备成长及角色存档均未落地，详见 [资源成长设计](v1-growth-design.md)。未启动游戏、调用模型或写入正式存档。后续实机步骤见 [V1.0 验收计划](testing.md#v10-资源成长验收计划)。

## V1.0 工程审查修复回归

- 单人和多人请求使用各自的 UUID 文件，读取前原子领取。已确认撤回的请求不会执行，领取之后无响应仍是结果未知。验证了并发领取与撤回只有一方成功。旧固定文件名已替换，游戏包和脚本需使用同一版。
- 回归确认两次拾完整个混合叠堆时累计计入其中的 6 份任务木材，未实际入包的部分不计。本机程序集在合成地图中走通原生砍树、`OnSpawn`、任务归因和原生入包。已验证铜斧的专服挥砍位置与 NPC 冷却，以及跟随时能从真实背包切回支持的武器反击。
- 本机夹具验证当前终态清除输入、旧任务终态不干扰替换、同轮迟到动作被拒绝，以及心跳过期、心跳内容无效与 AI 死亡时取消采集。本机程序集拾取夹具通过了真人预约、占槽保护、单次拾取广播及部分叠堆剩余量检查。
- 构建与打包通过，0 警告、0 错误。Python 79 项，C# 自检战斗／采集／邮箱 78 项、持有物 37 项、显示同步 110 项通过。程序集夹具位于本机忽略目录 `.local/audit-fix-*`。未启动游戏。真人客户端与服务器同时拾取、槽位复用和多地面堆发生部分转移时的完整对账仍缺联机证据。

## 2026-12-03 至 12-04 单真人联机回顾

- tModLoader 2026.10.3.1／Terraria 1.4.4.9，独立测试世界「放松苔原」。基础同行、跨坎、等候、继续、叫回和移动中停止通过，隔墙叫回没有报已到达。原生木材采集完成多树目标 `f00d95`，实际入包 67／60，另验了停止、换令、隔墙受阻和同队真人先拾。目标 `13bdc3` 因宿主掉线取消，重启后新目标 `4a8aa4` 拾取 11／10。
- 缺铁阔剑时拒绝，真人丢剑后被动拾取，服务器背包快照确认铁阔剑入包。真人打傀儡时未增加 AI 命中。自然受击、脱战回血、死亡与软核重生有实机证据。采集死亡场景中先结束了任务，尚未覆盖死亡发生时采集仍活跃。
- 模型指令遇到 `WinError 10013`。铁阔剑战斗目标 `4e70d1` 已绑武器与傀儡，零轮模型响应，未换装和攻击。近敌有反击命中，也有只跟随或挨打后无反击。客户端出现走路顿挫、挥斧姿势残留、死亡坠落、血量显示跳动和未看到墓碑。真人开启上帝模式时观察到敌怪忽视 AI，受伤和选敌原因尚未定位。
- 面板后续实机已确认生成、停止、状态、队伍和血量设为 10 再恢复 100。诊断输出覆盖服务端反击／敌怪目标和客户端动画采样。测试死亡及立即重生已接入，按钮闭环待验。调整追赶终点以减少分段刹停，流畅度待复验。

## 2026-12-04 通信迁移和单人邮箱退役

- 复查旧邮箱时，Windows 上复现了领取和撤回同时报告成功，推翻了前一批的独占假设。多人状态、心跳、目标、动作和结果改用同机 Windows 命名管道，单人自动化文件桥和相关脚本退役，游戏内手动 `/tpa` 保留。
- 拒绝旧宿主和已过期动作。发送后丢失回包时标记结果未知，宿主不会盲目重发。模型等待期间保留本地跟随或采集，首个模型动作申请接管；口令标点和停止别名走本地，模型失败优先显示实际错误。
- 去除单人邮箱后的离线检查为 Python 55 项、Combat 81 项通过，真实 Python ↔ .NET Windows 管道回归通过。模组构建 0 警告、0 错误。最终版命名管道尚未在 Host & Play 中运行，新版验收先检查状态及心跳，再验证活动任务停止。原始实机报告位于本地忽略目录 `.local/test-results`。

### 面板死亡与重生补证

2026-12-04 01:12–01:13 的后续 Host & Play 服务器日志记录 11 次面板测试死亡，每次新增一个原生墓碑射弹。9 次立即重生请求均得到回复并在当次或下一次服务器更新进入重生回调，另有一次自然倒计时重生。记录证实按钮与服务端生命周期；客户端死亡表现、墓碑射弹同步与落地仍待核对。

### 客户端姿势和血量同步

服务端状态包增加可选的挥砍和死亡姿势。客户端镜像在收斧时清除旧物品动画，面板使用服务器同步的血量和死亡状态来显示生命与控制重生按钮。持有物与姿势协议自检 37 条通过，显示回放自检 102 条通过，模组打包 0 警告、0 错误。新版画面仍需 Host & Play 定向复验；自动反击、上帝模式兼容和墓碑落地留待对应现场证据。

## 2026-12-06 资源成长与交流离线批次

本机 tModLoader 2026.10.3.1，内置 Terraria 1.4.4.9。Steam 的独立 Terraria 安装为 1.4.6.2。机制检查用 tModLoader 自己的程序集。未打开游戏世界或调用实际模型。

| 批次 | 实现与离线证据 |
| --- | --- |
| 1. B03 配方 | 本机 IL 确认原生扣料访问 `Main.myPlayer`，成品使用 `Main.mouseItem`。实际程序集夹具确认查询读取改配方并排除禁用配方。制作执行仍缺可验证的隔离与回滚路径 |
| 2. B04 木剑 | 本机程序集夹具用木剑走原生直接近战，左右相邻测试 NPC 从 100 血降到 94 和 92。宿主按木剑物品 ID 与原生命中类别识别结果 |
| 3. 物品管理 | 同类两槽库存求和，余额不足和地面槽满拒绝交付，原生跨槽拆分后掉落的 20 木材与 AI 扣量相符，真人库存保持。指定地面槽木剑通过原生拾取确认入包 |
| 4. B05 世界档案 | 用原生 TagIO 和 ItemIO 在内存往返恢复背包、选中槽和木剑修饰词。改变基础世界修订号后拒绝还原档案。完整磁盘保存／退出顺序和成对备份恢复仍待实机 |
| 5. 浅层挖矿 | 夹具发现将视线终点设在实心目标内会错误拒绝近处矿块，改为校验目标外的露出面。铜镐随后通过实际原生工具移除石块、产生掉落并经拾取记入任务进度。夹具手动进入采集阶段，移动及不同矿种待实机 |
| 6. 普通对话 | Python 受控验证对话无游戏工具，模型失败只发送对话结果。程序集夹具中采集目标与停止版本在对话入队后保持。实机需核对宿主异常和主动消息 |

集成回归通过。模组打包 0 警告、0 错误，Python 44 项（含 Windows 跨进程命名管道），C# 自检为战斗 80、显示 102、库存 37。程序集夹具原始输出在 `.local/growth-check/results.txt` 和 `.local/growth-wooden-combat/results.txt`。管道在受限执行环境内建立连接失败，同一跨进程测试在允许本机管道的执行环境通过。实机证据按 [集中验收方案](testing.md#下一阶段集中实机验收) 收集。

## 2026-12-06 同行、脱困、拾取与木弓

继续使用服务器权威虚拟 Player。原生调用验证使用本机 tModLoader 2026.10.3.1 和内存地图夹具。

| 改动 | 已验证的边界 |
| --- | --- |
| 同行 | 清晰同层时，超过 64 像素开始追赶，回到 40 像素内等候。同向旧路点仍可用时保留，反向持续 12 个模拟 tick 后才重新追赶。夹具对照确认在区间内维持已开始的追赶，收脚后小幅离开不会重建路点 |
| 脱困 | 朝障碍发出一次有起点和落点的跳跃尝试，无实际起跳也计入上限。夹具确认无进展时最多两次。对齐、下方有干燥落脚面的单向平台可发原生向下输入，停止能清除该输入。完整玩家更新下的下穿仍待 Host & Play |
| 拾取 | 接受、接近、等待、结果分开记录。用原生拾取返回和库存增量确认成功，槽位被新对象占用时结束且不入账。上一批正常拾取、背包差分及其余成长夹具回归通过 |
| 近战与木弓 | 自动近战反击在输入前重验威胁对象、距离、无遮挡和方向。夹具验证了敌怪在出手前移出范围时取消输入。通过原生 `Player.ItemCheck` 验证木弓扣除最后一支木箭、真人库存保持、射弹归属和空包拒绝。已出手的箭在停止后可以原生命中；真实连接占用 AI 槽位时旧箭不会由虚拟角色路径伤害 NPC。旧铜短剑同步和命中回归通过 |

模组打包 0 警告、0 错误。Python 45 项含 Windows 命名管道联通，C# 自检为战斗 86、显示 102、库存 37。内存地图夹具输出位于 `.local/companion-check/itemcheck-results.txt`。尚未运行本轮 Host & Play 场景或调用真实模型。 [实机步骤](testing.md#地表同行与近敌应战待实机)

## 2026-12-07 单条采集、停止与宿主重启

- 单真人 Host & Play 重进「放松苔原」后，通过 `/tpamp spawn` 恢复原 AI GUID，服务器记录恢复铜镐、选中槽及上一场的物品。新版 `/tpamp goal 挖土块` 直接接单，`d36ffd` 用铜镐挖掉方块并拾取 1／1；`7a5d3a` 在拾取 3／20 后被 `/tpamp stop` 取消。
- 在 `4c4846` 执行时断开宿主。任务先因没有剩余符合条件的露天泥土在 9／40 结束，早于心跳过期，故本次未验证心跳到期取消。重启宿主后接到新单 `9c5997` 并拾取 1／1，旧单未恢复。
- `scripts/test-multiplayer-goals.ps1` 通过，目标 A、B 均按计划中断，输入保持清零 60 tick。原始报告为 `.local/test-results/acceptance-44fe51c6657b4e66aba8bc9626cfdd58.json`。
- 玩家反馈移动时频繁跳跃、地面仍见泥土时任务结束。`4c4846` 在约 7 秒内触发四次恢复跳跃。同轮日志里 `(2111, 295)` 的草皮变为裸土后，因挥镐条件变化而被跳过。另有两块泥土先入包，随后在挥镐结算中误记为未确认掉落。
- 修正后，泥土在接单点左右各 24 格的浅层范围内搜索，顶部露出的泥土和顶部仍有普通土层、侧面露出的泥土均可选。一次挥镐受可达性变化打断时，同一合格土块可重试一次。使用实际 tModLoader 程序集的离线夹具验证裸土、草皮、侧面挥镐、原生掉落和入包及提早入包的反馈。原地形仍需用新版重跑。

### 同场地表同行与近敌应战

- 沿用正在运行的构建。02:07 的跟随诊断记录左右换向、追赶后近距收脚和多次跳后继续前进。其中 tick 35864 至 35976 在约两秒内开始三次恢复跳跃，已确认首两次落地各前进约 126 像素。现有记录未区分哪些起跳发生在纯平地。
- 02:07:56 至 02:08:03，AI 槽 254 持铜短剑自动反击。攻击序号 1–3 均原生命中同一近敌（NPC 槽 3，类型 335），伤害依次为 3、2、2。其后跟随进入待命，后续受击时诊断为 `defense=inactive`，生命一度降至 10。尚无足够证据确定跟随结束的具体原因。

### 默认面板测试操作

- 02:19 用普通 `-MultiplayerAgent` 启动新版，重进「放松苔原」后恢复了同一个 AI 档案。服务器接受面板「10 HP」并设为 10／100，随后接受「测试死亡」，记录原生死亡和约 10 秒后的倒计时重生。02:44 的采集中死亡测试确认「立即重生」生效。03:21:34 点「10 HP」后，03:21:36 点「满血」，服务器依次确认 10／100 和 100／100，玩家确认面板显示通过。

### 独立自卫实机

- 玩家确认 AI 在待命时会自动反击，隔墙对照未观察到攻击。02:21 至 02:22 的服务器日志记录槽 254 以铜短剑连续产生原生命中，其中攻击序号 13、19 分别将目标打到 0 以下或 0。隔墙结果由玩家现场观察，日志未独立确认墙体位置。
- 玩家反馈必须等怪物贴得很近才出手，AI 不会提前主动迎敌。铜短剑的自卫候选范围目前按水平中心差不超过 34 像素、脚底高度差不超过 28 像素及视线筛选。现象进入集中修复清单。

### 指定武器与再次攻击

- AI 通过本地口令选中槽 5 的木剑。手动短攻击和模型目标「攻击傀儡」均有木剑 `item=24` 的原生 `item-hit`，命中 NPC 槽 102。随后「切换到铜短剑攻击傀儡」由模型调用选槽工具，服务器确认铜短剑进入选中槽，再记录同一个傀儡的原生 `projectile-hit`，伤害 6。目标 `ef1942` 成功并结束输入。
- 紧接的「再次攻击」目标 `1e89f3` 未绑定上一次的傀儡。模型观察到无攻击目标，未调用动作工具，宿主返回 `unconfirmed`。这一结果属于续令，已记入集中修复清单。

### 背包交付与数量口令

- 「给我两个木材」落到模型目标 `ee7654`，未调用游戏动作，返回 `unconfirmed`，AI 木材前后均为 3。当前本地口令识别阿拉伯数字，中文数量问题记入集中修复清单。
- 「给我2个木材」在远处收到靠近提示，站到 AI 身边后成功生成 2 个木材（地面槽位 0）。AI 背包从 3 减到 1；再请求 2 个时服务器提示仅有 1 个并拒绝执行。玩家实际拾取数量以其画面或库存对照确认。

### 正常保存退出与重进

- 02:31:42 写入「放松苔原」的 `.wld` 和 `.twld`。02:32:06 执行 `/tpamp spawn` 恢复原 AI 档案（`created=False`）；木剑仍在第 5 槽，背包保留 1 个木材、16 个土块及原有修饰词。第 0 槽铜短剑保持选中，与退出前的战斗报告一致，起始装备各一件。玩家确认重进后状态正常。成对备份、错配拒绝和独立档案间的物品流转另行核对。

### 新版露天土坡复验

- `f0bed1` 实际入包 5／5，其中 `(2097, 294)` 首次挥镐受位置或可达性变化打断，重试成功。`aaf6d7` 入包 12／30 后以「当前搜索范围内没有更多可挖的泥土块」结束，所有选中目标都在 y=293 或 y=294。玩家看到 AI 主要沿两侧挖，结束后仍有可见土块。
- 当前实现同时要求目标在接单位置限定的浅层、当前脚边的搜索窗口和方块暴露规则内。接近目标用水平移动，缺少在单次目标中规划逐层下挖的逻辑。本次日志没有保存每格被筛掉的原因，无法独立确认截图红框中的每格为何未被选中。后续统一修复。
- 「向下挖」未匹配服务器采集口令。模型目标 `58039e` 只有一次 `status` 查询，前后持有铜镐，未下发挖掘动作，宿主把结果归纳为 `unconfirmed`。方向指令及本地失败反馈一并纳入集中修复。

### 木弓原生射击与站位要求

- 三笔木弓目标均实际命中傀儡 NPC 槽 100。各单只射一箭，服务端记录 AI 木箭连续从 9999 扣到 9996。空箭包拒绝及切换目标后的旧箭归属本轮尚未实测。
- `6b44a9` 的指令是「站远一点，再用木弓射击傀儡」。初始距离约 92 像素，宿主仅下发一次攻击，命中后报告成功，没有执行站位调整。整条指令未通过，前置移动条件及成功判定记入集中修复。

### 蓝史莱姆靠近受高度变化阻断

- `9e1bf3` 成功选中槽 0 的铜短剑。目标接单时脚底高度差为 16 像素，调用靠近前约 115 像素，超过服务器同层限制的 24 像素，靠近被拒绝。该目标未攻击和退避，聊天只显示 `unconfirmed`。任务结束后，同一 NPC 在自然自卫中被命中，不计作该目标通过。

### 采集中死亡与立即重生

- `681d0c` 在挖土任务实际入包 3／20 时触发面板「测试死亡」。死亡后约 33 毫秒服务器以「AI 已死亡」取消任务。约 2.5 秒后点「立即重生」，服务器在同一更新内进入重生回调。恢复后库存保留全部 36 个土块（起始 33 加本单 3），旧单未恢复。新单 `479d30` 完成 1／1，确认重生后可以继续接单。

### 跟随时上平台受阻

- 玩家反馈自己站上平台后 AI 无法上台，并收到超出跟随范围提示。服务端持续读取双方二维位置，当前跟随总距离上限为 480 像素，脚底高度差另限 112 像素。一般接近路线仅设置水平路点，平台只有受限的向下穿越逻辑。现场日志有接单与恢复跳跃，缺少同时刻的真人偏移量，尚不能判断这次提示命中了总距离还是高度差分支。此次下穿用例未成立。
- 玩家在另一处连续地表土坡再次收到「你已离开可跟随范围」，重新发跟随后反复退出。截图中 AI 在坡底，真人站在同一段坡上的较高位置。补验应覆盖沿连续坡面逐段追赶，避免仅因当前脚底高度差提前放弃可达路线。现场没有同步记录准确距离。

### 掉落物扫描与地形遮挡

- 玩家确认平地对照可以列出掉落物，服务器记录也返回了蓝浆果、橡实、碑石和脚镣的地面槽位。玩家反馈浅坑、较高位置和有障碍时会漏报，对应时段记录多次返回「附近没有可见掉落物」。扫描没有单独的同层限制，同时要求二维距离在 160 像素内、直线通过原生碰撞检查。现有日志无法单独确定每件物品被排除的条件。平地实测仅确认列表，指定拾取入包和真人先拾仍待验。
- 玩家通过让 AI 跟随走近掉落物，现场确认 AI 能自动拾取。两步查询槽位再拾取的流程未获得指定任务的实机结果。常规入口需能直接按物品或现场目标下令，槽位用于诊断。

### 缺镐与宿主提示

- 03:07 取走铜镐后，AI 收到挖土指令并明确提示「背包没有可用的镐」。工具归还阶段，命令到达宿主检查并出现英文启动提示；检查时未发现旧项目宿主进程，退出原因未确认。重启 Python 宿主后，游戏保持在线，`b59090` 成功重新接单并拾取 1／1。

### 跟随时并行对话

- 玩家完成跟随时查库存和普通对话。服务器在 03:10 记录两次普通对话入队及有文本回包，两个回包前后均有同一段跟随的移动记录。服务器日志没有单独保存本地库存对话的回复正文和停止版本，库存画面由玩家核对。宿主对话失败时的跟随行为未在本轮触发。

### 本轮跳过心跳到期取消

- `7ca4d9` 入包 35／40，约 23 秒后因搜索范围内没有更多可挖泥土而结束。本单未断开宿主。根据玩家决定，本轮按通过口径继续其他项目，心跳到期取消未取得通过证据，保留为后续可选复验项。

### 木剑配方与制作反馈

- 03:13:20 配方查询成功，返回工作台、木材×7 及 AI 现有木材×1。03:13:30 和 03:13:33 的制作请求均被拒绝，明确提示服务器制作尚未开放，返回库存仍为 1。玩家确认现场结果。B03 制作执行仍待实现。

## 2026-12-07 集中修复离线回归

- 本地交付支持中文数量。`再次攻击` 重验目标出生身份和范围。采集支持方向和续令；明确的拾取、采集、攻击不依赖模型宿主。模型任务结束时优先显示已有的服务器拒绝原因。
- `TerrainRoute` 以附近可站立点规划走、跳、下穿。实际 tModLoader 程序集夹具确认头顶低平台触发原生跳跃、附近障碍的恢复跳跃有限、下穿和停止输入。指定拾取按名称接单，原槽复用不算入包。
- 采集夹具覆盖铁矿、注册模组方块的掉落匹配、下方新露出的泥土、深度边界，以及原生铜镐破坏、掉落与入包。模组掉落测试使用夹具的注册方块。向下挖掘最终落脚和连续坡道跟随仍需游戏世界回归。
- 实时战斗夹具确认无需宿主即可绑定活怪，目标跳起后同一任务仍可在有效距离攻击，自动防卫能主动接近，停止取消追赶。木弓先退远要求按实际位置判断，射弹与耗箭仍由原生路径验证。
- 隔离测试确认 `-Background` 启动的同一宿主进程可跨启动终端存活，日志记录首次登记、管道离线和第二次连接成功。旧实机场次中宿主退出的具体原因没有证据。
- 最终模组构建 0 警告、0 错误；Python 45 项，Windows Python ↔ .NET 跨进程 1 项，C# 自检 87 项战斗、37 项库存与 102 项显示，以及 56＋38 项程序集夹具检查通过。测试包已部署到项目独立启动配置，尚未运行该包的 Host & Play。

## 2026-12-07 B03 木剑制作离线回归

- 实际 tModLoader 程序集夹具通过服务器 `/tpamp goal 制作木剑` 入口。正常配方从 AI 两个背包槽消耗 7 个木材并产出一把带原生修饰词的木剑，真人库存、鼠标物品和 `Main.myPlayer` 保持原样。构造的替代木材组和改为 12 个材料的注册配方按实际注册量扣除；成品经 ItemIO 往返保留修饰词。
- 缺工作台、材料不足、满包且扣料也无法腾出槽位、控制权在提交前失效、禁用配方及带自定义制作回调的配方均未扣料。满包时材料可全量扣空的槽可放入木剑。
- 打包 0 警告、0 错误。程序集夹具 52 条、战斗自检 87 条及库存自检 37 条通过。标准测试配置已部署此包，尚未进行 Host & Play 的实际工作台制作、装备命中和保存重进连贯验收。

## 2026-12-10 服务端任务与命名管道解耦

- 实际 tModLoader 程序集夹具 80 条通过。只读模式仍拒绝本地行动。无管道实例、无宿主时，本地跟随在第三次更新开始推进，采集可接单。挂起模型的接单和清理保留本地输入，首动作才接管。A → B → stop 拒绝旧动作，旧结果未打断 B，停止后 60 次更新未恢复旧输入。挂起宿主失联不影响本地跟随，已接管宿主的租约到期清除模型输入。另验死亡和退出清理。原始输出为 `.local/task-split-consolidated-repair-check/results.txt`。
- 模组构建和打包通过，0 警告、0 错误。木剑与资源成长程序集夹具 52 条、战斗自检 87 条、库存自检 37 条、显示自检 102 条、Python 45 项通过。Windows Python ↔ .NET 跨进程回归 1 项在允许本机管道的执行环境通过，覆盖租约和过期请求。木剑夹具输出为 `.local/task-split-wooden-sword-craft-check/results.txt`。Host & Play 待验。

## 2026-12-10 木剑共享查询与制作

- 实际 tModLoader 程序集夹具 78 条通过。真人与模型查询返回同一注册配方和库存信息。查询、条件不足、普通目标越权、过期身份和租约均未扣料或抢占原动作。授权成功制作一次后保留模型目标，回包的两种实际扣料、成品槽位和修饰词与库存一致。重复调用返回原结果，真人库存隔离及原有木剑失败分支通过。日志为 `.local/shared-wooden-sword-check/results.txt`。
- 构建和打包通过，0 警告、0 错误。第一批生命周期程序集夹具 80 条、战斗自检 87 条、库存自检 37 条、Python 47 项及 Windows Python ↔ .NET 管道回归 1 项通过。Python 验证只按服务器技能结果报告完成。Host & Play 与真实模型 API 待验。

## 2026-12-10 第三批通用配方与制作

- 实际 tModLoader 程序集夹具通过 `Recipe.SetupRecipes` 加载 2,940 条原版配方，56 条检查通过。木剑、工作台、木弓、木箭、火把和木盔甲三件均从原版注册配方查询并入包。工作台可无站制作，武器和木盔甲验证了缺站拒绝与相邻工作台制作。木箭单次 25 支，50 支批量制作覆盖合并至最大堆叠、余量复用空出的材料槽、满包容量不足无扣料。火把单次 3 个，验证用针叶木替代木材并与凝胶一同扣除。
- 定向配方夹具验证重叠组重新分配、材料不足不重复记账、多配方择用、禁用与条件／回调拒绝、同名歧义、批量上限及数量不可整除。模型授权绑定物品和产量，错误授权无扣料，成功批次只提交一次，重发返回原结果。真人库存和鼠标槽保持原样。输出为 `.local/registered-vanilla-recipes-check/third-batch-results.txt`。
- 构建和打包通过，0 警告、0 错误。前两批实际程序集回归 80 与 78 条、战斗自检 87 条、库存自检 37 条、Python 48 项及 Windows Python ↔ .NET 管道回归 1 项通过。Host & Play 与真实模型 API 待验。

## 2026-12-10 第四批目录整理与离线收尾

- 多人任务、协议桥、命名管道和宿主租约移入 `Common/Multiplayer/`，制作请求与配方事务移入 `Common/Crafting/`。6 个源码文件移动前后的 SHA-256 一致，战斗自检的源码引用已同步。构建、游戏启动、Agent 启动、多人验收四个脚本保持原样并通过语法检查。
- 模组构建和打包通过，0 警告、0 错误。实际 tModLoader 程序集夹具复跑通过，任务生命周期 80 条、木剑共享接口 78 条、原版注册配方与通用制作 56 条。三个现有夹具的 `fourth-batch-results.txt` 保留本次输出。战斗 87 条、库存 37 条、显示 102 条、Python 48 项及 Windows Python ↔ .NET 管道回归 1 项通过。
- 当前构建的 Host & Play 与真实模型 API 仍待验证。先验 V1.0 木剑成长链与安全中断，再按 [集中实测清单](acceptance-checklist.md#当前构建的离线证据与实机待验) 执行新版实机回归及制作扩展验收。

## 2026-12-10 模型木材采集离线回归

- 复用实际 tModLoader 程序集夹具，166 条通过，其中 86 条覆盖模型木材采集。模型委托经真实协议处理入口启动，服务端在内存地图调用原生斧击与拾取。已有库存和地面掉落计入零进度，原生入包后才成功；受控的三木材整堆验证了超过目标一木材时保留全部正常入包量。真人库存保持。
- 校验非授权目标、错误数量及过期世界／角色／控制者／宿主／目标／停止版本，确认重复请求在运行中和终态均只回读。异常覆盖缺斧、无合格树、满包、部分入包后超时、停止／换令、宿主清理和租约过期、死亡和移除。租约过期保留已入包资源，宿主提前回报成功与迟到请求被拒绝。本地采集在宿主离线时可执行。输出为 `.local/model-wood-collection-check/results.txt`。
- 构建和打包通过，0 警告、0 错误。战斗自检 87 条、共享制作程序集回归 78 条、Python 49 项及 Windows Python ↔ .NET 管道回归 1 项通过。Python 验证一次模型调用后查询状态，并按真实数量确认成功、部分失败和取消。Host & Play 与真实模型 API 待验，V1.0 正式验收范围沿用木剑成长链和安全中断。 [模型木材采集用例](testing.md#模型木材采集待实机)
