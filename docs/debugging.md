# 构建与调试

更新于 2026-12-07。安装与启动见 [运行说明](agent-setup.md)，验收动作见 [测试入口](testing.md)。

## 多人 Demo 快速定位

1. 确认通过 `scripts/play.ps1 -MultiplayerAgent` 启动，使用项目独立测试档，并让客户端与 Host & Play 服务器加载同一个模组包。实际打包产物在 `.local/tModLoader/Mods/TerrariaPlayerAgent.tmod`。
2. 使用 `/tpamp status` 或 `./scripts/run-agent.ps1 -Probe` 确认 AI 已生成，核对世界会话、角色代次、槽位和生命。 `-Probe` 的 `hostOnline` 只表示 Python 宿主租约。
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
| 角色停住或跳不上去 | 记录两次状态、左右及向下输入、坐标和 `TPA-Move` 的起跳、落点与失败原因。 |
| 有挥砍但没打中 | 以 `item-hit` 或 `projectile-hit` 的武器、攻击序号和 NPC 槽位为准。傀儡须被真人激活。 |
| 采集、拾取或制作数量不符 | 核对服务端终态、实际掉落、入包前后快照和 AI 身份；制作另看配方与 `Crafted` 事件。 |
| 反馈晚到或错误 | 按目标 ID 对照接单、停止版本、实际动作和终态，记录是否由模型接管。 |

反馈时附 `git rev-parse --short HEAD`、`git status --short`、tModLoader 版本、辅助模组开关、命令、预期与实际、发生时间及相关日志。C# 调试可附加到测试用游戏进程；频繁进入更新函数的断点会暂停游戏。

## 单人手动调试

独立配置进入单人世界后，可用 `/tpa spawn`、`/tpa status`、`/tpa right 2`、`/tpa jump` 和 `/tpa stop` 做最小回归。需要活动范围时用 `/tpa range 25`，再用 `/tpa home` 回到起点。开发启动可用 `/tpa equip iron` 和 `/tpa enemy slime` 验手动战斗，完成后用 `/tpa clear-enemies` 清理本入口生成的敌人。历史批量脚本和桌面输入排查见 [单人阶段报告](milestone-acceptance.md)。
