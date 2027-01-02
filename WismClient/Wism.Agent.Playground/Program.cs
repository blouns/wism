using System.Text.Json;
using Wism.Agent.Playground;
using Wism.Client.Modules.Profiles;

var command = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.OrdinalIgnoreCase)) ?? "sample";
var quiet = args.Any(arg => string.Equals(arg, "--quiet", StringComparison.OrdinalIgnoreCase));
try
{
    // The child receives a resolved content root and may run outside a checkout.
    if (command.Equals("eval-case", StringComparison.OrdinalIgnoreCase))
    {
        return RunEvalCase(args, quiet);
    }

    var profileId = ReadString(args, "profile", ModularGameProfileCatalog.DefaultProfileId);
    var packIds = ReadCsv(args, "packs");
    var selection = ModularGameProfileCatalog.Resolve(FindRepositoryRoot(), profileId, packIds);
    var runner = new PlaygroundScenarioRunner(quiet, selection);
    var channel = ReadString(args, "channel", null);

    switch (command.ToLowerInvariant())
    {
        case "production-branches":
            runner.ProductionBranches(
                ReadString(args, "checkpoint", null) ?? throw new ArgumentException("checkpoint is required"),
                ReadString(args, "sha256", null) ?? throw new ArgumentException("sha256 is required"),
                ReadString(args, "out", null) ?? throw new ArgumentException("out is required"),
                ReadInt(args, "rounds", 2));
            return 0;
        case "replay-record":
        case "replay-verify":
            var replayOut = ReadString(args, "out", null) ?? throw new ArgumentException("out is required");
            if (command.Equals("replay-record", StringComparison.OrdinalIgnoreCase))
            {
                var digest = runner.RecordReplay(replayOut, ReadInt(args, "seed", 1991),
                    ReadInt(args, "clans", 2), ReadInt(args, "maxTurns", 4), ReadInt(args, "turn", 2),
                    ReadString(args, "scenario", null) ?? "classic-ai-defended-siege",
                    ReadString(args, "aiProfile", null) ?? "strategic");
                Console.WriteLine($"referenceSha256={digest}");
                return 0;
            }

            return runner.VerifyReplay(replayOut,
                ReadString(args, "reference", null) ?? throw new ArgumentException("reference is required"),
                ReadString(args, "sha256", null) ?? throw new ArgumentException("sha256 is required")) ? 0 : 1;
        case "profile-checkpoint":
            if (args.Count(arg => arg.StartsWith("aiProfile=", StringComparison.OrdinalIgnoreCase)) > 1)
                throw new ArgumentException("aiProfile may be specified only once for profile-checkpoint.");
            return runner.ProfileCheckpoint(
                ReadString(args, "checkpoint", null) ?? throw new ArgumentException("checkpoint is required"),
                ReadString(args, "out", null) ?? throw new ArgumentException("out is required"),
                ReadString(args, "aiProfile", "tactical") ?? "tactical",
                ReadInt(args, "repetitions", 3)) ? 0 : 1;
        case "sample":
            Print(runner.Sample(), quiet);
            return 0;
        case "win":
            return Exit(Print(runner.Win(), quiet));
        case "lose":
            return Exit(Print(runner.Lose(), quiet));
        case "parallel":
            var agents = ReadInt(args, "agents", 2);
            var reports = runner.ParallelSmoke(agents);
            Console.WriteLine(JsonSerializer.Serialize(reports, JsonOptions()));
            return reports.All(report => report.Status == "Passed") ? 0 : 1;
        case "companion":
            var scenario = ReadString(args, "scenario", "win") ?? "win";
            var delayMs = ReadInt(args, "delayMs", 300);
            return Exit(Print(runner.CompanionDemo(scenario, delayMs, channel), quiet));
        case "world":
            var world = ReadString(args, "world", selection.BaseWorld) ?? selection.BaseWorld;
            var modRoot = ReadString(args, "modRoot", null);
            return Exit(Print(runner.WorldSample(world, modRoot), quiet));
        case "record":
            var recordScenario = ReadString(args, "scenario", "win") ?? "win";
            var name = ReadString(args, "name", DefaultCaptureName(recordScenario)) ?? DefaultCaptureName(recordScenario);
            var outputRoot = ReadString(args, "out", DefaultCaptureOutputRoot()) ?? DefaultCaptureOutputRoot();
            var generateTest = ReadBool(args, "generateTest", true);
            var result = runner.Record(recordScenario, name, outputRoot, generateTest, channel);
            PrintCapture(result, quiet);
            return string.Equals(result.Status, "Passed", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        case "campaign":
            var campaignSeed = ReadInt(args, "seed", selection.Launch.Seed ?? 1990);
            var campaignClans = ReadInt(args, "clans", selection.Launch.Clans ?? 2);
            var maxTurns = ReadInt(args, "maxTurns", selection.Launch.MaxTurns ?? 40);
            var campaignOut = ReadString(args, "out", Path.Combine(FindRepositoryRoot(), "artifacts", "campaigns"));
            var campaignName = ReadString(args, "name", null);
            var campaignModRoot = ReadString(args, "modRoot", null);
            var campaignDelayMs = ReadInt(args, "delayMs", 0);
            var campaignSize = ReadString(args, "size", "medium") ?? "medium";
            var campaignScenario = ReadString(args, "scenario", ReadString(args, "preset", selection.Launch.Scenario ?? "standard")) ?? "standard";
            var campaignCheckpointMode = ReadString(args, "checkpointMode", "full") ?? "full";
            var campaignAiProfile = ReadString(args, "aiProfile", "strategic") ?? "strategic";
            var campaign = runner.Campaign(campaignSeed, campaignClans, maxTurns, campaignOut, campaignName, campaignModRoot, campaignDelayMs, campaignSize, campaignScenario, channel, campaignCheckpointMode, campaignAiProfile);
            PrintCampaign(campaign, quiet);
            return string.Equals(campaign.Status, "Passed", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        case "eval":
            var evalSuiteName = ReadString(args, "suite", null);
            var evalSuite = EvalSuiteCatalog.Resolve(evalSuiteName);
            var evalSeed = ReadInt(args, "seed", 20260608);
            var evalCases = ReadInt(args, "cases", evalSuite.Cases);
            var evalMaxTurns = ReadInt(args, "maxTurns", evalSuite.MaxTurns);
            var evalOut = ReadString(args, "out", Path.Combine(FindRepositoryRoot(), "artifacts", "evals"));
            var evalModRoot = ReadString(args, "modRoot", null);
            var evalScenarios = HasArg(args, "scenarios") ? ReadCsv(args, "scenarios") : evalSuite.ScenarioFamilies;
            var evalClans = HasArg(args, "clans") ? ReadIntCsv(args, "clans", evalSuite.ClanCounts) : evalSuite.ClanCounts;
            var evalSizes = HasArg(args, "sizes") ? ReadCsv(args, "sizes") : evalSuite.Sizes;
            var evalCheckpointMode = ReadString(args, "checkpointMode", evalSuite.CheckpointMode) ?? evalSuite.CheckpointMode;
            var evalAiProfile = ReadString(args, "aiProfile", "strategic") ?? "strategic";
            var evalWorkers = ReadInt(args, "workers", 1);
            var evalProcessIsolated = ReadBool(args, "processIsolated", true);
            var evalTimeoutProfile = ReadString(args, "timeoutProfile", "calibrated") ?? "calibrated";
            var eval = new EvalBatchRunner().Run(new EvalBatchOptions(
                Seed: evalSeed,
                Cases: evalCases,
                MaxTurns: evalMaxTurns,
                OutputRoot: evalOut ?? Path.Combine(FindRepositoryRoot(), "artifacts", "evals"),
                ScenarioFamilies: evalScenarios,
                ClanCounts: evalClans,
                Sizes: evalSizes,
                ModRoot: evalModRoot,
                AiProfile: evalAiProfile,
                CheckpointMode: evalCheckpointMode,
                Workers: evalWorkers,
                ProcessIsolated: evalProcessIsolated,
                TimeoutProfile: evalTimeoutProfile));
            PrintEval(eval, quiet);
            return string.Equals(eval.Status, "Passed", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        case "jump":
            var checkpoint = ReadString(args, "checkpoint", null);
            if (string.IsNullOrWhiteSpace(checkpoint))
            {
                Console.Error.WriteLine("checkpoint=<path> is required.");
                return 2;
            }

            return Exit(Print(runner.Jump(checkpoint), quiet));
        case "worktrees":
            var plan = PlaygroundScenarioRunner.CreateWorktreePlan(FindRepositoryRoot(), ReadInt(args, "agents", 4));
            Console.WriteLine(JsonSerializer.Serialize(plan, JsonOptions()));
            return 0;
        default:
            Console.WriteLine("Usage: Wism.Agent.Playground [sample|win|lose|parallel|companion|world|record|campaign|eval|eval-case|replay-record|replay-verify|jump|worktrees] [--quiet] [profile=classic-warlords] [packs=a,b] [agents=N] [scenario=win] [name=CapturedAsciiWin] [out=path] [generateTest=true] [delayMs=300] [channel=id] [world=TestWorld] [modRoot=path] [seed=1990] [clans=2..8] [maxTurns=40] [size=medium|large] [checkpointMode=full|turns|summary] [aiProfile=strategic|strategic-baseline|tactical] [timeoutProfile=legacy|calibrated] [suite=smoke|focused|readiness|human-readiness|marathon] [workers=N] [processIsolated=true|false] [sizes=medium,large] [preset=standard|capture-pressure|ruin-search|classic-ai-production-vectoring] [scenarios=a,b] [cases=50] [checkpoint=path]");
            return 2;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}

static int RunEvalCase(string[] args, bool quiet)
{
    var caseId = ReadString(args, "caseId", "case-0001") ?? "case-0001";
    var caseIndex = ReadInt(args, "index", 1);
    var caseSeed = ReadInt(args, "seed", 20260608);
    var caseScenario = ReadString(args, "scenario", "standard") ?? "standard";
    var caseClans = ReadInt(args, "clans", 2);
    var caseMaxTurns = ReadInt(args, "maxTurns", 40);
    var caseSize = ReadString(args, "size", "medium") ?? "medium";
    var caseOut = ReadString(args, "out", Path.Combine(FindRepositoryRoot(), "artifacts", "evals"));
    var caseResultPath = ReadString(args, "result", null);
    var caseModRoot = ReadString(args, "modRoot", null);
    var caseCheckpointMode = ReadString(args, "checkpointMode", "full") ?? "full";
    var caseAiProfile = ReadString(args, "aiProfile", "strategic") ?? "strategic";
    var caseWallClockTimeoutSeconds = ReadInt(args, "wallClockTimeoutSeconds", 0);
    if (string.IsNullOrWhiteSpace(caseOut))
    {
        Console.Error.WriteLine("out=<path> is required.");
        return 2;
    }

    var caseResult = new EvalBatchRunner().RunSingleCase(
        caseId,
        caseIndex,
        caseSeed,
        caseScenario,
        caseClans,
        caseMaxTurns,
        caseSize,
        caseOut,
        caseModRoot,
        caseCheckpointMode,
        caseAiProfile,
        caseWallClockTimeoutSeconds);
    if (!string.IsNullOrWhiteSpace(caseResultPath))
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(caseResultPath))!);
        using var stream = File.Open(caseResultPath, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(stream, caseResult, JsonOptions());
    }

    PrintEvalCase(caseResult, quiet);
    return string.Equals(caseResult.Status, "Passed", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
}

static PlaygroundReport Print(PlaygroundReport report, bool quiet)
{
    if (quiet)
    {
        Console.WriteLine($"{report.Scenario}:{report.Status}:{report.Outcome}");
        return report;
    }

    Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions()));
    return report;
}

static void PrintCapture(CaptureResult result, bool quiet)
{
    if (quiet)
    {
        Console.WriteLine($"{result.Name}:{result.Status}:{result.OutputDirectory}");
        return;
    }

    Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions()));
}

