using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wism.Client.Commands.Games;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.Data.Entities;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

namespace Wism.Agent.Playground;

public sealed partial class PlaygroundScenarioRunner
{
    private ReplayTrace? replay;

    private static bool IsDecisionBoundary(GameState state) =>
        state is GameState.Ready or GameState.StartingTurn;

    private sealed record Reference(int Version, string Identity, CampaignOptions Options, int Turn,
        int CommandIndex, int LastCommandId, CampaignMoment[] Prefix, JArray Steps);

    private static readonly JsonSerializerSettings SnapshotSettings = new() { ContractResolver = new JsonContractResolver() };

    private sealed class ReplayTrace(int turn, ControllerProvider controllers)
    {
        public JArray Steps { get; } = new();
        public Reference? Start { get; private set; }
        public bool Recording => Start != null;

        public void Boundary(int current, CampaignOptions options, CampaignRecorder recorder)
        {
            if (current < turn) return;
            if (current == turn)
            {
                if (!IsDecisionBoundary(Game.Current.GameState))
                    throw new InvalidDataException("Checkpoint is not a clean player-turn boundary.");

                Start = new Reference(1, "", options with { OutputRoot = "", ModRoot = null }, turn,
                    recorder.CommandIndex, controllers.CommandController.GetCommandsAfterId(0)
                        .Select(command => command.Id).DefaultIfEmpty().Max(), recorder.Moments.ToArray(), Steps);
            }

            State(current);
        }

        public static JObject Snapshot()
        {
            var snapshot = Game.Current.Snapshot();
            snapshot.Timestamp = default;
            return JObject.Parse(JsonConvert.SerializeObject(snapshot, SnapshotSettings));
        }

        private void State(int turnNumber) =>
            Steps.Add(new JObject { ["kind"] = "state", ["turn"] = turnNumber, ["state"] = Snapshot() });

        public void Add(string kind, object value) =>
            Steps.Add(new JObject { ["kind"] = kind, ["value"] = JToken.FromObject(value) });

        public void Finish(CampaignRunResult run)
        {
            if (run.Status != "Passed" || run.Telemetry?.TimeoutKind != null)
                throw new InvalidDataException($"Campaign failed or timed out: {run.Telemetry?.TimeoutKind ?? run.Outcome}");
            if (!Recording)
                throw new InvalidDataException($"Campaign ended on turn {run.Turns} before boundary {turn}.");
            if (!Steps.Any(step => (string?)step["kind"] == "command"))
                throw new InvalidDataException("No commands after the requested boundary.");

            State(run.Turns);
            Add("outcome", new { run.Status, run.Outcome, run.Turns, run.VictoryOutcome });
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private string ReplayIdentity(string modRoot)
    {
        static object Pin(string root, string file) =>
            new { path = Path.GetRelativePath(root, file).Replace('\\', '/'), sha256 = Hash(File.ReadAllBytes(file)) };
        var binaries = AppContext.BaseDirectory;
        var manifest = new
        {
            RuntimeInformation.RuntimeIdentifier, RuntimeInformation.FrameworkDescription,
            culture = System.Globalization.CultureInfo.CurrentCulture.Name,
            packs = profileSelection?.PackIds,
            assemblies = Directory.EnumerateFiles(binaries, "*.dll").Order(StringComparer.Ordinal)
                .Select(file => Pin(binaries, file)),
            content = Directory.EnumerateFiles(modRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(file => Pin(modRoot, file))
        };
        return Hash(System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(manifest)));
    }

    private static string PrepareReplay(string output)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(output);
        var root = Path.GetFullPath(output);
        if (Directory.Exists(root)) throw new IOException("Replay requires a new output directory.");
        Directory.CreateDirectory(root);
        using var claim = File.Open(Path.Combine(root, ".owner"), FileMode.CreateNew, FileAccess.Write);
        return root;
    }

