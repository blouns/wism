using System.Diagnostics;
using System.Security.Cryptography;
using Newtonsoft.Json;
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
        if (repetitions < 2 || repetitions > 5) throw new ArgumentOutOfRangeException(nameof(repetitions));
        var profile = WarlordsClassicAiFactory.ResolveNamedProfile(aiProfile);
        if (Directory.Exists(output)) throw new IOException("Use a new comparison output directory.");
        Directory.CreateDirectory(output);
        var runs = new List<object>();
        string? reference = null;
        string? referenceOutcomes = null;
        bool parity = true, legal = true;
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
            using var recorder = enabled ? new LocalPerformanceRecorder(Path.Combine(output, "run-" + index)) : null;
            var probe = recorder == null ? null : new PerformanceProbe(recorder.Record) { DecisionId = 1 };
            var difficulty = player.AiDifficulty;
            var provider = WarlordsClassicAiFactory.CreateCommandProvider(controllers, loggerFactory.CreateLogger(), aiProfile: profile.Name);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var timer = Stopwatch.StartNew();
            PerformanceProbe.Current = probe;
            try { using (PerformanceProbe.Measure("ai-decision")) provider.GenerateCommands(); }
            finally { PerformanceProbe.Current = null; }
            timer.Stop();
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            var outcomes = new List<string>();
            var failedMoves = new List<object>();
            int emptyProductionReviews = 0;
            int movementExhaustions = 0;
            var defenderWins = new List<int>();
            var skippedCaptures = new List<int>();
            Command? previous = null;
            var executionMsByType = new SortedDictionary<string, double>(StringComparer.Ordinal);
            var executionTimer = new Stopwatch();
            foreach (var command in provider.GetBufferedCommands().OfType<Command>())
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
            if (index >= 0) runs.Add(new {
                Index = index, Enabled = enabled, PlanningMs = timer.Elapsed.TotalMilliseconds,
                ExecutionMs = executionMsByType.Values.Sum(), ExecutionMsByType = executionMsByType,
                AllocatedBytes = allocated, AiDifficulty = difficulty.ToString(), PathQueries = probe?.PathQueries,
                ExpandedNodes = probe?.ExpandedNodes, GraphCells = probe?.GraphCells,
                Outcomes = outcomes, EmptyProductionNoOps = emptyProductionReviews,
                DefenderWins = defenderWins, SkippedCapturesAfterDefeat = skippedCaptures,
                MovementExhaustions = movementExhaustions, FailedMoves = failedMoves, StateHash = hash
            });
        }
        File.WriteAllText(Path.Combine(output, "comparison.json"), JsonConvert.SerializeObject(new {
            CheckpointSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(checkpoint))),
            AiProfile = aiProfile,
            ResolvedAiProfile = new { profile.Name, profile.ClassicStrategy, profile.InfluenceMap,
                profile.CandidateProduction, profile.UnsupportedBuildRiskWeight },
            Repetitions = repetitions, IdenticalFinalStates = parity,
            Preparation = "StartTurnCommand before measurement when StartingTurn",
            NoUnexpectedCommandFailures = legal, Scope = "one decision with a fresh provider per checkpoint; provider-local planning memory is not persisted; not a full campaign or Unity rendering proof",
            Runs = runs
        }, Formatting.Indented));
        return parity && legal;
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
