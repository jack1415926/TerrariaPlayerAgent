using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

// Unified zero-game-dependency offline test runner for pure C# modules.
// Usage:
//   dotnet run --project tools/Unit.SelfCheck
//   dotnet run --project tools/Unit.SelfCheck -- --suite ambient|display|inventory|policy|agent
//   dotnet run --project tools/Unit.SelfCheck -- --pipe-smoke <directory>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is ["--pipe-smoke", var directory] && OperatingSystem.IsWindows())
            return RunPipeSmoke(directory);

        string? filter = null;
        if (args is ["--suite", var suite]) filter = suite.Trim().ToLowerInvariant();
        else if (args.Length > 0)
        {
            Console.Error.WriteLine("Usage: Unit.SelfCheck [--suite ambient|display|inventory|policy|agent|appearance|role] [--pipe-smoke <dir>]");
            return 2;
        }

        var suites = new (string Name, Action<CheckRunner> Run)[]
        {
            ("ambient", AmbientChecks.Run),
            ("display", DisplayChecks.Run),
            ("inventory", InventoryChecks.Run),
            ("policy", PolicyChecks.Run),
            ("agent", BuiltInAgentChecks.Run),
            ("appearance", AppearanceChecks.Run),
            ("role", RoleChecks.Run),
            ("fishing", FishingChecks.Run),
            ("summon", SummonChecks.Run),
            ("engineering", EngineeringChecks.Run),
            ("compat", CompatChecks.Run)
        };

        var runner = new CheckRunner();
        int ranSuites = 0;
        foreach (var (name, run) in suites)
        {
            if (filter != null && filter != name) continue;
            ranSuites++;
            int before = runner.Checks;
            int beforeFail = runner.Failures;
            run(runner);
            Console.WriteLine($"[{name}] {(runner.Failures == beforeFail ? "OK" : "FAIL")} ({runner.Checks - before} checks)");
        }

        if (ranSuites == 0)
        {
            Console.Error.WriteLine($"Unknown suite '{filter}'. Expected: ambient, display, inventory, policy.");
            return 2;
        }

        Console.WriteLine(runner.Failures == 0
            ? $"UNIT SELF-CHECK OK ({runner.Checks} checks across {ranSuites} suites)"
            : $"UNIT SELF-CHECK FAILED ({runner.Failures}/{runner.Checks})");
        return runner.Failures == 0 ? 0 : 1;
    }

    [SupportedOSPlatform("windows")]
    private static int RunPipeSmoke(string directory)
    {
        using var pipe = new WindowsAgentPipe(WindowsAgentPipe.NameFor(directory));
        var lease = new AgentHostLease();
        long until = Environment.TickCount64 + 15000, pauseUntil = 0;
        int actions = 0;
        while (Environment.TickCount64 < until)
        {
            if (Environment.TickCount64 >= pauseUntil)
                pipe.Dispatch(order =>
                {
                    var now = Environment.TickCount64;
                    string id = order.GetProperty("id").GetString()!;
                    string command = order.GetProperty("command").GetString()!;
                    string? session = order.TryGetProperty("hostSession", out var value) ? value.GetString() : null;
                    bool accepted = true;
                    switch (command)
                    {
                        case "host-heartbeat": accepted = lease.Renew(session, now); break;
                        case "host-disconnect": lease.Disconnect(session); break;
                        case "test-action":
                            accepted = session != null && lease.Current(now) == session;
                            if (accepted) actions++;
                            break;
                        case "pause-dispatch": pauseUntil = now + 450; break;
                    }
                    return new { id, ok = true, accepted, actions, statusText = "联机快照" };
                });
            Thread.Sleep(4);
        }
        return 0;
    }
}

internal sealed class CheckRunner
{
    public int Checks { get; private set; }
    public int Failures { get; private set; }

    public void Check(string name, bool condition)
    {
        Checks++;
        if (condition) return;
        Failures++;
        Console.Error.WriteLine($"FAIL  {name}");
    }

    public void Near(string name, float expected, float actual, float tolerance) =>
        Check($"{name} (expected {expected}, got {actual})", MathF.Abs(expected - actual) <= tolerance);
}
