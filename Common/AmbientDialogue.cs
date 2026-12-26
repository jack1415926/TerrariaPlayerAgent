using System;
using System.Collections.Generic;
using System.Text;

namespace TerrariaPlayerAgent.Common;

// Pure-C# ambient dialogue pools, edge-triggered reaction state machine, and read-only context summary.
// Deliberately free of Terraria/XNA dependencies so it can be verified deterministically offline.
public enum SpeechChannel : byte
{
    Ambient = 0,
    Alert = 1,
    Companion = 2,
    Player = 3
}

public enum AmbientBiome : byte
{
    Forest = 0,
    Snow = 1,
    Desert = 2,
    Jungle = 3,
    Corruption = 4,
    Crimson = 5,
    Hallow = 6,
    Ocean = 7,
    GlowingMushroom = 8,
    Graveyard = 9,
    Dungeon = 10,
    Temple = 11,
    Shimmer = 12,
    Meteor = 13
}

public enum AmbientDepth : byte
{
    Surface = 0,
    Space = 1,
    Underground = 2,
    Underworld = 3
}

public enum AmbientEvent : byte
{
    None = 0,
    Dawn,
    Nightfall,
    RainStart,
    Thunderstorm,
    Sandstorm,
    WindyDay,
    LanternNight,
    BloodMoon,
    SolarEclipse,
    SlimeRain,
    GoblinArmy,
    PirateInvasion,
    MartianMadness,
    PumpkinMoon,
    FrostMoon,
    InvasionOther,
    BossAppeared,
    BossDefeated,
    BossEscaped,
    BiomeForest,
    BiomeSnow,
    BiomeDesert,
    BiomeJungle,
    BiomeCorruption,
    BiomeCrimson,
    BiomeHallow,
    BiomeOcean,
    BiomeGlowingMushroom,
    BiomeGraveyard,
    BiomeDungeon,
    BiomeTemple,
    BiomeShimmer,
    BiomeMeteor,
    DepthUnderground,
    DepthUnderworld,
    DepthSpace,
    LowHealth,
    RecoveredHealth,
    Respawned,
    TooDark,
    HouseBuilt,
    WarehouseSorted,
    CraftingDone,
    IdleCompanion,
    PlayerLowHealth,
    PlayerDied,
    PlayerRespawned,
    PlayerDrowning,
    PlayerDebuffed,
    PlayerFarAway,
    InventoryAlmostFull,
    ActorDrowning,
    ActorDebuffed,
    SurroundedByHostiles,
    FoundLifeCrystal,
    FoundBoundNpc,
    FoundTravelingMerchant,
    FoundRareCreature,
    FoundTreasureChest,
    BirthdayParty,
    OldOnesArmy,
    LunarPillars,
    HardmodeUnlocked,
    EventEnded,
    AnglerQuestRefreshed,
    FishingRareCatch
}

public readonly struct AmbientSnapshot
{
    public bool DayTime { get; init; }
    public bool Raining { get; init; }
    public bool Thunderstorm { get; init; }
    public bool Sandstorm { get; init; }
    public bool Windy { get; init; }
    public bool LanternNight { get; init; }
    public bool BloodMoon { get; init; }
    public bool Eclipse { get; init; }
    public bool SlimeRain { get; init; }
    public bool PumpkinMoon { get; init; }
    public bool FrostMoon { get; init; }
    public int InvasionType { get; init; }
    public bool PartyActive { get; init; }
    public bool OldOnesArmy { get; init; }
    public bool LunarPillarsActive { get; init; }
    public bool Hardmode { get; init; }
    public bool LogisticsMode { get; init; }
    public bool BossActive { get; init; }
    public string BossName { get; init; }
    public AmbientBiome Biome { get; init; }
    public AmbientDepth Depth { get; init; }
    public int Life { get; init; }
    public int MaxLife { get; init; }
    public int Mana { get; init; }
    public int MaxMana { get; init; }
    public bool Dead { get; init; }
    public bool InDarkness { get; init; }
    public bool PeacefulIdle { get; init; }
    public int NearbyHostiles { get; init; }
    public string Activity { get; init; }

    // Self detailed state
    public int FreeInventorySlots { get; init; }
    public bool HasInventoryInfo { get; init; }
    public bool ActorDrowning { get; init; }
    public string ActorDebuff { get; init; }

    // Human controller (player) state
    public bool HasPlayer { get; init; }
    public int PlayerLife { get; init; }
    public int PlayerMaxLife { get; init; }
    public bool PlayerDead { get; init; }
    public bool PlayerDrowning { get; init; }
    public string PlayerDebuff { get; init; }
    public float PlayerDistancePx { get; init; }

    // Local visible discovery summary (for LLM chat context & dynamic formatting)
    public string DiscoveryLabel { get; init; }
    public string NearbyHighlights { get; init; }

    // Event lifecycle, angler quest & fishing milestone context
    public string EndedEventName { get; init; }
    public bool AnglerQuestAvailable { get; init; }
    public string AnglerQuestName { get; init; }
    public string CatchLabel { get; init; }
}

public readonly record struct AmbientSpeech(
    AmbientEvent Event,
    SpeechChannel Channel,
    string Text,
    bool MirrorToChat,
    bool ShowBubble);

