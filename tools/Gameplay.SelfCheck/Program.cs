using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using TerrariaPlayerAgent.GameplaySelfCheck;

// Run from the repository root after building the Debug mod DLL. No world or network is started.
// Usage:
//   dotnet run --project tools/Gameplay.SelfCheck -c Release
//   dotnet run --project tools/Gameplay.SelfCheck -c Release -- --list
//   dotnet run --project tools/Gameplay.SelfCheck -c Release -- --suite fishing
//   dotnet run --project tools/Gameplay.SelfCheck -c Release -- --suite combat,mobility
string tml = Path.GetFullPath(Environment.GetEnvironmentVariable("TML_PATH")!);
var files = Directory.GetFiles(tml + "/Libraries", "*.dll", SearchOption.AllDirectories);
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    string? path = files.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == name.Name);
    return path == null ? null : AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
};

return RunCli(args);

[MethodImpl(MethodImplOptions.NoInlining)]
static int RunCli(string[] args)
{
    var suiteDefs = new (string Name, Action<GameplayFixture> Run)[]
    {
        ("core", fx => fx.RunCore()),
        ("intent", fx => fx.RunIntent()),
        ("construction", fx => fx.RunConstruction()),
        ("backpack", fx => fx.RunBackpack()),
        ("storage", fx => fx.RunStorage()),
        ("survival", fx => fx.RunSurvival()),
        ("navigation", fx => fx.RunNavigation()),
        ("pickup-harvest", fx => fx.RunPickupHarvest()),
        ("growth", fx => fx.RunGrowth()),
        ("boss", fx => fx.RunBoss()),
        ("combat", fx => fx.RunCombat()),
        ("assistance", fx => fx.RunAssistance()),
        ("exploration", fx => fx.RunExploration()),
        ("plan", fx => fx.RunPlan()),
        ("display", fx => fx.RunDisplay()),
        ("shop-teleport", fx => fx.RunShopTeleport()),
        ("appearance", fx => fx.RunAppearance()),
        ("role", fx => fx.RunRole()),
        ("fishing", fx => fx.RunFishing()),
        ("mp", fx => fx.RunMultiplayer()),
        ("mobility", fx => fx.RunMobility()),
        ("special", fx => fx.RunSpecial()),
        ("summon", fx => fx.RunSummon()),
        ("engineering", fx => fx.RunEngineering()),
        ("compat", fx => fx.RunCompat()),
        ("fixtures", fx => fx.RunLiveTestFixtures()),
    };

    if (args is ["--list"])
    {
        foreach (var (name, _) in suiteDefs)
            Console.WriteLine(name);
        return 0;
    }

    HashSet<string>? selected = null;
    if (args is ["--suite", var raw])
    {
        selected = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        var known = suiteDefs.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var unknown = selected.Where(s => !known.Contains(s)).ToArray();
        if (unknown.Length > 0 || selected.Count == 0)
        {
            Console.Error.WriteLine($"Unknown suite(s): {string.Join(", ", unknown)}. Available: {string.Join(", ", suiteDefs.Select(s => s.Name))}");
            return 2;
        }
    }
    else if (args.Length > 0)
    {
        Console.Error.WriteLine($"Usage: Gameplay.SelfCheck [--list] [--suite <name[,name...]>]");
        Console.Error.WriteLine($"Available suites: {string.Join(", ", suiteDefs.Select(s => s.Name))}");
        return 2;
    }

    var totalSw = Stopwatch.StartNew();
    var fixture = new GameplayFixture();
    int ranSuites = 0;

    bool hasCustomAsm = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TPA_SELFCHECK_ASSEMBLY"));
    foreach (var (name, run) in suiteDefs)
    {
        if (selected != null && !selected.Contains(name))
            continue;
        if (selected == null && name == "fixtures" && !hasCustomAsm)
            continue;
        ranSuites++;
        var suiteSw = Stopwatch.StartNew();
        fixture.ResetForSuite();
        run(fixture);
        suiteSw.Stop();
        Console.WriteLine($"[{name}] OK ({fixture.SuiteChecks} checks, {suiteSw.Elapsed.TotalSeconds:F2}s)");
    }

    totalSw.Stop();
    Console.WriteLine($"GAMEPLAY SELF-CHECK OK ({fixture.TotalChecks} checks across {ranSuites} suites in {totalSw.Elapsed.TotalSeconds:F2}s)");
    return 0;
}
