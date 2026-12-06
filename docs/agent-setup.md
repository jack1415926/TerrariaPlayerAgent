# 安装、构建与 Agent 运行

更新于 2026-12-04。本文提供 Windows 新机准备、构建与 Agent 操作，验收结果见 [集中清单](acceptance-checklist.md)，命名管道和状态口径见 [多人协议](multiplayer-probe.md)。

## Windows 新机准备与构建

- 安装 Git、PowerShell 7、.NET 8 SDK 和 Python 3.12。`global.json` 选择兼容的 8.0 SDK；Python 宿主使用标准库。
- 实机需要 Steam 已登录并安装 Terraria、tModLoader、Cheat Sheet 和 HERO's Mod。已验证的组合为 Terraria 1.4.4.9、tML 2026.9.3.1 和 .NET SDK 8.0.428。
- 独立测试角色和世界使用项目内 `.local/tModLoader`。若需接续旧测试存档，只复制其中的 `Players` 与 `Worlds`；旧电脑角色名与世界名都没有要求。

在 PowerShell 7 中克隆并构建。将示例目录换成实际包含 `tMLMod.targets` 与 `tModLoader.dll` 的安装目录。

```powershell
git clone https://github.com/jack1415926/TerrariaPlayerAgent.git
Set-Location TerrariaPlayerAgent
$tml = 'C:\Program Files (x86)\Steam\steamapps\common\tModLoader'
.\scripts\build.ps1 -TmlPath $tml
```

启动时也传入 `-TmlPath $tml`，直接从仓库工作即可。产物位于 `.local/tModLoader/Mods/`。遇到钩子提示找不到原生分支时先核对 tML 版本；构建、占用及日志排查见 [调试说明](debugging.md)。

### 只有源码或无需启动游戏

先用 [离线检查](testing.md#仓库离线检查) 做 Python 与 Mock 工作。C# 构建可用同版本的 tModLoader 发布压缩包。旧版离线构建样本使用 [v2026.08.3.0](https://github.com/tModLoader/tModLoader/releases/tag/v2026.08.3.0)，它只作为该历史构建的依赖，当前实机版本见上文。解压到 `.local/tml/<版本>`，避免打包把游戏文件一并纳入。该压缩包路径只用于编译和打包，实机使用 Steam 安装。

在受限环境可把 .NET 与 NuGet 写路径设在项目内。只有需要隔离用户配置时才额外设置 APPDATA。

```powershell
$env:DOTNET_CLI_HOME = "$PWD\.local\dotnet-home"
$env:NUGET_PACKAGES = "$PWD\.local\nuget"
# 需要隔离用户配置时设置 $env:APPDATA = "$PWD\.local\appdata"
.\scripts\build.ps1 -TmlPath "$PWD\.local\tml\2026.08.3.0"
```

GitHub 网络异常时使用本机实际代理；此项目的构建与启动脚本不更改系统代理或 PowerShell 执行策略。只改文档、提示词或 Python 可复用运行中的游戏；C# 改动需要重建和重新加载模组。

## DeepSeek 配置

缺少本地配置时，复制模板后填写自己的 `TPA_API_KEY`。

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

`play.ps1` 将项目模组与两个辅助模组启用在独立配置中。AI 退出世界后不保存，验收时记录实际使用的辅助开关。

## 多人启动与固定傀儡 Demo

```powershell
.\scripts\play.ps1 -MultiplayerAgent -TmlPath $tml
.\scripts\run-agent.ps1 -HostMode -AgentMode multiplayer_server -MaxTurns 6
```

通过「开服并游玩」进入独立测试世界。持续游玩时省略 `-MaxGoals`，宿主按目标处理，空闲时待命。单次验收加 `-MaxGoals 1`，接完一单退出。后续出现 `Start run-agent.ps1…` 时，确认宿主窗口与心跳。

联机局内点左上方的 **AI 面板** 或按 **O**，可生成 AI、停止、跟随、等候、叫回、查看状态和设置队伍。用 `./scripts/play.ps1 -MultiplayerAgent -MultiplayerTestControls` 启动测试房间后，生成者可调整 AI 血量，点击 **测试死亡** 施加一次原生致死伤害，再点 **立即重生** 跳过倒计时。受击、死亡和重生仍由游戏处理；软核 AI 重生后保留背包。

面板的 **诊断** 开启 20 秒服务器和客户端采样。服务器记录反击判定、附近敌怪目标和 AI 状态，客户端记录收到的动画值和实际镜像姿势。客户端与服务器须加载同一构建。

### 固定傀儡任务

在平地让默认持铜短剑的 AI 与傀儡隔开几格，距离最多 480 像素，真人靠近使傀儡激活。新测试世界用 `/tpamp spawn new`，已有档案用 `/tpamp spawn`，再提交目标。

```text
/tpamp goal 靠近傀儡，用手上的铜短剑打中一次，然后停下告诉我结果
```

模型每轮读入最新的结构化位置和动作结果。任务选定最近的已激活傀儡，同层靠近最多 3 秒。每目标最多 6 轮模型请求和 3 次攻击尝试。服务器确认本轮指定武器命中后停手。主动取消时输入 `/tpamp stop`。背包换装及蓝史莱姆任务接入后的操作与验收场景见 [测试说明](testing.md#换装与蓝史莱姆合并验收待实机)。

完成、中断或失败都立即生成 `.local/test-results/goal-<目标ID>.json`，包含每轮发送给模型的观察、工具返回、动作时间窗、失败原因与确认的命中。宿主继续待命时也可读该报告。

手动武器、拾取和自动替换／停止的复测方式见 [测试入口](testing.md)。只读排查方式见 [调试说明](debugging.md)。

单在途模型请求会限制线程积累；旧请求可能仍在服务端执行／计费，新目标有时要等它返回才能开始模型调用。取消旧输入与取消服务端请求是两件事。

## 单人手动演示

单人模式可在游戏聊天内用 `/tpa spawn`、`/tpa status`、`/tpa right 2` 和 `/tpa stop`。单人文件桥和自动脚本已退役。外部 Python Agent 从「开服并游玩」通过 Windows 命名管道运行，目标在游戏中用 `/tpamp goal` 提交。历史测试结果见 [单人阶段报告](milestone-acceptance.md)。

## 已有检查与用量

仓库离线检查、现场验收和报告位置见 [测试入口](testing.md)。单人历史上下文与本轮短 Demo 的用量见 [上下文用量样本](development-experience.md#agent-上下文用量与后续观察)。

报告的 `turns=0` 也可能出现在请求已发出却在响应返回前取消的情况。