public static class AmbientDialogue
{
    private static readonly IReadOnlyDictionary<AmbientEvent, string[]> Pools =
        new Dictionary<AmbientEvent, string[]>
        {
            [AmbientEvent.Dawn] =
            [
                "天亮了，僵尸和恶魔眼总算下班了。",
                "太阳出来了，视野亮堂多了，可以放心出门干活。",
                "熬过一晚上了，外面总算清静下来。",
                "天蒙蒙亮了，今天打算先探图、挖矿还是盖房？",
                "大白天赶路踏实多了，趁视野好赶紧把地表活儿干完。",
                "早上好，外头的夜班怪都散场了。",
                "天一亮安全感直接拉满，咱这就出发？",
                "太阳升起来了，趁白天多攒点木材和矿石吧。",
                "终于天亮了，昨晚外面动静可不小。"
            ],
            [AmbientEvent.Nightfall] =
            [
                "天黑了，出门带好火把，希望向导今晚别乱开门。",
                "太阳下山了，僵尸和恶魔眼马上就该出来晃悠了。",
                "天擦黑了，咱是接着摸黑干，还是先回屋避避风头？",
                "入夜了，待会儿天上会掉坠落之星，路上顺手多捡几颗。",
                "天黑得真快，光线不够的地方多插几根火把。",
                "夜幕降临了，外面开始刷怪，咱尽量别走太散。",
                "傍晚一过就该轮到恶魔眼贴脸了，武器顺手放快捷栏吧。",
                "入夜了，如果打算下矿的话，其实晚上待在地下反而省心。",
                "天全黑了，回家整理下背包或者直接出去刷点晶状体都行。"
            ],
            [AmbientEvent.RainStart] =
            [
                "下雨了，等会儿飞鱼和雨伞史莱姆该满地乱蹦了。",
                "这雨下得视野有点糊，不过听着雨声还挺解压的。",
                "下起雨来了，幸好泰拉瑞亚里淋雨不会感冒掉血。",
                "雨天路倒是不滑，就是飞鱼总爱贴脸蹭一下。",
                "又下雨了，等入夜后地表还会刷雨衣僵尸呢。",
                "雨落下来了，地表看着挺有氛围，就是刷怪稍微烦人点。",
                "这雨一时半会儿停不了，要不趁现在下洞挖会儿矿？",
                "下雨天钓鱼有渔力加成，正好适合去水边甩几竿。"
            ],
            [AmbientEvent.Thunderstorm] =
            [
                "外面打雷了，还好这游戏里站树底下不会被劈。",
                "雷暴天来了，这闪电劈得天一闪一闪的。",
                "风大雨大的，雷声听着怪唬人，出门留神飞鱼和愤怒蒲公英。",
                "这雷暴下得真猛，电闪雷鸣加上雨幕视野糊得很。",
                "电闪雷鸣的，看着像要出大事，其实也就怪稍微多点。",
                "外面雷雨交加，咱干脆先在屋檐下缓两秒？",
                "打雷配大风，今天的天气存在感可太强了。",
                "雷暴来了，天暗得跟提前入夜似的。"
            ],
            [AmbientEvent.Sandstorm] =
            [
                "起沙尘暴了，这风沙糊得眼都睁不开，走慢点。",
                "沙尘暴来了，逆风走感觉跟原地踏步似的。",
                "沙漠刮大风了，小心里面的愤怒翻滚怪趁乱扑过来。",
                "黄沙漫天的，走位会受风向影响，打怪别靠太近。",
                "沙尘暴视野太差了，一不小心就容易一脚踩进沙坑里。",
                "这风沙吹得真带劲，要是没必要穿沙漠咱可以绕一下。",
                "风沙把路都遮得差不多了，紧跟着点别走散。",
                "沙尘暴天气里沙漠怪会变多，手里武器捏紧。"
            ],
            [AmbientEvent.WindyDay] =
            [
                "今天风不小，天上飘着的大风气球怪看着还挺喜感。",
                "大风天了，草木都在乱晃，出门正好透透气。",
                "这风吹得蒲公英满天飞，小心别惹到愤怒蒲公英。",
                "大风天草地上经常能碰到风筝和小动物，看着挺热闹。",
                "今天风速够大，气球挂着史莱姆在天上晃来晃去的。",
                "风把草和树叶吹得呼呼响，天上风筝飘得老高。",
                "树叶被吹得哗哗响，这种天气逛地图倒挺舒服。",
                "大风天来了，天上飘过气球怪的时候顺手打下来还能拿点东西。"
            ],
            [AmbientEvent.LanternNight] =
            [
                "灯笼夜来了，天上飘满孔明灯还挺好看的。",
                "今晚是灯笼夜，运气有加成，刷怪和钓鱼掉率都更友好。",
                "满天都是灯笼，打完硬仗之后看这个还挺治愈。",
                "灯笼升起来了，难得今晚既浪漫又能加点掉率。",
                "抬头看看，整个夜空都在飘灯笼，截张图都好看。",
                "灯笼夜的氛围真不错，今晚感觉手气会很顺。",
                "有灯笼在天上飘着，连夜晚都没那么阴森了。",
                "今晚运气加身，要不顺手去刷点平时老不出货的怪？"
            ],
            [AmbientEvent.BloodMoon] =
            [
                "月亮红了……行，今晚门肯定关不住，赶紧拿土块堵上吧。",
                "血月来了，家门口马上要变成僵尸开会现场。",
                "红月亮升起来了，今晚别指望安生干活，抄家伙吧。",
                "血月！把门顶住，或者干脆出去跟它们拼了。",
                "血月升起来了，连兔子和金鱼待会儿都得变红眼咬人。",
                "今晚是血月，刷怪率翻倍，家里 NPC 得稍微照看一下。",
                "红彤彤一片，血月来了，记得提前把血药备齐。",
                "血月降临！要是还没准备好硬刚，先躲地下挖矿也行。"
            ],
            [AmbientEvent.SolarEclipse] =
            [
                "日食来了，大白天比晚上还热闹，咱别走太散。",
                "太阳被挡住了，这波怪的伤害可不低，小心应付。",
                "日食！家里 NPC 先保住，怪全冲着这边来了。",
                "大白天突然黑成这样——日食来了，注意躲死神穿墙！",
                "日食降临，这波怪血厚攻高，药水和站位都要跟上。",
                "太阳没了，日食怪物全涌上来了，先找个开阔好走位的地方。",
                "日食来了！要是能刷出断裂英雄剑或者死神镰刀就赚大了。",
                "这波日食不好惹，咱们背靠背慢慢清，别被包围了。"
            ],
            [AmbientEvent.SlimeRain] =
            [
                "天上下史莱姆了，等会儿怕不是连史莱姆王都得来串门。",
                "史莱姆雨来了，正好顺手攒点凝胶回去做火把。",
                "史莱姆跟下饺子一样往下掉，这下凝胶管够了。",
                "天空开始掉史莱姆了，粉史莱姆要是有刷出来记得优先打。",
                "史莱姆雨！清够数量史莱姆王就会跳出来，提前备好血药。",
                "满天都在下史莱姆，虽然单只不疼，但扎堆撞过来也挺烦。",
                "这天气真离谱，天上下的是史莱姆不是雨，正好顺手刷一波。",
                "史莱姆雨开始了，咱拉到平地上清起来更顺手。"
            ],
            [AmbientEvent.GoblinArmy] =
            [
                "哥布林军队杀过来了，先顶住这波，打完就能去地下找哥布林工匠了。",
                "哥布林入侵！小心哥布林巫士的混沌球穿墙，挥武器能直接打掉。",
                "哥布林军队到家门口了，准备好接战！",
                "哥布林来了，别让他们把门全拆了，咱到外面开阔点的地方迎敌。",
                "满地的尖刺球马上就要来了，哥布林盗贼和战士很爱冲脸。",
                "哥布林军队压境了，清完这波就能解锁重铸和工匠作坊啦。",
                "注意高处的哥布林弓箭手和闪现的巫士，先把远程点掉！",
                "哥布林入侵开始，慢慢拉扯清进度条，别贪刀被集火。"
            ],
            [AmbientEvent.PirateInvasion] =
            [
                "海盗入侵来了，这群人火力挺猛，别站原地吃炮弹。",
                "海盗杀过来了，小心鹦鹉和海盗神射手，注意找掩体。",
                "海盗大军压境了，顶住这波说不定能掉好东西和一堆金币。",
                "海盗入侵！等会儿天上可能还要飞来荷兰飞盗船，留神头顶。",
                "海盗船长和弩手伤害都很高，咱别在狭小房间里硬扛。",
                "满屏幕海盗冲过来了，清完这波保底能捡一包金家具。",
                "海盗入侵开始，优先拉开距离处理远程，别被近战围死！",
                "小心炮击和连发子弹，稳住血线慢慢把入侵进度推完。"
            ],
            [AmbientEvent.MartianMadness] =
            [
                "火星暴乱来了！小心火星飞碟的死亡射线，找有屋顶的地方躲一躲。",
                "外星人打过来了，这波激光和导弹满天飞，走位拉满！",
                "火星人入侵开始了，注意特斯拉炮塔和走地机甲，伤害很夸张。",
                "火星暴乱！打完火星飞碟说不定能出宇宙车钥匙，拼一把。",
                "天上全是飞碟和无人机，别站空地发呆，赶紧找掩体拉扯。",
                "外星舰队压境了，这波强度不低，药水别省着喝。",
                "火星人来了，把护盾和走位准备好，优先点掉天上的飞碟！",
                "火星暴乱触发了，咱注意互相照应，别被电圈困住。"
            ],
            [AmbientEvent.PumpkinMoon] =
            [
                "南瓜月升起来了！今晚主打一个怪海战术，注意走位别被围住。",
                "南瓜月开始了，哀木和南瓜王待会儿全要出场，药水准备好了吗？",
                "月亮变成南瓜脸了，波次越往后越猛，咱们尽量拉在开阔场地打。",
                "南瓜月降临！清怪速度要跟上，争取今晚多冲几波。",
                "小心哀木的穿墙火球和烈焰波，站位别死磕地面。",
                "南瓜月来了，今晚估计一刻都停不下来，全力输出吧！",
                "万圣节气氛拉满了——就是这群树精和稻草人下手太重。",
                "南瓜月开启，注意血线和饰品增益，撑过这波收获肯定丰厚。"
            ],
            [AmbientEvent.FrostMoon] =
            [
                "霜月来了！常绿尖叫怪、圣诞坦克和冰雪女王马上轮番上阵。",
                "霜月升起来了，今晚火力密度极高，走位一刻都不能停。",
                "霜月降临！注意躲松针弹幕和冰柱，别站桩吃满伤害。",
                "圣诞主题听着挺喜庆，但霜月的怪打人是真不讲道理。",
                "霜月开始了，咱们拉开距离持续输出，注意及时喝药。",
                "这波霜月弹幕会很密，尽量保持机动性，别被卡在角落里。",
                "霜月开启！趁现在状态满，能推多少波算多少波。",
                "寒风配弹幕，霜月来了，注意盯紧自己的血条！"
            ],
            [AmbientEvent.InvasionOther] =
            [
                "外面来入侵事件了，准备迎战，别让怪把家里冲乱了。",
                "大批敌怪冲过来了，咱先稳住阵脚慢慢清。",
                "入侵事件刷出来了，注意走位和血量！",
                "敌军压境，先把战场拉到家门口稍微开阔一点的地方。",
                "外面打起来了，别让怪把 NPC 全扬了，咱们顶上去。",
                "事件开始了，看清弹幕和刷怪方向，别被前后夹击。",
                "这波怪数量不少，稳扎稳打把进度条推满就行。",
                "入侵警报拉响，武器药水检查一下，准备开清！"
            ],
            [AmbientEvent.BossAppeared] =
            [
                "{boss}来了！拉开身位，注意躲弹幕和冲撞。",
                "小心，{boss}刷出来了，药水和走位准备好了吗？",
                "{boss}现身了，你注意走位和血量，小心别被贴脸！",
                "大的来了——{boss}出现，这波咱们稳着打！",
                "{boss}已经进场，别贪刀，看清它的攻击前摇再出手。",
                "警报！{boss}就在附近，先拉开空间别被贴脸秒了。",
                "{boss}冲过来了，状态药水该喝就喝，别省！",
                "正主登场了，{boss}来了，咱们稳住节奏拿下它！",
                "{boss}刷出来了，尽量往平地或战斗平台上拉。"
            ],
            [AmbientEvent.BossDefeated] =
            [
                "总算拿下了，刚才那波打得手心直冒汗。",
                "搞定！喘口气，记得把战利品和宝藏袋收好。",
                "Boss 解决掉了，这波配合还挺像那么回事。",
                "呼，打完了，赶紧回点血整理一下背包。",
                "拿下！看看这次掉了什么好装备，手气怎么样？",
                "终于倒下了，刚才好几次走位都挺惊险的。",
                "漂亮，这场硬仗打赢了，咱先休整一下。",
                "Boss 清掉了，战利品别漏在地上，去摸一下包吧。"
            ],
            [AmbientEvent.BossEscaped] =
            [
                "Boss 退场跑掉了……没事，咱整理下装备回头再找它算账。",
                "差一点就留住了，让它给溜了，下次准备更充分点再来。",
                "Boss 消失了，先喘口气补满状态，不算亏。",
                "跑得还挺快，正好趁现在修整一下场地和药水。",
                "这次没打完让它脱战了，下次咱把平台铺宽点再开。",
                "Boss 撤了，还好人都还在，缓一缓继续。"
            ],
            [AmbientEvent.BiomeForest] =
            [
                "回到森林了，还是这儿看着顺眼，绿油油的最安心。",
                "走出去了，一听见森林 BGM 整个人都放松下来。",
                "回到开荒老家这一带了，这儿最适合歇脚。",
                "还是森林最亲切，到处都是树和普通史莱姆，看着就踏实。",
                "回到熟悉的地表森林了，空气都感觉清新不少。",
                "逛了一大圈回来，果然还是森林最让人松一口气。",
                "又见绿草地了，需要补木材的话顺手就能砍几棵。",
                "回到森林地带，这边怪温柔多了，正好整理下东西。"
            ],
            [AmbientEvent.BiomeSnow] =
            [
                "进雪原了，白花花一片，看着就觉得冷飕飕的。",
                "到雪地了，脚下冰面有点滑，急停的时候小心刹不住车。",
                "雪原这边风挺凉，顺路看看能不能碰到冰雪史莱姆。",
                "满地都是雪和针叶树，这儿的木头做建筑其实还挺好看。",
                "进冰雪群系了，雪地下面冰洞挺多，小心薄冰踩碎掉下去。",
                "雪原视野挺干净，就是掉进冰水里游起来有点费劲。",
                "到雪地了，要是碰上暴风雪，冰雪巨人可不好惹。",
                "踩在雪地上的声音挺脆的，就是看着有点冻人。"
            ],
            [AmbientEvent.BiomeDesert] =
            [
                "到沙漠了，沙块下面容易塌方，挖的时候看着点头顶。",
                "进沙漠了，仙人掌和秃鹫挺多，赶路留神脚下蚁狮。",
                "沙漠这边视野挺空旷，就是动不动就有仙人球滚过来。",
                "踏进沙地了，地下沙漠的蚁狮幼虫和马蜂可比地表凶多了。",
                "沙漠里的沙子一挖就往下掉，掏矿的时候别把自己埋了。",
                "到沙漠了，顺路可以瞅瞅附近有没有金字塔或者绿洲。",
                "满眼都是沙丘，在这儿跑图还挺容易碰到沙尘暴的。",
                "进沙漠地带了，小心从沙子里钻出来的蚁狮吐沙球。"
            ],
            [AmbientEvent.BiomeJungle] =
            [
                "进丛林了，这里的怪可比外面凶多了，步子放稳点。",
                "到丛林了，丛林史莱姆、蝙蝠和食人怪都很缠人，留神草丛。",
                "丛林地形又深又绕，多插点路标火把别迷路了。",
                "踏进丛林了，下面蜂巢和马蜂毒刺挺麻烦，血药备足。",
                "丛林开荒期算是经典劝退区，咱慢点推，别一头扎进怪堆。",
                "到处都是藤蔓和水洼，丛林里跳落点记得先看清楚。",
                "到丛林了，顺手可以留意一下红木和丛林孢子。",
                "丛林怪的伤害一直偏高，尽量别在窄洞里被前后夹击。"
            ],
            [AmbientEvent.BiomeCorruption] =
            [
                "一进腐化之地，音乐瞬间就阴间起来了，脚下看着点大裂谷。",
                "到腐化了，噬魂怪又要贴脸追人，尽量别被围在坑底。",
                "腐化之地坑太深了，没防摔装备千万别直接往下跳。",
                "满地紫黑紫黑的，腐化裂谷跳过去的时候算好助跑距离。",
                "进腐化之地了，下面暗影珠砸三颗就会叫出世界吞噬怪，别手滑。",
                "噬魂怪飞得又快又密，在腐化赶路尽量别停在半空挨撞。",
                "到腐化了，这儿的黑檀石普通铜镐可挖不动，得靠炸弹或更好的镐。",
                "腐化地形坑坑洼洼的，路过的话铺几块平台会好走很多。"
            ],
            [AmbientEvent.BiomeCrimson] =
            [
                "猩红之地这配色每次看都挺掉理智，拿完东西咱赶紧撤。",
                "进猩红了，脸怪和猩红喀迈拉都很缠人，留神身后。",
                "猩红这儿到处红彤彤的，斜着往下的洞口挺深，走路慢点。",
                "到猩红之地了，血爬虫爬墙很快，在洞里记得看头顶和墙壁。",
                "猩红心砸三颗会召唤克苏鲁之脑，没准备好的话先别急着敲。",
                "进猩红了，这儿的音乐和画风压迫感拉满，咱速战速决。",
                "猩红之地的怪普遍有点硬，别同时拉太多只过来。",
                "踏进猩红区域了，猩红矿和猩红石都要高镐力或者炸弹才好处理。"
            ],
            [AmbientEvent.BiomeHallow] =
            [
                "进神圣之地了，别被彩虹和童话配色骗了，这儿的怪下手贼狠。",
                "神圣之地的风景看着挺梦幻，就是妖精和独角兽冲撞太疼了。",
                "到神圣之地了，草地蓝汪汪的挺好看，但千万别放松警惕。",
                "神圣区域夜晚要小心七彩草蛉，没准备好可千万别手贱打死它。",
                "独角兽跑起来比人还快，在神圣平地赶路注意听冲锋动静。",
                "进神圣了，妖精尘和独角兽角以后做药做装备都挺有用。",
                "表面看着人畜无害，其实神圣之地每只怪都是狠角色。",
                "到神圣群系了，要是下到地下神圣，还能顺手采点水晶碎块。"
            ],
            [AmbientEvent.BiomeOcean] =
            [
                "走到海边了，都已经到地图尽头啦，吹吹海风挺舒服。",
                "到海洋了，水里鲨鱼和水母可不客气，下水前先看看氧气。",
                "海边景色真不错，顺手搜搜海底水中箱也不亏。",
                "终于走到海滩了，看看沙滩上有没有昏迷的渔夫。",
                "大海就在眼前，这边挺适合以后建个海边钓鱼点。",
                "到海洋群系了，海面开阔得很，以后打猪龙鱼公爵也是在这儿。",
                "踩到软绵绵的沙滩了，歇两秒听听海浪声。",
                "海边风景真治愈，就是水底氧气耗得快，下潜别太贪。"
            ],
            [AmbientEvent.BiomeGlowingMushroom] =
            [
                "发光蘑菇地！这儿的 BGM 魔性又带感，蓝汪汪的挺好看。",
                "撞见发光蘑菇地了，蘑菇记得顺手收一点，以后做药做装备都用得上。",
                "蓝蘑菇地里自带微光，视野比普通洞穴舒服多了。",
                "进蘑菇群系了，小心孢子僵尸和孢子蝙蝠，贴脸撞人挺烦。",
                "看到这片发蓝光的巨型蘑菇，就知道离生命水晶和宝箱通常不远了。",
                "发光蘑菇地一直挺有辨识度，以后还能顺手建个地表蘑菇地请松露人。",
                "蓝莹莹一片真养眼，顺路看看草地上有没有发光蜗牛。",
                "到蘑菇地了，这儿刷怪速度不慢，捡蘑菇的时候留神周围。"
            ],
            [AmbientEvent.BiomeGraveyard] =
            [
                "起雾了……周围墓碑太多都凑成墓地了，回头记得敲掉几块。",
                "这儿阴森森的，墓地群系大白天也会刷僵尸和鬼魂，咱别久留。",
                "墓碑堆成墓地了，这画面一看就知道之前战况挺惨烈。",
                "画面都灰蒙蒙的了，拆几块墓碑就能把墓地环境消掉。",
                "进墓地了，小心掘墓鬼丢土块，而且敲墓碑的时候也可能冒出鬼魂。",
                "雾气这么重，肯定附近插了七八块墓碑了。",
                "墓地环境倒是能解锁一些特殊配方，不过平时住家边上还是清掉比较好。",
                "这阴沉沉的 BGM 一响起来，我就知道附近墓碑超标了。"
            ],
            [AmbientEvent.BiomeDungeon] =
            [
                "到地牢了！要是还没打败骷髅王，千万别往深处冲，地牢守卫一巴掌就秒人。",
                "进地牢了，里面全是尖刺、水蜡烛和上锁金箱，走路一定慢点。",
                "地牢里头骷髅法师和诅咒骷髅头会穿墙丢弹幕，注意听声躲避。",
                "地牢的墙砖很结实，里面有不少金箱和好东西，记得带金钥匙。",
                "踏进地牢了，小心脚下的尖刺和隐藏的破裂地牢砖，一踩就塌。",
                "地牢光线暗、通道窄，顺手把水蜡烛拆掉能少刷不少怪。",
                "这里就是地牢了，打怪掉的骨头以后做死灵盔甲还挺有用。",
                "地牢里拐角容易藏机关和怪，咱推进别太急。"
            ],
            [AmbientEvent.BiomeTemple] =
            [
                "进丛林神庙了！这儿满地都是压力板、尖球和烈焰陷阱，一步都别乱踩。",
                "到神庙内部了，蜥蜴人和飞蛇血又厚打人又疼，稳着推。",
                "神庙砖硬得很，走过道的时候优先看脚下有没有压力板。",
                "丛林神庙机关密度全游戏数一数二，带个钢丝钳或看清电线会省心很多。",
                "进神庙了，前面祭坛就是打石巨人的地方，咱们先清清沿路陷阱。",
                "这儿气氛挺肃穆，就是飞蛇从墙角钻出来太阴间了。",
                "神庙箱子里能摸到丛林蜥蜴电池，记得沿路搜一搜。",
                "小心尖刺球陷阱！在神庙窄道里挨一下可不是闹着玩的。"
            ],
            [AmbientEvent.BiomeShimmer] =
            [
                "找到微光了！这片以太湖亮晶晶的，扔装备和物品进去还能嬗变。",
                "哇，撞见微光群系了，小心别直接一头栽进微光液体里，会相位穿墙掉下去的。",
                "以太微光！好多永久强化道具和饰品转化都要靠这池水。",
                "发现微光湖了，记住这个坐标，以后做东西转化材料方便得很。",
                "这片星光点点的水池就是微光了，掉进去会一路穿砖往下坠，站稳点。",
                "微光群系的 BGM 真空灵，总算把世界里的以太池找着了。",
                "站微光边上小心被怪撞进去，穿到下面的洞里可不好爬回来。",
                "以太微光到手！回头可以把多余的饰品拿来试试嬗变。"
            ],
            [AmbientEvent.BiomeMeteor] =
            [
                "到陨石坑了！没戴黑曜石骷髅头的话，直接踩陨石块会持续烫伤掉血。",
                "满地冒烟的陨石矿，流星头会穿墙飘过来，注意边清边挖。",
                "陨石砸出来好大一个坑，铺层普通方块垫脚或者喝黑曜石皮药水再挖吧。",
                "进陨石区了，流星头刷得挺勤，别光顾着挥镐忘了身后。",
                "这片陨石矿够做一套流星盔甲和太空枪了，小心烫脚。",
                "陨石块踩上去滋滋冒火，垫两块木头或石头站上面挖最稳妥。",
                "流星头贴脸会挂燃烧，先把刷出来的几只清掉再开工。",
                "好家伙，陨石把地形炸得稀碎，挖矿的时候顺便留神脚下火光。"
            ],
            [AmbientEvent.DepthUnderground] =
            [
                "下洞了，走路留点神，这游戏最防不胜防的就是头顶巨石。",
                "进地下了，听着洞穴 BGM，总觉得前面阴影里藏着压力板。",
                "到地底了，看到矿脉、黄金箱和生命水晶记得叫我一声。",
                "地下地形七拐八绕的，多留点照明，别一脚踩进机关里。",
                "进洞穴层了，见到孤零零摆在平地上的宝箱先看周围有没有炸药和巨石。",
                "地下矿多归矿多，蝙蝠和骷髅老爱从黑影里钻出来偷袭。",
                "下到地下了，顺手多插点沿路火把，回头找路也方便。",
                "洞穴深处说不定能撞见被绑住的哥布林工匠或者机械师，留意一下。",
                "地下到处都是黑漆漆的岔路，咱步子放稳点慢慢探。"
            ],
            [AmbientEvent.DepthUnderworld] =
            [
                "到地狱了，脚下全是岩浆，掉下去可没人捞。",
                "地狱这儿热得慌，以后顺手铺条长桥打血肉墙也方便。",
                "恶魔和熔岩史莱姆都在附近转悠，别光顾着挖狱石忘了看脚下。",
                "小心巫毒恶魔！没准备好的话千万别手滑把向导巫毒娃娃掉岩浆里。",
                "到地底最深处了，黑曜石建筑里有不少暗影箱，带暗影钥匙能开。",
                "地狱里的熔岩史莱姆死后会爆出一小滩岩浆，打完别立刻贴上去捡东西。",
                "这儿满屏火光，挖狱石会冒岩浆，记得先喝黑曜石皮药水。",
                "进地狱层了，骨蛇会钻地冲出来，听见挖土声就准备跳开。",
                "终于下到地狱了，空气看着都滚烫，站位一定离岩浆远点。"
            ],
            [AmbientEvent.DepthSpace] =
            [
                "飞上太空了！重力变轻飘飘的，小心鸟妖围过来。",
                "到高空了，这里跳一下能飘老远，注意看看附近有没有漂浮岛。",
                "上太空了，这高度要是进了困难模式还得防着飞龙，留神天上。",
                "天都黑成星空了，低重力下跳太高小心摔下去找不到落脚点。",
                "到云层上面来了，看看能不能摸到空岛上的天域箱。",
                "太空里鸟妖丢羽毛挺烦人的，顺手清理一下别被围殴。",
                "好轻飘飘的感觉，在这儿铺天桥跑图倒是挺省事。",
                "飞到世界顶层了，视野开阔得不行，就是鸟妖太热情。"
            ],
            [AmbientEvent.LowHealth] =
            [
                "我血快见底了（剩 {hp}），先拉扯一下别硬扛！",
                "有点撑不住了（生命 {hp}），先避一避等药水冷却。",
                "这波伤害太疼了，我只剩 {hp} 血，先缓一口气！",
                "残血告警（{hp}），快帮我掩护一下！",
                "血条告急（{hp}），再挨两下就得留墓碑了！",
                "我这边只剩 {hp} 血了，先往后退半步回口状态。",
                "快顶不住了（{hp}），稍微拉开点距离喘口气！"
            ],
            [AmbientEvent.RecoveredHealth] =
            [
                "血量拉回来了，刚才差点就交代在那儿了。",
                "缓过来了，状态稳住了，可以继续。",
                "好险，总算把血线抬上来了。",
                "回满一口气，刚才那波真是刀尖上跳舞。",
                "血条安全了，可以接着干活或者接着打。",
                "稳住了稳住了，差点以为要回出生点报到了。",
                "药水和回血起效了，现在状态好多了。"
            ],
            [AmbientEvent.Respawned] =
            [
                "复活了，我刚才是不是又给地图贡献了一块墓碑？",
                "回来了，装备都在，刚才那波属实大意了。",
                "缓过来了，走，把场子找回来。",
                "重新报到，下次一定注意走位，不贪刀了。",
                "从出生点爬回来了，刚才那下伤害属实没料到。",
                "又是一条好汉！等我归队，咱们接着来。",
                "复活完毕，希望我刚才掉的钱没被怪顺走太多。",
                "回血满状态复活了，刚才那波算交学费。"
            ],
            [AmbientEvent.TooDark] =
            [
                "这里黑得伸手不见五指，咱要不要插两根火把？",
                "太暗了，前面有没有坑和陷阱根本看不清。",
                "摸黑走有点瘆人，扔根荧光棒照照路吧。",
                "四周黑漆漆一片，万一前面藏着巨石压力板可就糟了。",
                "光线太差了，插根火把照亮一下安全多了。",
                "这黑得连脚下台阶都快看不清了，借点光吧。",
                "摸黑探路容易撞进怪怀里，点点火光稳妥点。"
            ],
            [AmbientEvent.HouseBuilt] =
            [
                "房子成型了！虽然是经典火柴盒，但能住人就行。",
                "木屋搞定了，总算不用整天在外面风吹雨打啦。",
                "新屋子盖好了，看看过会儿哪个 NPC 先搬进来住。",
                "完工！墙、门、桌椅、火把都齐活了，标准的泰拉瑞亚精装房。",
                "住房检查通过了，又有新住户可以入驻了。",
                "又多了一间安全屋，晚上总算多处落脚的地方。",
                "新房子落成，回头再顺手多放几个箱子就能当仓库用了。",
                "搞定收工，简洁实用，NPC 应该挑不出毛病。"
            ],
            [AmbientEvent.WarehouseSorted] =
            [
                "仓库理顺了，箱子分类和名称都帮你规整好了。",
                "箱子都分门别类收拾妥当，回头找材料省事多了。",
                "整理完工！强迫症看着这一排整齐的箱子应该会很舒服。",
                "仓库收拾利索了，空出来的格子回头又能囤不少货。",
                "东西都归位了，以后想查什么材料直接问我就行。",
                "一通大扫除搞定，箱子总算不再乱成一锅粥啦。"
            ],
            [AmbientEvent.CraftingDone] =
            [
                "清单上的东西都做齐了。",
                "制作完工！趁热检查一下成果，看看还缺不缺别的。",
                "这批制作已经完成。",
                "装备和物品都做好啦，有下一批需求随时吩咐。",
                "制作搞定，成果已经记下了。",
                "全都打造完毕，这波后勤还算给力吧。"
            ],
            [AmbientEvent.IdleCompanion] =
            [
                "这会儿风平浪静的，咱下一步打算干嘛？挖矿、盖房还是理箱子？",
                "先在这儿歇口气，你要去哪儿或者干嘛直接叫我。",
                "趁现在清静，正好可以整理下背包或者看看配方。",
                "我在这儿候着呢，随时可以出发。",
                "难得这么安生，要不顺手把箱子理一理，或者去探探没开过的图？",
                "歇够了喊我一声就行，砍树、挖矿、整理箱子、做装备我都能搭把手。",
                "现在挺太平的，你想先囤点物资还是出门转转？",
                "先原地待命，有新安排直接发指令或者聊两句就行。",
                "风平浪静的，正好喘口气规划下接下来的事。"
            ],
            [AmbientEvent.PlayerLowHealth] =
            [
                "你血条快见底了（剩 {playerHp}），赶紧拉开距离喝药！",
                "小心，你只剩 {playerHp} 血了，先撤半步回口状态！",
                "你血线太危险了（{playerHp}），别硬撑，赶紧补一口！",
                "注意血量！你那边就剩 {playerHp} 了，保命要紧！",
                "你快残血了（{playerHp}），先躲一下等药水冷却吧！",
                "血条告急啊（{playerHp}），先退出来缓口气！"
            ],
            [AmbientEvent.PlayerDied] =
            [
                "你倒了！先别急，等你复活回来咱再接着弄。",
                "哎呀，刚才那波伤害太狠了，等你在出生点复活慢慢过来。",
                "人没了……没事，稳住心态，复活了直接叫我。",
                "这波属实有点意外，我在附近候着，等你复活汇合。",
                "先深呼吸，泰拉瑞亚谁还没留过几块墓碑呢，复活咱继续。",
                "你先安心等倒计时复活，这边我留意着动静。"
            ],
            [AmbientEvent.PlayerRespawned] =
            [
                "复活回来了？缓口气，需要我回你身边或者接着干活直接说。",
                "欢迎回来！状态满了吧，咱们重新出发。",
                "回来了就好，刚才那块墓碑回头顺手记得敲掉。",
                "人齐了，整理一下装备和药水再过去稳妥点。",
                "复活归队！这回咱们稍微谨慎点推进。",
                "回来啦，需要我先帮你补点材料或者整理东西吗？"
            ],
            [AmbientEvent.PlayerDrowning] =
            [
                "你氧气快见底了！赶紧往上浮或者挖个气室换口气！",
                "要溺水了，别再往深处潜了，快冒个头呼吸！",
                "水下气泡快没了，赶紧上岸缓一下！",
                "小心憋气掉血！快往水面游或者用魔镜回城！",
                "氧气条快空了，先别贪水底箱子，换口气再下！",
                "快浮上去，再泡两秒就要开始扣血了！"
            ],
            [AmbientEvent.PlayerDebuffed] =
            [
                "你身上挂着{playerDebuff}呢，留神血条别掉太快。",
                "注意下状态栏，你中{playerDebuff}了，撑不住记得提前喝药。",
                "你这{playerDebuff}一直在扣血，先缓一缓等状态消。",
                "看着你身上还在冒{playerDebuff}特效，血线稳得住吗？",
                "小心持续掉血，你现在挂着{playerDebuff}，别再硬吃伤害了。",
                "中{playerDebuff}了，先拉到安全点的地方等它结束吧。"
            ],
            [AmbientEvent.PlayerFarAway] =
            [
                "你跑得好快，咱俩隔得有点远了，需要我跟过去记得喊我。",
                "我都快看不见你人影了，一个人探路留神脚下安全。",
                "咱们拉得有点散了，要是需要帮忙直接喊「回来」或「跟随我」。",
                "你走远啦，我先在这边待着，有需要随时叫我过去。",
                "距离拉得挺远了，那边地形要是复杂的话注意安全。",
                "隔着大半张屏了，回头要搬东西或者做装备随时喊我汇合。"
            ],
            [AmbientEvent.InventoryAlmostFull] =
            [
                "我背包快塞满了（剩 {freeSlots} 格），回头找个箱子清一下吧。",
                "背包快见底了，只剩 {freeSlots} 个空位，再捡东西就装不下啦。",
                "身上装得满满当当（空余 {freeSlots} 格），要不要回仓库存一波材料？",
                "提醒一下，我包里快没地方了，回头顺手整理下箱子正好。",
                "背包快爆仓了（剩 {freeSlots} 格），有不需要的杂物可以清一清。",
                "我这边背包空间告急，等会儿回据点咱把材料入库吧。"
            ],
            [AmbientEvent.ActorDrowning] =
            [
                "我快喘不上气了，得赶紧浮上去换口气！",
                "水里憋不住了，氧气快见底啦！",
                "要溺水了！赶紧找个水面或者高处冒头！",
                "气泡快掉光了，我得先离开水底！",
                "水下待太久了，再不换气就要掉血了！",
                "快没氧气了，先把我往水面带一下！"
            ],
            [AmbientEvent.ActorDebuffed] =
            [
                "身上挂了个{actorDebuff}，一直在掉血有点烦人。",
                "中{actorDebuff}了，我先稳着点等这状态过去。",
                "嘶，这{actorDebuff}看着挺麻烦，希望别再挨下一下。",
                "沾上{actorDebuff}了，我留神着自己血条呢。",
                "这波不小心吃了个{actorDebuff}，稍微缓两秒。",
                "状态栏挂着{actorDebuff}，先避开怪等它消掉。"
            ],
            [AmbientEvent.SurroundedByHostiles] =
            [
                "周围怪越聚越多了，咱别被包饺子，先拉开点空间！",
                "附近一下子刷出好多怪，注意走位别被卡在角落里。",
                "这儿怪密度有点高，先撤到开阔处或者回安全点吧。",
                "四面八方都有怪围过来了，先别站原地翻背包或挖矿了！",
                "敌怪有点扎堆，咱们拉扯一下，别同时吃好几只的伤害。",
                "附近刷怪太勤了，感觉这儿像放了根水蜡烛似的。"
            ],
            [AmbientEvent.FoundLifeCrystal] =
            [
                "那边瞅见一颗{discovery}！赶紧过去敲掉提升血量上限。",
                "发现好东西了——附近有{discovery}，别漏过去！",
                "看旁边，有颗{discovery}，下洞这趟直接回本了。",
                "视野里刷出{discovery}啦，先清一下周围陷阱再去拿。",
                "那边亮晶晶的是{discovery}！记得收进兜里。",
                "运气不错，附近正好有一颗{discovery}。"
            ],
            [AmbientEvent.FoundBoundNpc] =
            [
                "附近看到{discovery}了！快过去右键点一下解救对方。",
                "别走太快，旁边角落里有个{discovery}，救下来就能入住了。",
                "撞见{discovery}啦！这可是重要 NPC，千万别错过。",
                "那边有个{discovery}，留意周围敌怪再去搭把手。",
                "好家伙，终于碰上{discovery}了，赶紧过去看看。",
                "视野里有{discovery}，快去救一下，免得走远刷新没了。"
            ],
            [AmbientEvent.FoundTravelingMerchant] =
            [
                "{discovery}就在附近！快去逛逛他带了什么稀罕货。",
                "碰到{discovery}了，趁他还没走，赶紧看看货架。",
                "那边有{discovery}，说不定能挑到好用的饰品或材料。",
                "偶遇{discovery}啦，荷包准备好了吗，过去瞅两眼？",
                "视野里看见{discovery}了，错过了下次不知道得等啥时候。",
                "快去看一眼{discovery}，偶尔能淘到超实用的好东西。"
            ],
            [AmbientEvent.FoundRareCreature] =
            [
                "附近出现稀有目标：{discovery}！快留意一下！",
                "快看那边，刷出了{discovery}，平时可不多见！",
                "运气爆棚，视野里碰到{discovery}了！",
                "别错过了，旁边出现了{discovery}，怎么处理你拿主意。",
                "少见啊，这儿竟然刷了{discovery}，走远可就刷没了！",
                "注意附近，刚瞄到了{discovery}！"
            ],
            [AmbientEvent.FoundTreasureChest] =
            [
                "那边发现一个{discovery}！开箱前先瞄一眼脚下有没有陷阱。",
                "附近瞅见一个{discovery}，过去看看里面有什么吧！",
                "视野里有{discovery}！开箱前先留意周围压力板和炸药。",
                "探图收获来了，旁边藏着一个{discovery}，顺手搜刮一下。",
                "看见一个{discovery}，里面说不定装着好用的饰品。",
                "前面有个{discovery}，看看今天手气能不能开出好东西。"
            ],
            [AmbientEvent.BirthdayParty] =
            [
                "村里开派对啦！到处都在飘气球，顺手去派对女孩那儿逛逛吧。",
                "今天是派对日，连 NPC 都戴上派对帽了，气氛真热闹。",
                "派对开始咯，可以找派对女孩领个蛋糕块加点挖矿速度。",
                "难得大家一起开派对，今天就当放个假，顺便蹭点增益。",
                "气球和彩带满天飞，家里难得这么喜庆。",
                "派对开起来了，干活累了正好回来凑个热闹。"
            ],
            [AmbientEvent.OldOnesArmy] =
            [
                "旧日军团开启了！守好永恒水晶，别让怪贴到水晶座旁边！",
                "旧日军团涌过来了，炮台和哨兵赶紧摆出来守两头。",
                "传送门开了！注意护着水晶，前后两边的怪都得顾上。",
                "旧日军团开打，清完这一波还有更硬的，注意站位别漏怪。",
                "永恒水晶可经不起几下砸，咱们左右轮流拦着点！",
                "异界传送门刷怪了，有哨兵法杖的话赶紧铺开防线。"
            ],
            [AmbientEvent.LunarPillars] =
            [
                "天界柱降临了！四个区域怪都极猛，咱们一座一座稳着清。",
                "月亮事件开始了，先别乱飞，尤其是日耀柱那边地面打最稳。",
                "天界生物已经压过来了，打完四根柱子月亮领主就该醒了。",
                "四柱降临！每根柱子得清够小怪才能破盾，备好药水再上。",
                "天色都变了，天界柱事件已开启，挑一根顺手的先拆吧。",
                "月亮事件来了，记得顺手攒碎片，等会儿能合毕业武器。"
            ],
            [AmbientEvent.HardmodeUnlocked] =
            [
                "古老的光明与黑暗之魂已经释放，咱们正式进入困难模式了！",
                "肉后世界开启了！外面怪变强了一大截，先去砸祭坛找新矿吧。",
                "困难模式来了，神圣和邪恶蔓延会变快，家附近记得早做隔离。",
                "血肉墙倒下了，世界进入新阶段，接下来装备和血药都得换代。",
                "肉后开局第一件事先稳住防线，别被新刷的怪打个措手不及。",
                "正式迈入困难模式！各种新事件和新 Boss 马上就要排队上门了。"
            ],
            [AmbientEvent.EventEnded] =
            [
                "{event}总算结束了，长舒一口气，咱们清点下战利品吧。",
                "{event}过去咯，外头终于消停了，补补血整理下背包。",
                "挺过{event}了！地上应该掉了一堆战利品，顺手捡一圈。",
                "{event}收尾啦，总算能安心继续干正事了。",
                "刚才那波{event}可真够呛，好在顺利扛下来了。",
                "{event}结束了，检查下家里 NPC 都在不在、药水够不够。"
            ],
            [AmbientEvent.AnglerQuestRefreshed] =
            [
                "渔夫今日任务刷新啦，今天要钓的是{quest}，要我去试试吗？",
                "新的一天到了，渔夫今天指定要{quest}。",
                "提醒一下，今日渔夫任务鱼是{quest}，顺路的话可以钓一条。",
                "渔夫换新单子咯，今天目标：{quest}。",
                "今天渔夫想要{quest}，说一声「帮我钓今天的任务鱼」就行。",
                "新任务鱼刷新为{quest}了，攒钓鱼饰品和金钓竿的好机会。"
            ],
            [AmbientEvent.FishingRareCatch] =
            [
                "哇，这竿出货了——钓上来了{catch}！",
                "手气不错！刚收线就捞到个{catch}。",
                "这波钓鱼值回票价，居然起了{catch}！",
                "好家伙，鱼线一沉直接拉出个{catch}！",
                "钓鱼佬狂喜，收获{catch}！",
                "没白蹲水边，这竿稳稳拿到{catch}。"
            ]
        };

