# 测试、验收与排错指南

本文统一维护三类内容：① 仓库离线回归命令与按改动选测表；② 合并去重后的当前双端实机验收清单；③ 构建、日志取证与常见问题排错。历史阶段测试步骤归档于 [docs/archive](archive/README.md)，最近离线/实机验证证据见 [验证记录](validation.md)。

---

## 仓库离线检查

### 按改动选测试

日常新功能与单点修复**默认只跑改动直接命中的定向套件**，不跑无关模块全量；仅改动公共底座（主循环、协议、权限、存档、移动核心）或准备正式发 `.tmod` 包前执行全量回归。

| 改动范围 | 推荐起点与必跑检查 |
| --- | --- |
| 纯文档 | 检查内部链接、标题锚点、示例命令、口径一致性及 `git diff` |
| 启动脚本（`scripts/*.ps1`） | PowerShell 语法解析与受影响的启动参数组合验证 |
| 纯 C# 策略/解析/协议模块 | `Unit.SelfCheck -- --suite <对应套件>`（不动其他模块时不补全量） |
| C# 领域游戏逻辑（战斗/钓鱼/电路/移动等） | `dotnet build -p:BuildMod=false` + `Gameplay.SelfCheck -- --suite <受影响套件[,...]>` |
| 公共底座重构（主循环/协议/权限/存档/移动核心） | `dotnet build -p:BuildMod=false` + `Unit.SelfCheck` 全量 + `Gameplay.SelfCheck` 全量 |
| Magic Storage 适配 | `Gameplay.SelfCheck -- --suite storage` + `tools/Storage.SelfCheck/run.ps1`（需安装 0.7.0.11 + SerousCommonLib 1.0.7） |
| 内置宿主与游戏线程通信 | `Unit.SelfCheck -- --suite agent` 与 `Gameplay.SelfCheck -- --suite intent,plan`，隔离实机用 `-Suite protocol` 核对确认、迟到回包与请求预算 |
| 正式发包或联机大版本验收 | `Unit.SelfCheck` 全量 + `Gameplay.SelfCheck` 全量 + `scripts/build.ps1` 生成 `.tmod` 并记录 SHA-256，双端同包按下方清单实测 |

### 常用离线命令

1. **编译检查与实际游戏程序集回归（共 25 个独立领域套件）**（在内存中构造角色、世界与协议请求，不读写正式存档）：

```powershell
$env:TML_PATH = 'F:\SteamLibrary\steamapps\common\tModLoader'
dotnet build TerrariaPlayerAgent.csproj -p:BuildMod=false
if ($LASTEXITCODE) { throw 'Build failed' }

# 查看全部套件名
dotnet run --project tools/Gameplay.SelfCheck -c Release -- --list
# 日常开发定向单跑或逗号多选（未改测试代码时可加 --no-build）
dotnet run --project tools/Gameplay.SelfCheck -c Release -- --suite fishing
dotnet run --project tools/Gameplay.SelfCheck -c Release -- --suite mobility,engineering
# 改公共底座或发包前全量回归
dotnet run --project tools/Gameplay.SelfCheck -c Release
if ($LASTEXITCODE) { throw 'Gameplay checks failed' }
```

可用 `Gameplay.SelfCheck` 套件（位于 `tools/Gameplay.SelfCheck/Suites/`）：`core`、`intent`、`construction`、`backpack`、`storage`、`survival`、`navigation`、`pickup-harvest`、`growth`、`boss`、`combat`、`assistance`、`exploration`、`plan`、`display`、`shop-teleport`、`appearance`、`role`、`fishing`、`mp`、`mobility`、`special`、`summon`、`engineering`、`compat`。

2. **纯 C# 零游戏依赖自检（共 11 个套件）**：

```powershell
# 日常开发定向单跑：ambient / display / inventory / policy / agent / appearance / role / fishing / summon / engineering / compat
dotnet run --project tools/Unit.SelfCheck -c Release -- --suite engineering
# 改公共策略或发包前全量
dotnet run --project tools/Unit.SelfCheck -c Release
```

> 证据口径：程序集夹具证明原生调用、输入边界、权限与内存库存事务，**不等同于**完整游戏物理主循环（`Main.DoUpdate`）、多端网络表现或真实 LLM 语义准确度；后者须以真实双端 Host & Play / 专服结果为准。

---

## 专服实机自动化

使用 Windows、PowerShell 7、Python 3.10+ 标准库、Git、项目 .NET SDK 和可运行 tModLoader 的图形会话。脚本拉起一个专服和一个本机客户端，不使用系统键鼠。客户端可能显示窗口或占用显卡。脚本管理自己的进程，不关闭其他游戏。tML 的安装日志由游戏共享，请避免并行启动同一安装。

