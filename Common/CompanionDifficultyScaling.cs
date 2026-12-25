using System;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.GameContent.Events;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.Common;

// Native multiplayer difficulty scaling adaptation for Terraria 1.4.4.9 / tModLoader 2026.10.3.1.
//
// Verified native entrypoints:
// 1. Terraria.NPC.GetActivePlayerCount():
//    Loops Main.player[0..254] and counts player.active (in NetmodeID.Server).
//    Called by NPC.ScaleStats (Expert/Master/Journey>=2x/FTW Boss & boss-part scaling, plus
//    NPCLoader.ApplyDifficultyAndPlayerScaling for ModNPC & GlobalNPC hooks), NPC.GetBalance(),
//    and propagates to NPC.statsAreScaledForThisManyPlayers / GetMatchingSpawnParams / GetMyBalance.
//    Because the AI is an active Player in Main.player[], Combat mode is ALREADY counted once
//    natively (never double-counted). Logistics mode excludes the AI here without touching Player.active.
// 2. Terraria.Main.StartInvasion / Main.CanStartInvasion:
//    Loops Main.player[0..254] and counts player.active && player.ConsumedLifeCrystals >= 5.
//    Controls Goblin Army (80+40*N), Frost Legion (80+40*N), Pirate Invasion (120+60*N), and
//    Martian Madness (160+40*N). Combat mode follows exact vanilla Life Crystal rules;
//    Logistics mode excludes the AI slot inside that counting loop.
// 3. Terraria.GameContent.Events.DD2Event.Difficulty_{1,2,3}_SpawnMonsterFromGate:
//    Reads Main.CurrentFrameFlags.ActivePlayersCount for the 1.3^(N-1) enemy cap scaling.
//    Adjusted locally inside those methods so non-combat systems (Main.PlayerLoaded, bed sleep)
//    keep the real ActivePlayersCount untouched.
// 4. Terraria.GameContent.ItemDropRules.DropOneByOne.TryDroppingItem:
//    Reads Main.CurrentFrameFlags.ActivePlayersCount for Lunar Pillar fragment bonus drops per player.
//    Adjusted locally so Logistics mode does not inflate combat reward drops.
//
// Third-party Mod compatibility boundary:
// - Mods using ModNPC/GlobalNPC.ApplyDifficultyAndPlayerScaling, NPC.GetActivePlayerCount(),
//   NPC.GetBalance(), NPC.GetMyBalance(), or NPC.statsAreScaledForThisManyPlayers automatically
//   inherit Combat/Logistics scaling semantics.
// - Mods that bypass those public entrypoints and manually iterate Main.player[i].active or
//   Netplay.Clients[i].IsActive in custom AI/event code are outside the scope of this minimal adapter.
public sealed class CompanionDifficultyScaling : ModSystem
{
    public override void Load()
    {
        On_NPC.GetActivePlayerCount += AdjustNpcActivePlayerCount;
        IL_Main.StartInvasion += ExcludeLogisticsFromInvasionCount;
        IL_Main.CanStartInvasion += ExcludeLogisticsFromInvasionCount;
        IL_DD2Event.Difficulty_1_SpawnMonsterFromGate += AdjustDd2ActivePlayersCount;
        IL_DD2Event.Difficulty_2_SpawnMonsterFromGate += AdjustDd2ActivePlayersCount;
        IL_DD2Event.Difficulty_3_SpawnMonsterFromGate += AdjustDd2ActivePlayersCount;
        IL_DropOneByOne.TryDroppingItem += AdjustDropOneByOneActivePlayersCount;
    }

    public override void Unload()
    {
        On_NPC.GetActivePlayerCount -= AdjustNpcActivePlayerCount;
        IL_Main.StartInvasion -= ExcludeLogisticsFromInvasionCount;
        IL_Main.CanStartInvasion -= ExcludeLogisticsFromInvasionCount;
        IL_DD2Event.Difficulty_1_SpawnMonsterFromGate -= AdjustDd2ActivePlayersCount;
        IL_DD2Event.Difficulty_2_SpawnMonsterFromGate -= AdjustDd2ActivePlayersCount;
        IL_DD2Event.Difficulty_3_SpawnMonsterFromGate -= AdjustDd2ActivePlayersCount;
        IL_DropOneByOne.TryDroppingItem -= AdjustDropOneByOneActivePlayersCount;
    }

    internal static bool ShouldExcludeAuthoritativeActor()
    {
        if (Main.netMode == NetmodeID.SinglePlayer) return false;
        DemoPlayerSystem? demo = ModContent.GetInstance<DemoPlayerSystem>();
        return demo?.Actor is { } actor &&
               actor.whoAmI >= 0 && actor.whoAmI < 255 &&
               !demo.Role.CountInDifficultyScaling &&
               NativeCombat.IsAuthoritativeActor(actor);
    }

    internal static bool ShouldExcludeSlot(int slot)
    {
        if (Main.netMode == NetmodeID.SinglePlayer || slot < 0 || slot >= 255) return false;
        DemoPlayerSystem? demo = ModContent.GetInstance<DemoPlayerSystem>();
        return demo?.Actor is { } actor &&
               actor.whoAmI == slot &&
               !demo.Role.CountInDifficultyScaling &&
               NativeCombat.IsAuthoritativeActor(actor);
    }

