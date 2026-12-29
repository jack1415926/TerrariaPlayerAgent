using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.Common;

public sealed class MultiplayerProfile : ModSystem
{
    private const int Format = 1;
    private TagCompound? checkpoint;
    private readonly List<TagCompound> modAccessoryOverflow = [];
    private Guid actorId;
    private string? problem;
    internal CompanionRoleConfig RestoredRole { get; private set; } = CompanionRoleConfig.Default;
    internal string? ActorId => actorId == Guid.Empty ? null : actorId.ToString("N");
    internal bool HasSavedProfile => checkpoint != null && actorId != Guid.Empty && problem == null;

    internal string? Prepare(Player owner, Player actor, bool create)
    {
        RestoredRole = CompanionRoleConfig.Default;
        if (MultiplayerTestEquipPolicy.Enabled)
            return checkpoint != null || create ? "[TPA] 装备测试夹具请使用单独的隔离测试世界。" :
                Initialize(actor);
        if (problem != null) return problem;
        if (Main.netMode != NetmodeID.Server || owner == null || !owner.active ||
            owner.whoAmI < 0 || owner.whoAmI >= Main.maxPlayers)
            return "[TPA] AI 世界档案需要在活跃的多人联机服务端中由在线玩家使用。";
        if (checkpoint == null && actorId == Guid.Empty)
        {
            if (!create) return "[TPA] 尚无队友档案，请点击「新建」或输入 /tpamp spawn new。";
            string? failure = Initialize(actor);
            if (failure != null) return failure;
            actorId = Guid.NewGuid();
        }
        else
        {
            if (create) return "[TPA] 已有队友档案，请点击「恢复」或输入 /tpamp spawn。";
            try
            {
                TagCompound saved = checkpoint ?? throw new InvalidOperationException("Missing checkpoint.");
                RestoreWithModSlots(actor, saved, modAccessoryOverflow, Mod.Logger);
                RestoredRole = ReadRole(saved);
                var demo = ModContent.GetInstance<DemoPlayerSystem>();
                foreach (int slot in saved.GetList<int>("craftedSlots"))
                    demo.TrackCraft(actor.inventory[slot]);
            }
            catch (Exception ex)
            {
                problem = "[TPA] 无法恢复 AI 队友档案，请核对成对的世界存档（.wld / .twld）备份。";
                Mod.Logger.Error($"[TPA-MP] Profile restore refused: {ex}");
                return problem;
            }
        }
        Mod.Logger.Info($"[TPA-MP] Profile actor={actorId:N}, world={Main.ActiveWorldFileData.UniqueId}, created={create}, role={RestoredRole.ModeKey}");
        return null;
    }

    internal static CompanionRoleConfig ReadRole(TagCompound? data) =>
        data != null && data.ContainsKey("role")
            ? CompanionDifficultyScaling.LoadTag(data.GetCompound("role"))
            : CompanionRoleConfig.Default;

    private string? Initialize(Player actor)
    {
        if (StartingInventory.TryApply(actor) is not { } failure) return null;
        Mod.Logger.Error($"[TPA] starting inventory failed; AI not spawned: {failure}");
        return $"[TPA] 生成失败：初始背包初始化异常（{failure.GetType().Name}）。";
    }