下列命令按需选用，不要逐行全部执行。遵守[验证与交付](../AGENTS.md#验证与交付)的去重规则。比较历史结果时，直接用 `-Baseline` 读取已有报告，无需重跑基线。

```powershell
./scripts/live-test.ps1 -Validate
./scripts/live-test.ps1 -Validate -CompileCheck
./scripts/live-test.ps1 -List
./scripts/live-test.ps1 -ListWorlds
./scripts/live-test.ps1 -Changed -Fast -List
./scripts/live-test.ps1 -Case combat-heal-ctrl-dead,boss-eye -Brief
./scripts/live-test.ps1 -Suite boss-full -List
./scripts/live-test.ps1 -World master-post-golem -Pipeline "boss-duke-long:master-post-duke,boss-empress:master-post-empress" -Brief
./scripts/live-test.ps1 -Case pick-combined,pick-revise,keep-moving,source-full,source-local -Brief
./scripts/live-test.ps1 -Case boss-prime,survey-broken-return -Repeat 2 -Brief -Baseline 20261230-035409-1f75a2c1
./scripts/live-test.ps1 -Case follow-flat,slime-equipped,slime-follow,slime-moving
./scripts/live-test.ps1 -Suite storage,crafting
./scripts/live-test.ps1 -Suite all -Baseline 20261227-035401-8fe8dc60
./scripts/live-test.ps1 -NewOnly -Baseline 20261226-115110-cec95680
./scripts/live-test.ps1 -Suite dialogue,sync
./scripts/live-test.ps1 -Suite assistance,shop,container,teleport
./scripts/live-test.ps1 -Suite mp2 -Brief
./scripts/live-test.ps1 -ExtraMods MagicStorage,BossChecklist,WingSlotExtra -Validate
./scripts/live-test.ps1 -Suite protocol
./scripts/live-test.ps1 -Soak
./scripts/live-test.ps1 -Case boss-twins-dual -Brief
./scripts/live-test.ps1 -RerunFailed latest -FailFast -WaitLock 60 -Brief
./scripts/live-test.ps1 -RetryFailed
./scripts/live-test.ps1 -Report
./scripts/live-test.ps1 -Diagnose -View auto -Baseline 20261230-022434-4f99a3c1
./scripts/live-test.ps1 -Prune
python -B -m unittest discover -s tools/Gameplay.LiveTest
```

默认只读复制 `.local/tModLoader` 中「放松苔原」的 wld/twld（含 AI 档案）和 t 的 plr/tplr。用 `-World`、`-Player` 指定此目录下无扩展名的其他配对档。用 `-TmlPath` 指定安装。选择安全出生点、存活的控制者和战斗队友。不要在原档写入时复制。副本仅启用本模组，双端核验包哈希，使用 127.0.0.1 随机端口。测试包不能替换正式包。

**玩家操作次数**

新增涉及交互的场景时，在对应 JSON 条目中指定 `expectedInteraction`。四个值均为非负整数。例如，玩家先说「帮我拿点木材」，再一次补全箱子和数量，预期为 `{"messages":2,"clarifications":1,"proposals":0,"confirmations":0}`。

- `messages` 统计服务端收到的指令和补答，包括主动追问、换令和拒绝。测试自动发送的「确认」同时计入 `confirmations`。故意重发的失效确认也要计入。
- `clarifications` 通过等待补答的阶段变化和追问文本估算，`proposals` 统计提议回复。玩家主动要求复述与系统重复追问要结合事件区分。新用例还应断言实际物品、任务身份或世界状态变化。
- 最终报告对原本通过的场景逐项核对四个计数，任何偏差都会标记 `FAIL / interaction`。旧记录缺少该字段时保留原验收口径。不要为通过测试而自动增加确认或放宽计数。
- `interaction.assistance` 从 `before` 开始计数，排除启动和开场停止。首令、同令补发、其他后续操作、布场干预分别看 `initialInstructions`、`reissues`、`otherFollowups`、`fixtureActions`。接受与拒绝按服务端回包计，不能把补发次数当作恢复次数。旧场次按 `support-change` 在协防失去后重新生效时计恢复；区间内有框架补发记 `assistedRecoveries`，否则记 `autoRecoveries`。
- `fixture-only` 表示未观察到额外指令或记录的战中干预，`assisted` 表示存在补答、补发或干预。只有通过且原任务连续、单条发令与客户端派发序号匹配才标 `autonomousExecution=true`，仅证明接单后的执行。直接目标入口用 `outsideDispatch` 统计无法匹配框架派发的收包，不凭包的 `automatic` 标志推断真人操作。人工干预无法确认时 `manualInterventions` 为 null，旧日志缺失的恢复数据也保留 null。

**选集与开销**

- 默认 `all` 只跑离线玩法，保留首版场景。日常修复优先用 `-Case`，其次用受影响的 `-Suite` 或 `-Changed`（按当前 `git` 改动自动映射套件，可配合 `-List` 预览、配合 `-Fast` 跳过 `limit >= 1500` 的长耗时用例；19 项大师满血 Boss 攻坚独立归入 `-Suite boss-full`，不拖慢日常 `-Suite combat` 回归）。`-Case` 优先于套件。`-ListWorlds` 总览 `.local/tModLoader/Worlds/` 中各存档及经 `.wld` SHA-256 核验的 `.checkpoint.json` 进度元数据。`-Validate` 在不启服的情况下预检清单格式、依赖、tML 与存档前提（若世界附带已核验 `.checkpoint.json` 旁路元数据则做 0.01 秒本地进度兼容拦截），并交叉静检 `handler`、声明式 `contract` 类型及 `mp2` 访客探针数量；附加 `-CompileCheck` 会在隔离目录（`.local/live-tests/.compile-check/`）用增量 `dotnet build -p:LiveTestCheck=true -p:DefineConstants=TPA_LIVE` 完成全部 LiveTest C# 源码编译预检，并自动执行无头 `Gameplay.SelfCheck --suite fixtures`（可传 `-SkipFixtureCheck` 跳过）在不开服的前提下校验全部 Boss 声明式夹具（含昼夜被动装备增益与脏矩形地形包含关系）、词缀合法性、`CombatWeapon.Form`/弹药资源支持、跨进度负面门禁及非 Boss 战斗夹具。`-Baseline` 接受运行编号或 report.json 路径，并在精简摘要与报告中输出跨源码/状态变化的数值 **Delta 对照表**。`-NewOnly` 仅按基线中缺少的场景 ID 选择。
- 同源码与同 tML 安装默认复用 `.local/live-tests/.cache/` 中按 `sourceHash` 校验过的测试 `.tmod`（最多保留最近 5 份，写入遇 Windows 杀软短锁自动退避重试且缓存异常降级为警告不中断执行，传 `-NoCache` 可强制全量冷编译）；缓存未命中时在共享暂存区 `.local/live-tests/.build-staging/` 做增量同步与复用 `obj/` 编译，只把产出的 `.tmod` 复制到运行目录，不再逐轮拷贝全仓源码与 `bin`/`obj`。清单同时记录 `commonHash`（仅玩法源码哈希）以便区分玩法改动与测试框架改动，报告与 `brief.md` 头部显式输出 `tmod=<sha12> src=<hash12>` 构建指纹且 `Rerun` 命令保留非默认 `-World`、`-Difficulty`、`-ExtraMods`。若目标世界带有已核验 `.checkpoint.json` 且选中用例全部不兼容，运行器在开机前直接拦截；无旁路元数据时若全部选中用例在专服 `OnWorldLoad` 即因世界进度不符被判定为 `BLOCKED`，专服直接落盘早停，省去客户端冷启动等待。默认难度为**大师模式**（`-Difficulty master`，支持 `classic`/`expert`/`master`）。每次发布报告同步写入精简摘要 `brief.md`（约 1–3 KB）及阶段耗时拆分（`compile / boot / run / report`），传 `-Brief` 可让终端直接输出精简版；`-Diagnose` 支持按 `-FromRun`、`-Case`、`-Baseline` 与 `-View auto|boss|route|all` 只读提炼非 PASS 用例的卡点、状态差值、去重回复、Boss 与事件战术视图（按动态 `id-names` 映射的 `npcType` 伤害 Top-N、`fire=` 开火占空比、低血未喝药与真实战斗 `debuffs` 告警、自适应桶宽分段 DPS、离散阶段连续耗时统计、双维度受伤分类与死亡链快照、事件波次/掉落总结、`Mobility` 空间/地面/沥青/燃料/喝药时点一行摘要、AI DoT/落星/环境伤分账与跳锁检测）、探索卡点热区及去重关键事件时间线；附加 `-Window 1500..1950`（或 `25s..35s`）、`-AroundInjury -1` 或 `-Tail 10` 可直接按时间窗切片查看逐帧输入（含 `L/R/J/D`）、药水 CD、开火状态、Debuff、位置与目标状态。
- **逐个单跑、断点续跑、存档推进与多阶段链路**。例如 `./scripts/live-test.ps1 -Case boss-destroyer -Serial -Brief`，只填本次确需验收的 ID。每例独立启动双端，按指定顺序串行，普通失败继续记录，进程中断、停止或指定 `-FailFast` 后退出。终端打印队列编号，保存在 `.local/live-tests/.queues/`。用相同选集和顺序将 `-Serial` 换成 `-Resume <队列编号>`，复用 PASS 和 FAIL，保留失败退出码，继续未跑或无结论场次。源码、Python 工具、清单、难度、tML 指纹或配对档不同会拒绝续跑。改动后用 `-Changed -List` 预览，再显式选受影响项。队列只支持独立离线用例，排除依赖链、额外模组、重复、模型、协议、MP2 和稳定性专项。单用例推进隔离进度世界时，可传 `-CheckpointWorld <新档名>`（拒绝覆盖已有档）：开战前按用例实际脏矩形（覆盖 `boss-wof` 2800 格灰桥等全量场地）保存战场地形与角色档案检查点，原生击杀 `PASS` 后还原地形与角色并存盘重启专服，重载核验世界 `UniqueId`、全部 `downed*` 进度旗标与角色检查点一致后按 SHA-256 原子导出 `.wld`/`.twld` 及 `<新档名>.checkpoint.json` 旁路元数据至 `.local/tModLoader/Worlds/`，且重载核验日志独立记在 `_checkpoint` 下，不污染原用例跨重启 Tick。多阶段滚雪球推进可使用 `-Pipeline "case1:cp1,case2:cp2"`（或 JSON 步骤文件），自动把前一步重载核验通过的 checkpoint 喂给下一步，任一步失败即停并允许修复后传 `-Resume <队列编号>` 跳过已哈希核验步骤继续。
- **跨场次账本、对比和离线回放**。`./scripts/live-test.ps1 -History -Case boss-duke-long -Last 10` 自动汇总近期同用例运行记录（源码指纹、世界、终态、原因、时长、主输出占比、DPS、弹幕/接触受伤、药水与 Top 致伤源）；`./scripts/live-test.ps1 -Compare <runA>,<runB>` 输出两轮指标与逐致伤源 Delta；`./scripts/live-test.ps1 -Aggregate <run1>,<run2>` 按场次列出核心指标并统计尝试次数，不合并成同版本通过率。`./scripts/live-test.ps1 -Replay -FromRun <runId> -Case <caseId>` 在运行目录生成自包含 HTML，支持场地边界/平台线叠加、速度矢量、血条/翼时/药水 CD/开火/Debuff/`L R J D` 输入 HUD、阶段/喝药/波次里程碑跳转、非 Boss 路线卡点热区标注、键盘逐帧步进（`Space`/`←`/`→`/`[`/`]`）及受击点详情；旧短战缺场地或目标坐标时自动降级，采样无法还原帧间碰撞或末帧击杀，原报告不变。
- **预置、观察者与归因**。Boss 召唤前由 [BossFixture.cs](../tools/Gameplay.LiveTest/BossFixture.cs) 的单一声明式规格与独立不变量审计核对实际装备、饰品槽与唯一性、词缀、生命、武器、背包数量、弹药、药水、增益（含按原生装备标志推导的合法被动增益）、起点地面、碰撞及相关群系；困难模式满血 Boss 同步复用事件用例的合规观察者防具及空桥底石室（不无敌、不回血）以降低站桩控制者死亡噪声，而控制者阵亡复活期战中喝药容错由 `survival` 套件中的独立专项 `combat-heal-ctrl-dead` 快速回归验证。未审核配置会在发令前 BLOCKED，检查 `arena` 记录。清单不验证物品获取过程或完整地形。报告的 `reasonCode` 区分布场、死亡、脱战、超距停单、伤害归因、证据不足、进程退出及看门狗等，仍保留原始状态和原因，死亡次数本身不改变判定。
- **证据压缩**。正常收尾的运行默认执行无损 `.jsonl.gz` 压缩（解压校验 SHA-256 一致才移除对应明文，传 `-NoCompress` 可保留明文；保留 `-Compress` 兼容参数）。报告记录节约字节数或压缩警告。诊断、历史账本、对比、恢复和回放透明兼容两种格式，异常中断保留原始现场。
- 复测与并发护栏：`-RerunFailed latest|<runId>` 自动去重 `baseId` 只重跑上次失败项（Boss 调优阶段一律单用例 `-Case boss-xxx` 逐个复测，不打包重跑已通过 Boss）；`-FailFast` 在服务端遇首个非 PASS 即收束跳过后续用例；`-WaitLock <秒>` 遇同机并发锁时等待释放，锁冲突时通过旁路 `runner.lock.info` 打印占用进程 PID、用例、启动时间与目录；双端事件日志（`events.jsonl`/`client-events.jsonl`）统一使用 `FileShare.ReadWrite | FileShare.Delete` 共享流与退避重试，消除 Windows 共享锁 `IOException` 噪声。
- `-Repeat N` 支持在**同一次启服会话内**对选定用例连续重置场地复测 N 轮（不重复编译与重启，禁用于 `disk-reload`/`soak`/`protocol`，`mp2-late-join` 仅引导一次），并在报告与精简摘要中自动汇总通过率及核心指标的 `min / median / max`。
- 引导抖动容错：`-BootRetries`（默认 `1`，传 `0` 禁用）区分引导期（`startup`/`join` 超过 60 秒无进展或未进入执行前早退）与运行期失败，最近 10 秒仍有引导日志时最多等至 80 秒，保留 90 秒停滞保护。出现服务端事件文件后禁止自动重启。报告将启动耗时拆成专服就绪和客户端加入，异常退出保留端别和退出码。引导卡死时保留首轮日志（`*-boot-attempt1.log`）并自动重拉进程一次，结果显式记录 `bootRetries` 与尾日志，不掩盖稳定性问题。
- `-Reverse` 仅用于定位具体的顺序依赖。例如某例单跑通过、紧跟另一例时失败，可只选这两例验证残留状态。不要为常规验收追加逆序全量。退服重启始终在末尾。
- `-Soak` 在封闭测试道持续约 10 分钟重复移动、停止和查状态，检查是否还能行动、输入是否释放、待处理状态与射弹是否增长。它不证明任意世界可长期无人值守。
- `-Suite protocol` 单独运行内置宿主。测试专用 HTTP 处理器直接返回固定响应，依次检查迟到响应、确认后实际取料和请求预算拒绝。此处出现的预算异常是负面对照。`-Suite mp2` 单独拉起第二个本机隔离客户端（`client2`），依次验证晚加入镜像同步、访客干预期间的协防、非控制者写入拒绝、私聊回复隔离与双真人专家 Boss 缩放（不包含在默认 `all` 中）。

- 在线测试需明确授权。`-Suite model -AllowOnline -MaxCases 1 -MaxRequests 1` 仅测明确取料。改成 `-MaxCases 2 -MaxRequests 3` 加测缺数量时追问一次、补答「八块」后再提议。两例均检查确认前库存不变及确认后箱减八、背包增八。测试进程的 `model.jsonl` 记录 HTTP 状态、到读完响应的耗时（毫秒）、请求体字节数和接口上报的输入、输出、缓存命中 Token，缺失为 null。用 `events.jsonl` 的 `received` 至 `host-result` 核对服务端等待时间。仅通过进程环境向测试专服传入 `TPA_API_KEY` 和可选的 `TPA_API_BASE_URL`、`TPA_MODEL`，不读取项目 .env。默认不会启用，重试也需显式开启。预算按整个测试进程的 HTTP 尝试计，禁止自动重定向。运行目录不应公开，包含本机路径、角色名、日志和副本。
- 清单支持显式 `handler`（单一路由，避免领域分部类互相抢事件）与声明式 `contract`（在 `evidence.py` 独立复核归因命中、主输出占比 `minPrimaryDamageRatio`、收据、背包守恒、净消耗/增益、位移及双端访客镜像/私聊隔离）。场间由 `ResetWorldAndActors` 统一清理时间、事件（含南瓜月/霜月/血月/日食/入侵）、全图敌怪与弹幕及角色属性/装备/Buff/冷却，并经 `VerifyCleanFixture` 在发令前拦截脏状态（标 `BLOCKED / dirty_fixture`）；满血 Boss 用例同步逐帧分账环境伤害 `envDamage` 与控制者死亡计数 `controllerDeaths`，按下文完整击杀规则复核。非同步类事务用例按低频心跳采样以压缩日志体积与文件锁竞争。`-ExtraMods <Mod1,Mod2>` 从本机创意工坊或 `.local/tModLoader/Mods` 只读隔离加载第三方 `.tmod` 并按 `modReferences` 自动补齐强依赖（双端核验哈希且不污染纯原版基线比较）。

**运行与恢复**

脚本打印的目录名就是运行编号。用 PowerShell 变量 `$id` 保存此编号后可执行下列操作。

```powershell
./scripts/live-test.ps1 -Stop
./scripts/live-test.ps1 -Report -FromRun $id
./scripts/live-test.ps1 -Case boss-twins-dual -Brief
./scripts/live-test.ps1 -RerunFailed latest -FailFast -WaitLock 60 -Brief
./scripts/live-test.ps1 -RetryFailed -FromRun $id
./scripts/live-test.ps1 -Recover $id
./scripts/live-test.ps1 -CleanRun $id
```

- `-Stop` 向当前运行投递停止标记，也可以按 Ctrl+C。运行器看门狗默认 1200 秒，可用 `-Timeout` 修改。完整击杀场次按有效战斗心跳刷新，不设累计击杀时限。编译另限 120 秒，启动或游戏进度超过 90 秒无更新则超时。退出码 0 表示全通过或只读操作成功，1 表示存在未通过项目，2 表示工具错误，非法参数非零退出。
- 报告和重试默认用最后完成的报告。只重试非 PASS、非 SKIP 项，使用新副本；自定义档名和安装路径需重传。协议测试按整组复验。未执行项用 `-Case` 单独选择；串行队列用 `-Resume` 接续。
- `-Prune` 默认保留最近 10 次已完成的 v2 运行，可用 `-Keep` 调整。工具只删除更早且清单身份匹配的运行副本中的 `bin` 和 `obj`。源码快照、测试包、存档、事件和报告均保留。检索当前源码时使用默认遵守 `.gitignore` 的 `rg`，避免把 `.local/` 的历史副本算入项目。
- `-Recover` 使用本版 manifest、双端事件和单例 JSON 生成 recovered.json 与 recovered.md，不覆盖原报告。`-CleanRun` 仅清理已结束且归属可核对的本版源码副本 bin/obj，保留报告、包及配对存档。首版历史目录不支持上述两个写操作。

**如何读报告**

查看 `.local/live-tests/<运行编号>/report.md` 的领域矩阵和问题组，按 id 查询 report.json、events.jsonl 和 client-events.jsonl。先看客户端 dispatch/sent 与服务端 received 的 sequence，再看 accepted（固定入口）、提议、澄清、stage、输入、轨迹、结果和新收据。最终结论取汇总报告，单例 JSON 只含服务端初判。镜像比较采用同一服务端 Tick，缺样本保持未知。交付区分制作、丢出和控制者实际收到。`handoff-msg` 以消息发送前的背包（含弹药槽）为基准，确认消息不重置基准。480 tick 内须有两项制作、51 件丢出收据、AI 无目标残留、地面净增为零，服务端连续 18 次检查和客户端末两次独立采样均为木弓 +1、木箭 +50。若不同步，核对 `ground` 的槽号、归属和延迟，以及客户端 `inventory-before` / `inventory`，不得自动补发。翱翔徽章可逐帧回满翼时，除翼时消耗外，也可在未骑乘、跳跃计时耗尽且越过原生最大起跳高度后核验按翼上升。跨重启先后 Tick 不相减。日志中的异常按时间窗口关联，不证明因果。没有 host-result 不能断言模型理解有误。

PASS 需通过证据复核。FAIL 代表未满足该场景预期，可包括口语表达未覆盖。BLOCKED 为前置受阻，SKIP 为依赖不通过或主动停止，TIMEOUT 为限时内未完成，ERROR 为工具或证据链异常，INCONCLUSIVE 为未触发随机事件、未观察到指定动作或样本不足。不得直接把所有非 PASS 计为产品缺陷。

### 仍需真人的最小范围

1. 先核对 P、O 绑定。用中文输入法在面板输入并选字，观察组合串、候选遮挡、回车是否误发和不同缩放下的按钮居中。在队友工作时提出一次仓库整理，分别检查「取消提议」和「停止任务」的按钮位置、点击反馈和实际影响。发送一条长消息，上滚时收到回复应保持阅读位置，滚回底部后应跟随新消息。外观页检查全外观随机只留一处，改发色后对比预览和实装。物品页翻至最后一页核对功能槽名称（尤其矿车和抓钩）、空槽及只读限制。自动化只走公共发送入口，不操作 UI。
2. 在正式同包 Host & Play 观察骑乘跟随、换令及返回的流畅度，并核对矿车上下车时客户端坐骑显示。在普通背包没有空槽但已有同种箭可合堆的情况下接收弓箭，核对合堆后背包和弹药槽总增量、地面残留与 AI 扣账。另约第二真人验证跨机器同步、权限隔离、重连、多人缩放。专服回环连接具有本机身份。
3. 普通 Steam 启动、创意工坊同步与第三方整合环境保留现场验收。未自动化的游戏场景与本次结果见[验证记录](validation.md#本轮交付状态)，无需据此重复已取得同条件证据的测试。

## 当前联机验收清单

所有实机测试须保证**服务端与客户端加载同一 `.tmod` 候选包**（记录源码提交号、包 SHA-256 与启动模式），并在隔离测试世界（如「放松苔原」副本）中执行。未特别说明的项均可在模型离线时验证。

### 1. MP1 多人联机与独立专服
- **Mod 自动同步与 2 真人权限**：房主开 Steam Host & Play，未手动订阅本模组的好友进服验证 `ModNet.SyncMods` 自动同步重载；确认仅房主可创建/恢复 AI 及执行 `/tpamp llm`；访客 `/tpamp status` 与只读模式查询正常返回且标明控制者，写入指令、停止、改队、外观编辑与 `/tpamp llm` 全部被服务端拒绝且不泄漏 `llm.json` 路径或配置。
- **晚加入与断线重连**：AI 在场并处于钓鱼/召唤/抓钩/穿装备状态时，第二名真人晚加入，核对双方画面中 AI 不隐身、外观与装备正确同步；控制者断线后确认 AI 自动存盘并收起，控制者换槽重连后可恢复原档案。
- **独立专用服务器**：启动独立专服连接 2 名远端玩家，核对远端无法查 `llm.json`，首个恢复/创建者获得控制权、第二名玩家无法抢占，且 2 真人 + 战斗/后勤模式 Boss 血量缩放与原生人数一致。

### 2. 角色外观自定义与角色定位（15.1P / 15.2P）
- **自定义创建与原地编辑**：按 `O` 点「新建」，核对名称、10 种身体服装样式、70+ 发型、H/S/L 滑块实时预览、随机生成与 JSON 模板粘贴，以及取消不建档；AI 穿戴装备与消耗生命/魔力水晶后点「编辑外观」，核对原地保留背包/成长/设施记忆且不生成 `.plr` 文件；改名后核对面板标题、私聊提示与 `@新名称` 路由同步更新。
- **老档与双端显示**：无 `appearance`/`role` 字段的老档恢复按默认「Agent Demo」+ 战斗队友加载且库存完整；穿脱护甲饰品时双端外观叠加显示正常。
- **角色定位与多人难度缩放**：在专家/大师世界对照 1 真人无 AI、1 真人 + 战斗队友（=2P 血量）、1 真人 + 后勤助手（=1P 血量）的克苏鲁之眼/史莱姆王满血与普通模式/普通蓝史莱姆对照；5 颗生命水晶下对照哥布林军队规模（160 vs 120）。
- **后勤禁攻与切换锁定**：后勤模式下三入口及 `/tpamp attack` 均拒攻且不自动切模式，保留撤步避险、受伤治疗与非战斗工作；Boss 战/入侵/持续攻击期间打开角色设置确认锁定模式切换且不改当前 Boss 血量；战后战斗→后勤切换清理战斗射弹并保留非战斗宠物与非战斗任务；三入口自然语言询问当前模式/是否打怪/Boss 人数均准确只读回复。

### 3. 战斗、生存、召唤与钓鱼（16ABC / 16DE / 17AB / 17C）
- **单世界正常开荒、首次挑战**。每场以一种普通世界路线独立验收，腐化和猩红分别设例。布场前检查主副武器、防具、饰品与槽位、词缀、弹药、治疗与增益药水、食物、场地材料和光环。全部物资须能在该世界首次击败目标之前获得，不跨世界带入，不预支本王或后续首领掉落、商人、矿石与制作站。允许合理探索、钓鱼、重铸和重复挑战已过的前置首领。非必掉装备应注明来源。隔离布场模拟获取条件，不证明 AI 自行取得物资或已经推进原档。
  - 肉前大师 6 饰品槽，不使用恶魔之心。克眼前最多用金或铂金级防具，腐化路线可先破一个暗影珠取得火枪、解锁军火商。克眼后才用克盾；腐化用魔光弓和 Wrath，猩红用肌腱弓和 Rage。蜂王按克脑后已能采狱石并解救哥布林工匠准备，骷髅王按蜂王后可用毒刺项链准备。雏翼来自天空箱或钓箱，黑曜石护盾、死灵套和凤凰爆破枪留到地牢开放后。蜂王与骷髅王的邪箭可在打过邪恶首领后夜购。
  - 肉后才使用恶魔之心第 7 槽。毁灭者检查腐化、大师、已进困难且未击败任何机械首领。风暴弓来自神圣宝箱怪，发条式突击步枪来自血肉墙且无词缀，场地中心为出生点上方 70 格、向右 400 格的普通平台，下方保留天然地表。冰冻之翼使用暴雪时冰雪巨人掉落的冰雪羽，蠕虫围巾来自世吞。双子和机骷按已打过毁灭者、可重复取得神圣锭、力量之魂及蒸汽朋克人设备准备。腐化用蠕虫围巾，拾心药水可来自罐子或钓箱。世纪之花按三王后准备，地下丛林上层平台间距 11～12 格。猩红使用十字项链、混乱之脑和 Rage，腐化使用克盾、蠕虫围巾和 Wrath。两者均用叶绿连弩和灵液箭。腐化路线模拟在困难模式向[墓地树妖](https://terraria.wiki.gg/wiki/Graveyard)购买猩红种子，在本世界人工地下猩红获取灵液，未验自主取得。公爵按猩红世纪之花后、可探索强化地牢准备。
  - 场地使用进度内的木平台、篝火、心灯和沙漠取得的巴斯特雕像，沥青仅用于机械一王后的长跑道。地下邪恶地形、地下丛林、地狱与海岸分别在对应区域布场。核对 `arena` 的装备、词缀、槽数、增益和生物群系，以及 `before` 背包与实际攻击、弹药日志。换装或改场地只复验实质受影响的用例；Boss 每场独立启动，双客户端依赖的访客加入步骤随场执行。
- **Boss 阶段战术**。按需分别单跑 `boss-eye`、`boss-skull`。短克眼使用火枪与铂金宽剑，短骷髅王使用猩红之心掉落的夺命枪与熔岩大剑，均为 400 生命。仅短观察设置克眼初始生命 45% 或骷髅王悬停计时 720，后续原生 AI 运行。双客户端克眼使用铂金套、赫尔墨斯靴和云朵瓶，协战用迷你鲨，换武用燧发枪、两发火枪子弹和紫晶法杖。
- **机械首领与海岸战**。分别单跑 `boss-laser`、`boss-flame`、`boss-prime`、`boss-prime-post`、`boss-duke`。两只魔眼分别以三分之一生命起步，激光眼明确攻击，魔焰眼原地守卫。机骷短战按首个机械首领后已收集生命果、500 生命，配十字项链，守位另用冰冻海龟壳。主动攻击要求同一任务保持到观察结束、旋转结束后恢复头部输出，独立自卫不能代替原任务。公爵在海岸以 45% 生命起步，使用神圣套、悬浮板、战术霰弹枪和叶绿弹。检查阶段、实际命中、头手伤害、受伤、移动和治疗，死亡记失败。短观察不替代满血击杀。
- **大师模式一阶段全 Boss 完整击杀专项（2P 血量单刷）**。默认 `-Difficulty master` 下在隔离专服运行（含专服真实敌对弹幕结算、原生闪避、场地站台光环与不打断机动喝药/喝 Buff），调优阶段每次仅单跑一个目标用例（`./scripts/live-test.ps1 -Brief -Case boss-<id>`）：
  - 完整击杀清单使用 `limit=0`，仅在开战布场设置一次昼夜起点，战中正常走时。天亮后按原生行为继续，原生击杀回调、目标实例、阶段条件和伤害归因共同决定是否通过。双子须两只都击杀，世吞须末段死亡且无存活体节。预置装备、补给和场地只验证战斗能力。短阶段和事件仍按各自时长观察。
  - `-Timeout` 是运行器安全保护，完整战斗的 `boss-state` 心跳刷新看门狗。保留进程退出、连接丢失和 90 秒无服务端日志或客户端镜像更新保护。按 `boss-metrics` 的 `terminal` 区分原生击杀、队友死亡、首领离场和任务停止，停止原因查末条回复和目标状态。基础设施 `TIMEOUT` / `ERROR` 单列。耗时和本体 DPS（含归因持续伤害，双子合计，不含副目标）只作诊断。
  - **肉前 7 Boss**：`boss-king-slime`（金套+金弓+冻伤箭，背包药水自动喝 Buff）、`boss-eye-long`（铂金套+铂金弓+冻伤箭，背包自动喝 Buff）、`boss-eow`（铂金套+魔光弓+小丑箭，腐化地下）、`boss-boc`（铂金套+肌腱弓+小丑箭，猩红地下）、`boss-bee`（猩红套+虚幻熔火之怒+邪箭+护佑，地下丛林）、`boss-skull-long`（熔岩套+虚幻熔火之怒+邪箭+护佑）、`boss-wof`（死灵套+虚幻凤凰爆破枪+流星弹+护佑，地狱向右 2800 格灰桥）；
  - **困难模式 4 Boss**：`boss-destroyer`（精金射手套+虚幻代达罗斯风暴弓+圣箭+副武发条式突击步枪和水晶弹+护佑两栖靴、黑曜石护盾、冰冻之翼、蠕虫围巾、神话护身符、克盾、十字项链）、`boss-twins-dual` 与 `boss-prime-long`（机械一王后神圣射手套+虚幻巨兽鲨+水晶子弹+两栖靴+蠕虫围巾+护佑+正统 440 格蒸汽朋克人沥青空桥）、`boss-plantera`（三王后 500 HP 神圣射手套+烈焰之翼+虚幻叶绿连弩+魔法箭袋+护佑，124 格地下丛林洞穴、起点上方 10、22、33、44 格平台与深刺球坑）。
  - `run.catalog_rows` 把 `evidence.KILL_DEFAULTS` 与用例配置合并写入隔离目录的 `cases.json`。C# 与 Python 共用运行时 `contract`。直接伤害按角色、弹幕所有者和本体逐击复核；另列推断冻伤，须有该队友的冻伤箭命中及有效冻伤状态，单刻仅计 1 点。只有原生落星命中证据可以扣除落星伤害。其余未解释扣血均计入外部及未知伤害预算，不能归给队友。默认要求直接伤害为正，直接加推断伤害达到有效血量的 90%（向上取整），外部及未知伤害最多为初始生命的 12%（向下取整，至少容许 200 点），总账覆盖满血，双子各自达标。
  - 完整击杀和主动攻击短观察要求 `requireOriginalGoal`。按 `goal-change` 记录所有身份变化，不受常规阶段采样上限影响；中途停单、换令、补发或自卫接管不能算原单持续。守位观察用自身契约。旧记录的 `sampled` 仅说明采样未发现中断，缺少原生击杀字段的旧包复核标为 `INCONCLUSIVE`。短阶段对照另可用 `boss-eye,boss-skull,boss-laser,boss-flame,boss-prime,boss-prime-post,boss-duke`。
- **高阶首挑战与滚雪球推进链**。仅在隔离档逐个单跑 `./scripts/live-test.ps1 -Difficulty master -World "隔离档名" -Case boss-golem -CheckpointWorld "导出档名" -Brief`，按序涵盖 `boss-golem`、`boss-duke-long`、`boss-empress`、`boss-cultist`、四天界柱（`boss-pillar-vortex` / `boss-pillar-stardust` / `boss-pillar-nebula` / `boss-pillar-solar`）与 `boss-moon-lord`。发令前查看 `progress`，均要求大师困难模式、世纪之花已过、目标未过（天界柱另需邪教徒已过且对应柱子处于 `LunarApocalypseIsUp` 活跃态；月球领主需四柱全清）。缺档记阻塞，禁止写进度跳过。全链均为 500 生命、蘑菇矿射手套（枪/弓头盔按武器切换）、7 槽护佑饰品与困难模式补给，按当前世界邪恶替换混乱之脑或蠕虫围巾、Rage 或 Wrath，并按已验证击杀标志自动滚雪球升级：
  - **花后石巨人前（`boss-golem`）**：虚幻战术霰弹枪（花后强化地牢）、叶绿弹 2 组（1,998 发）、强效治疗药水 10 瓶；两栖靴、冰冻护盾、悬浮板、游侠徽章、神话护身符、忍者大师装备及对应邪恶饰品。地下丛林模拟战场（含背景木墙）。
  - **石巨人后公爵、夜间女皇与拜月教邪教徒（`boss-duke-long` / `boss-empress` / `boss-cultist`）**：迅速链式机枪（1.4.4.9 原生最优词缀）、叶绿弹 3 组、强效治疗药水 10 瓶；贝特西之翼、狙击镜、冰冻护盾、神话护身符、忍者大师装备与对应邪恶饰品，机动槽默认两栖靴，**击杀女皇后 `boss-cultist` 自动升级为翱翔徽章（无限飞行）**。公爵在海岸三层平台，女皇在 440 格三层平台夜战，邪教徒在 220 格三层平台夜战（原生击败邪教徒自动激活四天界柱并由 `-CheckpointWorld` 保留）。
  - **天界四柱（`boss-pillar-vortex` / `boss-pillar-stardust` / `boss-pillar-nebula` / `boss-pillar-solar`）**：7 槽饰品为翱翔徽章（已过女皇时）、冰冻护盾、贝特西之翼、夜间天界壳、神话护身符、忍者大师装备与对应邪恶饰品，配 4 组弹药与强效治疗药水 10 瓶。武器按击杀进度滚雪球：击败公爵后星旋柱解锁蘑菇矿头饰 + **虚幻海啸 + 圣箭**；击败星旋柱后解锁 `AttackForm.ChannelShot` 武器——星尘柱使用 **虚幻幻影弓（`Phantasm`）+ 圣箭**，星云柱与日耀柱使用 **虚幻星旋机枪（`VortexBeater`）+ 叶绿弹**。空中三柱为 440 格三层平台空桥（`Y+18` 实心刷怪地面），日耀柱为 440 格实心木块地面并启用千足蜈蚣贴地高度锁；四柱全清导出存档前清零 `MoonLordCountdown` 避免重载后意外提前刷出月总。
  - **四柱后月球领主（`boss-moon-lord`）**：蘑菇矿面具套、**虚幻星旋机枪（`VortexBeater`）** + 4 组叶绿弹（3,996 发）、翱翔徽章（已过女皇时）、冰冻护盾、贝特西之翼、夜间天界壳、神话护身符、忍者大师装备与对应邪恶饰品，治疗药水升级为四柱后 **超级治疗药水 10 瓶**（200 生命/瓶），440 格 64 格净空三层木平台空桥夜战。
  - 全链直接生成或定位原生满血实例，仅验战斗（祭坛与特殊召唤另验）。按完整击杀契约验收，本体与附属部位/清盾小怪分账，并跳过月总心脏（`ai[0]==2`）与四柱（`ai[2]==1`）原版死亡爆炸动画期的生命回满重置。
- **事件协防恢复**。单跑 `./scripts/live-test.ps1 -Difficulty master -Case event-recovery -Brief`。隔离客户端和 AI 各触发一次测试死亡，均等待原生重生。只发一次协防指令，核对玩家死亡时的命中、重生后距离从至少 400 px 缩到 144 px 内、AI 代次递增后新发起的防卫攻击命中及结束事件后自动退出。两次死亡注入计入布场干预，`recovered` 计一次自动恢复，不计人工补发。停止、换令和死亡期间事件结束另见 special 程序集检查。
- **整夜事件首领**。分别单跑 `./scripts/live-test.ps1 -Difficulty master -Case pumpkin-night -Brief` 和 `./scripts/live-test.ps1 -Difficulty master -Case frost-night -Brief`。控制者挂机，事件从第 1 波零分自然运行到天亮，至少观察 32,000 tick。要求接单成功、AI 对至少一只本事件首领有可归属伤害、同一实例出现原生击杀回调。按 `moon-hit` 和 `moon-kill` 的生成编号、类型与槽位核对。南瓜月计哀木、南瓜王，霜月计常绿尖叫怪、圣诞坦克、冰雪女王。按 `moon-drop` 单列同一来源的物品生成，钱币、心和专属物品分开记录。随机掉落、波次、分数和死亡次数只作诊断。未观察到目标时保留未通过，不能据此判定战斗缺陷。测试脚本不补发协防指令，也不在重生后把控制者传送回阵地。
  - 两场均按腐化世界石巨人后首次参战模拟，物资与场地预置，不使用本事件或另一场月亮事件掉落。采用传奇泰拉刃、500 基础生命、强效治疗药水 12 瓶、开场增益及各 4 份备用药食。共用护佑冰冻护盾、蠕虫围巾、蒸汽朋克翅膀、星星面纱、神话护身符和忍者大师装备。南瓜月用甲虫攻击胸甲和烈火手套，霜月用甲虫防御胸甲和天界壳。战斗地面平齐世界出生点，地面下除控制者石室外填实 48 格，随场采样敌人位置和视线。实测进度以[验证记录](validation.md#livetest-验收与历史证据复核)为准。
- **狭洞深水**。`cave-water-fire` 和 `cave-water-volley` 狭洞用地下封闭水道，检查没顶时木弓实弹消耗与归属命中。对射场配 400 HP 和铂金套，要求哥布林弓箭手的水中敌箭逼近、AI 至少命中两次并存活。
- **事件短观察、换波与双端**。布场参考[南瓜月攻略](https://terraria.wiki.gg/zh/wiki/Pumpkin_Moon_Strategies)和[霜月攻略](https://terraria.wiki.gg/zh/wiki/Guide%3AFrost_Moon_strategies)。按需运行 `./scripts/live-test.ps1 -Brief -Case pumpkin-field,frost-field,pumpkin-waves`，石巨人后甲虫防御套、传奇泰拉刃、冰冻护盾、泰拉闪耀靴、悬浮板、烈火手套、神话护身符、天界壳和忍者大师装备，实心地面和两层高台，挂机控制者位于地面下石室，不主动攻击。两项短观察与换波用例的隔离客户端在开场一次性配 500 生命和甲虫套等同期防具，不在战中补血、补装或强制复活。原有 `pumpkin-waves` 长观察沿用原测试角色，控制者死亡单列；事件从零分自然刷怪，`pumpkin-waves` 默认观察 7,200 tick，要求至少 30 次命中、25 分并实际进入第 2 波，不能用伤害代替波次。参数来自 `evidence.MOON_DEFAULTS`，按同一运行时契约复核。旧报告中的补发和本次单令执行分列，死亡单列不直接判缺陷。双端 `mp2` 用 `./scripts/live-test.ps1 -Brief -Case mp2-late-join,mp2-defense` 及分别单跑 `mp2-boss-coop`、`mp2-class-switch` 验证访客镜像与越权拒绝后的持续协防、Boss 战期间 3 次访客干预拒绝与中途换令/停止、跨职业换武（耗尽枪弹自动切法杖耗魔）及双端库存隔离。
- **持续协防与换波**。按需运行 `./scripts/live-test.ps1 -Case guard-night,guard-pumpkin`。血月队友使用熔岩套与熔岩大剑，布场约 90 秒分批投放近敌，检查末段命中与解除事件跟随。南瓜月从第一波门槛前两分开始，需实际击杀计分、出现第二波提示，并命中两波各自新生成的稻草人。另验未预置进度的整夜守点、阵地边缘击退和控制者受袭。入侵交接用 `./scripts/live-test.ps1 -Case goblins,event-supply`。
- **常规与特殊攻击**。按需运行 `./scripts/live-test.ps1 -Case melee-step,ranged-cover,throw-star,minion,sentry,whip,flail,yoyo,missile,charge,channel,auto-heal,fish-defense`。分别核对命令序列、弹药和魔力实际消耗、命中归因、钓鱼中断及恢复。首击不能证明完整引导或长期持续输出。
- **基础战斗与选武（16ABC）**：私聊「用铜短剑攻击蓝史莱姆三次」核对台阶追击、次数与目标死亡不换同类；面板发「用木弓攻击蓝史莱姆」核对近身退射、拉远跟进与短墙换位；「攻击蓝史莱姆」打光弹药后自动换武，强制指定武器不偷换；追击中发「停止」结束追击保留自卫，「停手」强制全局禁攻。
- **战斗生存与任务协同（16DE）**：真实敌对弹幕下观察自动起跳/走位/冲刺闪避与低血原生治疗；采集、施工、制作或钓鱼途中引近敌怪，确认暂停→自卫/避险→安全 90 tick 后恢复原单且不重复扣料，后勤助手遇敌仅避险/治疗后复工。
- **原生召唤与特殊武器（17AB）**：测试仆从（含双子魔眼/史莱姆法杖）、哨兵（冰霜九头蛇）、鞭子集火、链球/魔法飞弹/蓄能炮/悠悠球/智慧之书右键的双端显示与伤害隔离；验证换装降容退场、普通停止保留仆从、「解除召唤」/「停手」/后勤切换清退召唤物。
- **原生钓鱼（17C）**：测试「钓鱼状态」、缺竿/缺饵/首位松露虫/小水池拒单；「帮我在这个湖边钓5条鱼」核对双端浮漂与钓线、咬钩收线、真实渔获与概率耗饵；测指定木匣、持续钓鱼中途停止（浮漂立即清除且不误结算）、满包溢出返回与「钓完放进材料箱」（不触碰收藏品、不自动开匣），以及肉前珍珠木匣预检与后勤遇敌恢复。

### 4. 特殊移动、Boss 召唤、电路液体与工程（18AB / 18CD / 18.1P）
- **冲刺、轨道、绳索与飞行坐骑（18A / 18.1P）**：装备分趾袜/克苏鲁护盾核对原生冲刺位移、残影、长距离跨沟/过冲表现、卸装立即失能、冲刺中「停止」立即清输入与后勤护盾不撞怪；测试空矿车槽（木矿车）与机械矿车自动发射轨道钩上车、坡道岔路行驶与到站下车；测试地面→绳索竖井（含崖边下抓）→高台→轨道组合路线，以及翅膀/翱翔徽章无限飞行/UFO 悬停坐骑。
- **Boss 与事件召唤（18B）**：白天试可疑眼球查询与召唤（0 消耗提示等夜），「等到晚上再使用这个召唤物」先测停止防误触、再测入夜真实生成且只扣 1 个、Boss 在场冲突拒单；测多召唤物澄清、哥布林战旗/南瓜月/血泪/日耀碑牌（肉前拒单 vs 困难白天触发）、特殊物品不得走普通手持入口、「打开可疑眼球」防误触及后勤/禁攻硬拒绝。
- **电路、机关与液体（18C / 18.1P）**：施工魔杖切起止点模式，用扳手/电线/钢丝钳完成连灯/连门与按色拆线（不伤他色，普通拆块仍拒带线块）；测开关控灯、致动虚化与授权传送机；接飞镖陷阱验证默认拒单与后勤硬拒；构建超大规模电路（> 2,048 格）核对跨帧检查与并发改线失效重查体验；测空桶/无底桶/终极吸收绵/空桶拒微光/岩浆防护与黑曜石皮肤放行/防外溢/蓄水池注水。
- **隧道、竖井、轨道与临时设施回收（18D）**：测 50 格水平隧道遇宝箱/电线/高硬度块/岩浆安全止步；测 3 格宽竖井与地狱直通车（背包有绳索/平台时自动布设、无料不凭空生成）；测 ≤ 45° 坡度轨道建设并实车通行；工程中途给 AI 的一块临时平台接线后发「回收本次临时设施」，核对仅拆未改动临时平台、跳过已接线平台且不动原有建筑。

### 5. 口语交互、NPC 商店、容器与传送（14 / 14.1P / 15ABC）
- **三入口、面板输入法与闲聊保留**：公共聊天发普通话与 `@其他玩家` 不误拦截，`@队友` 与按 `P` 私聊正常隔离（第二名玩家看不到私聊）；面板「记录」用中文输入法发送消息后核对移动键不卡死；生成待确认提议后插发「今天天气不错」「你还剩多少血？」确认提议不丢失、再回复「确认」正常执行。
- **日常指令免确认**：通过私聊、面板和 `@队友` 分别指定补给箱取木材、存回木材、在工作台旁用队友背包材料做一把木剑。核对实际库存和产物，均不弹确认。多箱存取和单箱整理仅澄清目标。选定后验证箱名、库存、操作方向。仓库整理先核对范围，确认前改箱名应失效。普通仓库和魔法存储批量存入时，提议后新获得的另一堆材料应留在背包，原定材料被改动不得误存。先从指定箱取 1，再经选箱取 2，重发第一句应回第一单收据，合计只取 3。比较「帮我做套木甲，只用备料」和问来源后答「只用备料」，两者均无确认。仓库取料须显示箱名，确认前改名应拒绝执行。
- **补答与改口**：左右各放一个箱子，发「帮我拿点木材」，插问「刚才问什么」后回答「左边那个，拿三个」。查左箱减 3、右箱不变、队友增 3，无二次确认。再试先报数量、先选箱、临时改口和改名失效。拒绝方向相反、重复数量、问句及换令后迟到的补答。模型夹具核对合并提问和上一轮上下文，真实模型输出需单独验收。
- **查询与取消**：砍树期间发「整理仓库」，穿插「施工位置」「制作进度」、背包页共享权限。用队友消息和固定目标分别问「查询不存在的物品配方」，应报告未识别物品，保留原采集任务和同一提议。近处查箱直接读，远处查箱和仓库盘点不应换掉采集。点击「取消提议」后原采集继续，旧确认失效。另用「停止任务」验证前台和待答同时结束。离线核对「给我两个木材」「附近掉落物」「攻击蓝史莱姆一次」「查询魔法存储中的铁锭」「继续采集」能执行或解释具体条件。
- **施工魔杖显示与口语提议**：核对魔杖图标、手持翻转、单点十字、选区 L 形角点预览与缩放对齐；单点放置、开门和选区单件家具直接执行，拆除前改变目标、批量施工确认前改选区均应使旧提议作废。
- **NPC 商店（15A）**：试「附近有哪些 NPC」「跟护士对话」「看看旅商今天卖什么」「去护士那里买 5 个火把」（拒单）、「去商人那里买 20 个火把」（走位扣钱找零入包）；卖 3 把普通木剑并核对收藏木剑受保护。
- **容器与传送（15B / 15C）**：开克苏鲁之眼宝藏袋（确认后多件掉落）、3 个木匣中途停止只扣 1 个、满包溢出地面双端可见、收藏容器与无钥匙金锁盒拒单；测魔法海螺、恶魔海螺（先确认）、贝壳电话切换模式、传送药水（含半途停止不扣）与同队/无队虫洞药水对照。

### 6. 仓储、制作、整备与批量施工（11A/B / 12 / 13）
- **智能仓库（11A）**：3 个远距混箱 + 1 个排除箱，整理、合堆、命名、重进后不重复搬运；授权扩容 + 仓库取料建新箱；取货中开箱或叫停核对在途槽报告。
- **自主制作清单（11B）**：多箱原料 + 铁砧/祭坛制作永夜刃或木甲并装备，核对前缀与余料归还；满包/空槽交付交接；抽测一款加载的内容型 Mod 注册配方。
- **回城、坐骑与宠物（12）**：魔镜/回忆药水（含动画中断不重复扣）回城；兔/史莱姆坐骑切换与解除续行；狗哨 + 暗影珠/瓶中精灵/仙灵铃铛暗处照明、死亡重生无重复及重进保留五槽。
- **批量施工（13）**：12×6 或 13×7 框选「在选区里建木屋，取料 工料箱，允许制作」，用游戏原生住房查询交叉核对；屋顶单行平台桥停止后重发仅补空格。

#### 背包管理实机验收

- `./scripts/live-test.ps1 -Case pack-sort,pack-stack` 覆盖离线消息、整理零确认、跨两箱一次确认、收藏与快捷栏、控制者库存隔离。程序集定向运行 `--suite backpack,storage,assistance,intent`。
- 双端检查物品页按钮、任务进行中保留预留物资、采集或探索返程后的一次自主存入，以及自定义 ModItem 数据不同或拒绝合堆时的数量与附加数据。复核远处授权箱路线受阻时的反馈。

#### 跟随中补答制作

仅在需要验证跨任务连续性时运行 `./scripts/live-test.ps1 -Case follow-craft -Difficulty classic -Brief`。测试客户端发送「跟随我」，队友等路时发「帮我制作一套木甲」并问「你怎么还没弄好？」。队友应保留跟随与待答问题，不提前消耗木材。测试场地打开通道，队友追上并站稳后答「改成只用备料」。核对同一制作任务的成功收据、材料差额及三件成品，再发「补充 只用备料」验证旧答失效。交互计数包含最后一条负面对照。

#### 自主行为实机验收

- 无 Key 进入游戏，检查总览模式按钮、普通和测试面板布局。按[逐项授权](guide.md#自主行为与逐项授权)设置低箭量场景，先观察建议去重及未授权时材料不变，再授权并让队友在工作台旁补箭。记录确认次数、取料箱、原料变化与实际箭量。
- 在自主探索期间发「自主授权」，插入进度查询，再答「跟随」。应保留探索并显示待用跟随授权，无额外确认。插入闲聊和拒绝其他提议，观察玩家战斗时的让位、恢复、换令和停止，切换后勤定位确认不攻击。核对授权箱换名、占用及玩家远离时的处理。
- 常规游戏跨昼夜观察任务切换、提醒间隔、冷却与跟随回摆。断开控制者、死亡及重进世界后确认没有旧授权或任务恢复。检查模型请求日志，区分玩家聊天和本地行为决策。

#### 地下探索实机验收

- 跟随连续性按需选择 `follow-reopen`、`follow-sealed`、`follow-wait-replace` 校验平路开通、持续封堵及换令后不恢复。用 `follow-shuttle` 检查单次跟随多段折返。用 `follow-cave` 检查副本已有干燥岩层洞穴，选点不足记为布场阻塞。与预设岔洞 `survey-cave-branch` 区分。
- 隔离专服定向运行 `./scripts/live-test.ps1 -Case survey-corridor,survey-defense,survey-mine,follow-mixed`。核对 `survey` 事件的父任务、最远距离、重新观察次数、采矿分配与实收。标记场景必须保留目标矿，遇敌场景须暂停、自卫命中、恢复同一单并实际回到起点。岩层场景核对两处矿格和背包。混合地形检查入水、出水、再起跳与最终落地。
- `./scripts/live-test.ps1 -Brief -Case survey-long,disk-reload` 分别验证 118 格外铁矿及真实退服重载。采矿布场使用铜短剑、铜镐、木甲、火把、绳索与弱效治疗药。重载前实际观察 17 格外铁矿并回到起点，重启后核对矿格、记忆、可关联的路段与旧授权清除。复杂地下进阶按需运行 `./scripts/live-test.ps1 -Brief -Case survey-cave-branch,survey-broken-return,survey-recall-landing`：分别核对预设双岔洞避开 4 格深水坑经绳索/平台竖井下探采矿返程、返程原桥被破坏后立即失效旧路标并经下层洞道绕路返程、以及封路触发 `return_blocked` 后经 1 次确认授权使用魔镜真实传送回出生点与落点核验。按需单独运行 `./scripts/live-test.ps1 -Soak` 验证持续移动、停止与状态查询。复杂路线另记搜索峰值、换向、重复起跳和卡死情况。

- 在隔离世界选择带岔路、可见矿和墙后矿的洞口，按[使用指南](guide.md)下达有界探索。检查观察范围、暂停自卫、路线受阻换向、低血量回溯及实际返回位置。记下进度和探索记忆，重进后核对历史仍可读且无任务自动恢复。
- 只找矿时观察零破坏，明确授权后核对镐力、实际破坏数和实收入包。准备两件铁甲及部分原料，确认组合任务只补缺口。途中插入查询、拒绝其他提议、停止或换令，分别记录澄清次数、确认次数和最终物资。
- 在可控回程阻断场景检查原生回城实际落点、物品消耗和两端同步，未授权时不得传送。真实模型只提议观察，核对确认前无移动和旧回复被拒。

#### 特殊触发与事件协作实机验收

- 程序集选 `--suite special,summon,fishing,combat,assistance,role,plan,storage`。确认预检不执行，取消和迟到答复不生效，优先收藏电池阻止交互，后勤和禁攻拒绝间接召唤，时间设施复核冷却。
- 专服测试仅用获准的隔离副本。`./scripts/live-test.ps1 -Case special-capture,special-duke,special-queen,special-wall` 核对真实捕获、原生海钓、新首领实例、女皇接战和向导死亡。血肉墙需要副本已有向导。`./scripts/live-test.ps1 -Case special-altar -World "测试世界名"` 中的世界名需替换为 `.local/tModLoader/Worlds` 下已击败世纪之花的隔离档名（不含扩展名，需同时有 `.wld` 与 `.twld`）。脚本沿用原档进度，不满足时记录阻塞。
- `./scripts/live-test.ps1 -Case goblins,event-supply,special-sun,special-moon` 核对实际入侵及控制者木箭增量、快进方向和冷却。送箭依赖前一场旗帜触发的真实入侵。另验双真人并发、等夜期间换令、长波次协防与多端时间同步。

#### 世界进度与角色成长实机验收

- 程序集选择 `--suite growth,pickup-harvest,intent,assistance,plan,storage`，内置模型宿主选 Unit 的 `--suite agent`。模拟模型只验证上下文和提议协议。
- `./scripts/live-test.ps1 -Case grow-armor,grow-ore` 核对无额外确认的木甲穿戴，以及已有铜镐、铁锭 9、铁矿 2、木材 3 和附近熔炉、铁砧时只确认一次、采一块铁矿、返回并手持铁镐。验收绑定本单计划收据、实际库存、矿格、装备属性及交互次数。
- 双端补查后期存档的进度提示、长距离找矿中暂停和交战恢复、多人接管与自用/交付区分。真实模型另经授权后验证开放式需求、确认和迟到响应处理。

#### 复合准备实机验收

- 背包有木剑材料时发送「准备 木剑，只用备料」，应零澄清、零确认。已有成品再下单不耗料。换用「战前准备 木弓、木箭*100，取料 原木箱，最多补采20木材，装备」，一次确认后核对取料、避险恢复、木材余额、实际选中武器和弹药数量。
- 商人处钱币不足但持有木材和凝胶时按[使用指南](guide.md)准备火把，核对一次扣费与缺口制作。另测制作后交付、箱子中途被占用、换令和死亡，确认已提交成果保留、旧任务不恢复。
- 无 Key 时用模糊战前目标补答清单，插入进度查询和闲聊，再取消另一项提议。在线时检查模型提议的物品、授权箱和上限，确认前无写入。换令后迟到答复不能生效。分别记录澄清和确认次数、实际收货及双端表现。

### 7. 内置 C# 模型与创意工坊普通启动
直接从 Steam / tModLoader 启动（不运行 `scripts/play.ps1`）：
- 无 `llm.json` 时离线能力全通，控制面板无测试作弊按钮。
- `/tpamp llm` 查看路径填入真实 API Key（或本机 Ollama）→ `/tpamp llm reload`，连续 3 轮对话记住上下文并结合实时环境；切世界清空记忆。
- 填错 Key 时 `/tpamp chat` 返回友好中文错误且不卡顿帧率；退出世界无残留后台线程。
- 发起口语提议、授权模型技能（如「让模型拾取木材」）与复合计划（`plan wood 10 10`），核对服务端校验与停止取消。

### 8. 环境反应气泡与专项恢复
- **环境反应与面板（暂缓专项）**：先实现单个事件可重复触发，再核对多缩放头顶气泡位置、中文折行、淡出、轻度不刷聊天栏与高优预警同步进聊天栏。
- **Magic Storage 联机专项（暂缓）**：使用 `./scripts/play.ps1 -NormalPlay -MagicStorage` 验证多核心坐标绑定、真人占用/锁网/收藏保护、混合普通箱网络制作与重进。
- **在途宿主失联与异常存档恢复**：真实模型任务进行中令租约 15 秒过期，核对旧单失效与已入包保留；用独立世界副本验证成对 `.wld`/`.twld` 修订错配拒绝与异常退出恢复边界。

---

## 构建与排错速查

### 日志位置与快速取证
日志默认位于 tModLoader 安装目录的 `tModLoader-Logs`（本机常见路径 `F:\SteamLibrary\steamapps\common\tModLoader\tModLoader-Logs`）：

```powershell
$logRoot = 'F:\SteamLibrary\steamapps\common\tModLoader\tModLoader-Logs'
Get-Content -LiteralPath (Join-Path $logRoot 'server.log') -Tail 100
Get-Content -LiteralPath (Join-Path $logRoot 'client.log') -Tail 100
```

加载或联机握手失败另查 `Launch.log` 与 `environment-client.log`。内置宿主初始化、租约和模型错误可在服务端日志中搜索 `[TPA-BuiltIn]`。

### 常见现象排查表

| 现象 | 首先核对 |
| --- | --- |
| 构建或打包失败 | 检查 `-TmlPath` 是否含 `tMLMod.targets` 与 `tModLoader.dll`，`dotnet --list-sdks` 核对 .NET 8；若 `.tmod` 被占用先关闭游戏 |
| 生成/恢复 AI 失败 | 新世界须用 `spawn new`，旧档用 `spawn`；查 `server.log` 是无档、非控制者/房主权限不符，还是 `.wld`/`.twld` 修订错配 |
| 角色停住、顿挫或跳不上去 | 查 `/tpamp status` 与 `server.log` 的坐标及 `route.reason`；开 `TPA_MP_TIMING=1` 观察搜索耗时；画面穿模另开 `/tpamp diag` 对照镜像统计 |
| 有挥动但未计命中 | 以 `server.log` 的 `item-hit` / `projectile-hit` 攻击序号与目标实例为准；固定傀儡须由真人靠近激活；`/tpamp combat` 可开 20 秒选敌采样 |
| 采集、制作、箱务或钓鱼数量不符 | 对照服务端终态收据、实际掉落与库存前后快照，核对是否触及收藏品保护、满包溢出或真人占用宝箱 |
| 穿戴、用药或传送未生效 | 先发「查看整备」查槽位/冷却/条件；虫洞药水核对同色非零队伍与非收藏槽；后勤模式禁攻与 Boss 战切换锁定为预期行为 |
| 模型已配置但未启动 | 用 `/tpamp llm` 检查配置与禁用状态，核对服务端进程是否设置了 `TPA_BUILTIN_AGENT=0`。迁移方法见[在线模型配置](guide.md#三在线模型llm配置) |
| 反馈晚到或未执行 | 按目标 ID 对照接单、`stopRevision`、角色代次与宿主租约；确认是否为非控制者发令或模型等待期间被新指令替换 |

反馈问题请附：`git rev-parse --short HEAD`、`git status --short`、tModLoader 版本、启动模式、指令、预期与实际行为及相关日志片段。

### 单人手动调试入口
独立配置进入单人世界可用 `/tpa spawn`、`/tpa status`、`/tpa right 2`、`/tpa jump`、`/tpa stop`、`/tpa range 25`、`/tpa home`；开发模式下可用 `/tpa equip iron`、`/tpa enemy slime`、`/tpa clear-enemies`。旧单人文件桥与批量脚本已退役。