    internal string RecordReplay(string output, int seed, int clans, int maxTurns, int turn, string scenario, string profile)
    {
        if (turn < 1 || turn > maxTurns || maxTurns > 20 || clans is < 2 or > 8 ||
            !UsesClassicAiMission(scenario)) throw new ArgumentException("Use a Classic AI campaign and a boundary within turns 1..20.");
        var root = PrepareReplay(output);
        var mod = ConfigureModPath();
        var identity = ReplayIdentity(mod);
        replay = new ReplayTrace(turn, controllers);
        try
        {
            var run = Campaign(seed, clans, maxTurns, root, "control", mod, scenarioFamily: scenario,
                checkpointMode: "summary", aiProfile: profile);
            replay.Finish(run);
            if (ReplayIdentity(mod) != identity) throw new InvalidDataException("Inputs changed during control.");
            var bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(replay.Start! with { Identity = identity }));
            var path = Path.Combine(root, "reference.json");
            File.WriteAllBytes(path + ".partial", bytes);
            File.Move(path + ".partial", path);
            return Hash(bytes);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(root, "control-error.json"),
                JsonConvert.SerializeObject(new { status = "Censored", detail = error.Message }));
            throw;
        }
        finally { replay = null; }
    }

    internal bool VerifyReplay(string output, string reference, string sha256)
    {
        var root = PrepareReplay(output);
        try
        {
            var bytes = File.ReadAllBytes(reference);
            if (!Hash(bytes).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Reference digest mismatch.");
            var expected = JsonConvert.DeserializeObject<Reference>(System.Text.Encoding.UTF8.GetString(bytes))
                ?? throw new InvalidDataException("Missing reference.");
            var mod = ConfigureModPath();
            if (expected.Version != 1 || expected.Identity != ReplayIdentity(mod) ||
                expected.Turn < 1 || expected.Turn > expected.Options.MaxTurns || expected.Options.MaxTurns > 20 ||
                !UsesClassicAiMission(expected.Options.ScenarioFamily))
                throw new InvalidDataException("Replay input identity or boundary mismatch.");

            var options = expected.Options with { Name = "reload", OutputRoot = root, ModRoot = mod };
            var first = expected.Steps[0]!;
            if ((string?)first["kind"] != "state" || (int?)first["turn"] != expected.Turn ||
                expected.Prefix.Length == 0 || expected.Prefix[^1].CommandIndex != expected.CommandIndex ||
                expected.Prefix.Any(m => m.Kind is "command-timeout" or "campaign-timeout"))
                throw new InvalidDataException("Invalid boundary or command history.");
            var snapshot = JsonConvert.DeserializeObject<GameEntity>(first["state"]!.ToString(Formatting.None), SnapshotSettings);
            if (snapshot?.Random?.SeedArray == null || !IsDecisionBoundary(snapshot.GameState))
                throw new InvalidDataException("Missing deterministic RNG or invalid game phase.");
            ModFactory.WorldPath = "Mini-Illuria";
            MapBuilder.Initialize(mod, ModFactory.WorldPath);
            var load = new LoadGameCommand(controllers.GameController, snapshot);
            if (Execute(load) != ActionState.Succeeded) throw new InvalidDataException(load.FailureReason);

            // Loading is a transport operation, not a command in the resumed timeline.
            controllers.CommandController = new CommandController(loggerFactory,
                new WismClientInMemoryRepository(expected.LastCommandId));
            var restored = ReplayTrace.Snapshot();
            var mismatch = FirstDifference(first["state"]!, restored);
            if (mismatch != null)
            {
                File.WriteAllText(Path.Combine(root, "restored.json"), restored.ToString(Formatting.None));
                WriteReport("Diverged", mismatch, 0);
                return false;
            }

            var recorder = new CampaignRecorder(options, campaignTimings);
            recorder.RestorePrefix(expected.CommandIndex, expected.Prefix);
            replay = new ReplayTrace(expected.Turn, controllers);
            var run = ContinueCampaign(options, recorder, expected.Turn - 1);
            replay.Finish(run);
            if (ReplayIdentity(mod) != expected.Identity) throw new InvalidDataException("Inputs changed during reload.");
            File.WriteAllText(Path.Combine(root, "actual.json"), replay.Steps.ToString(Formatting.None));
            var difference = FirstDifference(expected.Steps, replay.Steps);
            WriteReport(difference == null ? "Passed" : "Diverged", difference, replay.Steps.Count);
            return difference == null;
        }
        catch (Exception error)
        {
            WriteReport("Censored", error.Message, 0);
            throw;
        }
        finally { replay = null; }

        void WriteReport(string status, string? detail, int steps)
        {
            var report = new
            {
                status, detail, steps, sha256,
                commands = replay?.Steps.Count(step => (string?)step["kind"] == "command") ?? 0,
                snapshots = replay?.Steps.Count(step => (string?)step["kind"] == "state") ?? 0
            };
            File.WriteAllText(Path.Combine(root, "parity.json"), JsonConvert.SerializeObject(report, Formatting.Indented));
        }
    }

    internal static string? FirstDifference(JToken expected, JToken actual)
    {
        // JToken.DeepEquals allows approximate floating point equality.
        if (expected.ToString(Formatting.None) == actual.ToString(Formatting.None)) return null;
        if (expected is JObject left && actual is JObject right)
        {
            foreach (var key in left.Properties().Concat(right.Properties()).Select(p => p.Name).Distinct())
            {
                if (left[key] == null || right[key] == null) return $"{expected.Path}.{key}";
                var path = FirstDifference(left[key]!, right[key]!);
                if (path != null) return path;
            }
        }
        if (expected is JArray a && actual is JArray b)
        {
            for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                var path = FirstDifference(a[i], b[i]);
                if (path != null) return path;
            }
            return $"{expected.Path}[{Math.Min(a.Count, b.Count)}]";
        }
        return expected.Path;
    }
}
