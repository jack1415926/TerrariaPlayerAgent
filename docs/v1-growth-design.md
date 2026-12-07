# V1.0 资源成长设计与原生机制调查

当前制作与存档调用链核对使用本机 tModLoader 2026.10.3.1（内置 Terraria 1.4.4.9）。按 [V1.0 规格](requirements-v1.0.md) 推进。实机结果在 [验收清单](acceptance-checklist.md) 记录。

## B01 与 B02 采集

`/tpamp goal 帮我收集 10 个木材` 走服务器本地入口。身份绑定世界会话、AI 代次、控制者和停止版本，由 C# 搜索、移动、挥斧和拾取。宿主心跳与本地采集独立；旧模型请求无权操作本地采集任务。

- 搜索以 AI 当前位置为中心，横向 24 格，纵向脚底上 5 格至下 3 格，并限制目标在任务起点左右 48 格内。第一条路线面向草地下的普通森林树，排除侧根、非底部树干、失效或受保护方块。复用原生水平导航、近距跨坎、物品范围和视线检查。
- 从 AI 自有背包选择普通挥动斧。通过 `Player.ItemCheck_Inner → ItemCheck_OwnerOnlyCode → ItemCheck_UseMiningTools → ItemCheck_UseMiningTools_ActuallyUseMiningTool`。最后一步原生处理斧力、命中累积、`WorldGen.CanKillTile`、`KillTile` 和掉落。只在受控服务器角色执行本任务时开启原生归属门控。树干移除后发送局部原生 tile square，地面掉落和拾取走正常物品机制。
- 原生工具调用栈中的树木掉落带有 `EntitySource_TileBreak`。用物品对象和实际地面转移追踪木材。原生拾取前后核对世界剩余与背包变化，连续拾取同一混合叠堆时保留剩余归因，整叠入包只累计其中的任务木材。多个地面堆之间部分转移、外部修改或物品对象无法对账时，进度可能偏低。
- 保留已拾取的正常物品。最多尝试 16 棵树，任务最长 120 模拟秒，单树砍伐至多 10 秒，并有限等待掉落可达和入包。失败、死亡、停止或替换会结束任务。状态快照和服务端日志记录尝试、掉落及增量。

砍伐覆盖普通森林树，实际出手前再次核对无遮挡和原生范围。真人可以正常拾取掉落。浅层镐采集按注册物品、简单实心方块和模组掉落匹配；「向下挖」沿脚边有界推进，可复用走、跳和下穿路线。方块保护和实际掉落决定进度。完整地下通行、其他树种和复杂混合目标留待后续。

## B03 基础制作调查

### 已核实

- 本机 `Recipe.SetupRecipes` 中，木剑为 `WoodenSword = 24`，消耗 7 个普通木材（`Wood = 9`），制作站为 `WorkBenches = 18`。正式实现应查 `Main.recipe` 中启用的注册配方，检查配方被模组更改、禁用或附加条件的情况。
- `Player.AdjTiles()` 按玩家位置建立相邻制作站及液体条件，还可能调用依赖客户端配方 UI 的 `Recipe.FindRecipes`。真人已经放置的工作台可以作为后续验收的制作站。
- `Main.CraftItem(Recipe)` 调用 `Recipe.Create()` 和 `RecipeLoader.OnCraft`。无参 `Recipe.Create()` 从 `Main.player[Main.myPlayer].inventory` 扣料，还读取本地玩家可用的箱子、虚空袋或模组材料，并刷新客户端配方。成品路径涉及客户端鼠标物品。它不能直接作为任意服务器 `Player` 的交易入口。

配方数据及钩子接口见 [tModLoader Recipe](https://docs.tmodloader.net/docs/stable/class_recipe.html) 和 [RecipeLoader](https://docs.tmodloader.net/docs/stable/class_recipe_loader.html)。

### 服务器木剑制作

`/tpamp goal 制作木剑` 在服务器游戏线程处理。调用 AI 的原生相邻制作站检查，匹配启用的注册木剑配方和材料组。在临时库存中预留材料、选择空槽（可复用被完整扣空的槽）并准备带原生修饰词的成品。提交前重验控制权、停止版本和库存，取消旧动作后提交 AI 自有库存，不访问真人背包、箱子、虚空袋或客户端鼠标物品。

已接入 `/tpamp goal 木剑配方`。从 `Main.recipe` 读取启用配方、材料数量、站点与条件说明，并汇总 AI 自有背包的同类型库存。条件说明可能依赖本地玩家，查询不执行条件谓词，也不计算替代配方组的可用数量。

本版支持无自定义条件或制作回调的一件木剑配方。配方带材料消耗回调、制作回调、成品全局创建回调或非单件输出时，服务器在扣料前给出原因。`Recipe.Create(int, int)` 是配方构造器；无参执行流程依赖客户端状态，因此服务器适配直接提交准备好的 AI 库存。尚未验通用制作和带客户端状态的模组配方。

## B04 装备成长

`DemoPlayerSystem.SelectItem` 选现有库存槽位。木剑与铁阔剑共用服务器原生直接近战、挥砍姿势和冷却路径，要求 `Swing`、直接近战和无射弹。验收以指定槽位、攻击序号、木剑类型、目标及原生 `item-hit` 为准。对 AI 自制木剑另核对材料、实际修饰词及退出重进恢复。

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
