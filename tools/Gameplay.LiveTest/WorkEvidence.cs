using System;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private static readonly JsonElement EmptyProof = JsonSerializer.SerializeToElement(new { });
    private ulong? workRequest;
    private string? workId;
    private int receivedTicks;
    private int priorPlayerBows, priorPlayerArrows;
    private int resumePlaced;
    private bool resumed, topologyChanged;
    private static Player Controller => Main.player[Probe.ControllerSlot];

    private void ResetWorkEvidence()
    {
        priorReceipt = Tasks.LiveReceipt;
        workRequest = null;
        workId = null;
        receivedTicks = 0;
        priorPlayerBows = Count(Controller, ItemID.WoodenBow);
        priorPlayerArrows = Count(Controller, ItemID.WoodenArrow);
        resumePlaced = 0;
        resumed = topologyChanged = false;
    }

    // The request is observed at the production ingress, before it can start work.
    private void NoteWorkRequest() => workRequest ??= Main.GameUpdateCount;

    private void NoteWorkGoal()
    {
        if (workRequest != null && Tasks.CurrentGoalId is { } goal && workId == null)
        {
            workId = goal;
            Log("work-start", new { goal, workRequest });
        }
    }

    private static string? Field(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Number(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) ? n : -1;

    private JsonElement WorkReceipt()
    {
        if (workRequest == null || workId == null || Tasks.LiveReceipt == null ||
            ReferenceEquals(priorReceipt, Tasks.LiveReceipt)) return EmptyProof;
        var receipt = JsonSerializer.SerializeToElement(Tasks.LiveReceipt);
        if (Field(receipt, "id") != workId || !receipt.TryGetProperty("acceptedTick", out var tick) ||
            !tick.TryGetUInt64(out var at) || at < workRequest.Value || at > Main.GameUpdateCount) return EmptyProof;
        return receipt;
    }

    private bool ChestTransfer(JsonElement e) =>
        Number(e, "transferred") == 8 && Number(e, "itemType") == ItemID.Wood && Field(e, "action") == "take" &&
        Number(e, "x") == Main.chest[boxes[0]].x && Number(e, "y") == Main.chest[boxes[0]].y;

    private bool ControllerReceived() => Count(Controller, ItemID.WoodenBow) - priorPlayerBows == 1 &&
                                         Count(Controller, ItemID.WoodenArrow) - priorPlayerArrows == 50;

    private bool Handoff(Player p, JsonElement e) =>
        Number(e, "dropped") == 51 && Number(e, "made") == 2 && Count(p, ItemID.WoodenBow) == 0 &&
        Count(p, ItemID.WoodenArrow) == 0 && Count(p, ItemID.Wood) < 100 &&
        Dropped(ItemID.WoodenBow) - priorBows + Count(Controller, ItemID.WoodenBow) - priorPlayerBows == 1 &&
        Dropped(ItemID.WoodenArrow) - priorArrows + Count(Controller, ItemID.WoodenArrow) - priorPlayerArrows == 50;

    private bool Housing(JsonElement e, string? code, int height)
    {
        int walls = 10 * (height - 2), wood = 24 + 2 * (height - 2) - 3;
        int steps = walls + wood + 4;
        return code == "housing_valid" && Number(e, "index") == steps && Number(e, "total") == steps &&
            Number(e, "changed") == steps && Number(e, "used") == steps &&
            e.TryGetProperty("housingChecked", out var check) && check.ValueKind == JsonValueKind.True &&
            e.TryGetProperty("housing", out var result) && result.ValueKind == JsonValueKind.Null &&
            Site.Count(t => t.WallType == WallID.Wood) == walls &&
            Site.Count(t => t.HasTile && t.TileType == TileID.WoodBlock) == wood &&
            new[] { TileID.WorkBenches, TileID.Chairs, TileID.Torches, TileID.ClosedDoor }.All(type => Site.Any(t => t.HasTile && t.TileType == type));
    }

    private int Platforms() => Enumerable.Range(TargetX, 9).Count(x => Main.tile[x, TargetY].HasTile && Main.tile[x, TargetY].TileType == TileID.Platforms);

    private bool AdvanceWorkScenario(Player p)
    {
        if (Id == "wire-change" && !topologyChanged && Tasks.Activity.Contains("增量检查"))
        {
            Tile trap = Main.tile[TargetX + 2, TargetY - 1];
            trap.ResetToType(TileID.Traps);
            trap.RedWire = true;
            topologyChanged = true;
            Log("fault", new { kind = "trap-branch", x = TargetX + 2, y = TargetY - 1, Tasks.Activity });
        }
        if (Id == "craft-stop" && stopped == 0 && Count(p, ItemID.WoodenSword) == 1 && Tasks.CurrentGoalId != null)
        {
            stopped = age;
            revision = Demo.StopRevision;
            Send("action", "stop");
            return true;
        }
        if (Id == "craft-stop" && stopped > 0 && age < stopped + 60) return true;
        if (Id != "bridge-resume" || resumed) return false;
        if (stopped == 0 && Platforms() is >= 2 and < 9 && Tasks.CurrentGoalId != null)
        {
            stopped = age;
            revision = Demo.StopRevision;
            Send("action", "stop");
        }
        if (stopped == 0) return false;
        if (age < stopped + 60) return true;
        var receipt = WorkReceipt();
        resumePlaced = Platforms();
        if (Demo.StopRevision <= revision || Tasks.CurrentGoalId != null || Field(receipt, "status") != "cancelled" ||
            resumePlaced is < 2 or >= 9 || Count(p, ItemID.WoodPlatform) + resumePlaced != 9)
        {
            Finish("FAIL", "Cancellation did not preserve the unfinished bridge and material balance");
            return true;
        }
        Log("before-resume", new { receipt, resumePlaced });
        workRequest = null;
        workId = null;
        priorReceipt = Tasks.LiveReceipt;
        resumed = true;
        accepted = null;
        Send("goal", Command);
        return true;
    }
}