    internal void Capture(Player? actor)
    {
        if (actor == null || actorId == Guid.Empty || problem != null) return;
        try
        {
            var demo = ModContent.GetInstance<DemoPlayerSystem>();
            checkpoint = new TagCompound
            {
                ["format"] = Format, ["actor"] = actorId.ToString("N"),
                ["world"] = Main.ActiveWorldFileData.UniqueId.ToString("N"),
                ["appearance"] = CompanionAppearanceNative.SaveTag(CompanionAppearanceNative.CaptureFrom(actor)),
                ["role"] = CompanionDifficultyScaling.SaveTag(demo.Role),
                ["inventory"] = actor.inventory.Select(ItemIO.Save).ToList(),
                ["craftedSlots"] = Enumerable.Range(0, 50).Where(slot => !actor.inventory[slot].IsAir &&
                    demo.CraftedSlot(actor, actor.inventory[slot].type) == slot).ToList(),
                ["armor"] = actor.armor.Select(ItemIO.Save).ToList(),
                ["dye"] = actor.dye.Select(ItemIO.Save).ToList(),
                ["hideMisc"] = (byte)actor.hideMisc,
                ["miscEquips"] = actor.miscEquips.Select(ItemIO.Save).ToList(),
                ["miscDyes"] = actor.miscDyes.Select(ItemIO.Save).ToList(),
                ["respawnTicks"] = actor.dead ? Math.Max(1, actor.respawnTimer) : 0,
                ["selected"] = actor.selectedItem, ["life"] = Math.Max(1, actor.statLife),
                ["maxLife"] = actor.statLifeMax, ["mana"] = actor.statMana, ["maxMana"] = actor.statManaMax,
                ["lifeCrystals"] = actor.ConsumedLifeCrystals, ["lifeFruit"] = actor.ConsumedLifeFruit,
                ["manaCrystals"] = actor.ConsumedManaCrystals,
                ["potionDelay"] = actor.dead ? 0 : actor.potionDelay,
                ["buffs"] = Enumerable.Range(0, actor.buffType.Length)
                    .Where(i => !actor.dead && SaveBuff(actor.buffType[i]) && actor.buffTime[i] > 0)
                    .Select(i => new TagCompound { ["id"] = actor.buffType[i], ["ticks"] = actor.buffTime[i] }).ToList()
            };
            var modSlots = ModAccessorySlots.CaptureTag(actor, modAccessoryOverflow);
            if (modSlots.Count > 0) checkpoint["modAccessorySlots"] = modSlots;
        }
        catch (Exception ex)
        {
            problem = "[TPA] 保存 AI 队友档案失败，请查看服务端日志。";
            Mod.Logger.Error($"[TPA-MP] Profile capture failed: {ex}");
        }
    }

    private static void Restore(Player actor, TagCompound data) => RestoreWithModSlots(actor, data, []);

    private static void RestoreWithModSlots(Player actor, TagCompound data, List<TagCompound> overflow, log4net.ILog? logger = null)
    {
        Item[] Read(string key, int length)
        {
            var items = data.GetList<TagCompound>(key);
            if (items.Count != length) throw new InvalidOperationException($"Invalid profile {key} length.");
            return items.Select(ItemIO.Load).ToArray();
        }
        actor.inventory = Read("inventory", actor.inventory.Length);
        actor.armor = Read("armor", actor.armor.Length);
        actor.dye = Read("dye", actor.dye.Length);
        actor.hideMisc = data.ContainsKey("hideMisc") ? data.GetByte("hideMisc") : (byte)3;
        actor.miscEquips = Read("miscEquips", actor.miscEquips.Length);
        actor.miscDyes = Read("miscDyes", actor.miscDyes.Length);
        foreach (string key in new[] { "selected", "maxLife", "life", "maxMana", "mana",
            "lifeCrystals", "lifeFruit", "manaCrystals" })
            if (!data.ContainsKey(key)) throw new InvalidOperationException($"Missing profile field {key}.");
        actor.selectedItem = data.GetInt("selected");
        if (actor.selectedItem is < 0 or >= 50 || data.GetInt("maxLife") < 100 || data.GetInt("maxMana") < 20)
            throw new InvalidOperationException("Invalid profile slot or base stats.");
        // Legacy live checkpoints did not carry a death timer.
        actor.respawnTimer = data.GetInt("respawnTicks");
        actor.dead = actor.respawnTimer > 0;
        if (actor.respawnTimer < 0)
            throw new InvalidOperationException("Invalid profile respawn state.");
        actor.ConsumedLifeCrystals = data.GetInt("lifeCrystals");
        actor.ConsumedLifeFruit = data.GetInt("lifeFruit");
        actor.ConsumedManaCrystals = data.GetInt("manaCrystals");
        actor.statLifeMax = actor.statLifeMax2 = data.GetInt("maxLife");
        actor.statManaMax = actor.statManaMax2 = data.GetInt("maxMana");
        actor.statLife = actor.dead ? 0 : Math.Clamp(data.GetInt("life"), 1, actor.statLifeMax);
        actor.statMana = Math.Clamp(data.GetInt("mana"), 0, actor.statManaMax);
        actor.potionDelay = actor.dead ? 0 : Math.Max(0, data.GetInt("potionDelay"));
        Array.Clear(actor.buffType);
        Array.Clear(actor.buffTime);
        if (!actor.dead)
        {
            int index = 0;
            foreach (TagCompound entry in data.GetList<TagCompound>("buffs"))
            {
                int id = entry.GetInt("id"), ticks = entry.GetInt("ticks");
                if (index >= actor.buffType.Length) break;
                if (!SaveBuff(id) || ticks <= 0) continue;
                actor.buffType[index] = id;
                actor.buffTime[index++] = ticks;
            }
        }
        var craftedSlots = data.GetList<int>("craftedSlots");
        if (craftedSlots.Any(slot => slot is < 0 or >= 50 || !NativeCombat.IsSupportedServerWeapon(actor.inventory[slot])))
            throw new InvalidOperationException("Invalid crafted equipment slot.");
        // Legacy v1 checkpoints did not store an appearance compound; keep the original default look.
        CompanionAppearance appearance = data.ContainsKey("appearance")
            ? CompanionAppearanceNative.LoadTag(data.GetCompound("appearance"))
            : CompanionAppearance.Default;
        CompanionAppearanceNative.ApplyTo(actor, appearance);
        overflow.Clear();
        if (data.ContainsKey("modAccessorySlots"))
        {
            try
            {
                ModAccessorySlots.RestoreTag(actor, data.GetList<TagCompound>("modAccessorySlots"),
                    overflow, out int restored, out int returnedToBag);
                if (restored > 0 || returnedToBag > 0 || overflow.Count > 0)
                    logger?.Info($"[TPA-MP] Mod accessory slots restored={restored}, returnedToBag={returnedToBag}, overflow={overflow.Count}");
            }
            catch (Exception ex)
            {
                logger?.Warn($"[TPA-MP] Mod accessory slots restore warning: {ex.Message}");
            }
        }
    }

