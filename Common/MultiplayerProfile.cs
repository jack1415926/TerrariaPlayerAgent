using System;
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
    private Guid actorId;
    private string? problem;
    internal string? ActorId => actorId == Guid.Empty ? null : actorId.ToString("N");

    internal string? Prepare(Player owner, Player actor, bool create)
    {
        if (MultiplayerTestEquipPolicy.Enabled)
            return checkpoint != null || create ? "Use a separate test world for equipment fixtures." :
                Initialize(actor);
        if (problem != null) return problem;
        if (!Netplay.Clients[owner.whoAmI].Socket.GetRemoteAddress().IsLocalHost() ||
            Netplay.Clients.Count(client => client.State == 10) != 1)
            return "AI world profiles require a single local Host & Play controller.";
        if (checkpoint == null && actorId == Guid.Empty)
        {
            if (!create) return "No AI profile found. In a new test world use /tpamp spawn new to create it explicitly.";
            string? failure = Initialize(actor);
            if (failure != null) return failure;
            actorId = Guid.NewGuid();
        }
        else
        {
            if (create) return "An AI profile already exists. Use /tpamp spawn to restore it.";
            try { Restore(actor, checkpoint ?? throw new InvalidOperationException("Missing checkpoint.")); }
            catch (Exception ex)
            {
                problem = "AI profile could not be restored. Check the world and mod-world backup pair.";
                Mod.Logger.Error($"[TPA-MP] Profile restore refused: {ex}");
                return problem;
            }
        }
        Mod.Logger.Info($"[TPA-MP] Profile actor={actorId:N}, world={Main.ActiveWorldFileData.UniqueId}, created={create}");
        return null;
    }

    private string? Initialize(Player actor)
    {
        if (StartingInventory.TryApply(actor) is not { } failure) return null;
        Mod.Logger.Error($"[TPA] starting inventory failed; AI not spawned: {failure}");
        return $"Spawn failed: starting inventory initialization failed ({failure.GetType().Name}).";
    }

    internal void Capture(Player? actor)
    {
        if (actor == null || actorId == Guid.Empty || problem != null) return;
        try
        {
            checkpoint = new TagCompound
            {
                ["format"] = Format, ["actor"] = actorId.ToString("N"),
                ["world"] = Main.ActiveWorldFileData.UniqueId.ToString("N"),
                ["inventory"] = actor.inventory.Select(ItemIO.Save).ToList(),
                ["armor"] = actor.armor.Select(ItemIO.Save).ToList(),
                ["dye"] = actor.dye.Select(ItemIO.Save).ToList(),
                ["miscEquips"] = actor.miscEquips.Select(ItemIO.Save).ToList(),
                ["miscDyes"] = actor.miscDyes.Select(ItemIO.Save).ToList(),
                ["selected"] = actor.selectedItem, ["life"] = Math.Max(1, actor.statLife),
                ["maxLife"] = actor.statLifeMax, ["mana"] = actor.statMana, ["maxMana"] = actor.statManaMax,
                ["lifeCrystals"] = actor.ConsumedLifeCrystals, ["lifeFruit"] = actor.ConsumedLifeFruit,
                ["manaCrystals"] = actor.ConsumedManaCrystals
            };
        }
        catch (Exception ex)
        {
            problem = "AI profile could not be captured. Check the server log.";
            Mod.Logger.Error($"[TPA-MP] Profile capture failed: {ex}");
        }
    }

    private static void Restore(Player actor, TagCompound data)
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
        actor.miscEquips = Read("miscEquips", actor.miscEquips.Length);
        actor.miscDyes = Read("miscDyes", actor.miscDyes.Length);
        actor.selectedItem = Math.Clamp(data.GetInt("selected"), 0, 49);
        actor.ConsumedLifeCrystals = data.GetInt("lifeCrystals");
        actor.ConsumedLifeFruit = data.GetInt("lifeFruit");
        actor.ConsumedManaCrystals = data.GetInt("manaCrystals");
        actor.statLifeMax = actor.statLifeMax2 = Math.Max(100, data.GetInt("maxLife"));
        actor.statManaMax = actor.statManaMax2 = Math.Max(20, data.GetInt("maxMana"));
        actor.statLife = Math.Clamp(data.GetInt("life"), 1, actor.statLifeMax);
        actor.statMana = Math.Clamp(data.GetInt("mana"), 0, actor.statManaMax);
    }

    public override void SaveWorldData(TagCompound tag)
    {
        if (Main.netMode == NetmodeID.Server) Capture(ModContent.GetInstance<DemoPlayerSystem>().Actor);
        if (checkpoint == null && problem == null) return;
        var data = checkpoint == null ? new TagCompound() : (TagCompound)checkpoint.Clone();
        if (problem == null) data["revision"] = (long)Main.WorldFileMetadata.Revision;
        else data["invalid"] = true;
        tag["profile"] = data;
        if (problem == null && Main.netMode == NetmodeID.Server)
            Mod.Logger.Info($"[TPA-MP] Profile serialized actor={ActorId}, revision={Main.WorldFileMetadata.Revision}");
    }

    public override void LoadWorldData(TagCompound tag)
    {
        try
        {
            checkpoint = tag.GetCompound("profile");
            if (!checkpoint.GetBool("invalid") && checkpoint.GetInt("format") == Format &&
                checkpoint.GetLong("revision") == Main.WorldFileMetadata.Revision &&
                Guid.TryParse(checkpoint.GetString("actor"), out actorId) && actorId != Guid.Empty &&
                Guid.TryParse(checkpoint.GetString("world"), out Guid world) && world == Main.ActiveWorldFileData.UniqueId)
                return;
        }
        catch (Exception ex) { Mod.Logger.Error($"[TPA-MP] Invalid profile: {ex}"); }
        problem = "AI profile does not match this world save. Restore matching .wld and .twld backups.";
        Mod.Logger.Warn($"[TPA-MP] {problem}");
    }

    public override void ClearWorld()
    {
        checkpoint = null;
        actorId = Guid.Empty;
        problem = null;
    }
}
