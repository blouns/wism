using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Client.AI.CommandProviders;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Locations;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Boons;
using Wism.Client.Data;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

// Authored, unrun. Constructed core full-turn regression with one retained real provider.
// This is not a native startup/recruitment/production parity adapter.
[TestFixture, NonParallelizable]
public class CaptureRallyFullTurnTests
{
    private ControllerProvider controllers;
    private AdaptaCommandProvider provider;
    private Player player, enemy;
    private Hero explorer;
    private Army escort, guard;
    private City home, target;
    private Location ruins;
    private readonly List<Step> steps = new();
    private readonly List<Command> completed = new();
    private readonly Dictionary<int, string> moveModules = new();
    private readonly HashSet<ReviewProductionCommand> verifiedEmptyReviews = new();
    private readonly List<int> verifiedEmptyRenewals = new();
    private bool reinforced;
    private bool observedSearchExhaustion;
    private int heroMovesBeforeEnd, escortMovesBeforeEnd;
    private string previousDirectory;

    [SetUp]
    public void SetUp()
    {
        previousDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        steps.Clear(); completed.Clear(); moveModules.Clear(); reinforced = false;
        verifiedEmptyReviews.Clear(); verifiedEmptyRenewals.Clear();
        observedSearchExhaustion = false; heroMovesBeforeEnd = escortMovesBeforeEnd = -1;
    }

    [TearDown]
    public void TearDown() { Environment.CurrentDirectory = previousDirectory; }

    [Test]
    public void SearchedOutHeroDoesNotPullViableAssaultBackDuringCompleteOwnTurn()
    {
        Stage(adjacentEscort: false);
        RunOwnTurn(reinforceAfterDeparture: false);
        PrintReceipt("viable-assault");
        AssertSearchAndDefense();
        Assert.That(steps.Any(s => s.Module == nameof(CaptureModule) && s.FromX == 25 && s.ToX == 26), Is.True,
            "Fixture must execute the actual Capture departure before evaluating its reversal");
        Assert.That(ImmediateCaptureReversals(), Is.Zero,
            "Unchanged baseline must fail here with an actual Capture->Rally return, not setup/timeout failure");
        Assert.That(target.Player, Is.SameAs(player), "Stopping the escort is not a fix; require the useful assault/capture");
        Assert.That(completed.OfType<AttackOnceCommand>().Any(c => c.Result == ActionState.Succeeded &&
            c.OriginalAttackingArmies.Contains(escort) && target.GetTiles().Any(t => t.X == c.X && t.Y == c.Y)), Is.True);
    }

    [Test]
    public void ReinforcedTargetStillAllowsLegitimateRallyAfterObservedCaptureDeparture()
    {
        Stage(adjacentEscort: false);
        RunOwnTurn(reinforceAfterDeparture: true);
        PrintReceipt("reinforced-after-departure");
        AssertSearchAndDefense();
        Assert.That(reinforced, Is.True, "Control must change the threat only after a real completed departure");
        Assert.That(ImmediateCaptureReversals(), Is.GreaterThanOrEqualTo(1),
            "A now-unviable assault must not suppress useful rally back to the hero");
        Assert.That(target.Player, Is.SameAs(enemy));
    }

    [Test]
    public void NoPriorCaptureDepartureAllowsOrdinaryAdjacentRallyIntoSearchedOutHero()
    {
        Stage(adjacentEscort: true);
        RunOwnTurn(reinforceAfterDeparture: false);
        PrintReceipt("no-prior-capture");
        AssertSearchAndDefense();
        Assert.That(steps, Is.Not.Empty);
        Assert.That(steps[0].Module, Is.EqualTo(nameof(RallyModule)));
        Assert.That((steps[0].FromX, steps[0].FromY, steps[0].ToX, steps[0].ToY), Is.EqualTo((26, 9, 25, 9)),
            "No historical Capture departure exists to justify overriding this ordinary merge");
    }