    private static bool SaveBuff(int id) => id > 0 && id < BuffID.Count &&
        (!Main.buffNoSave[id] || id is BuffID.PotionSickness or BuffID.ManaSickness);

    public override void SaveWorldData(TagCompound tag)
    {
        if (Main.netMode == NetmodeID.Server) Capture(ModContent.GetInstance<DemoPlayerSystem>().Actor);
        if (checkpoint == null && problem == null) return;
        var data = checkpoint == null ? new TagCompound() : (TagCompound)checkpoint.Clone();
        if (problem == null) data["revision"] = (long)Main.WorldFileMetadata.Revision;
        else data["invalid"] = (byte)1;
        if (Main.netMode == NetmodeID.Server && problem == null)
        {
            try { data["facilities"] = FacilityMemory.Current.Save(); }
            catch (Exception ex) { Mod.Logger.Warn($"[TPA-MP] Facility memory save omitted: {ex}"); }
        }
        tag["profile"] = data;
        if (problem == null && Main.netMode == NetmodeID.Server)
            Mod.Logger.Info($"[TPA-MP] Profile serialized actor={ActorId}, revision={Main.WorldFileMetadata.Revision}");
    }

    public override void LoadWorldData(TagCompound tag)
    {
        FacilityMemory.Current.ClearWorld();
        try
        {
            checkpoint = tag.GetCompound("profile");
            if (!checkpoint.ContainsKey("invalid") && checkpoint.GetInt("format") == Format &&
                checkpoint.GetLong("revision") == Main.WorldFileMetadata.Revision &&
                Guid.TryParse(checkpoint.GetString("actor"), out actorId) && actorId != Guid.Empty &&
                Guid.TryParse(checkpoint.GetString("world"), out Guid world) && world == Main.ActiveWorldFileData.UniqueId)
            {
                try { FacilityMemory.Current.Restore(checkpoint.GetCompound("facilities")); }
                catch (Exception ex)
                {
                    FacilityMemory.Current.ClearWorld();
                    Mod.Logger.Warn($"[TPA-MP] Facility memory ignored: {ex}");
                }
                return;
            }
        }
        catch (Exception ex) { Mod.Logger.Error($"[TPA-MP] Invalid profile: {ex}"); }
        problem = "[TPA] AI 队友档案与当前世界存档不匹配，请恢复成对的 .wld 与 .twld 备份。";
        Mod.Logger.Warn($"[TPA-MP] {problem}");
    }

    public override void ClearWorld()
    {
        checkpoint = null;
        modAccessoryOverflow.Clear();
        actorId = Guid.Empty;
        problem = null;
        RestoredRole = CompanionRoleConfig.Default;
    }
}
