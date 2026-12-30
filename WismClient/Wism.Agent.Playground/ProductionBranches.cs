using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wism.Client.AI.Framework;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Cities;
using Wism.Client.Commands.Games;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.Data.Entities;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

namespace Wism.Agent.Playground;

public sealed partial class PlaygroundScenarioRunner
{
    public void ProductionBranches(string checkpoint, string sha256, string output, int rounds)
    {
        if (rounds is < 1 or > 20) throw new ArgumentOutOfRangeException(nameof(rounds));
        var bytes = File.ReadAllBytes(checkpoint);
        var digest = Hash(bytes);
        if (!digest.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Checkpoint digest mismatch.");
        var document = JObject.Parse(Encoding.UTF8.GetString(bytes));
        if (document["WismGameEntity"] is not JObject) throw new InvalidDataException("Expected a saved game.");
        var last = (int?)document["LastCommandId"] ?? throw new InvalidDataException("Missing command cursor.");
        if (last < 0 || last > int.MaxValue - rounds * 8 * MaxBufferedCommandIterations)
            throw new InvalidDataException("Invalid command cursor.");
        var root = PrepareReplay(output);
        var mod = ConfigureModPath(null, "Illuria");
        var identity = ReplayIdentity(mod);
        var runs = new List<object>();
        JArray? reference = null;
        foreach (var arm in new[] { "natural", "reload", "LightInfantry", "Cavalry" })
        {
            // Reset mod data for every sibling. The game snapshot owns any shuffled hero order.
            ModFactory.ResetCache();
            var runner = new PlaygroundScenarioRunner(true, profileSelection);
            var trace = new JArray();
            try
            {
                runs.Add(runner.PlayOpening(document, last, mod, rounds, arm, reference, trace, root));
                reference ??= trace;
            }
            finally
            {
                File.WriteAllText(Path.Combine(root, arm + ".json"), trace.ToString(Formatting.None));
            }
        }
        if (identity != ReplayIdentity(mod)) throw new InvalidDataException("Replay inputs changed.");
        File.WriteAllText(Path.Combine(root, "summary.json"), JsonConvert.SerializeObject(
            new { digest, identity, rounds, runs }, Formatting.Indented));
    }

    internal static string? OpeningDifference(JObject document, JObject restored)
    {
        var expected = (JObject)document["WismGameEntity"]!.DeepClone();
        expected["Timestamp"] = restored["Timestamp"];
        // Old diagnostic checkpoints predate the recruitment field. An undrawn pool
        // serializes as null today. Compare that representation only at load time.
        if (document["SaveFormat"]?.Type is null or JTokenType.Null &&
            !expected.ContainsKey("HeroRecruitment") && restored["HeroRecruitment"]?.Type == JTokenType.Null)
        {
            restored = (JObject)restored.DeepClone();
            restored.Remove("HeroRecruitment");
        }
        return FirstDifference(expected, restored);
    }

    private object PlayOpening(JObject document, int cursor, string mod, int rounds, string arm,
        JArray? reference, JArray trace, string root)
    {
        var source = (JObject)document["WismGameEntity"]!;
        var snapshot = JsonConvert.DeserializeObject<GameEntity>(source.ToString(), SnapshotSettings)!;
        if (snapshot.World?.Name != "Illuria" || snapshot.GameState != GameState.Ready ||
            snapshot.Random?.SeedArray == null || snapshot.Players?.Length != 8 || snapshot.Players.Any(p => p.IsHuman))
            throw new InvalidDataException("Expected an eight-AI Illuria opening with saved RNG.");
        ModFactory.WorldPath = "Illuria";
        MapBuilder.Initialize(mod, ModFactory.WorldPath);
        var load = new LoadGameCommand(controllers.GameController, snapshot);
        if (Execute(load) != ActionState.Succeeded) throw new InvalidDataException(load.FailureReason);
        controllers.CommandController = new CommandController(loggerFactory, new WismClientInMemoryRepository(cursor));
        var queue = controllers.CommandController;
        var provider = WarlordsClassicAiFactory.CreateCommandProvider(controllers, loggerFactory.CreateLogger(), aiProfile: "tactical");
        var game = Game.Current;
        var origin = World.Current.GetCities().Single(c => c.ShortName == "Enmouth");
        var target = World.Current.GetCities().Single(c => c.ShortName == "Waybourne");
        var focal = origin.Player;
        if (game.GetCurrentPlayer().Clan.ShortName != "Sirians" || focal.Clan.ShortName != "Selentines" ||
            focal.Turn != 1 || focal.GetArmies().Count != 0 || origin.Barracks.ProducingArmy())
            throw new InvalidDataException("Expected a pre-activation Selentines opening.");

        string? choice = null;
        bool compare = reference != null;
        void Record(object value)
        {
            var step = JToken.FromObject(value);
            trace.Add(step);
            var i = trace.Count - 1;
            if (compare && (i >= reference!.Count || FirstDifference(reference[i], step) != null))
                throw new InvalidDataException($"{arm} diverged at step {i}.");
        }

        void Boundary(string phase)
        {
            var entity = game.Snapshot();
            entity.Timestamp = default;
            var serialized = JsonConvert.SerializeObject(entity, SnapshotSettings);
            if (phase == "loaded")
            {
                var state = JObject.Parse(serialized);
                var mismatch = OpeningDifference(document, state);
                if (mismatch != null)
                {
                    File.WriteAllText(Path.Combine(root, "restored.json"), state.ToString(Formatting.None));
                    throw new InvalidDataException($"Opening load mismatch: {mismatch}");
                }
            }
            if (phase == "decision" && arm == "natural")
                File.WriteAllText(Path.Combine(root, "decision.json"), serialized);
            Record(new { phase, cursor, state = Hash(Encoding.UTF8.GetBytes(serialized)) });
        }

        Boundary("loaded");
        int activations = 0;
        int ownTurns = 0;
        while (ownTurns < rounds && activations < rounds * 8 && game.GameState != GameState.GameOver)
        {
            var player = game.GetCurrentPlayer();
            if (game.GameState == GameState.StartingTurn)
            {
                queue.AddCommand(new StartTurnCommand(controllers.GameController, player));
                var offer = new RecruitHeroCommand(controllers.PlayerController, player);
                queue.AddCommand(offer);
                queue.AddCommand(new HireHeroCommand(controllers.PlayerController, offer));
                var review = new ReviewProductionCommand(controllers.CityController, player);
                queue.AddCommand(review);
                queue.AddCommand(new RenewProductionCommand(controllers.CityController, player, review));
            }
            int count = 0;
            while (game.GetCurrentPlayer() == player && game.GameState != GameState.GameOver)
            {
                if (++count > MaxBufferedCommandIterations) throw new InvalidDataException("Activation stalled.");
                if (!queue.CommandExists(cursor + 1))
                {
                    provider.GenerateCommands();
                    Record(new { generation = cursor, player.Turn, clan = player.Clan.ShortName });
                }
                var command = queue.GetCommand(++cursor) ?? throw new InvalidDataException("Empty AI batch.");
                if (choice == null && player == focal && command is StartProductionCommand order && order.ProductionCity == origin)
                {
                    var barracks = origin.Barracks;
                    if (player.Turn != 1 || player.GetCities().Count != 1 || player.GetArmies().Count != 1 ||
                        player.GetArmies().Single() is not Hero || barracks.ArmyInTraining != null ||
                        barracks.HasDeliveries() || order.DestinationCity != null)
                        throw new InvalidDataException("Expected an idle hero-only local order.");
                    foreach (var (name, turns) in new[] { ("LightInfantry", 1), ("Cavalry", 4) })
                        if (!barracks.CanStartProduction(ModFactory.FindArmyInfo(name)) ||
                            barracks.GetProductionKinds().Single(k => k.ArmyInfoName == name).TurnsToProduce != turns)
                            throw new InvalidDataException($"Unavailable production option {name}.");
                    Record(new { proposed = order.ArmyInfo.ShortName, player.Gold, player.AiDifficulty });
                    Boundary("decision");
                    choice = arm is "natural" or "reload" ? order.ArmyInfo.ShortName : arm;
                    if (choice != order.ArmyInfo.ShortName)
                    {
                        compare = false;
                        command = new StartProductionCommand(controllers.CityController, origin,
                            ModFactory.FindArmyInfo(choice)) { Id = order.Id };
                    }
                }

                int iterations = 0;
                ActionState result;
                do
                {
                    if (++iterations > MaxBufferedCommandIterations) throw new InvalidDataException("Command stalled.");
                    var gold = player.Gold;
                    var before = command is MoveOnceCommand move ? DescribeMove(move) : null;
                    var members = (command as ArmyCommand)?.Armies.ToArray();
                    // AI accepts affordable offers. An unavailable offer has no executable hire.
                    var skipped = command is HireHeroCommand hire && hire.RecruitHeroCommand.HeroAccepted != true;
                    // Classic RenewProductionProcessor acknowledges AI reviews without
                    // executing the human renewal. Executing both queued reviews double bills.
                    var acknowledged = command is RenewProductionCommand && !player.IsDead;
                    result = skipped ? ActionState.Failed : acknowledged ? ActionState.Succeeded : ExecuteCommand(command);
                    if (command is RecruitHeroCommand recruit && result == ActionState.Succeeded)
                    {
                        if (recruit.HeroPrice <= player.Gold) recruit.HeroAccepted = true;
                        else result = ActionState.Failed;
                    }
                    var executed = skipped ? new Wism.Companion.Shared.Events.CommandExecutedEvent
                    {
                        CommandType = nameof(HireHeroCommand), ActorId = player.Clan.ShortName, Result = result.ToString()
                    } : command.ToExecutedEvent(result);
                    executed.Timestamp = default;
                    Record(new
                    {
                        cursor, activation = activations + 1, executed, result, skipped, acknowledged, gold, after = player.Gold, before,
                        members = members?.Select(a => new { a.Id, a.IsDead, a.MovesRemaining, X = a.Tile?.X, Y = a.Tile?.Y }),
                        attackers = (command as AttackOnceCommand)?.OriginalAttackingArmies?.Select(a => a.Id),
                        defenders = (command as AttackOnceCommand)?.OriginalDefendingArmies?.Select(a => a.Id),
                        owner = target.Clan?.ShortName,
                        present = target.MusterArmies().Where(a => a.Player == focal).Select(a => a.Id),
                        roster = player == focal && command is StartTurnCommand or HireHeroCommand
                            ? focal.GetArmies().Select(a => new { a.Id, a.DisplayName, hero = a is Hero, X = a.Tile?.X, Y = a.Tile?.Y }) : null
                    });
                } while (result == ActionState.InProgress);
                if (command is StartProductionCommand start && start.ProductionCity == origin &&
                    player == focal && player.Turn == 1 && result != ActionState.Succeeded)
                    throw new InvalidDataException("Opening order rejected.");
            }
            activations++;
            if (player == focal) ownTurns++;
            Boundary("end");
            if (player == focal && choice == null) throw new InvalidDataException("No opening order.");
        }
        if (choice == null || (compare && trace.Count != reference!.Count))
            throw new InvalidDataException("Incomplete continuation.");
        return new { arm, choice, activations, ownTurns, censored = ownTurns < rounds, steps = trace.Count, owner = target.Clan?.ShortName, game.GameState };
    }
}
