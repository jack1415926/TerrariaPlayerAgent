# TerrariaPlayerAgent

在 Terraria／tModLoader 中加入一个由 AI 操作的独立玩家队友。目标是让一名真人与一个 AI 合作游玩，AI 听懂短目标，并沿用 Terraria 的移动、伤害、装备与资源规则。

早期 Host & Play 实测了真实 DeepSeek 一次靠近固定傀儡、用默认铜短剑命中并停手。服务端记录原生命中，聊天显示结果，每个目标生成一份本地报告。

## 运行 Demo

需要 Terraria、tModLoader、PowerShell 7、.NET 8 SDK 和 Python 3.12。最近实机环境为 Terraria 1.4.4.9／tModLoader 2026.10.3.1。多人宿主需要在运行服务器的 Windows 机器上使用同一用户运行。游戏路径、独立测试存档和 DeepSeek 配置见 [新机准备](docs/agent-setup.md#windows-新机准备与构建)。

在项目目录打包并启动游戏。脚本默认加载项目模组、Cheat Sheet 和 HERO's Mod。

```powershell
.\scripts\build.ps1
.\scripts\play.ps1 -MultiplayerAgent
```

在另一个 PowerShell 7 窗口启动常驻宿主。

```powershell
.\scripts\run-agent.ps1 -HostMode -MaxTurns 6
```

通过「开服并游玩」进入独立测试世界，准备一个同层的固定傀儡，让它与 AI 隔开几格。真人靠近可使傀儡激活。在游戏聊天输入以下两条命令。

```text
/tpamp spawn new
/tpamp goal 靠近傀儡，用手上的铜短剑打中一次，然后停下告诉我结果
```

下一步由 DeepSeek 选择。需取消当前任务时输入 `/tpamp stop`。详细报告在 `.local/test-results/goal-<目标ID>.json`。常驻宿主完成目标后回到待机，单次验收才加 `-MaxGoals 1`。

`spawn new` 用于在单真人本机 Host & Play 世界显式建立第一份档案。以后用 `/tpamp spawn` 恢复，`/tpamp remove` 仅收起角色。隔离的武器测试世界以 `-MultiplayerTestEquip` 启动，使用 `/tpamp spawn`。

## 当前范围

- 联机左上角的「AI 面板」可生成、停止、跟随、等候、叫回、查看状态和设置队伍。用 `-MultiplayerTestControls` 启动后还可设定血量、触发测试死亡或立即重生。
- 单真人 Host & Play 已验证基础跟随、跨坎、等候、继续和隔墙叫回。持续反击不稳定，跟随顿挫已调整一处原因，流畅度仍要复验。
- 原生木材采集已有实机记录。木剑多人挥砍、背包查询和交付、限区采矿、世界档案和普通对话已接入，待当前构建的集中实机验收。用 `/tpamp goal 木剑配方` 查询已注册配方，制作执行仍受服务器端原生交易路径阻塞。
- 多人宿主已迁移 Windows 命名管道，通过本机跨进程离线测试。新版联机接单与停止仍待实机复验。旧单人邮箱已退役，单人可在游戏里手动使用 `/tpa`。
- 铁阔剑拾取已验证。本轮指定武器换装和蓝史莱姆命中后退避被模型连接阻塞，早期固定傀儡成功记录仍保留在验收清单中。

常用扩展入口为 `/tpamp goal 你背包里有什么`、`/tpamp goal 给我20个木材`、`/tpamp goal 换上木剑` 和 `/tpamp chat 你觉得下一步做什么`。采矿先在远离建筑的露天地带用 `/tpamp goal 允许在我周围采矿` 标记范围，再下达 `/tpamp goal 帮我收集20个石块`。完整步骤见 [集中验收](docs/testing.md#下一阶段集中实机验收)。

同行支持分段追赶、有限跳跃恢复和有安全落点的单向平台下穿。查询 `附近掉落物` 后可下达 `拾取 #槽位`，以原生入包为准。木弓使用 AI 自有的木箭，每次攻击请求只发一箭。操作和取证见 [同行、拾取与木弓验收](docs/testing.md#地表同行与近敌应战待实机)。

项目按短任务队友、地表同行、资源成长三个阶段推进。V1 以一次正常装备升级、重进恢复和安全中断为交付条件。阶段状态见 [开发路线](TODO.md#开发阶段与交付)，实测证据见 [集中实测清单](docs/acceptance-checklist.md)，测试步骤见 [测试入口](docs/testing.md)。

## 代码与文档

| 路径 | 职责 |
| --- | --- |
| `Common/`、`Commands/` | 服务器 AI、原生战斗与交互、镜像、手动命令与目标桥 |
| `agent/run.py`、`agent/prompts/` | Python 宿主、模型工具与提示词 |
| `scripts/`、`tools/` | 构建、启动、验收、离线自检 |
| [Agent 运行说明](docs/agent-setup.md) · [多人命令与协议](docs/multiplayer-probe.md) | 操作、模式、命名管道和反馈状态 |
| [技术设计](docs/technical-design.md) · [游戏机制](docs/game-mechanics.md) | C#／Python 职责与原生规则 |
| [总体需求](docs/requirements-overall.md) · [V1.0 规格](docs/requirements-v1.0.md) · [资源成长设计](docs/v1-growth-design.md) | 产品范围、阶段验收条件与原生机制调查 |
| [TODO](TODO.md) · [验证记录](docs/validation.md) · [开发经验](docs/development-experience.md) | 后续工作、可追溯证据与复盘 |

本项目新增代码采用 [MIT License](LICENSE)。游戏文件、API 凭据、本地存档、报告及打包产物保留在本地。
