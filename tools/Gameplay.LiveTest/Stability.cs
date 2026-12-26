using System;
using System.Linq;
using Terraria;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private long soakStart;
    private int cycles, legStart, stopAt, peakEntities, peakPending, staleInputs;
    private float legX;
    private int legDirection;
    private long oldRevision;
    private bool finishing;

    private object Stability => new
    {
        cycles,
        peakEntities,
        peakPending,
        staleInputs,
        ms = soakStart == 0 ? 0 : Environment.TickCount64 - soakStart
    };

    private bool Soak(Player p)
    {
        if (soakStart == 0)
        {
            soakStart = Environment.TickCount64;
            legX = start;
            legDirection = 1;
            legStart = age;
        }
        int span = age - legStart;
        int projectiles = Main.projectile.Count(q => q.active && q.owner == p.whoAmI);
        peakEntities = Math.Max(peakEntities, projectiles);
        if (Tasks.LatestGoalId != null || Tasks.LiveIntent != "none") peakPending++;
        if (p.dead || !Probe.ControllerValid || projectiles > 12 || peakPending > 120 || Tasks.LiveFollowing)
        { Finish("FAIL", "Actor, task or projectile invariant violated"); return true; }
        if (stopAt == 0 && span >= 80)
        {
            float travelled = (p.Center.X - legX) * legDirection;
            if (travelled < 75 || accepted != true)
            { Finish("FAIL", "Sustained movement lost"); return true; }
            oldRevision = Demo.StopRevision;
            Send("action", "stop");
            stopAt = age;
        }
        if (stopAt > 0 && age - stopAt >= 45)
        {
            if (Demo.StopRevision <= oldRevision || p.controlLeft || p.controlRight ||
                Math.Abs(p.velocity.X) > .05f || Tasks.LatestGoalId != null || Demo.MovementInputActive)
            { staleInputs++; Finish("FAIL", "Task or inputs remained after stop"); return true; }
            if (!finishing && age - stopAt >= 60)
            {
                finishing = true;
                cycles++;
                Log("cycle", new { cycles, legDirection, dx = p.Center.X - legX, projectiles, Demo.StopRevision });
                Send("message", "状态");
            }
            if (age - stopAt >= 180)
            {
                if (!replies.Contains("生命"))
                { Finish("FAIL", "Status query did not answer"); return true; }
                if (Environment.TickCount64 - soakStart >= 600000 && cycles >= 60)
                { Pass(); return true; }
                legStart = age; stopAt = 0; legX = p.Center.X;
                legDirection = legX > start ? -1 : 1;
                replies = "";
                accepted = null;
                finishing = false;
                Send("goal", legDirection == 1 ? "向右走三秒" : "向左走三秒");
            }
        }
        if (age >= Case.limit || Environment.TickCount64 - soakStart > 690000)
            Finish("TIMEOUT", "Stability wall-clock or tick budget");
        return true;
    }
}