    public static IReadOnlyList<string> LinesFor(AmbientEvent evt) =>
        Pools.TryGetValue(evt, out string[]? lines) ? lines : Array.Empty<string>();

    public static string FormatLine(string template, in AmbientSnapshot snap)
    {
        if (template.IndexOf('{') < 0) return template;
        string boss = string.IsNullOrWhiteSpace(snap.BossName) ? "Boss" : snap.BossName.Trim();
        string hp = $"{snap.Life}/{Math.Max(1, snap.MaxLife)}";
        string playerHp = $"{snap.PlayerLife}/{Math.Max(1, snap.PlayerMaxLife)}";
        string actorDebuff = string.IsNullOrWhiteSpace(snap.ActorDebuff) ? "负面状态" : snap.ActorDebuff.Trim();
        string playerDebuff = string.IsNullOrWhiteSpace(snap.PlayerDebuff) ? "负面状态" : snap.PlayerDebuff.Trim();
        string discovery = string.IsNullOrWhiteSpace(snap.DiscoveryLabel) ? "好东西" : snap.DiscoveryLabel.Trim();
        string endedEvent = string.IsNullOrWhiteSpace(snap.EndedEventName) ? "事件" : snap.EndedEventName.Trim();
        string quest = string.IsNullOrWhiteSpace(snap.AnglerQuestName) ? "任务鱼" : snap.AnglerQuestName.Trim();
        string caught = string.IsNullOrWhiteSpace(snap.CatchLabel) ? "好东西" : snap.CatchLabel.Trim();
        return template
            .Replace("{boss}", boss, StringComparison.Ordinal)
            .Replace("{hp}", hp, StringComparison.Ordinal)
            .Replace("{playerHp}", playerHp, StringComparison.Ordinal)
            .Replace("{actorDebuff}", actorDebuff, StringComparison.Ordinal)
            .Replace("{playerDebuff}", playerDebuff, StringComparison.Ordinal)
            .Replace("{freeSlots}", Math.Max(0, snap.FreeInventorySlots).ToString(), StringComparison.Ordinal)
            .Replace("{discovery}", discovery, StringComparison.Ordinal)
            .Replace("{event}", endedEvent, StringComparison.Ordinal)
            .Replace("{quest}", quest, StringComparison.Ordinal)
            .Replace("{catch}", caught, StringComparison.Ordinal);
    }

