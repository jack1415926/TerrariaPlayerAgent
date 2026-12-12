# TerrariaPlayerAgent

在 Terraria／tModLoader 中加入一个由 AI 操作的独立玩家队友。目标是让一名真人与一个 AI 合作游玩，AI 听懂短目标，并沿用 Terraria 的移动、伤害、装备与资源规则。

## 运行 Demo

需要 Terraria、tModLoader、PowerShell 7、.NET 8 SDK 和 Python 3.12。最近实机环境为 Terraria 1.4.4.9／tModLoader 2026.10.3.1。多人宿主需要在运行服务器的 Windows 机器上使用同一用户运行。游戏路径、独立测试存档和 DeepSeek 配置见 [新机准备](docs/agent-setup.md#windows-新机准备与构建)。

在项目目录打包并启动游戏。脚本默认加载项目模组、Cheat Sheet 和 HERO's Mod。

```powershell
.\scripts\build.ps1
.\scripts\play.ps1 -MultiplayerAgent
```

正常开荒可改用 `./scripts/play.ps1 -NormalPlay`。该模式只启用本项目，关闭测试装备、调血、立即重生和自动换令验收。开发模式仍沿用上述脚本参数。客户端与服务器须使用同一新版包。

通过「开服并游玩」进入独立测试世界。让真人靠近激活一个和 AI 同层的固定傀儡。在游戏聊天输入以下命令。

```text
/tpamp spawn new
/tpamp goal 靠近傀儡，用手上的铜短剑打中一次，然后停下告诉我结果
```

服务器根据最新游戏位置靠近和攻击，确认原生命中后停手。需要时用 `/tpamp stop`。模型对话和普通模型短目标可按 [运行说明](docs/agent-setup.md#多人启动与固定傀儡-demo) 启动宿主。

`spawn new` 建立第一份 AI 档案，以后用 `/tpamp spawn` 恢复，`/tpamp remove` 收起运行中的角色。也可以在面板上点「新建」或「恢复」。死亡期间收起后，恢复时继续重生倒计时。

**`/tpamp stop` 取消当前任务，队友仍会主动自卫。** 碰到迫近敌怪时，采集会暂停，安全后可继续原单。主动取消后，旧单结束。需要禁攻时用 `/tpamp goal 停手`，解除用 `/tpamp goal 允许攻击`。原地守位用「等候」，禁止主动移动用「别动」。 [多人命令](docs/multiplayer-probe.md)

### 自主制作并装备

在普通森林和已有工作台附近，用 `-NormalPlay` 启动 Host & Play 后下令。模型宿主可以保持离线。

```text
/tpamp goal 给你自己做一把木剑并换上
```

队友先看自己背包里可用的材料，缺木材时用斧头补料，再靠近可达的工作台、制作并选中新剑。用 `/tpamp status` 查看进度。遇到缺工具、缺站点或无法换装时，会说明原因和已经完成的部分。该指令已通过离线回归，完整联机流程待实机验收。 [验收步骤](docs/testing.md#自主制作并装备实机验收)

### 普通世界宝箱

在 Host & Play 中让队友靠近普通宝箱，关闭真人的宝箱界面后在聊天中下令。以下示例使用玩家命名为「补给箱」的宝箱。

```text
/tpamp goal 附近有哪些宝箱？
/tpamp goal 看看补给箱里有多少木材
/tpamp goal 从补给箱取八个木材
/tpamp goal 把四个木材存回补给箱
```

按你的箱名替换「补给箱」，同名时可说「第一个宝箱」。每单等完成再发下一条。原样重发最近一条普通取存口令会查回执，要再做一次就加「再」。模型宿主可以保持离线。原生开箱呈现和完整联机流程待验收。 [Host & Play 验收](docs/testing.md#普通世界宝箱实机验收)

### 世界施工与门

Host & Play 中先用 `/tpamp goal 施工位置` 查看真人和队友各自中心所在的图格。施工命令里的两个数字是目标图格的 `X Y`。例如你在 `(120, 80)`，右边一格就是 `(121, 80)`，下边一格就是 `(120, 81)`。鼠标移动不会改变「施工位置」的读数。把下面的示例坐标替换为你选的施工格，每条命令放置或拆除一个图格或一件家具。

```text
/tpamp goal 在 120 80 放置木材
/tpamp goal 在 121 80 放置背景墙木墙
/tpamp goal 在 123 80 摆放工作台
/tpamp goal 拆除 121 80 的背景墙
/tpamp goal 拆除 120 80 的方块
/tpamp goal 打开 125 79 的门
/tpamp goal 关闭 125 79 的门
```

材料和合适工具需在 AI 的普通背包。家具放置以原生放置原点为准，例如工作台以左格为锚，宝箱以左下格为锚。施工前可以用宝箱交互或正常拾取为队友补料。可用 `/tpamp stop` 取消在途施工。代码已通过离线回归，完整 Host & Play 流程待验收。 [结构化入口及实机验收](docs/testing.md#世界施工与门实机验收)

### 共享材料与自主制作

在 Host & Play 里可以连续发出以下口令。首次授权前，先在 AI 附近用「附近有哪些宝箱」确认箱名。制作时需要等每条任务的终态。

```text
/tpamp goal 已知设施
/tpamp goal 看看补给箱里有什么
/tpamp goal 记忆库存 木材
/tpamp goal 授权从补给箱取最多十个木材
/tpamp goal 自主制作一把木剑并装备
/tpamp goal 撤销共享授权
```

已知设施和合法查看后的库存快照随 AI 的世界档案保存。共享授权按箱、物品和数量绑定当前会话，重进后需要重新授权。有合适材料和站点时，队友也可以按注册配方制作中间产物。要允许部署工作台，用「自主制作四个木墙，允许在 120 80 放置工作台」，并将坐标换成有支撑的指定空位。

已通过实际游戏程序集的离线回归。路径、客户端显示和磁盘保存重进仍待 Host & Play 验收。 [自主制作与集中验收](docs/testing.md#合作开荒与基础能力集中验收)

## 当前范围

- 联机左上角的「AI 面板」可生成、停止、跟随、等候、叫回、查看状态和设置队伍。生成者默认可设定血量、触发测试死亡，或在 AI 死亡时立即重生。
- 单真人 Host & Play 已验证基础跟随、原地自卫、木剑和木弓命中、正常存档恢复及背包交付。新版局部寻路、活怪战斗、指定拾取和 AI 自制木剑成长链已完成离线检查，待实机回归。
- 本地跟随、拾取、交付、采集、配方查询、制作和明确攻击指令支持宿主离线。让 AI 带足材料靠近工作台，输入 `/tpamp goal 制作木剑`。其他制作口令、批量规则和模型授权见 [通用配方与制作](docs/v1-growth-design.md#通用配方与制作)。
- 模型木材采集已通过离线回归。接通模型宿主后，可用 `/tpamp goal 让模型收集10个木材` 授权一次采集。服务器推进砍树和拾取，按本次实际入包反馈。 [宿主启动](docs/agent-setup.md#模型木材采集) · [待实机用例](docs/testing.md#模型木材采集待实机)

V1 以一次正常装备升级、重进恢复和安全中断为交付条件。看进展用 [集中实测清单](docs/acceptance-checklist.md)，实际操作用 [测试入口](docs/testing.md)，下一批工作看 [开发待办](TODO.md)。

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