static void PrintCampaign(CampaignRunResult result, bool quiet)
{
    if (quiet)
    {
        Console.WriteLine($"{result.Name}:{result.Status}:{result.Outcome}:{result.OutputDirectory}");
        return;
    }

    Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions()));
}

static void PrintEval(EvalRunResult result, bool quiet)
{
    if (quiet)
    {
        Console.WriteLine($"{result.RunId}:{result.Status}:{result.Scorecard.PassedCases}/{result.Scorecard.TotalCases} cases:{result.OutputDirectory}");
        return;
    }

    Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions()));
}

static void PrintEvalCase(EvalCaseResult result, bool quiet)
{
    if (quiet)
    {
        Console.WriteLine($"{result.CaseId}:{result.Status}:{result.ScenarioFamily}:{result.Outcome}");
        return;
    }

    Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions()));
}

static int Exit(PlaygroundReport report) =>
    string.Equals(report.Status, "Passed", StringComparison.OrdinalIgnoreCase) ? 0 : 1;

static int ReadInt(IReadOnlyList<string> args, string name, int fallback)
{
    var prefix = name + "=";
    var value = args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    return value is not null && int.TryParse(value[prefix.Length..], out var parsed) ? parsed : fallback;
}

static string? ReadString(IReadOnlyList<string> args, string name, string? fallback)
{
    var prefix = name + "=";
    var value = args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    return value is not null ? value[prefix.Length..] : fallback;
}