    public static string BiomeName(AmbientBiome biome) => biome switch
    {
        AmbientBiome.Snow => "雪原",
        AmbientBiome.Desert => "沙漠",
        AmbientBiome.Jungle => "丛林",
        AmbientBiome.Corruption => "腐化之地",
        AmbientBiome.Crimson => "猩红之地",
        AmbientBiome.Hallow => "神圣之地",
        AmbientBiome.Ocean => "海洋",
        AmbientBiome.GlowingMushroom => "发光蘑菇地",
        AmbientBiome.Graveyard => "墓地",
        AmbientBiome.Dungeon => "地牢",
        AmbientBiome.Temple => "丛林神庙",
        AmbientBiome.Shimmer => "微光",
        AmbientBiome.Meteor => "陨石区",
        _ => "森林"
    };

    public static string DepthName(AmbientDepth depth) => depth switch
    {
        AmbientDepth.Space => "太空",
        AmbientDepth.Underground => "地下洞穴",
        AmbientDepth.Underworld => "地狱",
        _ => "地表"
    };
}

public sealed class AmbientReactionEngine
{
    public const long GlobalAmbientCooldownMs = 22_000;
    public const long GlobalAlertCooldownMs = 6_000;
    public const long LowHealthCooldownMs = 12_000;
    public const long BiomeCooldownMs = 240_000;
    public const long WeatherTimeCooldownMs = 120_000;
    public const long DarkCooldownMs = 180_000;
    public const long IdleCooldownMs = 240_000;
    public const long BiomeDwellMs = 2_500;
    public const long DarknessDwellMs = 8_000;
    public const long IdleDwellMs = 90_000;
    public const long DebuffDwellMs = 2_500;
    public const long PlayerFarDwellMs = 6_000;
    public const long SurroundedDwellMs = 2_000;
    public const float PlayerFarDistancePx = 1200f;
    public const float PlayerNearRearmPx = 720f;

