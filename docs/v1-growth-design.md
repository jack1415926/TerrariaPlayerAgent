# V1.0 资源成长设计与原生机制调查

当前制作与存档调用链核对使用本机 tModLoader 2026.10.3.1（内置 Terraria 1.4.4.9）。按 [V1.0 规格](requirements-v1.0.md) 推进。实机结果在 [验收清单](acceptance-checklist.md) 记录。

## B01 与 B02 采集

`/tpamp goal 帮我收集 10 个木材` 由现有多人目标入口识别。一个目标使用同一个服务器任务身份，绑定世界会话、AI 代次、控制者、宿主会话和停止版本。Python 宿主维持原有心跳，实时的搜索、移动、挥斧和拾取由 C# 负责。采集期间不发布模型动作邮箱，跟随、自卫和短目标服从同一套停止及替换规则。没有新调度框架。

- 搜索以 AI 当前位置为中心，横向 24 格，纵向脚底上 5 格至下 3 格，并限制目标在任务起点左右 48 格内。第一条路线面向草地下的普通森林树，排除侧根、非底部树干、失效或受保护方块。复用原生水平导航、近距跨坎、物品范围和视线检查。
- 从 AI 自有背包选择普通挥动斧。通过 `Player.ItemCheck_Inner → ItemCheck_OwnerOnlyCode → ItemCheck_UseMiningTools → ItemCheck_UseMiningTools_ActuallyUseMiningTool`。最后一步原生处理斧力、命中累积、`WorldGen.CanKillTile`、`KillTile` 和掉落。只在受控服务器角色执行本任务时开启原生归属门控。树干移除后发送局部原生 tile square，地面掉落和拾取走正常物品机制。
- 原生工具调用栈中的树木掉落带有 `EntitySource_TileBreak`。用物品对象和实际地面转移追踪木材。原生拾取前后核对世界剩余与背包变化，连续拾取同一混合叠堆时保留剩余归因，整叠入包只累计其中的任务木材。多个地面堆之间部分转移、外部修改或物品对象无法对账时，进度可能偏低。
- 保留已拾取的正常物品。最多尝试 16 棵树，任务最长 120 模拟秒，单树砍伐至多 10 秒，并有限等待掉落可达和入包。失败、死亡、宿主会话变化、停止或替换都会结束任务。按任务 ID 记录尝试、掉落及增量，状态快照可读当前或上一条采集结果。

暂未覆盖掌树、雪地树及其他木材类型、地下与多层寻路、地图视野系统或复杂混合意图。局部扫描会读取候选瓦片，实际砍伐前必须再次满足无遮挡和原生距离。真人可以正常拾取掉落。任务不会锁住掉落物。

## B03 基础制作调查

### 已核实

- 本机 `Recipe.SetupRecipes` 中，木剑为 `WoodenSword = 24`，消耗 7 个普通木材（`Wood = 9`），制作站为 `WorkBenches = 18`。正式实现应查 `Main.recipe` 中启用的注册配方，检查配方被模组更改、禁用或附加条件的情况。
- `Player.AdjTiles()` 按玩家位置建立相邻制作站及液体条件，还可能调用依赖客户端配方 UI 的 `Recipe.FindRecipes`。真人已经放置的工作台可以作为后续验收的制作站。
- `Main.CraftItem(Recipe)` 调用 `Recipe.Create()` 和 `RecipeLoader.OnCraft`。无参 `Recipe.Create()` 从 `Main.player[Main.myPlayer].inventory` 扣料，还读取本地玩家可用的箱子、虚空袋或模组材料，并刷新客户端配方。成品路径涉及客户端鼠标物品。它不能直接作为任意服务器 `Player` 的交易入口。

