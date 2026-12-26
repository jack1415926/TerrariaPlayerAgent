# 构建与调试

更新于 2026-12-18。安装与启动见 [运行说明](agent-setup.md)，验收动作见 [测试入口](testing.md)。

## 多人 Demo 快速定位

1. 辅助复现直接运行 `scripts/play.ps1`，正常开荒使用 `-NormalPlay`。两端加载同一个项目模组包。产物在 `.local/tModLoader/Mods/TerrariaPlayerAgent.tmod`，使用前对照源码提交并记录哈希。 [新包复验步骤](testing.md#首轮修复定向复验)
2. 用 `/tpamp status` 确认 AI 已生成。外部管道连通时可用 `./scripts/run-agent.ps1 -Probe` 核对世界会话、角色代次、槽位和生命。`hostOnline` 表示 Python 宿主租约。
3. 本地任务失败先查 `server.log` 的接单和终态。模型目标另外查 `.local/test-results/goal-<ID>.json`；对话或模型宿主离线时看 `host-*.stdout.log`、`host-*.stderr.log`。连续模型任务省略 `-MaxGoals 1`。
4. 画面问题同时保留客户端和服务器日志。用 `/tpamp diag` 读取显示统计，或 `/tpamp combat` 开启 20 秒选敌、位置和姿势采样。

## 构建和重载

`build.ps1` 和 `play.ps1` 的 `-TmlPath` 指向含 `tMLMod.targets` 和 `tModLoader.dll` 的安装目录。构建用 SDK，`dotnet --list-sdks` 可核对 `global.json` 所要求的 .NET 8。打包失败时保存完整构建输出；若旧包被游戏占用，正常保存并关闭测试游戏后再构建。C# 及 IL 钩子更新需重新加载模组，已加载的旧包不能用于验证新版。

Steam 云角色也可能出现在菜单。请选择项目的本地测试角色与世界；需要复制世界时一并保留 `.wld` 和 `.twld`。正式角色和世界通过原来的游戏配置使用。

## 日志位置和取证

日志通常位于 tModLoader 安装目录的 `tModLoader-Logs`。本机默认路径为 `F:\SteamLibrary\steamapps\common\tModLoader\tModLoader-Logs`。

```powershell
$logRoot = 'F:\SteamLibrary\steamapps\common\tModLoader\tModLoader-Logs'
Get-Content -LiteralPath (Join-Path $logRoot 'server.log') -Tail 100
Get-Content -LiteralPath (Join-Path $logRoot 'client.log') -Tail 100
```

连不上服务器或加载失败时另看 `Launch.log` 和 `environment-client.log`。下一次启动可能覆盖日志，先保留当天复现片段。

| 现象 | 首先核对 |
| --- | --- |
| 生成失败 | 新世界用 `spawn new`，已有档案用 `spawn`。检查服务端是无档、身份不符还是配对存档错配。 |
| 角色停住或跳不上去 | 记录两次状态、实际坐标及左右、跳跃和向下输入。外部探针可对照 `actor.route` 的 `status`、`plan`、`motion` 与 `reason`。区分仍在规划、当前动作和实际落点。开 `TPA_MP_TIMING=1` 可取搜索耗时。 [寻路定向复验](testing.md#第-82-批动态搜索定向验收) |
| 有挥砍但没打中 | 以 `item-hit` 或 `projectile-hit` 的武器、攻击序号和 NPC 槽位为准。傀儡须被真人激活。 |
| 采集、拾取或制作数量不符 | 核对服务端终态、实际掉落、入包前后快照和 AI 身份；制作另看配方与 `Crafted` 事件。 |
| 穿戴、用药或补给结果不符 | 先用「查看整备」核对实际槽、物品、冷却和适用条件。管道连通时，快照的 `survival`、`survivalUse` 和 `autonomousCraft` 可分别对照角色状态、消耗与效果、补给步骤。 |
| 外部探针报 `WinError 2` | 保存探针报错和两端启动日志中的管道名，核对同机、同 Windows 用户及档案对应的 `TPA_BRIDGE_DIR`。本地任务用 `/tpamp status` 和 `server.log` 核对。 [管道复验](testing.md#命名管道复验) |
| 反馈晚到或错误 | 按目标 ID 对照接单、停止版本、实际动作和终态，记录是否由模型接管。 |

反馈时附 `git rev-parse --short HEAD`、`git status --short`、tModLoader 版本、辅助模组开关、命令、预期与实际、发生时间及相关日志。C# 调试可附加到测试用游戏进程；频繁进入更新函数的断点会暂停游戏。

## 单人手动调试

独立配置进入单人世界后，可用 `/tpa spawn`、`/tpa status`、`/tpa right 2`、`/tpa jump` 和 `/tpa stop` 做最小回归。需要活动范围时用 `/tpa range 25`，再用 `/tpa home` 回到起点。开发启动可用 `/tpa equip iron` 和 `/tpa enemy slime` 验手动战斗，完成后用 `/tpa clear-enemies` 清理本入口生成的敌人。历史批量脚本和桌面输入排查见 [单人阶段报告](milestone-acceptance.md)。