    private readonly Random rng;
    private readonly Dictionary<AmbientEvent, long> lastEventAt = new();
    private readonly Dictionary<AmbientEvent, Queue<int>> recentLineIndices = new();
    private readonly Queue<string> recentLines = new();

    private bool initialized;
    private AmbientSnapshot prev;
    private AmbientBiome stableBiome;
    private AmbientBiome pendingBiome;
    private long pendingBiomeSinceMs;
    private AmbientDepth stableDepth;
    private AmbientDepth pendingDepth;
    private long pendingDepthSinceMs;
    private long darknessSinceMs;
    private long idleSinceMs;
    private long actorDebuffSinceMs;
    private long playerDebuffSinceMs;
    private long playerFarSinceMs;
    private long playerRespawnedAtMs = long.MinValue / 4;
    private long surroundedSinceMs;
    private bool lowHealthArmed = true;
    private bool wasLowHealth;
    private bool playerLowHealthArmed = true;
    private bool inventoryFullArmed = true;
    private bool playerFarArmed = true;
    private long lastBossKilledAtMs = long.MinValue / 4;
    private long lastAmbientAtMs = long.MinValue / 4;
    private long lastAlertAtMs = long.MinValue / 4;
    private string lastAnnouncedQuest = "";

    public AmbientReactionEngine(int? seed = null)
    {
        rng = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    public IReadOnlyCollection<string> RecentLines => recentLines;

    public void Reset()
    {
        initialized = false;
        prev = default;
        stableBiome = pendingBiome = AmbientBiome.Forest;
        pendingBiomeSinceMs = 0;
        stableDepth = pendingDepth = AmbientDepth.Surface;
        pendingDepthSinceMs = 0;
        darknessSinceMs = 0;
        idleSinceMs = 0;
        actorDebuffSinceMs = 0;
        playerDebuffSinceMs = 0;
        playerFarSinceMs = 0;
        playerRespawnedAtMs = long.MinValue / 4;
        surroundedSinceMs = 0;
        lowHealthArmed = true;
        wasLowHealth = false;
        playerLowHealthArmed = true;
        inventoryFullArmed = true;
        playerFarArmed = true;
        lastBossKilledAtMs = long.MinValue / 4;
        lastAmbientAtMs = long.MinValue / 4;
        lastAlertAtMs = long.MinValue / 4;
        lastAnnouncedQuest = "";
        lastEventAt.Clear();
        recentLines.Clear();
    }

    public bool Evaluate(in AmbientSnapshot snap, long nowMs, out AmbientSpeech speech)
    {
        speech = default;
        if (!initialized)
        {
            initialized = true;
            prev = snap;
            stableBiome = pendingBiome = snap.Biome;
            pendingBiomeSinceMs = nowMs;
            stableDepth = pendingDepth = snap.Depth;
            pendingDepthSinceMs = nowMs;
            darknessSinceMs = snap.InDarkness ? nowMs : 0;
            idleSinceMs = snap.PeacefulIdle ? nowMs : 0;
            lowHealthArmed = snap.MaxLife <= 0 || snap.Life * 4 > snap.MaxLife;
            wasLowHealth = !lowHealthArmed;
            playerLowHealthArmed = !snap.HasPlayer || snap.PlayerMaxLife <= 0 || snap.PlayerLife * 4 > snap.PlayerMaxLife;
            inventoryFullArmed = !snap.HasInventoryInfo || snap.FreeInventorySlots > 2;
            playerFarArmed = !snap.HasPlayer || snap.PlayerDistancePx < PlayerFarDistancePx;
            lastAnnouncedQuest = snap.AnglerQuestAvailable ? (snap.AnglerQuestName ?? "") : "";

            // Only emit urgent danger if spawned straight into active Boss or critical HP.
            if (!snap.Dead && snap.BossActive)
                return TryEmit(AmbientEvent.BossAppeared, snap, nowMs, out speech);
            if (!snap.Dead && IsLowHealth(snap))
            {
                lowHealthArmed = false;
                wasLowHealth = true;
                return TryEmit(AmbientEvent.LowHealth, snap, nowMs, out speech);
            }
            if (!snap.Dead && IsPlayerLowHealth(snap))
            {
                playerLowHealthArmed = false;
                return TryEmit(AmbientEvent.PlayerLowHealth, snap, nowMs, out speech);
            }
            return false;
        }

        AmbientSnapshot old = prev;
        prev = snap;

        if (snap.Dead)
        {
            darknessSinceMs = 0;
            idleSinceMs = 0;
            actorDebuffSinceMs = 0;
            surroundedSinceMs = 0;
            return false;
        }

        // Respawn edge
        if (old.Dead && !snap.Dead)
        {
            lowHealthArmed = true;
            wasLowHealth = false;
            darknessSinceMs = 0;
            idleSinceMs = 0;
            actorDebuffSinceMs = 0;
            surroundedSinceMs = 0;
            stableBiome = pendingBiome = snap.Biome;
            pendingBiomeSinceMs = nowMs;
            stableDepth = pendingDepth = snap.Depth;
            pendingDepthSinceMs = nowMs;
            return TryEmit(AmbientEvent.Respawned, snap, nowMs, out speech);
        }

        // 1. High-priority alerts: human player safety, self critical safety, world alerts
        if (snap.HasPlayer)
        {
            if (snap.PlayerDead && !old.PlayerDead)
            {
                playerLowHealthArmed = true;
                playerDebuffSinceMs = 0;
                playerFarSinceMs = 0;
                if (TryEmit(AmbientEvent.PlayerDied, snap, nowMs, out speech)) return true;
            }
            else if (!snap.PlayerDead && old.PlayerDead)
            {
                playerLowHealthArmed = true;
                playerDebuffSinceMs = 0;
                playerFarSinceMs = 0;
                playerRespawnedAtMs = nowMs;
                if (TryEmit(AmbientEvent.PlayerRespawned, snap, nowMs, out speech)) return true;
            }
            else if (!snap.PlayerDead)
            {
                if (snap.PlayerMaxLife > 0 && snap.PlayerLife * 2 > snap.PlayerMaxLife)
                    playerLowHealthArmed = true;
                if (playerLowHealthArmed && IsPlayerLowHealth(snap))
                {
                    if (TryEmit(AmbientEvent.PlayerLowHealth, snap, nowMs, out speech))
                    {
                        playerLowHealthArmed = false;
                        return true;
                    }
                }
                if (snap.PlayerDrowning && !old.PlayerDrowning)
                    if (TryEmit(AmbientEvent.PlayerDrowning, snap, nowMs, out speech)) return true;
            }
        }

        if (snap.ActorDrowning && !old.ActorDrowning)
            if (TryEmit(AmbientEvent.ActorDrowning, snap, nowMs, out speech)) return true;
        if (snap.MaxLife > 0 && snap.Life * 2 > snap.MaxLife)
        {
            if (wasLowHealth)
            {
                wasLowHealth = false;
                lowHealthArmed = true;
                if (TryEmit(AmbientEvent.RecoveredHealth, snap, nowMs, out speech)) return true;
            }
            else
            {
                lowHealthArmed = true;
            }
        }
        if (lowHealthArmed && IsLowHealth(snap))
        {
            if (TryEmit(AmbientEvent.LowHealth, snap, nowMs, out speech))
            {
                lowHealthArmed = false;
                wasLowHealth = true;
                return true;
            }
        }

        if (snap.BossActive && !old.BossActive)
            if (TryEmit(AmbientEvent.BossAppeared, snap, nowMs, out speech)) return true;
        if (snap.BloodMoon && !old.BloodMoon)
            if (TryEmit(AmbientEvent.BloodMoon, snap, nowMs, out speech)) return true;
        if (snap.Eclipse && !old.Eclipse)
            if (TryEmit(AmbientEvent.SolarEclipse, snap, nowMs, out speech)) return true;
        if (snap.PumpkinMoon && !old.PumpkinMoon)
            if (TryEmit(AmbientEvent.PumpkinMoon, snap, nowMs, out speech)) return true;
        if (snap.FrostMoon && !old.FrostMoon)
            if (TryEmit(AmbientEvent.FrostMoon, snap, nowMs, out speech)) return true;
        if (snap.SlimeRain && !old.SlimeRain)
            if (TryEmit(AmbientEvent.SlimeRain, snap, nowMs, out speech)) return true;
        if (snap.InvasionType > 0 && snap.InvasionType != old.InvasionType)
        {
            AmbientEvent invasionEvent = snap.InvasionType switch
            {
                1 => AmbientEvent.GoblinArmy,
                3 => AmbientEvent.PirateInvasion,
                4 => AmbientEvent.MartianMadness,
                _ => AmbientEvent.InvasionOther
            };
            if (TryEmit(invasionEvent, snap, nowMs, out speech)) return true;
        }
        if (snap.Hardmode && !old.Hardmode)
            if (TryEmit(AmbientEvent.HardmodeUnlocked, snap, nowMs, out speech)) return true;
        if (snap.OldOnesArmy && !old.OldOnesArmy)
            if (TryEmit(AmbientEvent.OldOnesArmy, snap, nowMs, out speech)) return true;
        if (snap.LunarPillarsActive && !old.LunarPillarsActive)
            if (TryEmit(AmbientEvent.LunarPillars, snap, nowMs, out speech)) return true;

        // 2. Boss despawned without a confirmed kill milestone (avoid false "we defeated it!" celebrations)
        if (!snap.BossActive && old.BossActive && nowMs - lastBossKilledAtMs > 5_000)
            if (TryEmit(AmbientEvent.BossEscaped, snap, nowMs, out speech)) return true;

        // 2b. Major world event ended (relief reaction)
        string? endedEvent = DetectEndedMajorEvent(old, snap);
        if (endedEvent != null)
        {
            AmbientSnapshot endedSnap = snap with { EndedEventName = endedEvent };
            if (TryEmit(AmbientEvent.EventEnded, endedSnap, nowMs, out speech)) return true;
        }

        // 2c. Party & daily Angler quest refresh
        if (snap.PartyActive && !old.PartyActive)
            if (TryEmit(AmbientEvent.BirthdayParty, snap, nowMs, out speech)) return true;
        if (snap.AnglerQuestAvailable && !string.IsNullOrWhiteSpace(snap.AnglerQuestName))
        {
            bool questChanged = !string.Equals(snap.AnglerQuestName, lastAnnouncedQuest, StringComparison.Ordinal);
            bool rearmedAtDawn = snap.DayTime && !old.DayTime && !old.AnglerQuestAvailable;
            if ((questChanged || rearmedAtDawn) &&
                TryEmit(AmbientEvent.AnglerQuestRefreshed, snap, nowMs, out speech))
            {
                lastAnnouncedQuest = snap.AnglerQuestName;
                return true;
            }
        }

        // 3. Time & weather transitions (only when outdoors / on surface so underground actors don't comment on sky weather)
        bool skyVisible = snap.Depth is AmbientDepth.Surface or AmbientDepth.Space;
        bool onSurface = snap.Depth == AmbientDepth.Surface;
        if (skyVisible && snap.DayTime != old.DayTime)
        {
            AmbientEvent timeEvt = snap.DayTime ? AmbientEvent.Dawn : AmbientEvent.Nightfall;
            if (TryEmit(timeEvt, snap, nowMs, out speech)) return true;
        }
        if (onSurface)
        {
            if (snap.LanternNight && !old.LanternNight)
                if (TryEmit(AmbientEvent.LanternNight, snap, nowMs, out speech)) return true;
            if (snap.Thunderstorm && !old.Thunderstorm)
                if (TryEmit(AmbientEvent.Thunderstorm, snap, nowMs, out speech)) return true;
            if (snap.Sandstorm && !old.Sandstorm)
                if (TryEmit(AmbientEvent.Sandstorm, snap, nowMs, out speech)) return true;
            if (snap.Raining && !old.Raining && !snap.Thunderstorm)
                if (TryEmit(AmbientEvent.RainStart, snap, nowMs, out speech)) return true;
            if (snap.Windy && !old.Windy && !snap.Raining && !snap.Sandstorm)
                if (TryEmit(AmbientEvent.WindyDay, snap, nowMs, out speech)) return true;
        }

        // 4. Depth & biome transitions with dwell hysteresis to prevent border-crossing spam
        if (snap.Depth != pendingDepth)
        {
            pendingDepth = snap.Depth;
            pendingDepthSinceMs = nowMs;
        }
        else if (snap.Depth != stableDepth && nowMs - pendingDepthSinceMs >= BiomeDwellMs)
        {
            stableDepth = snap.Depth;
            AmbientEvent depthEvt = snap.Depth switch
            {
                AmbientDepth.Underworld => AmbientEvent.DepthUnderworld,
                AmbientDepth.Underground => AmbientEvent.DepthUnderground,
                AmbientDepth.Space => AmbientEvent.DepthSpace,
                _ => AmbientEvent.None
            };
            if (depthEvt != AmbientEvent.None && TryEmit(depthEvt, snap, nowMs, out speech))
                return true;
        }

        if (snap.Biome != pendingBiome)
        {
            pendingBiome = snap.Biome;
            pendingBiomeSinceMs = nowMs;
        }
        else if (snap.Biome != stableBiome && nowMs - pendingBiomeSinceMs >= BiomeDwellMs)
        {
            stableBiome = snap.Biome;
            AmbientEvent biomeEvt = snap.Biome switch
            {
                AmbientBiome.Snow => AmbientEvent.BiomeSnow,
                AmbientBiome.Desert => AmbientEvent.BiomeDesert,
                AmbientBiome.Jungle => AmbientEvent.BiomeJungle,
                AmbientBiome.Corruption => AmbientEvent.BiomeCorruption,
                AmbientBiome.Crimson => AmbientEvent.BiomeCrimson,
                AmbientBiome.Hallow => AmbientEvent.BiomeHallow,
                AmbientBiome.Ocean => AmbientEvent.BiomeOcean,
                AmbientBiome.GlowingMushroom => AmbientEvent.BiomeGlowingMushroom,
                AmbientBiome.Graveyard => AmbientEvent.BiomeGraveyard,
                AmbientBiome.Dungeon => AmbientEvent.BiomeDungeon,
                AmbientBiome.Temple => AmbientEvent.BiomeTemple,
                AmbientBiome.Shimmer => AmbientEvent.BiomeShimmer,
                AmbientBiome.Meteor => AmbientEvent.BiomeMeteor,
                _ => AmbientEvent.BiomeForest
            };
            // Avoid announcing "back to forest" while underground/underworld.
            if ((biomeEvt != AmbientEvent.BiomeForest || snap.Depth == AmbientDepth.Surface) &&
                TryEmit(biomeEvt, snap, nowMs, out speech))
                return true;
        }

        // 5. Player debuff, separation, self debuff, bag space, and surrounding threats
        if (snap.HasPlayer && !snap.PlayerDead)
        {
            if (!string.IsNullOrWhiteSpace(snap.PlayerDebuff))
            {
                if (playerDebuffSinceMs == 0) playerDebuffSinceMs = nowMs;
                else if (nowMs - playerDebuffSinceMs >= DebuffDwellMs &&
                         TryEmit(AmbientEvent.PlayerDebuffed, snap, nowMs, out speech))
                {
                    playerDebuffSinceMs = 0;
                    return true;
                }
            }
            else playerDebuffSinceMs = 0;

            if (snap.PlayerDistancePx <= PlayerNearRearmPx)
            {
                playerFarArmed = true;
                playerFarSinceMs = 0;
            }
            else if (playerFarArmed && snap.PlayerDistancePx >= PlayerFarDistancePx &&
                     nowMs - playerRespawnedAtMs > 10_000)
            {
                if (playerFarSinceMs == 0) playerFarSinceMs = nowMs;
                else if (nowMs - playerFarSinceMs >= PlayerFarDwellMs &&
                         TryEmit(AmbientEvent.PlayerFarAway, snap, nowMs, out speech))
                {
                    playerFarArmed = false;
                    playerFarSinceMs = 0;
                    return true;
                }
            }
        }
        else
        {
            playerDebuffSinceMs = 0;
            playerFarSinceMs = 0;
        }

        if (!string.IsNullOrWhiteSpace(snap.ActorDebuff))
        {
            if (actorDebuffSinceMs == 0) actorDebuffSinceMs = nowMs;
            else if (nowMs - actorDebuffSinceMs >= DebuffDwellMs &&
                     TryEmit(AmbientEvent.ActorDebuffed, snap, nowMs, out speech))
            {
                actorDebuffSinceMs = 0;
                return true;
            }
        }
        else actorDebuffSinceMs = 0;

        if (!snap.BossActive && snap.NearbyHostiles >= 5)
        {
            if (surroundedSinceMs == 0) surroundedSinceMs = nowMs;
            else if (nowMs - surroundedSinceMs >= SurroundedDwellMs &&
                     TryEmit(AmbientEvent.SurroundedByHostiles, snap, nowMs, out speech))
            {
                surroundedSinceMs = 0;
                return true;
            }
        }
        else surroundedSinceMs = 0;

        if (snap.HasInventoryInfo)
        {
            if (snap.FreeInventorySlots >= 6) inventoryFullArmed = true;
            else if (inventoryFullArmed && snap.FreeInventorySlots <= 2 &&
                     TryEmit(AmbientEvent.InventoryAlmostFull, snap, nowMs, out speech))
            {
                inventoryFullArmed = false;
                return true;
            }
        }

        // 6. Sustained darkness
        if (snap.InDarkness && snap.NearbyHostiles == 0)
        {
            if (darknessSinceMs == 0) darknessSinceMs = nowMs;
            else if (nowMs - darknessSinceMs >= DarknessDwellMs &&
                     TryEmit(AmbientEvent.TooDark, snap, nowMs, out speech))
            {
                darknessSinceMs = 0;
                return true;
            }
        }
        else
        {
            darknessSinceMs = 0;
        }

        // 6. Peaceful idle companionship
        if (snap.PeacefulIdle && snap.NearbyHostiles == 0 && !snap.BossActive)
        {
            if (idleSinceMs == 0) idleSinceMs = nowMs;
            else if (nowMs - idleSinceMs >= IdleDwellMs &&
                     TryEmit(AmbientEvent.IdleCompanion, snap, nowMs, out speech))
            {
                idleSinceMs = nowMs;
                return true;
            }
        }
        else
        {
            idleSinceMs = 0;
        }

        return false;
    }

    public bool TryTriggerMilestone(AmbientEvent evt, in AmbientSnapshot snap, long nowMs, out AmbientSpeech speech)
    {
        speech = default;
        if (evt == AmbientEvent.BossDefeated)
            lastBossKilledAtMs = nowMs;
        if (snap.Dead) return false;
        return TryEmit(evt, snap, nowMs, out speech);
    }

    public string BuildContextSummary(in AmbientSnapshot snap)
    {
        var sb = new StringBuilder(192);
        sb.Append(snap.DayTime ? "白天" : "夜晚");
        if (snap.Depth == AmbientDepth.Surface)
        {
            if (snap.Thunderstorm) sb.Append("、雷暴");
            else if (snap.Raining) sb.Append("、下雨");
            if (snap.Sandstorm) sb.Append("、沙尘暴");
            else if (snap.Windy) sb.Append("、大风");
            if (snap.LanternNight) sb.Append("、灯笼夜");
        }

        if (snap.BloodMoon) sb.Append("、血月");
        if (snap.Eclipse) sb.Append("、日食");
        if (snap.PumpkinMoon) sb.Append("、南瓜月");
        if (snap.FrostMoon) sb.Append("、霜月");
        if (snap.SlimeRain) sb.Append("、史莱姆雨");
        if (snap.InvasionType == 1) sb.Append("、哥布林军队入侵");
        else if (snap.InvasionType == 2) sb.Append("、雪人军团");
        else if (snap.InvasionType == 3) sb.Append("、海盗入侵");
        else if (snap.InvasionType == 4) sb.Append("、火星暴乱");
        else if (snap.InvasionType > 0) sb.Append("、入侵事件进行中");
        if (snap.OldOnesArmy) sb.Append("、旧日军团");
        if (snap.LunarPillarsActive) sb.Append("、天界柱事件");
        if (snap.PartyActive) sb.Append("、派对");
        if (snap.BossActive)
            sb.Append($"、正在遭遇{(string.IsNullOrWhiteSpace(snap.BossName) ? "Boss" : snap.BossName)}");
        if (snap.Hardmode) sb.Append("（困难模式）");

        sb.Append($"；位置：{AmbientDialogue.DepthName(snap.Depth)}/{AmbientDialogue.BiomeName(snap.Biome)}");
        if (snap.Dead) sb.Append("；我已死亡等待重生");
        else sb.Append($"；我生命 {snap.Life}/{snap.MaxLife}，魔力 {snap.Mana}/{snap.MaxMana}");
        if (!string.IsNullOrWhiteSpace(snap.ActorDebuff) && !snap.Dead) sb.Append($"（{snap.ActorDebuff}）");
        if (snap.HasInventoryInfo) sb.Append($"，背包空余 {snap.FreeInventorySlots} 格");
        if (snap.InDarkness && !snap.Dead) sb.Append("，周围较黑");
        if (snap.NearbyHostiles > 0) sb.Append($"，附近有 {snap.NearbyHostiles} 个敌怪");

        if (snap.HasPlayer)
        {
            if (snap.PlayerDead) sb.Append("；玩家已死亡等待重生");
            else
            {
                int tiles = Math.Max(0, (int)Math.Round(snap.PlayerDistancePx / 16f));
                sb.Append($"；玩家生命 {snap.PlayerLife}/{snap.PlayerMaxLife}，距我约 {tiles} 格");
                if (!string.IsNullOrWhiteSpace(snap.PlayerDebuff)) sb.Append($"（{snap.PlayerDebuff}）");
            }
        }
        if (!string.IsNullOrWhiteSpace(snap.NearbyHighlights))
            sb.Append($"；附近可见：{snap.NearbyHighlights}");
        if (snap.AnglerQuestAvailable && !string.IsNullOrWhiteSpace(snap.AnglerQuestName))
            sb.Append($"；今日渔夫任务鱼：{snap.AnglerQuestName}");
        if (!string.IsNullOrWhiteSpace(snap.Activity)) sb.Append($"；当前状态：{snap.Activity}");
        if (recentLines.Count > 0)
            sb.Append($"；刚才说过：「{string.Join("」「", recentLines)}」");
        return sb.ToString();
    }

    private bool TryEmit(AmbientEvent evt, in AmbientSnapshot snap, long nowMs, out AmbientSpeech speech)
    {
        speech = default;
        IReadOnlyList<string> pool = AmbientDialogue.LinesFor(evt);
        if (pool.Count == 0) return false;

        bool alert = IsAlert(evt);
        long globalCooldown = alert ? GlobalAlertCooldownMs : GlobalAmbientCooldownMs;
        long lastGlobal = alert ? lastAlertAtMs : Math.Max(lastAmbientAtMs, lastAlertAtMs);
        if (nowMs - lastGlobal < globalCooldown) return false;

        long eventCooldown = CooldownFor(evt);
        if (lastEventAt.TryGetValue(evt, out long prevAt) && nowMs - prevAt < eventCooldown)
            return false;

        string template = PickLine(evt, pool, snap.LogisticsMode);
        string text = AmbientDialogue.FormatLine(template, snap);
        lastEventAt[evt] = nowMs;
        if (alert) lastAlertAtMs = nowMs;
        else lastAmbientAtMs = nowMs;

        recentLines.Enqueue(text);
        while (recentLines.Count > 2) recentLines.Dequeue();

        speech = new AmbientSpeech(
            evt,
            alert ? SpeechChannel.Alert : SpeechChannel.Ambient,
            text,
            MirrorToChat: alert,
            ShowBubble: true);
        return true;
    }

    private string PickLine(AmbientEvent evt, IReadOnlyList<string> pool, bool logisticsMode)
    {
        if (pool.Count == 1) return pool[0];
        if (!recentLineIndices.TryGetValue(evt, out var history))
        {
            history = new Queue<int>();
            recentLineIndices[evt] = history;
        }
        bool Allowed(int idx) => !logisticsMode || !IsAggressiveCombatLine(pool[idx]);
        int allowedCount = 0;
        for (int i = 0; i < pool.Count; i++)
            if (Allowed(i)) allowedCount++;
        bool enforceFilter = logisticsMode && allowedCount > 0;

        int maxRemember = Math.Min(Math.Max(1, (enforceFilter ? allowedCount : pool.Count) - 1), Math.Max(4, pool.Count / 2));
        int chosen = -1;
        for (int attempt = 0; attempt < 24; attempt++)
        {
            int candidate = rng.Next(pool.Count);
            if ((!enforceFilter || Allowed(candidate)) && !history.Contains(candidate))
            {
                chosen = candidate;
                break;
            }
        }
        if (chosen < 0)
        {
            for (int i = 0; i < pool.Count; i++)
                if ((!enforceFilter || Allowed(i)) && !history.Contains(i)) { chosen = i; break; }
        }
        if (chosen < 0)
        {
            for (int i = 0; i < pool.Count; i++)
                if (!enforceFilter || Allowed(i)) { chosen = i; break; }
        }
        if (chosen < 0) chosen = 0;
        history.Enqueue(chosen);
        while (history.Count > maxRemember) history.Dequeue();
        return pool[chosen];
    }

    private static bool IsAggressiveCombatLine(string line) =>
        line.Contains("抄家伙", StringComparison.Ordinal) ||
        line.Contains("跟它们拼了", StringComparison.Ordinal) ||
        line.Contains("稳着清", StringComparison.Ordinal) ||
        line.Contains("挑一根顺手的先拆", StringComparison.Ordinal) ||
        line.Contains("左右轮流拦着点", StringComparison.Ordinal) ||
        line.Contains("顺手打下来", StringComparison.Ordinal) ||
        line.Contains("去刷点", StringComparison.Ordinal) ||
        line.Contains("手里武器捏紧", StringComparison.Ordinal) ||
        line.Contains("全力输出", StringComparison.Ordinal) ||
        line.Contains("持续输出", StringComparison.Ordinal) ||
        line.Contains("准备开清", StringComparison.Ordinal) ||
        line.Contains("咱们顶上去", StringComparison.Ordinal) ||
        line.Contains("把场子找回来", StringComparison.Ordinal);

    private static bool IsLowHealth(in AmbientSnapshot snap) =>
        snap.MaxLife > 0 && snap.Life > 0 && snap.Life * 4 <= snap.MaxLife;

    private static bool IsPlayerLowHealth(in AmbientSnapshot snap) =>
        snap.HasPlayer && !snap.PlayerDead && snap.PlayerMaxLife > 0 && snap.PlayerLife > 0 &&
        snap.PlayerLife * 4 <= snap.PlayerMaxLife;

    private static string? DetectEndedMajorEvent(in AmbientSnapshot old, in AmbientSnapshot snap)
    {
        if (old.BloodMoon && !snap.BloodMoon) return "血月";
        if (old.Eclipse && !snap.Eclipse) return "日食";
        if (old.PumpkinMoon && !snap.PumpkinMoon) return "南瓜月";
        if (old.FrostMoon && !snap.FrostMoon) return "霜月";
        if (old.SlimeRain && !snap.SlimeRain) return "史莱姆雨";
        if (old.OldOnesArmy && !snap.OldOnesArmy) return "旧日军团";
        // Do not emit "things calmed down" when Lunar Pillars end: Moon Lord countdown starts immediately.
        if (old.InvasionType > 0 && snap.InvasionType == 0)
            return old.InvasionType switch
            {
                1 => "哥布林入侵",
                2 => "雪人军团",
                3 => "海盗入侵",
                4 => "火星暴乱",
                _ => "入侵事件"
            };
        return null;
    }

    private static bool IsAlert(AmbientEvent evt) => evt is
        AmbientEvent.LowHealth or
        AmbientEvent.PlayerLowHealth or
        AmbientEvent.PlayerDied or
        AmbientEvent.PlayerDrowning or
        AmbientEvent.ActorDrowning or
        AmbientEvent.BossAppeared or
        AmbientEvent.BloodMoon or
        AmbientEvent.SolarEclipse or
        AmbientEvent.SlimeRain or
        AmbientEvent.PumpkinMoon or
        AmbientEvent.FrostMoon or
        AmbientEvent.GoblinArmy or
        AmbientEvent.PirateInvasion or
        AmbientEvent.MartianMadness or
        AmbientEvent.InvasionOther or
        AmbientEvent.OldOnesArmy or
        AmbientEvent.LunarPillars or
        AmbientEvent.HardmodeUnlocked;

    private static long CooldownFor(AmbientEvent evt) => evt switch
    {
        AmbientEvent.LowHealth or AmbientEvent.PlayerLowHealth => LowHealthCooldownMs,
        AmbientEvent.PlayerDied or AmbientEvent.PlayerRespawned => 15_000,
        AmbientEvent.PlayerDrowning or AmbientEvent.ActorDrowning => 20_000,
        AmbientEvent.PlayerDebuffed or AmbientEvent.ActorDebuffed => 75_000,
        AmbientEvent.PlayerFarAway => 180_000,
        AmbientEvent.InventoryAlmostFull => 300_000,
        AmbientEvent.SurroundedByHostiles => 90_000,
        AmbientEvent.FoundLifeCrystal or AmbientEvent.FoundBoundNpc or
            AmbientEvent.FoundTravelingMerchant or AmbientEvent.FoundRareCreature or
            AmbientEvent.FoundTreasureChest => 35_000,
        AmbientEvent.BossAppeared => 25_000,
        AmbientEvent.BossDefeated => 45_000,
        AmbientEvent.BossEscaped => 45_000,
        AmbientEvent.Respawned => 15_000,
        AmbientEvent.HouseBuilt or AmbientEvent.WarehouseSorted or AmbientEvent.CraftingDone or
            AmbientEvent.FishingRareCatch => 30_000,
        AmbientEvent.EventEnded => 45_000,
        AmbientEvent.BirthdayParty or AmbientEvent.AnglerQuestRefreshed => WeatherTimeCooldownMs,
        AmbientEvent.RecoveredHealth => 60_000,
        AmbientEvent.TooDark => DarkCooldownMs,
        AmbientEvent.IdleCompanion => IdleCooldownMs,
        AmbientEvent.Dawn or AmbientEvent.Nightfall or AmbientEvent.RainStart or
            AmbientEvent.Thunderstorm or AmbientEvent.Sandstorm or
            AmbientEvent.WindyDay or AmbientEvent.LanternNight => WeatherTimeCooldownMs,
        AmbientEvent.BloodMoon or AmbientEvent.SolarEclipse or AmbientEvent.SlimeRain or
            AmbientEvent.PumpkinMoon or AmbientEvent.FrostMoon or
            AmbientEvent.GoblinArmy or AmbientEvent.PirateInvasion or
            AmbientEvent.MartianMadness or AmbientEvent.InvasionOther or
            AmbientEvent.OldOnesArmy or AmbientEvent.LunarPillars or
            AmbientEvent.HardmodeUnlocked => WeatherTimeCooldownMs,
        _ => BiomeCooldownMs
    };
}

public enum WorldSituationQueryKind : byte
{
    None = 0,
    Time,
    Weather,
    Events,
    Location,
    Nearby
}

public readonly struct WorldSituationSnapshot
{
    public AmbientSnapshot Ambient { get; init; }
    public double GameTime { get; init; }
    public int InvasionProgress { get; init; }
    public int InvasionProgressMax { get; init; }
    public int RemainingPillars { get; init; }
    public string PillarNames { get; init; }
    public int TileX { get; init; }
    public int TileY { get; init; }
    public int FriendlyNpcCount { get; init; }
}

// Pure-C# offline situational query matcher and formatter for time, weather, world events, location, and visible discoveries.
public static class CompanionWorldQuery
{
    public static WorldSituationQueryKind Classify(string normalized)
    {
        string t = normalized.Trim().ToLowerInvariant().TrimEnd('?', '？', '!', '！', '。', '吗', '么', '呢', '呀', '啊');
        if (t.Length == 0) return WorldSituationQueryKind.None;

        if (t is "现在几点" or "现在几点了" or "几点了" or "现在什么时间" or "什么时间" or "现在是白天还是晚上" or "白天还是晚上" or
            "天快黑了" or "快天黑了" or "还有多久天黑" or "离天黑还有多久" or "天快亮了" or "快天亮了" or
            "还有多久天亮" or "离天亮还有多久" or "查看时间" or "时间")
            return WorldSituationQueryKind.Time;

        if (t is "现在什么天气" or "什么天气" or "天气怎么样" or "查看天气" or "天气" or
            "外面下雨了" or "在下雨" or "下雨了" or "起沙尘暴了" or "刮大风了" or "大风天" or "今晚是灯笼夜" or "灯笼夜")
            return WorldSituationQueryKind.Weather;

        if (t is "现在有什么事件" or "当前事件" or "世界事件" or "事件状态" or "现在有事件" or
            "入侵进度" or "入侵打到多少了" or "哥布林打到多少了" or "海盗打到多少了" or "火星打到多少了" or
            "血月了" or "现在是血月" or "日食了" or "现在是日食" or "史莱姆雨" or "南瓜月" or "霜月" or
            "派对开始了" or "今天有派对" or "旧日军团" or "四柱还剩几个" or "天界柱进度" or
            "现在是困难模式" or "肉后了" or "进肉后了" or "打完肉山了" or "世界进度")
            return WorldSituationQueryKind.Events;

        if (t is "我们在哪" or "现在在哪" or "你在哪" or "你在哪里" or "我们在哪里" or
            "我们在什么群系" or "现在在什么群系" or "这是什么群系" or "什么群系" or "什么环境" or
            "现在在什么深度" or "当前位置" or "所在位置" or "这里是什么地方")
            return WorldSituationQueryKind.Location;

        if (t is "附近有什么发现" or "附近有什么" or "周围有什么" or "附近有生命水晶" or "附近有水晶" or
            "附近有旅商" or "旅商来了" or "附近有稀有怪" or "附近有被困npc" or "附近有被困的npc" or
            "看看周围" or "观察周围")
            return WorldSituationQueryKind.Nearby;

        return WorldSituationQueryKind.None;
    }

