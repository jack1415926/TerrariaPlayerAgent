# 测试与回归入口

更新于 2026-12-10。各用例的通过状态见 [集中实测清单](acceptance-checklist.md)，原始过程和测试数量见 [验证记录](validation.md)。

## 下一阶段集中实机验收

使用独立本地测试角色和世界。按 [启动说明](agent-setup.md#多人启动与固定傀儡-demo) 构建并通过「开服并游玩」进入，确保两端使用同一个构建。正常成长验收关闭测试装备、免伤和刷怪改动。本地用例可以在 Python 宿主离线时执行。测试模型对话或委托模型执行目标时启动宿主。

新档用 `/tpamp spawn new`，已有档案用 `/tpamp spawn`。用 `/tpamp status`、`/tpamp combat` 和 `./scripts/run-agent.ps1 -Probe` 记录关键步骤前后状态。生成、背包和实际命中看服务器日志；姿势、平滑与提示文本同时检查客户端。

优先完成 [资源成长验收](#v10-资源成长验收计划) 和本轮新改动的代表性回归。已通过项目只在受改动影响或出现新症状时复测。扩展联机与长期稳定性单独安排。

## V1.0 资源成长验收计划

1. **建档和同行。** 在新世界生成 AI，确认起始铜短剑、铜镐和铜斧。用跟随、等待和叫回通过一段地表路线。
2. **采木与制作。** 在普通森林树旁输入 `/tpamp goal 收集10个木材`，对照树干移除、地面掉落、AI 入包和本单进度。让 AI 靠近工作台，查询 `/tpamp goal 木剑配方`，再发 `/tpamp goal 制作木剑`。按注册配方核对实际扣量、成品和修饰词，真人库存保持。补一次缺料、无工作台或满包的失败对照，确认材料未扣。
3. **装备和命中。** 发 `/tpamp goal 换上木剑`，让真人激活同层傀儡，再发 `/tpamp goal 用木剑攻击傀儡一次`。服务器记录应显示同一个指定 NPC、AI 的 `item=24` 和本次 `item-hit`，命中后停止该任务的出招。
4. **正常重进。** 保存退出，再用「开服并游玩」进同一世界并执行 `/tpamp spawn`。核对 AI GUID、木剑修饰词、背包及选中槽，确认起始装备各一件、旧任务处于停下状态。

异常恢复使用复制的测试档。正常配对的 `.wld` 和 `.twld` 应恢复；不同保存代次应拒绝恢复。另对照已由真人拿走、已存入箱子及仍在地面未拾取的物品。掉落物是否随世界保存由原生规则决定。

## 地表同行与近敌应战（待实机）

1. 输入 `/tpamp combat` 开启 20 秒诊断，再发 `/tpamp goal 跟随我`。平地做短折返和持续反向，验证收脚、换向和追赶。对照平地、连续坡面及小坎，核对频繁起跳是否消失。
2. 真人站在 AI 正上方约三格的单向平台，验证原地跳上并落稳。真人站到对齐的下层干燥地面，检查 AI 自己下穿；无安全落点、低顶或高墙时应停止并说清受阻原因。
3. 让 AI 原地等候，留出开阔侧和实墙侧。引活怪自然移动，核对 AI 能先接近到有效距离再出手，有武器冷却时尊重原生规则。墙另一侧不出招。
4. 在活怪附近发「回来」或 `/tpamp stop`。验证换令后的路线和攻击归属，停止应清除旧移动和持续攻击输入。仍在武器范围内的敌怪可触发新的自卫，已经发出的原生射弹可自然命中。

## 换装与蓝史莱姆合并验收（待实机）

- 尚无铁阔剑时发 `/tpamp goal 换到铁阔剑，然后攻击傀儡`，应明确缺武器。交付正常取得的铁阔剑后再发，确认选中槽及同一指定 NPC 的 `item=4` 原生 `item-hit`。铜短剑和木剑旧构建的通过证据见集中清单。
- 在开阔地引一只蓝史莱姆，留出退路，发 `/tpamp goal 换到铜短剑，靠近蓝史莱姆，打中一次然后退避`。同一个目标短时跳起后仍可继续判断。以原生命中和实际撤离位置共同通过；目标持续不可达时应保留已完成的换装并报告原因。
- 固定靶适合定向对照。放开同层靠近距离后核对靠近、指定 NPC 的攻击序号和命中、停手反馈；「再次攻击」应重验上一目标。用活怪实际移动验证反应速度。

### 指定掉落物和木弓

- 丢一小堆木材，发 `/tpamp goal 捡起地上的木材`。分别用平地、浅坑、低平台和实墙验证。掉落物位置变化、真人先拾、满包、命令中断时，成功数量必须与 AI 实际入包一致。查询 `附近掉落物` 和使用槽位只用于诊断。
- 交给 AI 正常来源的木弓和木箭。在已激活的同层傀儡附近发 `/tpamp goal 站远一点，再用木弓射击傀儡`。确认先拉开再射，以 `bow-shot` 和 `projectile-hit` 对照唯一箭矢、NPC、攻击序号及 AI 扣箭量。空箭应拒绝；停止或换令后，旧箭的命中不能计入新任务。

## 采集、交付与生命周期边界

- **挖掘。** 用 `收集5个土块`、`从这里往下挖两层` 和已知露天铁矿或受支持的简单模组矿物核对原生掉落及实际入包。缺铜镐、满包、地形受阻或超过浅层限制应报告实际进度和原因。
- **交付。** 站在 AI 身边，分别发 `给我两个木材` 和 `给我2个木材`。每次对照 AI 扣量、地面掉量和真人实际拾取。库存不足时本单不扣料。
- **面板与生命周期。** 测试死亡须在采集任务仍活跃时操作，观察旧任务终止、持有物保留和立即重生后可接新单。血量和死亡姿势看面板与服务端，墓碑落地另做现场对照。Buff 用一个已知限时效果观察倒计时与清除，项目没有专用施加脚本。
- **对话。** 跟随中用 `/tpamp chat 你有多少木材` 和普通对话对照库存、正在执行的命令及停止版本。模型对话仅返回文字；失败时本地动作也应继续。

## 模型木材采集（待实机）

1. 在独立 Host & Play 世界让 AI 带正常来源的斧头，站在有可达森林树的区域。按 [启动说明](agent-setup.md#模型木材采集) 检查 `hostOnline`，发 `/tpamp goal 让模型收集10个木材`。用 `server.log` 与 `.local/test-results/goal-<ID>.json` 对照目标 ID、一次 `collect-wood 10` 和终态入包数。观察斧击、掉落和实际拾取，原生整堆入包可超额。
2. 分别验无斧、无可达树、满包与部分入包后失败。对照服务端 `woodSkill` 和宿主目标报告的 `acquired`、状态和原因，核对双方库存。
3. 分别在采集中发送 `/tpamp stop` 或新目标。另开一单验证心跳到期，确认采集在心跳到期前仍处于进行中，并用死亡或移除验证生命周期清理。核对取消原因、已入包木材和迟到请求。断开宿主后用 `/tpamp goal 收集10个木材` 对照本地入口。

## 多人目标替换与停止

进入 Host & Play、生成 AI、启动有至少两个可用目标额度的模型宿主，确保无活动目标，再执行：

```powershell
.\scripts\test-multiplayer-goals.ps1
```

用 `-MultiplayerAgent` 开发模式在没有敌怪的平地运行。脚本等待 A 向右产生实际位移才提交 B，在 B 左移输入后调用玩家停止，观察 60 tick。自卫仍然有效，干扰时换场重跑。报告在 `.local/test-results/acceptance-<id>.json`。失败先保留报告与服务端日志。

### 命名管道复验

两端加载同一构建后运行 `.\scripts\run-agent.ps1 -Probe`，核对 `netMode=2`、`hostOnline`、世界会话和 AI 槽位。宿主离线时本地任务可接单；模型任务需要宿主心跳。真实心跳到期取消为可选复验，故障检查应包含宿主重启后拒绝旧动作并接收新任务。

## 仓库离线检查

玩法、配方、档案和宿主回执回归使用实际游戏程序集。在仓库根目录执行以下命令。测试在内存中构造角色、地图与协议请求，不读写现有世界。需自行安装兼容的 tModLoader，缺少依赖时不能记为通过。

```powershell
$env:TML_PATH = 'F:\SteamLibrary\steamapps\common\tModLoader'
dotnet build TerrariaPlayerAgent.csproj -p:BuildMod=false
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet run --project tools/Gameplay.SelfCheck
if ($LASTEXITCODE) { throw 'Gameplay checks failed' }
```

### 按改动选测试

| 改动 | 起点 |
| --- | --- |
| 文档 | 检查链接、围栏、示例命令及证据状态。 |
| 启动脚本 | 检查 PowerShell 语法与受影响的启动参数。 |
| Python 单项行为 | 用 `unittest -k <关键词>` 选定向用例；身份或通信变动时再扩相关套件。 |
| C# 原生路径 | 先跑对应自检；原生钩子和玩家可见效果需要独立程序集或实机证据。 |
| 跨进程协议 | 加跑 Windows Python ↔ .NET 命名管道回归。 |

### 跨模块回归入口

```powershell
New-Item -ItemType Directory -Force .local/test-mailbox | Out-Null
$env:TPA_TEST_MAILBOX = "$PWD\.local\test-mailbox"
python -B -m unittest discover -s agent -p test_run.py -v

dotnet run --project tools/InventorySync.SelfCheck -c Release
dotnet run --project tools/DisplaySync.SelfCheck -c Release
dotnet run --project tools/Combat.SelfCheck -c Release

$env:TPA_PIPE_SMOKE_DLL = "$PWD\tools\Combat.SelfCheck\bin\Release\net8.0\Combat.SelfCheck.dll"
python -B -m unittest discover -s agent -p test_pipe_transport.py -v
```

最后一项需要 Windows 和已经构建的 Combat 自检 DLL。库存自检使用替身，显示自检回放协议，战斗自检验证策略和调用契约。本机实际 tModLoader 程序集夹具单独记入验证记录，完整 Host & Play 仍按相应场景取证。

## 单人历史 smoke 入口

旧文件邮箱和批量脚本已于 2026-12-04 退役。当前单人手动命令见 [调试说明](debugging.md#单人手动调试)。单人阶段结果见 [单人阶段报告](milestone-acceptance.md) 与 [验证记录](validation.md)。旧脚本样例与输入排查步骤可查 `git show fbbe387:docs/testing.md`。