    private void Stage(bool adjacentEscort)
    {
        controllers = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        var map = World.Current.Map;
        Assert.That((map.GetLength(0), map.GetLength(1)), Is.EqualTo((39, 17)));
        player = Game.Current.GetCurrentPlayer();
        enemy = Game.Current.Players.Single(p => p != player);
        Assert.That(Game.Current.Players.SelectMany(p => p.GetArmies()), Is.Empty);
        for (var x = 18; x <= 34; x++)
        for (var y = 6; y <= 15; y++)
        {
            Assert.That(map[x, y].City == null && map[x, y].Location == null, Is.True);
            Assert.That(map[x, y].GetAllArmies(), Is.Empty);
            map[x, y].Terrain = MapBuilder.TerrainKinds["Road"];
        }
        home = AddCity("CohesionHome", 20, 14, player);
        foreach (var city in player.GetCities().Where(c => c != home).ToArray()) enemy.ClaimCity(city);
        player.Capitol = home;
        target = AddCity("CohesionTarget", 27, 9, enemy);
        target.Defense = 0;
        foreach (var tile in target.GetTiles())
        {
            var defender = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), tile);
            Assert.That(defender.Tile, Is.SameAs(tile));
            defender.Strength = 1;
        }
        map[26, 8].Terrain = map[26, 10].Terrain = MapBuilder.TerrainKinds["Water"];
        ruins = Location.Create(new LocationInfo {
            ShortName = "CohesionRuin", DisplayName = "Cohesion Ruin", Kind = "Ruins", Terrain = "Road"
        });
        World.Current.AddLocation(ruins, map[25, 9]);
        ruins.Boon = new GoldBoon(); ruins.Monster = null; ruins.Searched = false;
        player.IsHuman = false; player.AiDifficulty = AiDifficultyTier.Lord; player.Gold = 0;
        explorer = player.HireHero(ruins.Tile);
        escort = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), map[adjacentEscort ? 26 : 25, 9]);
        escort.Strength = Army.MaxStrength;
        guard = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), home.Tile);
        guard.Strength = 1;
        var threat = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), map[19, 14]);
        threat.Strength = Army.MaxStrength;
        Assert.That(threat.Tile, Is.SameAs(map[19, 14]));
        Assert.That(guard.Tile, Is.SameAs(home.Tile));
        Assert.That(explorer.Tile, Is.SameAs(ruins.Tile));
        Assert.That(escort.Tile, Is.SameAs(map[adjacentEscort ? 26 : 25, 9]));
        Assert.That(explorer.MovesRemaining, Is.GreaterThan(0), "Search must cause exhaustion naturally");
        Assert.That(escort.MovesRemaining, Is.GreaterThan(8));
        Assert.That(enemy.GetCities().Count, Is.GreaterThan(1), "Do not create a last-city score bonus");
        Assert.That(new CombatEstimator().EstimateAttack(new List<Army> { escort }, target.Tile).WinProbability,
            Is.GreaterThan(0.8));
        Assert.That(new GarrisonPolicy().GetMobileArmies(new List<Army> { guard }), Is.Empty,
            "The control must begin with a genuinely reserved threatened-city defender");
        provider = WarlordsClassicAiFactory.CreateCommandProvider(controllers,
            TestUtilities.CreateLogFactory().CreateLogger(), Game.Current.PathingStrategy, aiProfile: "tactical");
    }

    private City AddCity(string name, int x, int y, Player owner)
    {
        var map = World.Current.Map;
        foreach (var tile in new[] { map[x, y], map[x + 1, y], map[x, y - 1], map[x + 1, y - 1] })
            Assert.That(tile.City == null && tile.Location == null && tile.GetAllArmies().Count == 0, Is.True);
        var city = City.Create(new CityInfo {
            ShortName = name, DisplayName = name, Income = 20, Defense = 0,
            ProductionInfos = Array.Empty<ProductionInfo>()
        });
        World.Current.AddCity(city, map[x, y]); owner.ClaimCity(city);
        return city;
    }

    private void RunOwnTurn(bool reinforceAfterDeparture)
    {
        var entryTurn = player.Turn;
        var commandController = controllers.CommandController;
        var start = new StartTurnCommand(controllers.GameController, player);
        commandController.AddCommand(start);
        Assert.That(start.Execute(), Is.EqualTo(ActionState.Succeeded));
        completed.Add(start);
        var lastId = start.Id;
        var decisions = 0;
        var attempts = 0;
        while (Game.Current.GetCurrentPlayer() == player && Game.Current.GameState != GameState.GameOver)
        {
            Assert.That(++attempts, Is.LessThanOrEqualTo(2048), "Bounded core command drain did not finish");
            if (!commandController.CommandExists(lastId + 1))
            {
                Assert.That(++decisions, Is.LessThanOrEqualTo(128), "Provider did not reach a real EndTurn");
                provider.GenerateCommands();
                foreach (var move in provider.GetBufferedCommands().OfType<MoveOnceCommand>()
                    .Where(c => c.Armies.Contains(escort)))
                {
                    var trace = provider.LastDecisionTraces.Single(t => t.ArmyIds.Contains(escort.Id) &&
                        t.CommandNames.Contains(nameof(MoveOnceCommand)) && t.Outcome == "executed");
                    moveModules.Add(move.Id, trace.ModuleName);
                }
                Assert.That(commandController.CommandExists(lastId + 1), Is.True);
            }
            var command = commandController.GetCommand(lastId + 1);
            if (command is EndTurnCommand)
            {
                heroMovesBeforeEnd = explorer.MovesRemaining;
                escortMovesBeforeEnd = escort.MovesRemaining;
                Assert.That(heroMovesBeforeEnd, Is.Zero, "Check exhaustion before EndTurn legitimately replenishes it");
            }
            var before = escort.Tile;
            var oldMoves = escort.MovesRemaining;
            var emptyProductionBefore = EmptyProductionState(command);
            var result = command.Execute();
            if (command is MoveOnceCommand && escort.Tile != before)
            {
                Assert.That(moveModules.ContainsKey(command.Id), Is.True, "Missing actual-step module attribution");
                steps.Add(new Step { Command = command.Id, Module = moveModules[command.Id],
                    FromX = before.X, FromY = before.Y, ToX = escort.X, ToY = escort.Y,
                    BeforeMoves = oldMoves, AfterMoves = escort.MovesRemaining });
            }
            if (result == ActionState.InProgress) continue; // Never truncate a route or replan mid-command.
            var exhaustedEscortRoute = result == ActionState.Failed && command is MoveOnceCommand failedMove &&
                failedMove.Armies.Count == 1 && failedMove.Armies[0] == escort && escort.Tile == before &&
                failedMove.Path != null && failedMove.Path.Count > 1 && failedMove.Path[1] != null &&
                escort.MovesRemaining < escort.GetEffectiveMovementCost(failedMove.Path[1]);
            var emptyProductionNoOp = result == ActionState.Failed &&
                VerifyEmptyProductionFailure(command, emptyProductionBefore);
            Assert.That(result == ActionState.Succeeded || exhaustedEscortRoute || emptyProductionNoOp, Is.True,
                $"Unexpected core command failure: {command.GetType().Name} id={command.Id}");
            completed.Add(command); lastId = command.Id;
            if (command is SearchRuinsCommand search && search.Armies.Contains(explorer))
            {
                Assert.That(explorer.MovesRemaining, Is.Zero, "Observe actual search exhaustion at the command boundary");
                observedSearchExhaustion = true;
            }
            // Mirror the small, known AI search processor side effect; append after existing work.
            if (command is SearchRuinsCommand && Game.Current.ArmiesSelected())
                commandController.AddCommand(new DeselectArmyCommand(controllers.ArmyController,
                    Game.Current.GetSelectedArmies()));
            if (reinforceAfterDeparture && !reinforced && command is MoveOnceCommand &&
                moveModules.TryGetValue(command.Id, out var module) && module == nameof(CaptureModule) &&
                escort.Tile == World.Current.Map[26, 9])
            {
                target.Defense = 9;
                foreach (var tile in target.GetTiles())
                {
                    foreach (var army in tile.GetAllArmies()) army.Strength = Army.MaxStrength;
                    for (var i = 0; i < 3; i++)
                    {
                        var defender = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), tile);
                        Assert.That(defender.Tile, Is.SameAs(tile));
                        defender.Strength = Army.MaxStrength;
                    }
                }
                Assert.That(new CombatEstimator().EstimateAttack(new List<Army> { escort }, target.Tile).WinProbability,
                    Is.LessThan(0.1), "Threat-change control must really invalidate the solo assault");
                reinforced = true;
            }
        }
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.StartingTurn));
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(enemy));
        Assert.That(player.Turn, Is.EqualTo(entryTurn + 1));
        Assert.That(completed.OfType<EndTurnCommand>().Count(), Is.EqualTo(1));
    }

    private int ImmediateCaptureReversals() => steps.Zip(steps.Skip(1), (a, b) =>
        a.Module == nameof(CaptureModule) && b.Module == nameof(RallyModule) &&
        a.FromX == b.ToX && a.FromY == b.ToY && a.ToX == b.FromX && a.ToY == b.FromY).Count(match => match);

    private JObject EmptyProductionState(Command command)
    {
        if (!(command is ReviewProductionCommand) && !(command is RenewProductionCommand)) return null;
        if (command.Player != player || Game.Current.GetCurrentPlayer() != player) return null;
        var any = controllers.CityController.TryGetProducedArmies(player, out var produced, out var delivered);
        Assert.That(produced, Is.Not.Null);
        Assert.That(delivered, Is.Not.Null);
        if (any || produced.Count != 0 || delivered.Count != 0) return null;
        var state = JObject.FromObject(GamePersistance.SnapshotGame(Game.Current));
        state.Remove("Timestamp");
        return state;
    }

    private bool VerifyEmptyProductionFailure(Command command, JObject before)
    {
        if (before == null) return false;
        var review = command as ReviewProductionCommand;
        var renew = command as RenewProductionCommand;
        if (review != null)
        {
            // This command assigns its result lists only when TryGetProducedArmies returns true.
            if (review.ArmiesProducedResult != null || review.ArmiesDeliveredResult != null) return false;
        }
        else if (renew != null)
        {
            if (!verifiedEmptyReviews.Contains(renew.ReviewProductionCommand) ||
                renew.ReviewProductionCommand.Player != player ||
                renew.ReviewProductionCommand.Result != ActionState.Failed ||
                (renew.ArmiesToRenew != null && renew.ArmiesToRenew.Count != 0)) return false;
        }
        else return false;
        var after = EmptyProductionState(command);
        if (after == null) return false;
        Assert.That(JToken.DeepEquals(before, after), Is.True,
            "An empty production review/linked renewal may fail only with unchanged full state and RNG");
        if (review != null) verifiedEmptyReviews.Add(review);
        else verifiedEmptyRenewals.Add(command.Id);
        TestContext.Progress.WriteLine("EMPTY_PRODUCTION_NO_COMPLETION " + JsonConvert.SerializeObject(new {
            command.Id, Command = command.GetType().Name, Result = command.Result.ToString(),
            LinkedReviewId = renew?.ReviewProductionCommand.Id,
            ProducedBefore = 0, DeliveredBefore = 0, ProducedAfter = 0, DeliveredAfter = 0,
            FullSnapshotUnchangedExcludingTimestamp = true
        }));
        return true;
    }

    private void AssertSearchAndDefense()
    {
        Assert.That(completed.OfType<SearchRuinsCommand>().Count(c => c.Armies.Contains(explorer) &&
            c.Result == ActionState.Succeeded), Is.EqualTo(1));
        Assert.That(ruins.Searched && !explorer.IsDead, Is.True);
        Assert.That(observedSearchExhaustion, Is.True);
        Assert.That(heroMovesBeforeEnd, Is.Zero);
        Assert.That(explorer.MovesRemaining, Is.EqualTo(explorer.Moves), "EndTurn normally replenishes the army");
        Assert.That(explorer.Tile, Is.SameAs(ruins.Tile));
        Assert.That(!guard.IsDead && guard.Tile.City == home && home.Player == player, Is.True,
            "The same threatened-city defender must remain at home through the complete own turn");
    }

    private void PrintReceipt(string scenario) => TestContext.Progress.WriteLine("CAPTURE_RALLY_CORE " +
        JsonConvert.SerializeObject(new { Scenario = scenario, Steps = steps,
            Reversals = ImmediateCaptureReversals(), TargetOwner = target.Player?.Clan.ShortName,
            HeroMovesBeforeEnd = heroMovesBeforeEnd, EscortMovesBeforeEnd = escortMovesBeforeEnd,
            HeroMovesAfterEnd = explorer.MovesRemaining, EscortMovesAfterEnd = escort.MovesRemaining,
            EndTurns = completed.OfType<EndTurnCommand>().Count(), Reinforced = reinforced,
            FailedMovesAtExhaustion = completed.OfType<MoveOnceCommand>().Count(c => c.Result == ActionState.Failed),
            VerifiedEmptyReviewIds = verifiedEmptyReviews.Select(c => c.Id).OrderBy(id => id).ToArray(),
            VerifiedEmptyRenewalIds = verifiedEmptyRenewals.ToArray(),
            Scope = "Constructed retained core provider; actual search and terminal turn; not native parity" }));

    private sealed class Step
    {
        public int Command, FromX, FromY, ToX, ToY, BeforeMoves, AfterMoves;
        public string Module;
    }
}