    public static string Format(WorldSituationQueryKind kind, in WorldSituationSnapshot data)
    {
        AmbientSnapshot a = data.Ambient;
        return kind switch
        {
            WorldSituationQueryKind.Time => FormatTime(a.DayTime, data.GameTime),
            WorldSituationQueryKind.Weather => FormatWeather(a),
            WorldSituationQueryKind.Events => FormatEvents(data),
            WorldSituationQueryKind.Location => FormatLocation(data),
            WorldSituationQueryKind.Nearby => FormatNearby(data),
            _ => ""
        };
    }

    private static string FormatTime(bool dayTime, double gameTime)
    {
        double clamped = Math.Max(0, gameTime);
        // Terraria: day starts 04:30 (54000 ticks = 15h); night starts 19:30 (32400 ticks = 9h).
        double totalHours = dayTime ? 4.5 + clamped / 3600.0 : 19.5 + clamped / 3600.0;
        if (totalHours >= 24.0) totalHours -= 24.0;
        int hour = (int)Math.Floor(totalHours) % 24;
        int minute = (int)Math.Floor((totalHours - Math.Floor(totalHours)) * 60.0) % 60;
        double remainingTicks = Math.Max(0, (dayTime ? 54000.0 : 32400.0) - clamped);
        int realMinutes = (int)Math.Round(remainingTicks / 3600.0);
        string phase = dayTime ? "白天" : "夜晚";
        string next = dayTime ? "天黑" : "天亮";
        string remain = realMinutes <= 0 ? $"不到 1 分钟就要{next}" : $"距离{next}约 {realMinutes} 分钟";
        return $"[TPA] 当前时间：{phase} {hour:00}:{minute:00}（{remain}）。";
    }

