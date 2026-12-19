# 游戏机制笔记

各节保留其调用链核对日期。早期调查使用 tModLoader 2026.08.3.0，后续多人基线使用 tModLoader 2026.10.3.1（内置 Terraria 1.4.4.9）。当前运行方式和验收见 [技术设计](technical-design.md) 与 [集中清单](acceptance-checklist.md)。

这是随开发按需补充的小型资料笔记。玩法优先查 [Official Terraria Wiki](https://terraria.wiki.gg/)，代码接入以本机版本和项目实际行为为准；不凭印象填写数值，不预先抓取全站或建设数据库。Wiki 新版本规则不直接当成本机旧版本规则。

## 移动与局部地形（2026-10-22）

按键组合由原生 Player 物理处理，方向跑跳同时设置水平输入和跳跃，不直接改坐标。局部支撑与障碍复用 Collision.SolidCollision，脚下探测使用 acceptTopSurfaces=true 以包含平台；接口签名对照 [tML 2026.08 Collision 文档](https://docs.tmodloader.net/docs/stable/class_collision.html)，并由本机编译和地形实测确认接入。

站在平台上按向下键可下落。单人 `down` 和多人局部导航都能施加原生 `controlDown`；多人正向落地证据见验收清单。实心地面仍按原生碰撞规则处理。地形字符网格用于概览，液体种类和未知区域需另行判断。 [平台规则](https://terraria.wiki.gg/wiki/Platforms)

本机 2026.10.3.1 的普通跳跃采样、平台首个落点和坠落伤害分支见 [第七批专项机制核对](movement-navigation-review.md#7a-现有链路与确认的问题)。当前的动态扩区、空中抓附与解钩仍通过原生输入和接触验证执行。 [第 8.2 批运动设计](technical-design.md#第-82-批动态搜索区域与连续空中状态)

## 初始武器与测试武器

原失败点(2103,295)的现场检查为Grass，上方(2103,294)是Trees，isTreeTrunk=true、frameX=0、frameY=132，CanKillTile=false。本机WorldGen.CanKillTile的树干支撑分支返回false；Player.PickTile随后将本次挖掘伤害置0，因此会按冷却挥镐但既不变泥土也不移除。该规则也见 [Official Terraria Wiki 方块说明](https://terraria.wiki.gg/wiki/Block)，API见 [WorldGen文档](https://docs.tmodloader.net/docs/stable/class_world_gen.html)。修复遵守该规则，未强制移除树或支撑。

单人开发命令 `/tpa equip pick` 发放测试铜镐（`item=3509`，镐力 35）。多人新档通过 `StartingInventory` 初始化经典起始三件，恢复存档时读取原物品。

普通挥动镐接入本机 `ItemCheck_Inner → ItemCheck_OwnerOnlyCode → ItemCheck_UseMiningTools → PickTile`；前两层跳过额外玩家槽位的归属检查作有限适配。工具目标 `Player.tileTargetX/Y` 是共享静态字段，只在本次原生范围检查和挖掘方法调用内替换，并用 finally 恢复；不切换 Main.myPlayer，不写真人鼠标位置。`IsTargetTileInItemRange` 和 `PickTile` 签名见 [tML Player 文档](https://docs.tmodloader.net/docs/stable/class_player.html)，本机IL摘录保存在被Git忽略的 `.local/research`。

本次原生铜镐实测同一草地方块先从type2变为type0泥土，15ticks后才真正移除。仅看到类型变化不能当作挖掉；拾取仍需背包证据。

原生使用和命中链见下方的机制研究。表格用于查物品身份，实机结论统一见集中清单。

| 名称 | 本机 ItemID | 项目实际用途与状态 |
| --- | --- | --- |
| 铜短剑 Copper Shortsword | `CopperShortsword = 3507` | 多人经典发放、默认选中、刺击剑身与固定傀儡原生命中已验；单人仍使用历史测试物资 |
| 铜阔剑 Copper Broadsword | `CopperBroadsword = 3508` | 与铜短剑是不同物品；本项目未验证 |
| 铁阔剑 Iron Broadsword | `IronBroadsword = 4` | 多人隔离夹具下确认史莱姆击杀和同一傀儡的重复挥砍；单人测试装备也已有实测 |
| 木剑 Wooden Sword | `WoodenSword = 24` | 多人支持正常拾取、工作台制作、直接近战；也可作为隔离测试装备 |
| 木弓 Wooden Bow | `WoodenBow = 39` | 多人使用 AI 自有木箭，按原生发射和命中处理 |

本机依据：tML 2026.08.3.0 程序集（本次离线核对使用 `.local/tml/2026.08.3.0` 副本，原安装目录为 `F:\SteamLibrary\steamapps\common\tModLoader`）中 `Terraria.ID.ItemID` 常量；`UICharacterCreation.SetupPlayerStatsAndInventoryBasedOnDifficulty` 的普通初始武器发放使用 3507／3509／3506 并各调用 `Prefix(-1)`。`Player` 构造函数初始化背包物品对象，但不执行建角发装备流程；批次3的 `DemoPlayerSystem.Spawn` 只在多人服务器、发布 actor 之前调用 `StartingInventory`，只发放普通经典三件，失败不留下 AI；单人仍由 `Equip` 向 slot 0 发放测试剑。

单人历史证据来自已退役的批量回归。2026-10-21 的 `.local/test-results/smoke-20261021-215122.json` 记录的是 AI 槽 1 的铁阔剑和木剑命中。多人默认铜短剑的结果另见集中清单。

Wiki 查阅入口：[Copper Shortsword](https://terraria.wiki.gg/wiki/Copper_Shortsword)、[Iron Broadsword](https://terraria.wiki.gg/wiki/Iron_Broadsword)。本次全文访问返回 403，以上物品 ID、建角流程和短剑 useStyle／projectile 路径已由本机程序集确认；不声称已经读取这些条目的全文。

## 死亡与自动重生

玩家死亡后自动重生是队友持续游玩的必要行为，本批已接入。Wiki 入口：[Death](https://terraria.wiki.gg/wiki/Death)、[Spawn](https://terraria.wiki.gg/wiki/Spawn)、[Expert Mode](https://terraria.wiki.gg/wiki/Expert_Mode)。Wiki 的重生位置说明为有效床出生点或世界出生点；专家模式说明普通计时从 10 秒增加至 15 秒。本项目使用本机原生计时，不硬编码这些秒数。

本机依据：`GetRespawnTime` 在普通单人世界给出 600 ticks；`UpdateDead` 对额外槽位也递减 respawnTimer，但实际 Spawn 分支限于本地玩家。本项目在原生 UpdateDead 后为 AI 补调重生，保留同一 Player 和背包。`Spawn(ReviveFromDeath)` 原生恢复生命、位置和出生保护，配合 FindSpawn / CheckSpawn 使用有效出生点，否则回世界出生点。当前 AI 没有设置床的入口，因此只验收世界出生点；中核／硬核和金币惩罚尚不在本批范围。remove → spawn 仍是创建新对象的开发操作，不等同于原角色复活。

## 维护方式

每次只补当前功能用到的结论和来源；遇到误解或 bug 就更正对应条目，不增加重复核对流程。玩法规则、项目实现、已经实测的结果分别写清楚。

当前支持铜短剑刺击、普通原版挥砍、受支持的直射弓和宝石法杖。弓用箭种为木箭、烈焰箭（`FlamingArrow`）和霜冻箭（`FrostburnArrow`）。较早 Host & Play 已观察到铜短剑、木剑、木弓与紫晶法杖命中，新包的起手距离和命中留待复验。枪械、召唤、鞭子和持续引导留待后续。 [当前实现](technical-design.md#角色成长与生存整备) · [原档实机证据](validation.md#2026-12-16-原档实机验收收尾)

## 原生武器机制研究（批次5，2026-11-18）

本节保留 2026-11-18 批次的机制调查及当时证据，依据 tML 2026.08.3.0 程序集与 IL。`useStyle`、`shoot`、`noMelee` 用来辅助辨认命中路径。

### 共用主流程

- `Player.Update` 调用 `ItemCheckWrapped`，后者对每个玩家槽调用 `Player.ItemCheck`；`ItemCheck` 经 `PlayerLoader.PreItemCheck` 进入 `ItemCheck_Inner`。这条外层流程没有按 `Main.myPlayer` 直接跳过整个虚拟槽。
- `ItemCheck_Inner` 开头的 `Main.myPlayer` 门控、`ItemCheck_OwnerOnlyCode` 的 `whoAmI == Main.myPlayer` 门控，以及 `ItemCheck_Shoot` 在非本地时的提前返回，是服务器 AI 需要逐项处理的客户端身份条件。
- `controlUseItem` / `releaseUseItem` 驱动使用输入；`itemAnimation`、`itemTime`、`itemAnimationMax` 和冷却由原生 `ItemCheck` 维护。`ItemCheck_ApplyUseStyle_Inner` 开头有 `Main.dedServ` 早退；专用服务器跳过使用样式的视觉位置／旋转。
- `ItemCheck_GetMeleeHitbox` 在 `Main.dedServ` 时跳过按手持物品帧重算矩形，改用 `itemLocation`（由服务器侧 `ItemCheck_ApplyHoldStyle_Inner` 设置）作为基础；因此服务器近战命中框比本地客户端简化，必须实机确认。
- 直接近战命中走 `ItemCheck_OwnerOnlyCode → ItemCheck_MeleeHitNPCs → ProcessHitAgainstNPC → NPC.StrikeNPC`；`ProcessHitAgainstNPC` 经 `CombinedHooks.OnPlayerHitNPCWithItem` 调用 `ItemLoader.OnHitNPC`、`NPCLoader.OnHitByItem`、`PlayerLoader.OnHitNPCWithItem`。IL 中这些调用没有额外的 `netMode` 早退；服务器模拟是否确实触发仍需实机。
- 射弹武器走 `ItemCheck_Shoot → Projectile.NewProjectile`，owner 由传入的 player 槽位决定；服务器权威 Actor 可以拥有 projectile。射弹命中由 `GlobalNPC.OnHitByProjectile`（服务端、按 owner）观察，不依赖客户端 `ModPlayer.OnHitNPCWithProj`。
- 瞄准：本地客户端主要使用 `Main.mouseX/Y`、`itemRotation` 和 `fullRotation`；专用服务器没有真实鼠标，`useStyle` 位置计算又会被 `dedServ` 跳过。该批次的 AI 输入为水平左右，后续本地目标已对受支持射弹提供目标方向。
- 资源：弓箭的 `useAmmo` 路径在 `ItemCheck_Shoot` 中经 `PickAmmo` 选弹并消耗；魔法武器的魔力检查／消耗在原生物品使用流程内；召唤、鞭子和持续类武器还有各自的特殊分支。本批只研究，不统一抽象。

### 代表性机制

| 类型 | 代表物品 | 原生物品使用路径 | 关键输入／资源 | 关键归属或客户端条件 | 该批次证据 |
| --- | --- | --- | --- | --- | --- |
| 普通挥砍 | Iron Broadsword（4） | `ItemCheck_Inner → ItemCheck_OwnerOnlyCode → ItemCheck_MeleeHitNPCs → ProcessHitAgainstNPC → NPC.StrikeNPC` | `controlUseItem`；无弹药；原生冷却 | `Main.myPlayer` 两处门控；dedServ 近战框使用 `itemLocation` | Host & Play 已验证（隔离测试物资） |
| 短剑刺击 | Copper Shortsword（3507） | `ItemCheck_Inner → ItemCheck_OwnerOnlyCode → ItemCheck_Shoot → CopperShortswordStab(938)` | `useStyle=13`、`shoot=938`、`noMelee=1`；无弹药；原生冷却 | `ItemCheck_Shoot` 非本地早退；服务器射弹 owner | Host & Play 已验证 |
| 弓箭 | Wooden Bow（39） | `ItemCheck_Shoot → PickAmmo → projectile` | 弓与箭 `useAmmo`；消耗箭 | `ItemCheck_Shoot`／瞄准；弹药库存 | 未实现，仅研究 |
| 魔法 | Wand of Sparking（3069） | 原生使用 → `ItemCheck_Shoot` → 魔法 projectile | 魔力检查／消耗；瞄准 | 客户端使用样式、魔力、射弹 owner | 未实现，仅研究 |
| 召唤 | Slime Staff（1309） | 原生使用 → minion 生成／召唤物所有权 | 魔力；召唤槽 | `ItemCheck_MinionAltFeatureUse` 等特殊分支 | 未实现，仅研究 |
| 鞭子 | Bone Whip（5074） | 原生使用 → 鞭击／特殊射弹或命中 | 原生冷却；非普通挥砍 | 特殊命中与客户端表现 | 未实现，仅研究 |

### 本批结论

- 普通挥砍与铜短剑可以共用：`IsAuthoritativeActor` 身份保护、`DemoPlayerSystem.Attack` 输入时长、Stop／Remove／死亡／目标替换清理、`Snapshot` 和 `combatEvents` 观察。
- 两者不能共用同一条命中适配：普通挥砍需要 `ItemCheck_OwnerOnlyCode` 的直接近战门控，铜短剑需要 `ItemCheck_Shoot` 的射弹门控；命中记录也分别是 `item-hit` 与 `projectile-hit`。
- 本批当时仅开放 `IronBroadsword` 和 `CopperShortsword`；后来新增了木剑与木弓，见上表。
- 专用服务器的铁阔剑复用原生挥砍姿势计算和 `UpdateMeleeHitCooldowns`，并避开专属客户端的乐器逻辑。同一个固定傀儡在多条攻击指令下重复触发原生 `item-hit`。
- 铜短剑的横向输入替代专用服务器没有有效操作者的鼠标瞄准。服务器跟踪发射该射弹的 `Player` 对象，放行 NPC 原生命中并广播 `SyncProjectile`。客户端采用原生刺击射弹绘制剑身。
- 原生 `UpdateBuffs` 倒计时和玩家更新中的到期清除限权威 AI 放行。本机程序集已验证。拾取复用 `GrabItems`／`PickupItem` 并广播地面堆叠变化；Host & Play 已确认墓碑入包。

## 物品拆分、放下和浅层挖矿（2026-12-06）

- 本机 `ItemLoader.TransferWithLimit` 克隆来源物品，再调用 tModLoader 的拆分钩子。交付在库存副本上执行，保留不同槽的修饰词和附加数据。 `Item.NewItem(Item)` 克隆输入并执行生成钩子。世界槽位满时原生可能复用旧位置，交付因此预先要求足够空位。
- `Player.ItemCheck_UseMiningTools_ActuallyUseMiningTool` 会按所持工具进入 `Player.PickTile`，后者调用原生方块保护、镐力、破坏和掉落逻辑。采集范围以 AI 接单时的位置为中心，服务器每次挥镐前重验范围、工具和可达性。采集计数属于已确认入包的本次掉落物。