static bool ReadBool(IReadOnlyList<string> args, string name, bool fallback)
{
    var value = ReadString(args, name, null);
    return value is null ? fallback : bool.TryParse(value, out var parsed) ? parsed : fallback;
}

static string[] ReadCsv(IReadOnlyList<string> args, string name)
{
    var value = ReadString(args, name, string.Empty);
    return string.IsNullOrWhiteSpace(value)
        ? Array.Empty<string>()
        : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

static int[] ReadIntCsv(IReadOnlyList<string> args, string name, IReadOnlyList<int> fallback)
{
    var values = ReadCsv(args, name)
        .Select(value => int.TryParse(value, out var parsed) ? parsed : (int?)null)
        .Where(value => value.HasValue)
        .Select(value => value!.Value)
        .ToArray();
    return values.Length > 0 ? values : fallback.ToArray();
}

static bool HasArg(IReadOnlyList<string> args, string name)
{
    var prefix = name + "=";
    return args.Any(arg => arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}

static string DefaultCaptureName(string scenario)
{
    if (string.IsNullOrWhiteSpace(scenario))
    {
        return "CapturedAsciiWin";
    }

    var suffix = string.Equals(scenario, "win", StringComparison.OrdinalIgnoreCase)
        ? "AsciiWin"
        : char.ToUpperInvariant(scenario[0]) + scenario[1..].ToLowerInvariant();
    return $"Captured{suffix}";
}

static string DefaultCaptureOutputRoot()
{
    return Path.Combine(
        FindRepositoryRoot(),
        "WismClient",
        "Wism.Client.Test",
        "AgentPlayground",
        "Captures");
}

static string FindRepositoryRoot()
{
    var current = new DirectoryInfo(Environment.CurrentDirectory);
    while (current is not null)
    {
        if ((Directory.Exists(Path.Combine(current.FullName, ".git")) || File.Exists(Path.Combine(current.FullName, ".git"))) &&
            Directory.Exists(Path.Combine(current.FullName, "WismClient")))
        {
            return current.FullName;
        }

        current = current.Parent;
    }

    return Environment.CurrentDirectory;
}

static JsonSerializerOptions JsonOptions() => new()
{
    WriteIndented = true
};
