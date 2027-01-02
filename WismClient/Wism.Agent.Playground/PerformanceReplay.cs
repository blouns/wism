using System.Diagnostics;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wism.Client.AI.Framework;
using Wism.Client.Commands;
using Wism.Client.Commands.Players;
using Wism.Client.Commands.Armies;
using Wism.Client.MapObjects;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Diagnostics;

namespace Wism.Agent.Playground;

public sealed partial class PlaygroundScenarioRunner
{
    private const long CheckpointDecisionId = 1;
    private const string CheckpointDecisionScope = "ai-decision";
    private static readonly JsonLoadSettings CheckpointCaptureJsonSettings = new()
    {
        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
    };

    // A lost battle returns Failed and leaves the game ready. Its immediately
    // following capture command cannot run. Rejected attacks have no battle result.
    internal static bool IsResolvedDefeat(Command command, Command? previous)
    {
        if (command.Result != ActionState.Failed || Game.Current.GameState != GameState.Ready)
            return false;

        if (command is AttackOnceCommand attack)
            return attack.LastAttackResult == AttackResult.DefenderWinBattle;

        return command is CompleteBattleCommand completion &&
               ReferenceEquals(previous, completion.AttackCommand) &&
               completion.AttackCommand.Result == ActionState.Failed &&
               completion.AttackCommand.LastAttackResult == AttackResult.DefenderWinBattle;
    }

    public bool ProfileCheckpoint(string checkpoint, string output, string aiProfile = "tactical", int repetitions = 3)
    {
        // Only measured planning should use a probe; never feed setup or replay scopes to the caller.
        var priorProbe = PerformanceProbe.Current;
        PerformanceProbe.Current = null;
        try { return ProfileCheckpointIsolated(checkpoint, output, aiProfile, repetitions); }
        finally { PerformanceProbe.Current = priorProbe; }
    }

