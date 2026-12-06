# 测试与回归入口

包版本 0.1.1，文档更新于 2026-12-04。当前多人测试与历史单人入口分列，结果见 [集中清单](acceptance-checklist.md)。

## 真实 DeepSeek Demo 回归

按 [运行说明](agent-setup.md#多人启动与固定傀儡-demo) 提交一次固定傀儡目标，留出同层直线靠近距离。观察是否一次靠近、命中后停手并反馈。报告用 `approach` 到达、指定 NPC 的同序号 `projectile-hit`、最终输入清零和服务器成功反馈共同判定；命中其他靶或者模型只说完成按未确认处理。

如果只需复测第一击和端到端反馈，宿主使用 `-MaxGoals 1`。重复真人短目标则使用常驻宿主。空挥、取消和过期射弹的受控测试见下方离线入口。

## 换装与蓝史莱姆合并验收（待实机）

使用 `play.ps1 -MultiplayerAgent` 和常驻多人宿主。准备平地、一个已激活傀儡，以及由真人正常取得的铁阔剑。

1. AI 背包只有起步物品时提交 `/tpamp goal 换到铁阔剑，然后攻击傀儡`。确认反馈缺铁阔剑，AI 没有出招。
2. 真人把铁阔剑丢到 AI 脚边并退开。确认物品入包，再原样提交目标。对照目标报告中的 `select`、选中槽位与 `item-hit`，确认武器类型为 4、NPC 是绑定傀儡、攻击者为 AI，随后停手。
3. 同层引一只蓝史莱姆到 AI 附近，距 AI 不超过 240 像素，留出退路。提交 `/tpamp goal 换到铜短剑，靠近蓝史莱姆，打中一次然后退避`。用同一报告核对最新敌怪方位、指定 NPC 的铜短剑命中及退避导航到位。敌怪若被这一击打倒仍应退避。仅命中或退路受阻时，结果应体现退避尚未确认。

可在同一世界继续复测默认铜短剑打傀儡，以及攻击或退避中输入 `/tpamp stop` 后旧动作是否清零。上述新增场景尚无实机结果。

## 多人武器与拾取回归

1. 用 `scripts/play.ps1 -MultiplayerAgent -MultiplayerTestEquip` 启动独立配置，一名真人通过「开服并游玩」进入测试世界。固定傀儡摆在平地，真人不攻击该靶。
2. 在傀儡附近 `/tpamp spawn`，确认服务器背包已选中铜短剑。朝靶执行 `/tpamp attack left 1` 或 `/tpamp attack right 1`，核对客户端剑身、伤害数字和服务器 `projectile-hit`。
3. 执行 `/tpamp equip iron`，保持 AI 与同一傀儡的位置，等一轮攻击自然结束后重复同方向命令。以每轮出现同一 NPC 的原生 `item-hit` 为通过条件。普通攻击回归无需反复 `stop`；测试取消才在动作尚未结束时调用。
4. 在 AI 脚边丢一小份普通物品，真人退开。检查物品离开地面，并对照两次服务器背包快照。已验证墓碑入包；需要精确计量时用已知数量的独立堆叠。活怪用于验证击杀、接触伤害、死亡和重生。

未验场景为 Host & Play 中限时 Buff 的递减与到期清除。此项与战斗和拾取可在同一名真人＋一个 AI 的世界中进行。当前没有专门的 Buff 施加或回归脚本。

## 地表同行与近敌应战（待实机）

用 `play.ps1 -MultiplayerAgent` 开启 Host & Play。新世界用 `/tpamp spawn new` 建档，已有档案用 `/tpamp spawn`。同行命令在服务器执行，控制模型短目标时启动 Python 宿主。

1. 输入 `/tpamp combat` 打开 20 秒诊断，再输入 `/tpamp goal 跟随我`。沿带小坎的地表走一段，分别短暂折返和持续反向。核对 `TPA-Combat` 中的方向输入、位置、与真人的距离和控制版本。短转向先收掉旧输入，持续转向再追，追赶后回到近距才等候。
2. 在跟随中引一只近身敌怪。先确认敌怪从无遮挡方向接近会触发原生攻击，再让同样距离的敌怪出现在完整实墙另一侧，确认没有新的攻击输入。AI 用手上支持的武器原地反击，并在出招后继续跟随。
3. 在应战中发 `/tpamp goal 回来`，确认停止发出新的攻击输入，靠近玩家后原地等候。用 `/tpamp stop` 中断跟随或回来，确认旧路线和出招不会恢复。已经发出的原生攻击或射弹可自然结束。
4. 让玩家和 AI 分居高墙两侧，水平距离小于 48 像素时发「回来」。确认没有隔墙报告到达，原生跨越尝试失败后停下并说明受阻。
5. 测一处可跳台阶和一处原生单向平台。核对 `TPA-Move` 记录起跳点、落点和水平净位移。连续没有进展时停止重试。真人在对齐的下层干燥地面时，确认 AI 下穿平台并重新跟随。移除落脚面或改成深坑后，确认它停下。下穿前停令应清除 `down` 输入。

### 指定掉落物和木弓

- 真人在平地丢出一小叠木材，用 `/tpamp goal 附近掉落物` 确认槽位，再发 `/tpamp goal 拾取 #槽位`。观察状态快照依次记录接收、接近、等待原生拾取及终态。测试真人先拾、满包、停止和换令。入包数量与实际服务器库存变化一致时才通过。
- 正常取得木弓和木箭后交给 AI，先发 `/tpamp goal 换上木弓`。平地同侧激活傀儡，执行 `/tpamp attack left 1` 或 `/tpamp attack right 1`，也可用宿主目标「用木弓射中傀儡」。对照 `bow-shot` 的箭量前后值及射弹归属，核对原生 `projectile-hit` 的目标、武器和攻击序号。单次指令只发一箭，试用最后一支箭及空包。真人木箭持有量应保持。
- 箭发出后中途停止或换令。已发射的箭可正常命中，不能作为新目标的完成证据。同层敌怪反击只要求现有近战武器，成功反馈来自原生命中，重复命中提示有间隔。

## 多人目标替换与停止

通过现有 `scripts/play.ps1 -MultiplayerAgent` 启动，默认加载项目模组、Cheat Sheet、HERO's Mod；真人完成测试世界选择、必要登录和实际辅助设置，执行 `/tpamp spawn`。宿主在线、剩余至少2目标额度、无活动目标时运行：

```powershell
.\scripts\test-multiplayer-goals.ps1
```

服务器按真实接单、替换、移动开始事件自动停止，再观察60tick；脚本不伪造模型、位移或伤害，不需要真人抢时序。服务器最长60秒、脚本最长70秒，输出 `.local/test-results/acceptance-<id>.json`。运行中不人工操作；失败保留报告并先查现场，不能盲目重跑。该脚本使用真实宿主的两个目标额度，不是离线测试。

以 [Agent 运行说明](agent-setup.md) 启动宿主。自动脚本需要两个目标额度，运行时保持场景输入空闲。

### 命名管道首轮联机验证

两端加载同一构建。进入 Host & Play 后生成 AI，运行 `./scripts/run-agent.ps1 -Probe`，检查 `netMode=2`、世界会话与 AI 槽位。启动 `./scripts/run-agent.ps1 -HostMode` 后，先用一条木材目标验证心跳与服务器本地控制，并在动作中停止。模型可用时，再跑上方替换／停止脚本，验证模型动作确实经管道下发。

### 客户端姿势定向复验

用同一构建打开 `-MultiplayerAgent -MultiplayerTestControls` 测试房间。用面板生成 AI、开启诊断并验证三个动作：

1. 让 AI 砍一棵树，核对任务结束后挥斧姿势是否消失。
2. 用面板设为 10 HP，观察面板、角色血量和服务端状态是否一致。出现跳动时，以同一 tick 附近的 `TPA-Display` 和 `TPA-Combat` 记录对照。
3. 点击「测试死亡」并观察死亡姿势，然后点「立即重生」。确认重生后旧姿势清除。若要核对墓碑落地，单独观察一次死亡后的射弹和世界瓦片；服务端生成射弹已有记录。

## V1.0 资源成长验收计划

完整验收使用独立的新 Host & Play 世界、一名真人和一个 AI，保持原生伤害、刷怪和物品规则，关闭测试物资发放。启动显式多人 Agent 模式和常驻宿主。

1. **地表协作**。生成角色并核对铜短剑、铜镐、铜斧。沿地表路线完成跟随、跨小坎、近敌应战、隔墙不出招和叫回。在 AI 之外同步核对真人库存和输入。
2. **普通木材采集**。在有普通森林树的地表输入 `/tpamp goal 帮我收集 10 个木材`。查看服务器 `WoodCollection` 记录，逐项对照选斧、目标树干、原生切除、地面木材和 AI 入包。背包自带木材不计入；允许正常超额。对多棵树换目标的正向用例，把请求量设得高于第一棵实际掉落量。
3. **采集失败和中断**。另验斧头缺失、背包满、隔墙、真人先拾、AI 死亡、采集中 `stop`、有效新目标替换及模型宿主过期。应报告实际进度和原因。原生已经入包的物品保留，旧任务和自动行为不会在停止后恢复。第二观察端可用于检查树木瓦片和地面物品同步。
4. **制作、使用和恢复**。B03 开放执行后，使用已放置工作台制作木剑。核对正常配方材料实际扣减、成品入包、选中及原生命中相同武器。在正常退出再进后对照身份、背包、装备与成长数据，验证不会重复发放初始装备，未完成动作不重启。另验材料不足、无制作站及异常退出检查点。

## 下一阶段集中实机验收

使用备份过的独立本地经典测试世界和独立真人角色。先通过 `scripts/build.ps1` 打包，运行 `scripts/play.ps1 -MultiplayerAgent`，进入「开服并游玩」，再在 PowerShell 7 运行 `scripts/run-agent.ps1 -HostMode`。保持原生世界规则，关闭辅助模组的物资、免伤和刷怪改动。每步可运行 `scripts/run-agent.ps1 -Probe` 记录前后快照，核对世界会话、角色代次、停止版本和 AI 实际库存，模型目标另查 `.local/test-results/goal-<目标ID>.json`。

| 场景 | 真人操作与前置 | 可核对的通过证据 |
| --- | --- | --- |
| 1. 建档或恢复 | 新世界发送 `/tpamp spawn new`，已有档案用 `/tpamp spawn`。同一角色在线时再发一次生成命令 | 只有一个 AI。新档正常获得经典初始装备，重复生成保持库存和 GUID。非控制者无法接管 |
| 2. 同行与战斗 | 地表发送 `/tpamp goal 跟随我`、`等候`、`回来`，跨小坎后让同层敌怪逐步接近，再隔墙对照 | 快照核对位置和同行状态，原生命中事件匹配 AI 槽位和实际武器。隔墙不出招，叫回能中断应战 |
| 3. 木材与浅层资源 | 普通树旁发送 `/tpamp goal 帮我收集10个木材`。在远离房屋的露头发送 `/tpamp goal 允许在我周围采矿`，再发 `/tpamp goal 帮我收集20个石块`、`挖一些铜矿` 或 `收集10个泥土块`。每单重标，同样可测锡矿 | 采集记录有原生方块移除、掉落与 AI 入包。过去库存、真人先拾或不合格方块不计入进度。无标记、隔墙、满包、缺工具要有对应反馈 |
| 4. 背包与交付 | 采集中问 `/tpamp goal 你背包里有什么` 或 `你有多少木材`。到 AI 身边发 `给我20个木材`，先看掉落，再手动拾取。丢一把同层的剑后用 `把这把剑捡起来` 或按已知槽位 `拾取 #编号` | 查询前后目标和停止版本相同。交付扣量等于地面实际生成量，拾取前真人库存不变。剑只有确认入 AI 背包才报告成功。多把剑时请求澄清 |
| 5. 配方与工作台 | 已放置工作台，并让 AI 自己采木。发送 `/tpamp goal 木剑配方` 和 `制作木剑` | 配方显示注册材料、制作站和同类库存，制作请求明确反馈尚未开放，库存不变。制作实际扣料和成品入包仍受 B03 阻塞 |
| 6. 木剑原生攻击 | 将正常获得的木剑交给 AI。发送 `/tpamp goal 换上木剑`，在傀儡已激活且同层时下达 `/tpamp goal 用木剑攻击傀儡一次` | 持有物和命中记录均为 `item=24`，`item-hit` 匹配目标和此次攻击序号。分别观察挥砍收尾及中途停止。真人制剑后正常交付可验战斗；AI 自行制作须等 B03 |
| 7. 并行对话 | 正在跟随或砍树时发送 `/tpamp chat 你觉得接下来做什么`，再发送 `/tpamp chat 你有多少木材` | 对话可给建议或明确失败。库存答复来自服务器，目标和停止版本保持，聊天文本不会下发动作 |
| 8. 主动反馈 | 让 AI 正常采集成功、隔墙受阻并让其自然受伤到低血量。姿势、血量和死亡专项可另开 `-MultiplayerTestControls` | 任务终态只提醒一次，采集数与快照相符。低生命每段危险只提醒一次，高于一半后再次掉到四分之一才重新触发 |
| 9. 生命周期 | 在实际移动或挥砍中 `/tpamp stop` 或换令，采集中让角色死亡并重生。宿主断开、重启并重新下达一条短目标 | 旧动作停止，入包资源保留，旧宿主或旧请求不再执行。可用 `scripts/test-multiplayer-goals.ps1` 自动安排目标替换和停止，失败时保留报告和 server.log |
| 10. 保存退出与重进 | 最少持有一件正常获得且带修饰词的装备。在独立测试世界先测试 `remove` 后恢复，再正常保存退出和重进。使用单独复制的档案做异常退出与成对备份对照 | 相同世界、相同 AI GUID、背包和选中槽相符，默认待命。错配档案应拒绝恢复和重新发放起始物。检查保存前分别放入箱子、真人已拾取及仍在地面的物品，地面掉落遵循原生世界保存边界 |

武器夹具单独使用 `-MultiplayerAgent -MultiplayerTestEquip` 和独立未建档世界，发送 `/tpamp spawn`、`/tpamp equip wood` 后测一次木剑挥砍。将夹具命中记录在对应测试场景，正常成长链另行核对物品来源。新版命名管道、角色姿势和此前未补的边界仍按上节对应步骤取证。

## 仓库离线检查

### 按改动选测试

日常改动默认跑受影响的最小用例。先确认正常入口、改动触发条件和既有行为，再决定覆盖哪些相邻路径。全套命令供跨模块改动、联机协议或启动环境变更，以及需要建立交付基线时选用。

| 改动范围 | 从这里开始 |
| --- | --- |
| 仅文档 | 检查变更、链接和示例。通常无需运行游戏或代码测试 |
| PowerShell 启动参数或测试脚本 | 检查脚本语法，再验受影响的入口。有运行时影响时才启动相应用例 |
| Python 口令、模型结果或单项任务行为 | 优先用 `unittest -k` 运行相关用例。修改公共任务控制、身份校验或中断逻辑时，再扩到相关测试类或整套 Python |
| C# 战斗、采集、背包或显示 | 运行负责该行为的自检。改了模组 C# 时按需构建；涉及原生钩子或玩家可见行为时，另验一个能观察到结果的实机场景 |
| 命名管道的封包、请求期限、身份或重连 | 运行涉及的协议用例；改动影响 Python 和 .NET 互通时，加跑一次真实 Windows 跨进程回归 |

例如，只改傀儡攻击中断，可以先跑：

```powershell
python -B -m unittest discover -s agent -p test_run.py -k stop_during_dummy_attack -v
```

若定向检查失败、发现共享路径受影响，或离线用例无法覆盖改动，再扩大验证。已经通过的实机用例，只有其依赖行为受改动或出现新症状时才复测。报告说明实际跑了哪些检查和仍需验证的部分。

### 跨模块回归入口

```powershell
New-Item -ItemType Directory -Force .local/test-mailbox | Out-Null
$env:TPA_TEST_MAILBOX = "$PWD\.local\test-mailbox"
python -B -m unittest discover -s agent -p test_run.py -v
```

主套件包含 40 项 Python 检查，覆盖多人目标、取消与恢复、换装、指定命中和退避。Windows 命名管道另跑跨进程测试。本机历史额外验证留在被忽略的 `.local/research`，涉及实际程序集和本机环境。

C# 自检同样可脱离游戏和 API 运行。

```powershell
dotnet run --project tools/InventorySync.SelfCheck -c Release   # 37 项断言：持有物及姿势协议、起始发放与失败处理
dotnet run --project tools/DisplaySync.SelfCheck -c Release    # 102 项断言：显示同步回归
dotnet run --project tools/Combat.SelfCheck -c Release         # 79 项断言：攻击、身份、生命周期、木材和宿主租约
```

Windows 跨进程回归直接使用同一套管道收发代码。先构建 Combat 自检，再运行：

```powershell
$env:TPA_PIPE_SMOKE_DLL = "$PWD\tools\Combat.SelfCheck\bin\Release\net8.0\Combat.SelfCheck.dll"
python -B -m unittest discover -s agent -p test_pipe_transport.py -v
```

InventorySync使用`tools/InventorySync.SelfCheck/TerrariaShim.cs`的本地最小`Item`／`Player`／`PlayerLoader`替身，因此只验证清单、槽位放置和调用点，不验证真实发放、客户端绘制或重生保留；其中单一调用点检查会从构建目录向上找到仓库根并读取`Common/DemoPlayerSystem.cs`，需在仓库内运行。

CombatSelfCheck验证`MultiplayerAttackPolicy`的命令解析／身份与物品校验、`TPA_MP_TEST_EQUIP` 服务端开关的前置拒绝，以及 `projectile-hit` 的 `heldItemAtHit`／`projectileOwner` 字段语义；并对`DemoPlayerSystem`、`MultiplayerProbe`、`MultiplayerAgentBridge`、`NativeCombat`的关键调用顺序做源码契约检查。它不加载tModLoader，不执行IL钩子，也不证明原生projectile或近战命中真的发生。

本机实际程序集回放另覆盖两种武器左右命中、铁阔剑同靶重击、Buff 到期、物品预约与部分堆叠，以及傀儡目标绑定、误用武器拒绝和终态反馈顺序。仓库内自检主要覆盖协议、策略与源码契约。

## 单人历史 smoke 入口

> 以下单人邮箱、PowerShell 脚本和桌面输入诊断是历史记录。相应入口已于 2026-12-04 退役；当前单人可在游戏聊天内手动使用 `/tpa`。

继续使用现有独立测试角色和普通小世界。只有C#程序集修改才需要构建并加载新版；tmod占用时按debugging.md处理重载或关闭旧实例。文档、提示词和外部Agent修改复用运行中的游戏。需要构建／启动时使用：

```powershell
Set-Location 'F:\codex_project\TerrariaPlayerAgent'
.\scripts\build.ps1
.\scripts\play.ps1
```

`play.ps1` 默认在独立测试配置中启用 Cheat Sheet 和 HERO's Mod，需事先在本机安装或订阅。实机测试可用它们控制白天、刷怪等条件，减少环境干扰；需要战斗测试时恢复刷怪或生成指定敌怪。记录实际使用的设置和测试结果，已生成的敌怪是否仍在须另行检查。辅助设置下的结果不能直接证明正常规则下的表现。

进入测试世界后，不需要在聊天框输入测试命令。可以在 PowerShell 或由 AI 直接运行：

```powershell
.\scripts\smoke-test.ps1
.\scripts\invoke-test.ps1 -Command status | ConvertTo-Json -Depth 8
.\scripts\invoke-test.ps1 -Command '/tpa spawn'
.\scripts\invoke-test.ps1 -Command '/tpa right 2'
.\scripts\invoke-test.ps1 -Command '/tpa stop'
.\scripts\invoke-test.ps1 -Command '/tpa remove'
```

smoke-test.ps1 提示后有 3 秒切回游戏，再移除旧演示角色，生成新角色，依次检查独立槽位、重复生成、更新次数、移动超时、停止、跳跃、重复移除。失败会抛出异常；结束时清理测试角色。请勿在运行脚本时同时手动给 AI 发指令。AI 从后台工具调用且游戏已经有焦点时可用 `-FocusDelaySeconds 0`。

报告位于 `.local/test-results/smoke-日期时间.json`，记录每项布尔结果和位置、输入、更新计数等证据。失败可能表示角色控制错误，也可能是起点地形不适合测试，例如被墙挡住或站在空中；查看报告中的前后位置和速度，不将所有失败都归为同一个问题。

基础移动测试只使用已有平整地表，不修改世界方块、不生成测试物资。战斗选项会直接发测试武器和生成敌人。截图仍用于检查可见性和动画，人工仍用于体验验收。

## 双向战斗选项（2026-10-21）

运行 `.\scripts\smoke-test.ps1 -Combat`，沿用相同 JSON 协议和报告目录。先执行原有 10 项移动检查，再以铁阔剑攻击史莱姆、僵尸，以木剑攻击恶魔眼；检查原生命中事件的攻击者、武器、目标槽位及目标生命变化。随后让原生僵尸接触伤害消耗 AI 的 100 生命，检查死亡、死后拒绝动作及交错攻击／停止／移除后的重建。共 25 项通过，报告见 validation.md；不增加独立测试服务。

新增白名单命令为 `/tpa equip wood/iron`、`/tpa enemy slime/zombie/eye`、`/tpa clear-enemies`、`/tpa attack left/right [seconds]`。发物品、生成及清理测试敌人只在 -tpatest 下开放；攻击默认 2 秒，最多 10 秒模拟时间。

快照 actor 增加 item、itemAnimation、attackTicks、usingItem、hitCount、hurtCount、deathCount、enemies 和 combatEvents。每次 spawn 重置计数，最多保留最近 64 条事件；日志同时记录 `[TPA] Combat`。item-hit 中 targetLifeAfter 是命中钩子中的 NPC 生命；hurt 中 lifeBefore 是原生扣血前生命，致死结果由 death 和最终快照确认。自然怪物也会出现在事件中，按 NPC 槽位筛选，不能拿其他怪物的命中当作测试目标通过。

测试不直接调用 Hurt、KillMe 或扣血，不修改 NPC 属性、伤害倍率、刷怪、时间或暂停规则。原生怪物会移动、击退和攻击真人，测试需在近距离平地进行。AI 不会自主追敌；普通／软核 AI 现已支持自动重生。同一怪物的双向实测补充记录位于 `.local/test-results/combat-slime.json`。

## 自动重生选项（2026-10-21）

`.\scripts\smoke-test.ps1 -Respawn` 只运行本批相关场景，不重跑移动及三种敌人的完整检查。测试发放铁阔剑后，让 AI 走向原生僵尸以保持接触（白天僵尸会走开），待死亡后清理测试敌人，等原生倒计时结束自动重生；检查角色槽位和死亡记录延续、武器保留、旧动作清空、恢复移动及原生挥剑，再次死亡后 remove 并等待原计时结束，确认角色没有重新出现。`-Respawn` 与 `-Combat` 同时传入时优先执行重生场景。

快照增加 respawnTimer 和 respawnCount。death 事件记录原生初始倒计时，respawn 事件记录游戏 tick、槽位、恢复生命、保留武器、重生位置及世界出生点；本机普通世界实测计时和位置见 validation.md。报告仍在 `.local/test-results/smoke-日期时间.json`。

## 移动跨坎的小范围复测

沿用 invoke-test.ps1，在已有自然台阶附近 spawn，等角色落地后采集 status，执行 `/tpa left 6` 或 `/tpa right 6`，结束后再次 status。比较 autoJumpCount、位置、deathCount 和 moveTicks：应发生自动起跳并走过台阶，不能把死亡后返回出生点的位移算作跨坎。日志记录 `[TPA] AutoJump` 的触发位置。本次仅使用现有地形和入口，未修改世界方块、增加测试服务或重跑战斗与死亡整套测试。

自动重生逻辑始终默认开启；脚本清理测试角色不会修改该设置。本次跨坎测试后重新在真人旁生成了一个角色供继续观察。

## 测试入口的工作方式

针对挖掘目标可通过已有入口只读检查：`.\scripts\invoke-test.ps1 -Command 'tile 2103 295'`。reply是JSON，包含当前方块、CanKillTile和正上方物体／树干frame信息；只在独立开发入口开放，不执行任意代码或改变世界。用于本次原失败目标定位，不新增测试服务或通用调试平台。

- 只有通过 `-tpatest` 启动才启用。play.ps1 已添加该参数，普通 Steam 启动不启用入口。
- 脚本写入独立配置的 `TPA/request-single-<id>.json`。游戏每三次输入更新检查一次，以同目录重命名领取请求后才执行。超时撤回与领取竞争同一个请求文件。
- **测试游戏必须保持前台。** 本机单人失焦会暂停，并跳过输入及世界更新；后台请求可能超时，不宣称支持后台测试。普通状态/动作命令也可以先在 PowerShell 输入好，再切回游戏；批量脚本已提供 3 秒切换时间。AI 从后台工具调用时只需聚焦游戏一次，不需要逐步截图。
- 每条请求带唯一 id，响应写入 `response-id.json`，脚本读完移除。使用原子重命名避免半写入文件，每次只允许一条请求。
- 只接受现有 `/tpa` 演示动作，以及下文列出的输入诊断动作，不执行任意代码、外部程序或其他模组命令；不开网络端口。
- `/tpa` 请求复用现有 DemoCommand.Action 及角色控制层；没有复制一套行为实现。它不模拟聊天输入，也不测试 tModLoader 的聊天命令分发器。
- `ok=true` 代表请求已处理，不代表游戏行为已通过；行为通过需要状态断言或人工观察。
- accepted 表示游戏是否接受命令。Agent 动作可携带 expectedStopRevision，过期时返回 interrupted=true 且不执行。单人停止使用独立的 `stop-<id>.json`，优先于普通请求。游戏操作在游戏线程执行。
- 默认等待 5 秒。超时会报错，不能当作成功或直接重复执行有副作用的动作；先查询 status。
- 快照包含人类与 AI 的位置、生命、控制意图、更新计数、聊天和输入状态，不包含聊天内容。

## 自动打开聊天框

如果只是需要打开聊天框，可以直接调用游戏 API：

```powershell
.\scripts\invoke-test.ps1 -Command chat-open
.\scripts\invoke-test.ps1 -Command chat-close
```

这是原生 OpenPlayerChat/ClosePlayerChat API 路径，不是假装物理回车已经成功。聊天框之后是否可正常键盘输入仍属于输入链路测试。

如果需要验证原生 Enter 处理路径：

```powershell
.\scripts\test-enter.ps1
```

脚本提示后有 3 秒切回测试游戏，确保游戏处于前台。它向本游戏的 SDL 队列注入按下和松开，中间保持六次输入更新，再检查 FNA 按住采样与聊天打开状态。它不会向 Windows 或其他应用发送键盘输入。由 AI 在已聚焦的游戏窗口后台调用时可用 `-FocusDelaySeconds 0`。

此测试会先关闭聊天框，结束后也关闭聊天框，不用于提交聊天消息。原生 SDL 队列注入是游戏本地测试适配器，不代表 Computer Use 工具本身已经修好。

## Enter 故障调查结果

对照环境：同一单人测试世界，原生聊天逻辑，测试时没有菜单遮挡。

| 输入方式 | SDL 键盘事件 | FNA Enter 按住采样 | 聊天框 |
| --- | --- | --- | --- |
| Computer Use `Return` | 0 | 0 | 未打开 |
| 人工 Enter | 2，按下/松开相差 20ms | 1 | 打开 |
| Computer Use 普通字母 `a` | 0 | 0 | 在已打开聊天框内对照，不测试打开 |
| Computer Use `KP_Enter` | 0 | 0 | 未打开 |
| 本游戏 SDL Enter，保持六次输入更新 | 2 | 6 | 打开 |

自动 KP_Enter 对照时，Main.hasFocus 和 SDL_GetKeyboardFocus 均报告存在焦点，chatRelease=true，optionsOpen=false。人工对照证明探针可以捕获真实事件。

**已确认的故障边界：当前 Computer Use 键盘调用没有形成游戏可见的 SDL 键盘事件。** 不只是回车别名问题，也没有证据表明是聊天逻辑损坏。由于连事件都没有，当前证据不支持“按下和松开太快，帧采样漏掉”作为本次直接解释。

**尚未确证：工具内部具体用了何种注入方式，为什么没有形成 SDL 事件。** 没有修改或绕过桌面工具内部实现，也不声称原工具已修复。当前稳定方案是通过本地测试入口运行角色动作；需要原生 Enter 路径时使用上述游戏本地输入适配器。

诊断可以手动开启和关闭，默认不追踪：`trace-start` / `trace-stop`。只保留 Enter 事件和计数，不记录文本或其他按键值。

## 外部资料及其适用边界

- [SDL2 官方键盘状态说明](https://wiki.libsdl.org/SDL2/SDL_GetKeyboardState)：按下和松开均发生在事件处理之前，状态查询可能看不到按住。它是调查候选，不是本次已经证实的原因。
- [FNA SDL2 输入实现](https://github.com/FNA-XNA/FNA/blob/master/src/FNAPlatform/SDL2_FNAPlatform.cs)：FNA 处理 SDL 按键事件后维护自己的键盘状态。
- [FNA issue 671](https://github.com/FNA-XNA/FNA/issues/671)：报告了输入焦点不同步导致鼠标可用、键盘状态为空的情况；不是本项目已经复现的同一原因。
- [SDL2 官方 SDL_PushEvent](https://wiki.libsdl.org/SDL2/SDL_PushEvent)：支持事件队列注入，但不会改变 SDL 的设备状态；本项目已实测 FNA 事件处理后能识别 Enter，不能推定所有 SDL 游戏均可用。

## 本批验证记录

编译打包成功，0 警告、0 错误。第一轮自动测试暴露了共用响应文件在 Windows 上的占用竞争，已改成每个请求独立响应文件。另确认单人失焦原生暂停会导致入口超时；曾尝试其他回调，但没有得到稳定的后台通路，已撤回这些改动，保留前台批量测试。没有修改游戏暂停规则。

未安装 Cheat Sheet / HERO's Mod，未改变伤害、刷怪或资源规则。历史命令回填小模组已记入 TODO.md，本批不实现。

## 字符入口小对照（2026-10-21 晚间重新启动后）

新增诊断只在 trace-start 到 trace-stop 之间订阅 IImeService 的字符监听器，统计可打印字符数量，不保存文字内容；停止时解除订阅。

| 方式 | IME 已启用 | 游戏字符入口计数 | 聊天框长度 |
| --- | --- | --- | --- |
| Computer Use type_text 输入 /tpa status | true | 0 | 0 |
| 用户手动输入 abc，不提交 | true | 3 | 3 |

两次采样均有窗口焦点、SDL 键盘焦点且聊天框打开。原始计数分别保存在 .local/test-results/ime-auto.json 与 ime-manual.json。人工结果证明监听器有效；自动输入失败位于到达 IImeService 字符监听器之前，不是游戏收到文字却未显示。

writingText 在本回调采样时两次均为 false，但 IME 已启用且人工输入正常，因此不把这个瞬时值单独当作输入功能关闭的判据。测试结束已关闭追踪和聊天框。

补充网络调查：未找到当前 Computer Use 与此 tModLoader 版本完全一致、已确认可直接套用的修复。微软 KEYBDINPUT 文档明确区分 Unicode/VK_PACKET 输入和物理扫描码输入，并说明字符消息的转换环节；这是后续检查工具注入兼容性的依据，不能据此断定工具实际使用了哪一种方式：
https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-keybdinput

SDL 的历史 issue 892 也讨论了 Windows 字符消息、外部输入和编码的相互影响，但现象、版本均不同，不视为本问题根因或现成修复：
https://github.com/libsdl-org/SDL/issues/892

结论：当前角色控制架构与原生聊天文字接收路径均已有正常运行证据；需要继续定位的是桌面自动输入到 Windows/游戏字符入口之间的兼容环节。没有为此修改角色控制层或声称已修复自动文字输入。

## 游戏窗口内的原生聊天替代路径（2026-10-21）

已新增固定、只读的 /tpa status 全链路测试：

```powershell
.\scripts\test-chat.ps1
```

按提示在 3 秒内切回游戏。游戏已处于前台、由后台工具调用时可加 -FocusDelaySeconds 0。聊天输入必须为空；脚本拒绝覆盖已有草稿。

流程：打开原生聊天框 → 等待 IME 启用 → 每次输入更新向本游戏自己的 Windows 窗口发送一个 WM_CHAR → 检查 IME 收到 11 个字符、输入长度为 11 且命令尚未执行 → 发送提交字符 → 检查原生 ChatCommandCaller 执行 status 恰好一次。

实现位于 Common/NativeChatInput.cs；仅通过 -tpatest 开发入口暴露 chat-type-status 与 chat-submit-status 两个固定动作。窗口句柄来自本游戏 SDL 窗口，不接收外部窗口地址，不使用系统剪贴板，不接收任意文本，不直接赋值 Main.chatText，也不直接调用 DemoCommand.Action 提交。提交仍由原生聊天处理器解析。

DemoCommand 的执行计数、最后动作和调用者类型用于区分原生 ChatCommandCaller 与测试入口的 TestCaller。角色控制逻辑未改动。

实测：11 个可打印字符到达 IME；输入长度 11；提交前执行计数不变；提交后增加 1、lastAction=status、lastCaller=ChatCommandCaller，聊天框关闭并清空。报告：.local/test-results/chat-20261021-213338.json。编译 0 警告、0 错误。

这是 Windows 游戏进程内的替代适配器，**不代表 Computer Use 的物理按键或 type_text 已修复，也不宣称支持任意聊天命令、其他窗口或其他操作系统**。失败时不会自动清掉已输入的部分文字，需人工确认并清理后再测；结束后关闭字符追踪和聊天框。

消息语义参考：
- https://learn.microsoft.com/en-us/windows/win32/inputdev/wm-char
- https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendmessagew
