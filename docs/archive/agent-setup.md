# 安装、构建与 Agent 运行

本文适用于 14.1P，提供 Windows 新机准备、构建与启动说明。验收结果见 [集中清单](acceptance-checklist.md)，命令及通信见 [多人协议](multiplayer-probe.md)。

## Windows 新机准备与构建

- 安装 Git、PowerShell 7 和 .NET 8 SDK。`global.json` 选择兼容的 8.0 SDK。使用外部模型宿主、探针或 Python 自检时再安装 Python 3.12。
- 实机需要 Steam、Terraria 和 tModLoader。正常开荒模式只加载项目模组，开发模式还启用 Cheat Sheet 与 HERO's Mod。候选构建和较早实机基线使用 tModLoader 2026.10.3.1（内置 Terraria 1.4.4.9）。模组包版本见 `build.txt`。
- 角色和世界在 `.local/tModLoader/Players` 与 `Worlds`。接续旧测试世界时，在游戏关闭后复制测试角色及配对的 `.wld`／`.twld`，AI 档案保存在世界中。

在 PowerShell 7 中克隆并构建。将示例目录换成实际包含 `tMLMod.targets` 与 `tModLoader.dll` 的安装目录。

```powershell
git clone https://github.com/jack1415926/TerrariaPlayerAgent.git
Set-Location TerrariaPlayerAgent
$tml = 'C:\Program Files (x86)\Steam\steamapps\common\tModLoader'
.\scripts\build.ps1 -TmlPath $tml
```

启动时也传入 `-TmlPath $tml`，直接从仓库工作即可。产物位于 `.local/tModLoader/Mods/`。遇到钩子提示找不到原生分支时先核对 tML 版本；构建、占用及日志排查见 [调试说明](debugging.md)。

### 只有源码或无需启动游戏

Python 和 C# 自检见 [离线检查](testing.md#仓库离线检查)。完整 C# 模组仍需要兼容的 tModLoader，可把同版本发布压缩包解压到 `.local/tml/<版本>` 用于编译和打包；实机使用 Steam 安装。

在受限环境可把 .NET 与 NuGet 写路径设在项目内。只有需要隔离用户配置时才额外设置 APPDATA。

```powershell
$env:DOTNET_CLI_HOME = "$PWD\.local\dotnet-home"
$env:NUGET_PACKAGES = "$PWD\.local\nuget"
# 需要隔离用户配置时设置 $env:APPDATA = "$PWD\.local\appdata"
$tmlVersion = '2026.10.3.1'
.\scripts\build.ps1 -TmlPath (Join-Path $PWD ".local\tml\$tmlVersion")
```

GitHub 网络异常时使用本机实际代理；此项目的构建与启动脚本不更改系统代理或 PowerShell 执行策略。只改文档、提示词或 Python 可复用运行中的游戏；C# 改动需要重建和重新加载模组。

## DeepSeek 配置

### 内置模型与口语目标

进入「开服并游玩」后输入 `/tpamp llm`，查看服务器本机的 `TPA/llm.json` 路径。编辑其中的 `baseUrl`、`model` 和 `apiKey`，使用兼容 OpenAI 聊天接口的服务。修改后可等待自动热加载，或输入 `/tpamp llm reload`。配置和凭据留在服务器本机。只用本地目标时可跳过模型配置。

生成队友后按 **P** 切换为队友私聊，也可在公共聊天栏用「@队友 跟我来」。按 **O** 打开「记录」页，可发消息、看澄清并确认或取消提议。口语模型理解需要内置宿主持有当前租约。

### 可选 Python 宿主

调试旧宿主协议时，复制模板并填写自己的 `TPA_API_KEY`。设定 `TPA_BUILTIN_AGENT=0` 可关闭内置宿主，让外部宿主接管兼容的聊天和显式模型目标。

```powershell
if (-not (Test-Path .env)) { Copy-Item .env.example .env }
notepad .env
```

`scripts/run-agent.ps1` 读取本地 `.env` 的 `TPA_` 变量，已有进程变量优先。Python 只从环境读取凭据，变量见 `.env.example`。

| 配置 | 默认值 |
| --- | --- |
| API地址 | https://api.deepseek.com |
| 模型 | deepseek-flash |
| thinking | disabled |
| 最大输出 | 1024 tokens |
| 普通任务请求预算 | 8次，可用-MaxTurns修改（1–30） |
| API／游戏请求超时 | 45秒／5秒 |

这些是当前启动器配置，不代表未来服务状态或计费承诺。网络使用当前进程配置；本机已有通过HTTP_PROXY／HTTPS_PROXY指向Clash的运行记录，不设置全局Git代理。

`play.ps1` 在独立配置中选择启用模组，AI 档案与测试世界一并保存。验收时记录实际启动模式与同一候选包的 SHA-256。

## 正常开荒与集中验收

```powershell
.\scripts\play.ps1 -NormalPlay -TmlPath $tml
```

进入「开服并游玩」，使用独立本地测试档。首次建档用 `/tpamp spawn new`，已有档案用 `/tpamp spawn`。可直接用游戏内 `/tpamp goal` 执行成长、宝箱、施工和补给，并用 `/tpamp status` 和服务端日志取证。本地流程可以保持宿主离线。原档问题的定向复验用默认启动模式，档案恢复专项使用副本。 [第 8.2 批定向验收](testing.md#第-82-批动态搜索定向验收) · [首轮修复复验](testing.md#首轮修复定向复验)

## 多人启动与固定傀儡 Demo

```powershell
.\scripts\play.ps1 -TmlPath $tml
```

默认启用多人队友、Cheat Sheet 和 HEROs Mod，并使用项目独立配置。续测原档时，直接在「开服并游玩」中选择之前的测试角色与世界。固定傀儡任务可以离线执行。需要专项调试外部宿主时，用下面的命令启动。

```powershell
.\scripts\run-agent.ps1 -HostMode -Background -MaxTurns 6
```

`-Background` 在 `.local/test-results` 保存 stdout 和 stderr。`-Probe` 在管道连通时输出 `hostOnline`。仅验收一条模型目标时可加 `-MaxGoals 1`。第七批的 Windows 管道夹具在默认沙箱内连接失败，沙箱外复跑通过。第 8.2 批的 Python 宿主回归与该独立管道夹具分开记录。排查时保留宿主和服务器日志，本地任务可继续走游戏内入口。 [命名管道复验](testing.md#命名管道复验)

联机局内点左上方的 **AI 面板** 或按 **O**，可生成 AI、停止、跟随、等候、叫回、查看状态和设置队伍。生成者默认可调整 AI 血量，点击 **测试死亡** 施加一次原生致死伤害，再点 **立即重生** 跳过倒计时。受击、死亡和重生仍由游戏处理，软核 AI 重生后保留背包。需要关闭这些按钮时，启动脚本传入 `-MultiplayerTestControls:$false`。

「总览」显示队友活动和快捷操作，「物品」显示背包与装备，「记录」用于查看历史、发送消息和确认提议。施工魔杖由真人在工作台合成。带预设采木上限的复合制作也可以在宿主离线时直接发 `/tpamp goal 最多砍十个木材，然后做一把木剑`。 [聊天、面板与魔杖复验](testing.md#141p-聊天面板与施工魔杖定向复验)

面板的 **诊断** 开启 20 秒服务器和客户端采样。服务器记录反击判定、附近敌怪目标和 AI 状态，客户端记录收到的动画值和实际镜像姿势。客户端与服务器须加载同一构建。

### 固定傀儡任务

在平地让默认持铜短剑的 AI 与傀儡隔开几格，距离最多 480 像素，真人靠近使傀儡激活。新测试世界用 `/tpamp spawn new`，已有档案用 `/tpamp spawn`，再提交目标。

```text
/tpamp goal 靠近傀儡，用手上的铜短剑打中一次，然后停下告诉我结果
```

服务器选定附近已激活的傀儡，按最新位置靠近、选择指定武器并出招。确认本轮原生命中后停手。主动取消时输入 `/tpamp stop`。若目标仍有效，「再次攻击」会以新任务执行。背包换装及蓝史莱姆场景见 [测试说明](testing.md#换装与蓝史莱姆合并验收待实机)。

本地战斗的结果和原生命中查游戏的 `server.log`。模型任务另保存 `.local/test-results/goal-<目标ID>.json`，记录模型观察、工具返回、动作时间窗与失败原因。

手动武器、拾取和自动替换／停止的复测方式见 [测试入口](testing.md)。只读排查方式见 [调试说明](debugging.md)。

单在途模型请求会限制线程积累；旧请求可能仍在服务端执行／计费，新目标有时要等它返回才能开始模型调用。取消旧输入与取消服务端请求是两件事。

### 模型木材采集

按上节启动多人游戏和模型宿主。用 `.\scripts\run-agent.ps1 -Probe` 确认 `hostOnline=true`，再让已生成的 AI 带一把可用斧头，靠近可达的森林树。

```text
/tpamp goal 让模型收集10个木材
```

这条指令授权模型收集 10 个木材。宿主提交一次采集请求，随后持续查询服务端结果。中途可用 `/tpamp stop` 停止，已拾取的木材留在 AI 背包。用 `server.log` 和 `.local/test-results/goal-<目标ID>.json` 对照实际入包量与终止原因。宿主离线时可直接用 `/tpamp goal 收集10个木材`。 [实机用例](testing.md#模型木材采集待实机)

## 单人手动演示

单人模式可在游戏聊天内用 `/tpa spawn`、`/tpa status`、`/tpa right 2` 和 `/tpa stop`。单人文件桥和自动脚本已退役。历史测试结果见 [单人阶段报告](milestone-acceptance.md)。

## 已有检查与用量

仓库离线检查、现场验收和报告位置见 [测试入口](testing.md)。单人历史上下文与本轮短 Demo 的用量见 [上下文用量样本](development-experience.md#agent-上下文用量与后续观察)。

报告的 `turns=0` 也可能出现在请求已发出却在响应返回前取消的情况。