    private bool ProfileCheckpointIsolated(string checkpoint, string output, string aiProfile, int repetitions)
    {
        if (repetitions < 2 || repetitions > 5) throw new ArgumentOutOfRangeException(nameof(repetitions));
        var profile = WarlordsClassicAiFactory.ResolveNamedProfile(aiProfile);
        if (Directory.Exists(output)) throw new IOException("Use a new comparison output directory.");
        Directory.CreateDirectory(output);
        var runs = new List<object>();
        string? reference = null;
        string? referenceOutcomes = null;
        bool parity = true, legal = true, capturesHealthy = true;
        var totalTime = Stopwatch.StartNew();
        // One unreported warmup, then balanced off/on order. Each run reloads persisted RNG state.
        for (int index = -1; index < repetitions * 2; index++)
        {
            if (totalTime.Elapsed > TimeSpan.FromMinutes(4)) throw new TimeoutException("Replay time budget reached.");
            bool enabled = index >= 0 && (index / 2 % 2 == 0 ? index % 2 == 1 : index % 2 == 0);
            Jump(checkpoint);
            if (Game.Current.GameState == GameState.GameOver) throw new InvalidDataException("Checkpoint is already terminal.");
            var player = Game.Current.GetCurrentPlayer();
            if (player.IsHuman) throw new InvalidDataException("Checkpoint must be at an AI decision boundary.");
            if (Game.Current.GameState == GameState.StartingTurn &&
                ExecuteCommand(new StartTurnCommand(controllers.GameController, player)) != ActionState.Succeeded)
                throw new InvalidDataException("Could not prepare the checkpoint's starting turn.");
            var recorderDirectory = enabled ? Path.Combine(output, "run-" + index) : null;
            var difficulty = player.AiDifficulty;
            var provider = WarlordsClassicAiFactory.CreateCommandProvider(controllers, loggerFactory.CreateLogger(), aiProfile: profile.Name);
            PerformanceProbe? probe;
            Stopwatch timer;
            long allocated;
            using (var recorder = recorderDirectory == null ? null : new LocalPerformanceRecorder(recorderDirectory))
            {
                probe = recorder == null ? null : new PerformanceProbe(recorder.Record) { DecisionId = CheckpointDecisionId };
                allocated = GC.GetAllocatedBytesForCurrentThread();
                timer = Stopwatch.StartNew();
                PerformanceProbe.Current = probe;
                try { using (PerformanceProbe.Measure(CheckpointDecisionScope)) provider.GenerateCommands(); }
                finally { PerformanceProbe.Current = null; }
                timer.Stop();
                allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            }
            var outcomes = new List<string>();
            var failedMoves = new List<object>();
            int emptyProductionReviews = 0;
            int movementExhaustions = 0;
            var defenderWins = new List<int>();
            var skippedCaptures = new List<int>();
            Command? previous = null;
            var executionMsByType = new SortedDictionary<string, double>(StringComparer.Ordinal);
            var executionTimer = new Stopwatch();
            var commands = provider.GetBufferedCommands().OfType<Command>().ToArray();
            foreach (var command in commands)
            {
                var beforeMove = command is MoveOnceCommand pendingMove ? DescribeMove(pendingMove) : null;
                executionTimer.Restart();
                var result = ExecuteCommand(command);
                int iterations = 0;
                while (result == ActionState.InProgress && iterations++ < 4096) result = ExecuteCommand(command);
                executionTimer.Stop();
                var commandType = command.GetType().Name;
                executionMsByType[commandType] = executionMsByType.GetValueOrDefault(commandType) +
                    executionTimer.Elapsed.TotalMilliseconds;
                // These commands use Failed for an empty production query, not an illegal move.
                // Preserve the raw result while separating the documented no-op pair.
                var emptyProduction = result == ActionState.Failed &&
                    ((command is ReviewProductionCommand review && review.ArmiesProducedResult == null && review.ArmiesDeliveredResult == null) ||
                     (command is RenewProductionCommand renew && renew.ReviewProductionCommand.Result == ActionState.Failed));
                if (emptyProduction) emptyProductionReviews++;
                var exhausted = result == ActionState.Failed && command is MoveOnceCommand move &&
                    IsExpectedMovementExhaustion(move.Armies, move.Path, iterations);
                if (exhausted) movementExhaustions++;
                if (result == ActionState.Failed && command is MoveOnceCommand failedMove)
                    failedMoves.Add(new { CommandIndex = outcomes.Count, Continuations = iterations,
                        ExpectedExhaustion = exhausted, Before = beforeMove, After = DescribeMove(failedMove) });
                var defenderWon = result == ActionState.Failed && IsResolvedDefeat(command, previous);
                if (defenderWon)
                {
                    if (command is AttackOnceCommand) defenderWins.Add(outcomes.Count);
                    else skippedCaptures.Add(outcomes.Count);
                }
                legal &= result == ActionState.Succeeded || emptyProduction || exhausted || defenderWon;
                previous = command;
                outcomes.Add(command.GetType().Name + ":" + result);
            }
            var snapshot = Game.Current.Snapshot();
            snapshot.Timestamp = default;
            var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(snapshot))));
            reference ??= hash;
            parity &= reference == hash;
            var outcomeSignature = string.Join(";", outcomes);
            referenceOutcomes ??= outcomeSignature;
            parity &= referenceOutcomes == outcomeSignature;
            if (index >= 0)
            {
                var capture = ReadCheckpointCapture(recorderDirectory);
                if (enabled) capturesHealthy &= capture.Healthy == true;
                runs.Add(new {
                    Index = index, Enabled = enabled, Capture = capture, DecisionWork = DescribeCheckpointDecision(commands),
                    PlanningMs = timer.Elapsed.TotalMilliseconds,
                    ExecutionMs = executionMsByType.Values.Sum(), ExecutionMsByType = executionMsByType,
                    AllocatedBytes = allocated, AiDifficulty = difficulty.ToString(), PathQueries = probe?.PathQueries,
                    ExpandedNodes = probe?.ExpandedNodes, GraphCells = probe?.GraphCells,
                    Outcomes = outcomes, EmptyProductionNoOps = emptyProductionReviews,
                    DefenderWins = defenderWins, SkippedCapturesAfterDefeat = skippedCaptures,
                    MovementExhaustions = movementExhaustions, FailedMoves = failedMoves, StateHash = hash
                });
            }
        }
        File.WriteAllText(Path.Combine(output, "comparison.json"), JsonConvert.SerializeObject(new {
            CheckpointSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(checkpoint))),
            AiProfile = aiProfile,
            ResolvedAiProfile = new { profile.Name, profile.ClassicStrategy, profile.InfluenceMap,
                profile.CandidateProduction, profile.UnsupportedBuildRiskWeight },
            Repetitions = repetitions, IdenticalFinalStates = parity,
            Preparation = "StartTurnCommand before measurement when StartingTurn",
            NoUnexpectedCommandFailures = legal, RecorderCapturesHealthy = capturesHealthy,
            Scope = "one decision with a fresh provider per checkpoint; provider-local planning memory is not persisted; not a full campaign or Unity rendering proof",
            Runs = runs
        }, Formatting.Indented));
        return parity && legal && capturesHealthy;
    }

    internal static string DescribeCheckpointDecision(IReadOnlyList<Command> commands) =>
        commands.Count == 0 ? "no-commands" :
        commands.Count == 1 && commands[0] is ReviewProductionCommand ? "production-review-only" :
        commands.Any(command => command is AttackOnceCommand) ? "attack-command" : "other-commands";

    internal sealed record CheckpointCapture(bool? Healthy, string? Failure = null, long? Rows = null, long? Bytes = null);

    internal static CheckpointCapture ReadCheckpointCapture(string? directory)
    {
        if (directory == null) return new(null);

        try
        {
            // Dispose waits only briefly. A missing or partial receipt is not proof of shutdown.
            var receipt = JObject.Parse(File.ReadAllText(Path.Combine(directory, "receipt.json")), CheckpointCaptureJsonSettings);
            if (receipt["Status"] is not JValue { Value: string status } ||
                receipt["Dropped"] is not JValue { Value: long dropped } ||
                receipt["Written"] is not JValue { Value: long written } ||
                receipt["Bytes"] is not JValue { Value: long bytes } ||
                dropped < 0 || written < 0 || bytes < 0)
                return new(false, "invalid-receipt");
            if (status != "closed") return new(false, "recorder-stop:" + status);
            if (dropped != 0) return new(false, "dropped-samples");
            if (written == 0 || bytes == 0) return new(false, "empty-capture");

            using var stream = File.OpenRead(Path.Combine(directory, "samples.jsonl"));
            if (stream.Length != bytes) return new(false, "byte-count-mismatch", Bytes: stream.Length);
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n') return new(false, "incomplete-final-row");
            stream.Position = 0;

            using var reader = new StreamReader(stream);
            long rows = 0, decisions = 0, plans = 0;
            while (reader.ReadLine() is { } line)
            {
                var sample = JObject.Parse(line, CheckpointCaptureJsonSettings);
                rows++;
                if (sample["Kind"] is not JValue { Value: "scope" } ||
                    sample["Name"] is not JValue { Value: string name } || string.IsNullOrWhiteSpace(name) ||
                    sample["Decision"] is not JValue { Value: long decision })
                    return new(false, "invalid-sample-row");
                if (decision != CheckpointDecisionId)
                    return new(false, "unexpected-decision-id");

                if (name == CheckpointDecisionScope) decisions++;
                if (name == "ai-plan-total") plans++;
            }
            if (rows != written) return new(false, "row-count-mismatch", rows, bytes);
            if (decisions != 1 || plans != 1) return new(false, "unexpected-decision-work", rows, bytes);
            return new(true, Rows: rows, Bytes: bytes);
        }
        catch (FileNotFoundException) { return new(false, "missing-capture-file"); }
        catch (DirectoryNotFoundException) { return new(false, "missing-capture-directory"); }
        catch (IOException) { return new(false, "capture-read-error"); }
        catch (UnauthorizedAccessException) { return new(false, "capture-access-denied"); }
        catch (JsonException) { return new(false, "invalid-capture-json"); }
    }

    // Materialize values before execution; the command mutates both armies and its path.
    private static object DescribeMove(MoveOnceCommand move) => new {
        TargetX = move.X, TargetY = move.Y,
        Armies = move.Armies.Select(a => new {
            a.Id, a.ShortName, a.MovesRemaining, a.IsDead, X = a.Tile?.X, Y = a.Tile?.Y
        }).ToArray(),
        Path = move.Path?.Select(t => new { t.X, t.Y }).ToArray()
    };

    internal static bool IsExpectedMovementExhaustion(List<Army> armies, IList<Tile>? path, int completedSteps)
    {
        if (completedSteps <= 0 || armies.Count == 0 || path == null || path.Count < 2 ||
            armies.Any(a => a.IsDead || a.Tile != path[0]) || !path[1].CanTraverseHere(armies)) return false;
        var applicable = Game.Current.MovementCoordinator.GetArmiesWithApplicableMoves(armies, path[1]);
        return !Game.Current.MovementCoordinator.HasSufficientMovesAdjacentTile(applicable, path[1]);
    }
}