配方数据及钩子接口见 [tModLoader Recipe](https://docs.tmodloader.net/docs/stable/class_recipe.html) 和 [RecipeLoader](https://docs.tmodloader.net/docs/stable/class_recipe_loader.html)。

### 实现前置与一致性

优先调查可显式传入 Player 的原生交易路径。若本版本没有可复用入口，再评审一个只支持注册木剑配方的服务器适配。适配必须隔离材料来源、配方可用性和成品落点；在同一服务器更新内重验身份、工作台、材料和入包空间，确定所有受影响槽位。验证原生配方消耗和创建钩子的副作用、成品修饰词和材料回滚，证明失败不会让扣料或产物单独生效。还要覆盖材料分散在多个槽位、目标被替换、背包空间不足，以及真人库存和鼠标物品保持原状。

已接入 `/tpamp goal 木剑配方`。从 `Main.recipe` 读取启用配方、材料数量、站点与条件说明，并汇总 AI 自有背包的同类型库存。条件说明可能依赖本地玩家，查询不执行条件谓词，也不计算替代配方组的可用数量。

B03 制作执行受阻。程序集中的 `Recipe.Create(int, int)` 是配方构造器。实际执行用无参 `Recipe.Create()`，原生扣料还调用材料与消耗钩子。个别创建钩子可能产生超出背包范围的副作用，需要确认可隔离、可回滚后再接入正常制作。

## B04 装备成长

`DemoPlayerSystem.SelectItem` 选现有库存槽位。木剑与铁阔剑共用服务器原生直接近战、挥砍姿势和冷却路径，要求 `Swing`、直接近战和无射弹。验收以指定槽位、攻击序号、木剑类型、目标及原生 `item-hit` 为准。真人按正常途径得到木剑再交给 AI 可验选槽和攻击。AI 自行制作成长仍依赖 B03。

## B05 世界档案

| 事项 | 当前设计 |
| --- | --- |
| 角色身份 | 首次正常生成分配 AI GUID。虚拟槽位和 ActorGeneration 只用于运行时隔离。稳定角色身份进入存档 |
| 所属世界 | 使用 `Main.ActiveWorldFileData.UniqueId`，区分运行时 `WorldSession.Id`。V1 默认世界绑定，世界副本应按同一个档案的分支处理，禁止默认带装备跨世界 |
| 控制者归属 | 单人 Host & Play 档案由宿主明确认领。Player／Socket token 仅验证当前连接；角色昵称或客户端自报 UUID 只能作提示。多人转让和跨世界迁移需要产品确认 |
| 内容与序列化 | 保存格式版本、世界／AI GUID、世界保存修订号、生命和魔力、成长计数、背包与装备槽位及选中槽。使用 `ItemIO` 和 `TagCompound` 保留物品数据 |
| 保存顺序 | `SaveWorldData` 捕获运行中角色。移除或控制者离线时保留内存档案，待下一次世界保存写入 `.twld`。连接令牌、旧目标和输入都只在运行时存在 |
| 恢复顺序 | 校验版本、世界 GUID 与 `Main.WorldFileMetadata.Revision`。在发布到玩家槽位前恢复库存。首次仅由本机单真人显式 `spawn new` 建档，正常恢复用 `spawn`。武器测试夹具须使用独立世界 |
| 异常退出 | 成对文件修订一致才放行恢复。错配、坏档或未知版本会拒绝角色生成。现阶段由操作者使用 tModLoader 的有效成对备份恢复，自动搜寻旧检查点尚未接入 |

本机 `WorldFile.SaveFileFormatHeader` 先递增并序列化基础世界修订号，`InternalSaveWorld` 写入基础世界后再调用 `WorldIO.Save`。修订校验能拒绝文件代次不一致，世界文件与独立真人角色存档间的物品流转仍需实机检查。掉落到地面但未拾取的物品沿用原生保存语义。序列化参考 [ItemIO](https://docs.tmodloader.net/docs/stable/class_item_i_o.html) 和 [TagCompound](https://docs.tmodloader.net/docs/stable/class_tag_compound.html)。
