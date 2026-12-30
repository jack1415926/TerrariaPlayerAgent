using System;

namespace TerrariaPlayerAgent.UnitSelfCheck;

// Unified zero-game-dependency offline test runner for pure C# modules.
// Usage:
//   dotnet run --project tools/Unit.SelfCheck
//   dotnet run --project tools/Unit.SelfCheck -- --suite ambient|display|inventory|policy|agent
internal static class Program
{
    private static int Main(string[] args)
    {
        string? filter = null;
        if (args is ["--suite", var suite]) filter = suite.Trim().ToLowerInvariant();
        else if (args.Length > 0)
        {
            Console.Error.WriteLine("Usage: Unit.SelfCheck [--suite ambient|display|inventory|policy|agent|appearance|role|fishing|summon|engineering|compat]");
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
            Console.Error.WriteLine($"Unknown suite '{filter}'.");
            return 2;
        }

        Console.WriteLine(runner.Failures == 0
            ? $"UNIT SELF-CHECK OK ({runner.Checks} checks across {ranSuites} suites)"
            : $"UNIT SELF-CHECK FAILED ({runner.Failures}/{runner.Checks})");
        return runner.Failures == 0 ? 0 : 1;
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