    private static string FormatWeather(in AmbientSnapshot a)
    {
        var tags = new List<string>(4);
        if (a.Thunderstorm) tags.Add("雷暴");
        else if (a.Raining) tags.Add("下雨");
        if (a.Sandstorm) tags.Add("沙尘暴");
        else if (a.Windy) tags.Add("大风天");
        if (a.SlimeRain) tags.Add("史莱姆雨");
        if (a.LanternNight) tags.Add("灯笼夜（幸运加成）");

        string weather = tags.Count == 0 ? (a.DayTime ? "晴朗白天" : "平静夜晚") : string.Join("、", tags);
        string extra = a.Raining || a.Thunderstorm ? "（雨天钓鱼有渔力加成）" : "";
        string depthNote = a.Depth is AmbientDepth.Underground or AmbientDepth.Underworld
            ? $"；当前位于{AmbientDialogue.DepthName(a.Depth)}，实际体感以地表天气为准"
            : "";
        return $"[TPA] 当前天气：{weather}{extra}{depthNote}。";
    }

    private static string FormatEvents(in WorldSituationSnapshot data)
    {
        AmbientSnapshot a = data.Ambient;
        var active = new List<string>(6);
        if (a.BossActive)
            active.Add($"Boss 战（{(string.IsNullOrWhiteSpace(a.BossName) ? "Boss" : a.BossName)}）");
        if (a.BloodMoon) active.Add("血月");
        if (a.Eclipse) active.Add("日食");
        if (a.PumpkinMoon) active.Add("南瓜月");
        if (a.FrostMoon) active.Add("霜月");
        if (a.SlimeRain) active.Add("史莱姆雨");
        if (a.InvasionType > 0)
        {
            string name = a.InvasionType switch
            {
                1 => "哥布林军队入侵",
                2 => "雪人军团",
                3 => "海盗入侵",
                4 => "火星暴乱",
                _ => "入侵事件"
            };
            if (data.InvasionProgressMax > 0)
            {
                int pct = Math.Clamp((int)Math.Round(100.0 * data.InvasionProgress / data.InvasionProgressMax), 0, 100);
                active.Add($"{name}（进度 {pct}%）");
            }
            else
            {
                active.Add(name);
            }
        }
        if (a.OldOnesArmy) active.Add("旧日军团");
        if (a.LunarPillarsActive)
        {
            string detail = !string.IsNullOrWhiteSpace(data.PillarNames)
                ? $"剩余 {data.RemainingPillars} 座：{data.PillarNames}"
                : $"剩余 {Math.Max(1, data.RemainingPillars)} 座";
            active.Add($"天界柱事件（{detail}）");
        }
        if (a.PartyActive) active.Add("派对");
        if (a.LanternNight) active.Add("灯笼夜");

        string mode = a.Hardmode ? "困难模式（肉后）" : "困难模式前（肉前）";
        if (active.Count == 0)
            return $"[TPA] 当前没有正在进行的大型世界事件（世界阶段：{mode}，{(a.DayTime ? "白天" : "夜晚")}）。";
        return $"[TPA] 当前进行中的事件：{string.Join("、", active)}（世界阶段：{mode}）。";
    }

    private static string FormatLocation(in WorldSituationSnapshot data)
    {
        AmbientSnapshot a = data.Ambient;
        string dark = a.InDarkness ? "，周围偏暗" : "";
        string threat = a.NearbyHostiles > 0 ? $"，附近有 {a.NearbyHostiles} 个敌怪" : "";
        return $"[TPA] 当前位置：{AmbientDialogue.DepthName(a.Depth)} / {AmbientDialogue.BiomeName(a.Biome)}，图格坐标 ({data.TileX}, {data.TileY}){dark}{threat}。";
    }

    private static string FormatNearby(in WorldSituationSnapshot data)
    {
        AmbientSnapshot a = data.Ambient;
        string highlights = string.IsNullOrWhiteSpace(a.NearbyHighlights) ? "暂无特别亮点" : a.NearbyHighlights;
        string npcs = data.FriendlyNpcCount > 0 ? $"附近可见友好 NPC {data.FriendlyNpcCount} 位" : "附近暂无可见友好 NPC";
        string hostiles = a.NearbyHostiles > 0 ? $"，附近敌怪 {a.NearbyHostiles} 个" : "，附近暂无敌怪";
        return $"[TPA] 视野内发现：{highlights}；{npcs}{hostiles}。";
    }
}