    private static int AdjustNpcActivePlayerCount(On_NPC.orig_GetActivePlayerCount orig)
    {
        int count = orig();
        if (Main.netMode == NetmodeID.SinglePlayer) return count;
        return ShouldExcludeAuthoritativeActor() ? Math.Max(0, count - 1) : count;
    }

    private static int AdjustCombatActivePlayersCount(int count)
    {
        if (Main.netMode == NetmodeID.SinglePlayer) return count;
        return ShouldExcludeAuthoritativeActor() ? Math.Max(0, count - 1) : count;
    }

    private static void ExcludeLogisticsFromInvasionCount(ILContext il)
    {
        var cursor = new ILCursor(il);
        int loopVar = -1;
        if (!cursor.TryGotoNext(MoveType.After,
            i => i.MatchLdsfld<Main>(nameof(Main.player)),
            i => i.MatchLdloc(out loopVar),
            i => i.OpCode == OpCodes.Ldelem_Ref,
            i => i.MatchLdfld<Entity>(nameof(Entity.active))))
            throw new InvalidOperationException($"TPA invasion player count pattern missing in {il.Method.Name}; recheck tML version.");

        cursor.Emit(OpCodes.Ldloc, il.Body.Variables[loopVar]);
        cursor.EmitDelegate<Func<bool, int, bool>>((active, slot) => active && !ShouldExcludeSlot(slot));
    }

    private static bool IsActivePlayersCountField(Instruction instruction) =>
        instruction.OpCode == OpCodes.Ldsfld &&
        instruction.Operand is FieldReference field &&
        field.Name == nameof(Main.CurrentFrameFlags.ActivePlayersCount) &&
        field.DeclaringType.Name == nameof(Main.CurrentFrameFlags);

    private static void AdjustDd2ActivePlayersCount(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.After, IsActivePlayersCountField))
            throw new InvalidOperationException($"TPA DD2 ActivePlayersCount pattern missing in {il.Method.Name}; recheck tML version.");

        cursor.EmitDelegate<Func<int, int>>(AdjustCombatActivePlayersCount);
    }

    private static void AdjustDropOneByOneActivePlayersCount(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.After, IsActivePlayersCountField))
            throw new InvalidOperationException($"TPA DropOneByOne ActivePlayersCount pattern missing in {il.Method.Name}; recheck tML version.");

        cursor.EmitDelegate<Func<int, int>>(AdjustCombatActivePlayersCount);
    }

    // Mode switching is disallowed during active Boss fights, invasions/wave events, or unfinished sustained attacks
    // to prevent changing multiplayer difficulty scaling rules mid-encounter.
    internal static string? GetModeSwitchBlockReason(Player? actor, DemoPlayerSystem demo)
    {
        if (HasActiveBoss())
            return "当前正在进行 Boss 战，请待 Boss 战结束后再切换角色模式。";
        if (HasActiveCombatEvent())
            return "当前正在进行入侵或大型战斗事件，请待事件结束后再切换角色模式。";
        if (actor != null && HasUnfinishedSustainedAttack(actor, demo))
            return "队友正在进行持续攻击或武器动作，请等待攻击结束或先停止后再切换角色模式。";
        return null;
    }

    internal static bool HasActiveBoss()
    {
        if (NPC.MoonLordCountdown > 0 || Main.CurrentFrameFlags.AnyActiveBossNPC)
            return true;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (!npc.active) continue;
            if (npc.boss ||
                npc.type is NPCID.EaterofWorldsHead or NPCID.EaterofWorldsBody or NPCID.EaterofWorldsTail or NPCID.BrainofCthulhu ||
                (npc.type >= NPCID.None && npc.type < NPCID.Sets.DangerThatPreventsOtherDangers.Length &&
                 NPCID.Sets.DangerThatPreventsOtherDangers[npc.type]))
                return true;
        }
        return false;
    }

    internal static bool HasActiveCombatEvent() =>
        (Main.invasionType > 0 && Main.invasionSize > 0) ||
        DD2Event.Ongoing ||
        Main.pumpkinMoon ||
        Main.snowMoon ||
        NPC.LunarApocalypseIsUp;

    internal static bool HasUnfinishedSustainedAttack(Player actor, DemoPlayerSystem demo)
    {
        if (demo.AttackInputActive) return true;
        if (!actor.dead && actor.channel && NativeCombat.IsSupportedServerWeapon(actor.HeldItem)) return true;
        if (!actor.dead && actor.itemAnimation > 0 && demo.OwnsWeaponUse(actor.HeldItem)) return true;
        return false;
    }

    internal static TagCompound SaveTag(CompanionRoleConfig role)
    {
        CompanionRoleConfig safe = role.TryValidate(out var normalized, out _) ? normalized : CompanionRoleConfig.Default;
        return new TagCompound
        {
            ["version"] = CompanionRoleConfig.ProfileVersion,
            ["mode"] = (byte)safe.Mode,
            ["allowCombat"] = (byte)(safe.AllowCombat ? 1 : 0),
            ["countInDifficultyScaling"] = (byte)(safe.CountInDifficultyScaling ? 1 : 0)
        };
    }

    internal static CompanionRoleConfig LoadTag(TagCompound? tag)
    {
        if (tag == null || tag.Count == 0 || !tag.ContainsKey("mode"))
            return CompanionRoleConfig.Default;
        return CompanionRoleConfig.SanitizeForRestore(tag.GetByte("mode"));
    }
}
