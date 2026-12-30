using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.GameContent;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    // Runtime consent, not a task queue. The admitted goal is the only running job.
    internal sealed record AssistPermit(LocalBehavior Behavior, ulong Expires, WorldChest? Box = null, string? Name = null, GrowthUpgrade? Upgrade = null)
    {
        internal bool Bound => Main.GameUpdateCount < Expires &&
            (Box == null || Box.Name == Name && WorldChest.Read(Box.Tile) == Box);
    }

    private sealed class Assistance(bool enabled, string world, int generation, string controller)
    {
        internal bool Enabled => enabled;
        internal string Mode => enabled ? "自主协助" : "建议";
        internal bool Valid(MultiplayerTasks tasks) => tasks.Probe.ControllerValid && tasks.Probe.ControllerToken == controller &&
            WorldId == world && tasks.Demo.ActorGeneration == generation && tasks.Demo.Actor is { dead: false } actor &&
            tasks.CanOrderChest(tasks.Probe.ControllerSlot, actor);
        internal readonly Dictionary<LocalBehavior, AssistPermit> Grants = [];
        internal readonly Dictionary<LocalBehavior, ulong> Cooldowns = [];
        internal readonly List<BehaviorCandidate> Review = [];
        internal readonly HashSet<string> Reported = [];
        internal ulong NextReview, NextNotice, StationarySince;
        internal Vector2 OwnerPoint;
        internal string Outcome = "等待合适时机";
        internal int DropSlot = -1;
        internal int Notices;
    }

    private Assistance? assistance;
    private const ulong GrantLifetime = 18_000;
    private const string GrantHelp = "请指定一项：跟随、拾取木箭、补箭、补箭，取料 箱名、整理 箱名、整理背包、快速堆叠 箱名、提升采矿、探索、采铁矿。";

    private static string AssistName(LocalBehavior action) => action switch
    {
        LocalBehavior.AssistFollow => "跟随",
        LocalBehavior.SupplyArrows => "补箭",
        LocalBehavior.FetchArrows => "拾取木箭",
        LocalBehavior.SortBox => "单箱整理",
        LocalBehavior.QuickStack => "快速堆叠",
        LocalBehavior.UpgradePick => "提升采矿",
        LocalBehavior.SortPack => "整理背包",
        LocalBehavior.Scout => "探索",
        LocalBehavior.MineIron => "采铁矿",
        LocalBehavior.Suggest => "建议",
        _ => "待命"
    };

    private string AssistanceStatus(bool diagnostic)
    {
        if (assistance is not { } state) return "[TPA] 指令模式。无自主授权。";
        var grants = state.Grants.Values.Where(p => p.Bound).Select(p =>
            $"{AssistName(p.Behavior)}{(p.Box == null ? "" : $"「{p.Name}」")}({(p.Expires - Main.GameUpdateCount) / 60}秒)");
        string summary = string.Join("、", grants.DefaultIfEmpty("无"));
        string scores = string.Join("、", state.Review.Select(c => $"{AssistName(c.Behavior)} {c.Utility}"));
        string cooldown = string.Join("、", state.Cooldowns.Where(p => p.Value > Main.GameUpdateCount)
            .Select(p => $"{AssistName(p.Key)} {(p.Value - Main.GameUpdateCount + 59) / 60}秒"));
        return $"[TPA] {state.Mode}模式。待用授权：{summary}。{Activity}。{state.Outcome.TrimEnd('。')}" +
            (diagnostic ? $"。{localDecision.Scores()}。上次可行候选：{(scores.Length == 0 ? "无" : scores)}。冷却：{(cooldown.Length == 0 ? "无" : cooldown)}。提醒 {state.Notices} 次" : "");
    }

    private void ResetAssistance()
    {
        if (assistance == null) return;
        ClearAssistanceQuestion();
        if (activeGoal?.Assistance != null)
        {
            CancelActiveGoal("自主授权已撤销", "authorization_lost");
            if (!SafetyOwnsInputs) Demo.Stop();
        }
        if (companion.Assisting)
        {
            companion.EndFollow();
            if (!SafetyOwnsInputs) Demo.Stop();
        }
        assistance = null;
        localDecision.Opportunities = [];
    }

    private void ClearAssistanceQuestion()
    {
        if (pendingModel?.goal.Intent is not { } intent) return;
        if (intent.AssistQuestion != null) ClearPending();
        else if (intent.PreviousPending?.goal.Intent?.AssistQuestion != null) intent.PreviousPending = null;
    }

    // A missing box name requests a choice. A null name means this option needs no box.
    private static LocalBehavior ParseGrant(string option, out string? boxName)
    {
        int space = option.IndexOf(' ');
        string verb = (space < 0 ? option : option[..space]).Replace(',', '，');
        boxName = verb is "整理" or "快速堆叠" or "补箭，取料"
            ? (space < 0 ? "" : option[(space + 1)..].Trim())
            : null;
        return (boxName == null ? option : verb) switch
        {
            "整理" => LocalBehavior.SortBox,
            "快速堆叠" => LocalBehavior.QuickStack,
            "补箭" or "补箭，取料" => LocalBehavior.SupplyArrows,
            "提升采矿" or "提升采矿能力" => LocalBehavior.UpgradePick,
            "整理背包" => LocalBehavior.SortPack,
            "跟随" => LocalBehavior.AssistFollow,
            "拾取木箭" => LocalBehavior.FetchArrows,
            "探索" => LocalBehavior.Scout,
            "采铁矿" => LocalBehavior.MineIron,
            _ => LocalBehavior.Wait
        };
    }

    private bool? ConfigureAssistance(int sender, string text, string normalized, Player actor, out string reply,
        WorldChest? chosen = null)
    {
        reply = "";
        if (assistance != null && !assistance.Valid(this)) ResetAssistance();
        if (normalized is "自主状态" or "自主诊断")
        {
            reply = AssistanceStatus(normalized == "自主诊断");
            return true;
        }
        if (normalized is not ("指令模式" or "建议模式" or "自主协助模式" or "撤销自主授权") &&
            !normalized.StartsWith("自主授权", StringComparison.Ordinal)) return null;
        if (!CanOrderChest(sender, actor) || MultiplayerLocalGoals.BlocksWrite(text, normalized))
        {
            reply = "[TPA] 请在控制者和队友存活时明确指定自主设置。";
            return false;
        }
        if (normalized is "指令模式" or "建议模式" or "自主协助模式" or "撤销自主授权")
        {
            if (normalized == "撤销自主授权" || normalized != (assistance?.Mode ?? "指令") + "模式")
            {
                ResetAssistance();
                if (normalized is "建议模式" or "自主协助模式")
                    assistance = new(normalized == "自主协助模式", WorldId, Demo.ActorGeneration, Probe.ControllerToken!);
            }
            reply = AssistanceStatus(false) + (assistance?.Enabled == true ? " 用「自主授权」选择权限。" : "");
            return true;
        }
        if (assistance is not { Enabled: true } state || !state.Valid(this))
        {
            reply = "[TPA] 请先切换到自主协助模式。";
            return false;
        }
        string option = normalized[4..].Trim();
        LocalBehavior action = ParseGrant(option, out string? boxName);
        if (boxName == "")
        {
            var boxes = WorldChest.Nearby(actor).Where(b => !b.Locked && !b.Busy).Take(17).ToArray();
            if (boxes.Length != 1)
            {
                reply = AskLocalChest(actor, text, null, boxes, option);
                return boxes.Length > 0;
            }
            chosen = boxes[0];
            boxName = chosen.Name;
        }
        if (option == "")
        {
            var question = LocalIntentGoal(text, default, actor, null);
            var intent = question.Intent!;
            intent.AssistQuestion = option;
            intent.Question = GrantHelp;
            intent.WaitingForAnswer = true;
            SubmitModelGoal(question, null, out _);
            reply = "[TPA] " + intent.Question;
            return true;
        }
        if (action == LocalBehavior.Wait) { reply = "[TPA] " + GrantHelp; return false; }
        WorldChest? box = chosen;
        if (boxName != null && chosen == null)
        {
            if (WorldChest.Nearby(actor).Where(b => b.Name == boxName).ToArray() is not [WorldChest selected] ||
                selected.Locked || selected.Busy)
            { reply = "[TPA] 请指定唯一、可见、未锁定且无人使用的普通箱。"; return false; }
            box = selected;
        }
        GrowthUpgrade? upgrade = null;
        if (action == LocalBehavior.UpgradePick)
        {
            upgrade = GrowthUpgrade.Choose(actor, false, true, false, out string gap, prepared: true);
            if (upgrade == null) { reply = "[TPA] " + gap + "。只用背包现成材料，未授权。"; return false; }
        }
        string scope = action switch
        {
            LocalBehavior.AssistFollow => "五分钟内空闲时跟随，不允许摔伤",
            LocalBehavior.FetchArrows => "接近并拾取一堆分配给队友的木箭，最多100支",
            LocalBehavior.SupplyArrows => "低箭量时用背包现成材料补至100支木箭" +
                (box == null ? "" : $"，可从{Label(box)}取木箭和注册配方所需普通材料"),
            LocalBehavior.UpgradePick => $"只用背包备料制作并手持{upgrade!.Summary}，不采集、不取箱",
            LocalBehavior.SortPack => "背包拥挤且存在可合堆物资时整理普通槽",
            LocalBehavior.QuickStack => $"向{Label(box!)}存入同类普通材料，保留快捷栏、手持、收藏和补给",
            LocalBehavior.SortBox => $"只整理{Label(box!)}，保留名称，不扩容",
            LocalBehavior.Scout => "观察附近12格，30秒内尝试返回，不开路不采矿",
            _ => "在附近12格找铁矿，最多采1格并尝试返回，限30秒，不开路"
        };
        (bool, string) Grant()
        {
            if (!ReferenceEquals(assistance, state) || !state.Valid(this) || box != null && ChangedChest(actor, box, boxName!))
                return (false, "[TPA] 模式或授权对象已变化，请重新下令。");
            if (state.Grants.TryGetValue(action, out var prior) && prior.Bound || activeGoal?.Assistance?.Behavior == action)
                return (false, "[TPA] 已有同类授权或正在执行，未叠加额度。");
            if (upgrade != null && GrowthUpgrade.Choose(actor, false, true, false, out _, upgrade.Type, true) != upgrade)
                return (false, "[TPA] 镐力、配方或备料已变化，请重新下令。");
            state.Grants[action] = new(action, Main.GameUpdateCount + GrantLifetime, box, boxName, upgrade);
            state.NextReview = 0;
            return (true, $"[TPA] 已授权{scope}。五分钟内有效，除跟随外每项只启动一次。");
        }
        if (box != null || action == LocalBehavior.MineIron || upgrade != null)
        {
            reply = PrepareDirectOffer(sender, actor, text, default, $"空闲时{scope}，五分钟内限一次", Grant);
            return true;
        }
        (bool ok, reply) = Grant();
        if (ok) ClearAssistanceQuestion();
        return ok;
    }

    private void UpdateAssistance()
    {
        if (assistance is not { } state) return;
        if (!state.Valid(this))
        {
            ResetAssistance();
            return;
        }
        var owner = Main.player[Probe.ControllerSlot];
        if (Vector2.DistanceSquared(state.OwnerPoint, owner.Center) > 32 * 32)
        {
            state.OwnerPoint = owner.Center;
            state.StationarySince = Main.GameUpdateCount;
        }
        if (activeGoal?.Assistance is { } permit && !permit.Bound)
        {
            CancelActiveGoal("自主授权到期或箱子已变化", "authorization_lost");
            if (!SafetyOwnsInputs) Demo.Stop();
        }
        if (activeGoal?.Assistance != null && state.Grants.TryGetValue(LocalBehavior.AssistFollow, out var leash) &&
            leash.Bound && !owner.WithinRange(Demo.Actor!.Center, 16 * 16))
        {
            CancelActiveGoal("玩家已走远，结束自主后勤并恢复跟随", "owner_moved");
            if (!SafetyOwnsInputs) Demo.Stop();
            state.Cooldowns.Remove(LocalBehavior.AssistFollow);
            state.NextReview = 0;
        }
        if (companion.Assisting && (!state.Grants.TryGetValue(LocalBehavior.AssistFollow, out var follow) || !follow.Bound))
        {
            companion.EndFollow();
            if (!SafetyOwnsInputs) Demo.Stop();
        }
    }

    private bool OwnerFighting => Main.player[Probe.ControllerSlot] is { itemAnimation: > 0, HeldItem.damage: > 0 } ||
        localRisk.Target != null && localRisk.Target.WithinRange(Main.player[Probe.ControllerSlot].Center, 160);

    private void ReviewAssistance(Player actor, Player owner, float gap, ulong tick)
    {
        localDecision.Opportunities = [];
        if (assistance is not { } state || tick < state.NextReview || activeGoal != null || pendingModel != null ||
            pickupChoice is { } choice && Matches(choice.Scope) && choice.Options.Any(o => tick < o.Drop.Expires) ||
            equipmentCheck != null || companion.HasOrder && !companion.Assisting ||
            Demo.MovementInputActive && !companion.Assisting || localRisk.Hostile || localRisk.Environment ||
            companion.Risk.IncomingShot || localRisk.Target != null || OwnerFighting || actor.reuseDelay > 0) return;
        state.NextReview = tick + 60;
        state.Review.Clear();
        state.DropSlot = -1;
        localDecision.Opportunities = state.Review;
        foreach (var pair in state.Grants.ToArray())
            if (!pair.Value.Bound) state.Grants.Remove(pair.Key);

        bool Ready(LocalBehavior action) => state.Enabled && state.Grants.ContainsKey(action) &&
            tick >= state.Cooldowns.GetValueOrDefault(action);
        bool camp = gap <= 160 && tick - state.StationarySince >= 120 && owner.velocity.LengthSquared() < 1;
        bool underground = actor.Center.Y / 16 > Main.worldSurface || actor.ZoneDirtLayerHeight || actor.ZoneRockLayerHeight;
        bool eventRisk = WorldEvents.Dangerous || Main.invasionSize > 0;
        int travelRisk = (Main.dayTime ? 0 : 5) + (Main.raining && !underground ? 4 : 0) +
            (actor.ZoneCorrupt || actor.ZoneCrimson || actor.ZoneDungeon ? 8 : 0);
        var pack = actor.inventory.Take(WorldChest.InventorySlots);
        bool bow = pack.Any(i => !i.IsAir && i.useAmmo == AmmoID.Arrow);
        int arrows = actor.inventory.Take(58).Where(i => i.ammo == AmmoID.Arrow && WorldChest.Available(i)).Sum(i => i.stack);
        bool low = bow && arrows < 10;
        bool medicine = pack.Any(i => i.healLife > 0 && WorldChest.Available(i));
        bool injured = actor.statLife * 2 < actor.statLifeMax2;
        bool needHeal = !medicine && actor.statLife < actor.statLifeMax2;
        var ore = FacilityMemory.Current.Exploration.NearestOre(TileID.Iron, actor.Bottom.ToTileCoordinates(), 12);
        bool shortage = lastResultController == Probe.ControllerToken && lastResult?.Contains("缺少") == true &&
            (lastResult.Contains("铁矿") || lastResult.Contains("铁锭"));
        bool hasStock = CraftBatchOrder.Stock(actor, ItemID.Wood, false) > 0 &&
            CraftBatchOrder.Stock(actor, ItemID.StoneBlock, false) > 0;
        if (Ready(LocalBehavior.AssistFollow) && gap > 128 && !companion.Assisting)
            state.Review.Add(new(LocalBehavior.AssistFollow, 35 + (int)Math.Min(30, gap / 16), "与玩家距离较远"));
        bool full = pack.Count(i => i.IsAir) <= 4;
        var loose = WorldChest.LooseSlots(actor).Select(s => actor.inventory[s]).ToArray();
        bool clutter = loose.GroupBy(i => i.type).Any(g => g.Count() >= 3);
        if (camp && eventRisk && !injured && low && Ready(LocalBehavior.SupplyArrows) &&
            state.Grants[LocalBehavior.SupplyArrows].Box == null && LocalTerrain.Grounded(actor) &&
            CanSupplyArrows(actor, null, out _))
            state.Review.Add(new(LocalBehavior.SupplyArrows, 52, "事件间隙用现成材料补箭"));
        if (camp && !eventRisk && !injured && LocalTerrain.Grounded(actor))
        {
            if (low && Ready(LocalBehavior.FetchArrows))
            {
                int slot = MultiplayerPickup.NearbySlots(actor).FirstOrDefault(s => EligibleArrows(actor, Main.item[s]), -1);
                if (slot >= 0)
                {
                    state.DropSlot = slot;
                    int cost = (int)(Vector2.Distance(actor.Center, Main.item[slot].Center) / 16);
                    state.Review.Add(new(LocalBehavior.FetchArrows, 59 - cost - travelRisk, "箭量不足，附近有分配给我的木箭"));
                }
            }
            if (low && Ready(LocalBehavior.SupplyArrows))
            {
                WorldChest? box = state.Grants[LocalBehavior.SupplyArrows].Box;
                if (CanSupplyArrows(actor, box, out string reason))
                    state.Review.Add(new(LocalBehavior.SupplyArrows, 48 - arrows - (box == null ? 0 : 4), "弓可用，箭不足10支"));
                else state.Outcome = "补箭等待：" + reason;
            }
            // Re-evaluate live stock after gathering or returning, never enqueue work during a plan.
            if (Ready(LocalBehavior.QuickStack) && state.Grants[LocalBehavior.QuickStack].Box is { } store &&
                store.Accessible(actor) && (full || clutter || loose.Sum(i => (long)i.stack) >= 20) &&
                loose.Where(i => store.QuickCapacity(i) > 0).Sum(i => (long)i.stack) >= (full ? 1 : 10))
                state.Review.Add(new(LocalBehavior.QuickStack, full ? 46 : 36, "驻留在授权箱旁，有同类材料可存"));
            if (Ready(LocalBehavior.SortPack) && (full || clutter) && loose.Any(a => a.stack < a.maxStack &&
                loose.Any(b => !ReferenceEquals(a, b) && a.type == b.type && a.prefix == b.prefix &&
                    WorldChest.SameSavedData(a, b) && Terraria.ModLoader.ItemLoader.CanStack(a, b))))
                state.Review.Add(new(LocalBehavior.SortPack, 35, "背包拥挤，有可合堆材料"));
            if (Ready(LocalBehavior.UpgradePick) && state.Grants[LocalBehavior.UpgradePick].Upgrade is { } upgrade)
            {
                if (GrowthAdvisor.Pick(actor) >= ContentSamples.ItemsByType[upgrade.Type].pick)
                    state.Grants.Remove(LocalBehavior.UpgradePick);
                else if (GrowthUpgrade.Choose(actor, false, true, false, out _, upgrade.Type, true) == upgrade)
                    state.Review.Add(new(LocalBehavior.UpgradePick, 38, "现有镐力不足，备料和铁砧已就绪"));
            }
            if (Ready(LocalBehavior.SortBox) && state.Grants[LocalBehavior.SortBox].Box is { } bin &&
                bin.InReach(actor) && !bin.Locked && !bin.Busy && bin.Storage.item.Count(WorldChest.Available) >= 2)
                state.Review.Add(new(LocalBehavior.SortBox, 34, "玩家驻留，可整理指定箱"));
            bool canTravel = !needHeal && !actor.wet && LocalTerrain.UnsupportedGroundMovement(actor) == null;
            if (canTravel && Ready(LocalBehavior.Scout))
                state.Review.Add(new(LocalBehavior.Scout, 31 + (underground ? 7 : 0) - travelRisk, "附近地形可调查"));
            if (canTravel && Ready(LocalBehavior.MineIron) && (ore != null || underground || shortage) &&
                WoodCollection.PickaxeSlot(actor) >= 0 && pack.Any(i => i.IsAir) &&
                CraftBatchOrder.Stock(actor, ItemID.IronOre, false) == 0)
                state.Review.Add(new(LocalBehavior.MineIron, 36 + (ore != null ? 8 : 0) - travelRisk,
                    ore != null ? "附近有待复核的铁矿记录" : "背包无铁矿，具备探矿条件"));
        }

        BehaviorCandidate? advice = null;
        void Suggest(bool needed, int value, string tip)
        {
            if (!needed) state.Reported.Remove(tip);
            else if (tick >= state.NextNotice && !state.Reported.Contains(tip) && (advice == null || value > advice.Value.Utility))
                advice = new(LocalBehavior.Suggest, value, tip);
        }
        Suggest(full && loose.Length > 0, 24, "背包只剩四格以内，建议回去存东西。");
        Suggest(!full && clutter, 19, "同类材料占了多格，可以让我整理背包。");
        Suggest(needHeal, 26, "我受伤了，背包没有可用治疗物品。");
        Suggest(low && !hasStock, 23, "箭不足10支，建议补充木材、石块或成品木箭。");
        Suggest(low && hasStock, 23, "箭不足10支，背包有木材和石块，建议到工作台补箭。");
        Suggest(eventRisk, 27, "事件期间暂缓外出，安全时可按授权就地补箭。");
        Suggest(ore != null && shortage, 18, "记忆里附近有铁矿，可以让我重新找铁矿。");
        if (!low && !needHeal && !full && !eventRisk && tick >= state.NextNotice &&
            GrowthAdvisor.Advice(actor, Demo.Role.AllowCombat && !HoldFire) is { Length: > 0 } tip)
            Suggest(true, 16, tip + "。");
        if (advice.HasValue) state.Review.Add(advice.Value);
    }

    private static bool CanSupplyArrows(Player actor, WorldChest? box, out string reason)
    {
        reason = "授权箱暂时不可用";
        if (box != null && !box.Accessible(actor)) return false;
        var offers = box == null ? [] : box.Storage.item.Where(WorldChest.Available).GroupBy(i => i.type)
            .Select(g => new CraftPlan.Offer(box.Tile, g.Key, g.Sum(i => i.stack))).ToArray();
        int inAmmoSlots = actor.inventory.Skip(54).Take(4)
            .Where(i => i.type == ItemID.WoodenArrow && WorldChest.Available(i)).Sum(i => i.stack);
        bool adjacent = RegisteredRecipes.RefreshStations(actor);
        return CraftPlan.Build(actor, ItemID.WoodenArrow, 100 - inAmmoSlots, offers,
            tile => adjacent && tile >= 0 && tile < actor.adjTile.Length && actor.adjTile[tile],
            false, null, out reason, out _, replenish: true, refreshed: adjacent, preparedOnly: true, preparation: true) != null;
    }

    private static bool EligibleArrows(Player actor, Item item) =>
        item is { active: true, type: ItemID.WoodenArrow, stack: > 0 and <= 100, noGrabDelay: 0 } &&
        item.playerIndexTheItemIsReservedFor == actor.whoAmI && item.WithinRange(actor.Center, 96) &&
        Collision.CanHitLine(actor.position, actor.width, actor.height, item.position, item.width, item.height) &&
        actor.ItemSpace(item).CanTakeItemToPersonalInventory;

    private bool TryAssist(LocalBehavior choice, Player actor, ulong tick)
    {
        if (assistance is not { } state || localDecision.Opportunities.Count == 0) return false;
        var selected = state.Review.Where(c => c.Behavior == choice).OrderByDescending(c => c.Utility).FirstOrDefault();
        if (!selected.Allowed) return false;
        if (choice == LocalBehavior.Suggest)
        {
            state.Reported.Add(selected.Reason);
            state.NextNotice = tick + 1800;
            state.Notices++;
            state.Outcome = selected.Reason;
            Probe.NotifyController("[TPA] " + selected.Reason);
            return false;
        }
        if (!state.Enabled || !state.Valid(this) || !state.Grants.TryGetValue(choice, out var permit) || !permit.Bound)
            return false;
        string name = AssistName(choice);
        if (choice == LocalBehavior.AssistFollow)
        {
            companion.AssistFollow(Demo, Probe.ControllerToken!);
            state.Cooldowns[choice] = tick + 600;
            state.Outcome = selected.Reason;
            return true;
        }
        state.Grants.Remove(choice);
        state.Cooldowns[choice] = tick + 1800;
        string title = "自主" + name;
        switch (choice)
        {
            case LocalBehavior.FetchArrows:
                if (state.DropSlot < 0 || !EligibleArrows(actor, Main.item[state.DropSlot])) return false;
                StartPickup(CreateGoal(title, "") with { Assistance = permit }, actor, state.DropSlot);
                break;
            case LocalBehavior.SupplyArrows:
                StartPreparation(title, actor, [new(ItemID.WoodenArrow, 100)], permit.Box == null ? [] : [permit.Box],
                    null, null, false, false, true, 0, null, permit);
                break;
            case LocalBehavior.UpgradePick:
                StartGrowth(title, actor, permit.Upgrade!, permit);
                break;
            case LocalBehavior.SortPack:
                StartBackpack(title, actor, [], [], permit: permit);
                break;
            case LocalBehavior.QuickStack:
                StartBackpack(title, actor, [new(permit.Box!, permit.Name!)],
                    PackMaterials(actor).Where(m => permit.Box!.QuickCapacity(m.Expected) > 0).ToArray(), permit: permit);
                break;
            case LocalBehavior.SortBox:
                SortOneChest(title, actor, permit.Box!, permit);
                break;
            case LocalBehavior.Scout:
            case LocalBehavior.MineIron:
                var survey = choice == LocalBehavior.Scout ? new ExplorationRequest("探索", 12, 30) :
                    new ExplorationRequest("寻找铁矿", 12, 30, new(actor.Bottom.ToTileCoordinates(), TileID.Iron,
                        ItemID.IronOre, "铁矿", 1), 1);
                StartExploration(title, actor, survey, permit);
                break;
        }
        if (activeGoal == null) { state.Outcome = name + "未启动，已进入冷却"; return false; }
        state.Outcome = $"{name}，{selected.Reason}";
        return true;
    }

    private void FinishAssistance(Goal goal, string status, string description)
    {
        if (goal.Assistance is not { } permit || assistance is not { } state) return;
        state.Outcome = AssistName(permit.Behavior) + (status == "succeeded" ? "完成" : "结束，已冷却") + "：" + CleanSentence(description);
        state.Cooldowns[permit.Behavior] = Main.GameUpdateCount + (status == "succeeded" ? 600u : 1800u);
        state.NextReview = Main.GameUpdateCount + 60;
    }
}
