using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class CaptureBlockerLegalityTests
{
    private string previousDirectory;

    [SetUp]
    public void SetUp()
    {
        previousDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
    }

    [TearDown]
    public void TearDown() => Environment.CurrentDirectory = previousDirectory;

    [TestCase("Road")]
    [TestCase("Forest")]
    public void BidRejectsAdjacentBlockerWhenOneAttackerCannotPayAttackCost(string terrain)
    {
        var f = CreateFixture(terrain, favorable: true);
        f.Attackers[0].MovesRemaining = f.RequiredMoves - 1;
        Assert.That(f.Attackers[0].MovesRemaining, Is.GreaterThan(0));
        Assert.That(f.Blocker.CanAttackHere(f.Attackers), Is.False);
        AssertRealRouteAndOdds(f, favorable: true);

        Assert.That(f.Module.GenerateBids(World.Current), Is.Empty,
            "A favorable blocker is not an actionable city bid without legal movement.");
    }

    [TestCase("Road")]
    [TestCase("Forest")]
    public void RememberedTargetRechecksAdjacentBlockerAttackCost(string terrain)
    {
        var f = CreateFixture(terrain, favorable: true);
        var bid = f.Module.GenerateBids(World.Current).Single();
        Assert.That(bid.Armies, Is.EquivalentTo(f.Attackers));
        // Stage an allocation-time budget change after the real bid remembered its target.
        // No private target dictionary, path mock, or candidate-only API is used.
        f.Attackers[0].MovesRemaining = f.RequiredMoves - 1;
        Assert.That(f.Blocker.CanAttackHere(f.Attackers), Is.False);
        AssertRealRouteAndOdds(f, favorable: true);

        var commands = f.Module.GenerateCommands(bid.Armies, World.Current).ToList();
        Assert.That(commands, Is.Empty, "The remembered target must not bypass current attack legality.");
        Assert.That(f.Module.LastBlockingReason, Is.EqualTo(BlockedReasonCategories.InsufficientMoves));
    }

    [TestCase("Road")]
    [TestCase("Forest")]
    public void ExactLegalMovementAndFavorableOddsStillQueueRealBlockerAttack(string terrain)
    {
        var f = CreateFixture(terrain, favorable: true);
        Assert.That(f.Attackers.All(army => army.MovesRemaining == f.RequiredMoves), Is.True);
        Assert.That(f.Blocker.CanAttackHere(f.Attackers), Is.True);
        AssertRealRouteAndOdds(f, favorable: true);
        var bid = f.Module.GenerateBids(World.Current).Single();
        Assert.That(bid.Armies, Is.EquivalentTo(f.Attackers));

        var commands = f.Module.GenerateCommands(bid.Armies, World.Current).ToList();
        var attack = commands.OfType<AttackOnceCommand>().Single();
        Assert.That(attack.X, Is.EqualTo(f.Blocker.X));
        Assert.That(attack.Y, Is.EqualTo(f.Blocker.Y));
        Assert.That(attack.Armies, Is.EquivalentTo(f.Attackers));
        Assert.That(commands.OfType<PrepareForBattleCommand>().Count(), Is.EqualTo(1));
        Assert.That(commands.OfType<CompleteBattleCommand>().Count(), Is.EqualTo(1));
        Assert.That(commands.OfType<MoveOnceCommand>(), Is.Empty,
            "The hypothetical combat route must not become movement through the enemy.");
        Assert.That(f.Attackers.All(army => army.Tile == f.Origin && army.MovesRemaining == f.RequiredMoves), Is.True,
            "Generating commands must not execute combat or spend movement.");
    }

    [TestCase("Road")]
    [TestCase("Forest")]
    public void EnoughMovementDoesNotOverrideUnfavorableBlockerOdds(string terrain)
    {
        var f = CreateFixture(terrain, favorable: false);
        Assert.That(f.Blocker.CanAttackHere(f.Attackers), Is.True);
        AssertRealRouteAndOdds(f, favorable: false);
        Assert.That(f.Module.GenerateBids(World.Current), Is.Empty);
        Assert.That(f.Module.GenerateCommands(f.Attackers, World.Current), Is.Empty);
    }

    [Test]
    public void PursuitTakesBestDefendedCityTileAcrossMixedTerrain()
    {
        var controllers = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(controllers), Is.EqualTo(ActionState.Succeeded));
        var player = Player.Create(Clan.Create(ModFactory.FindClanInfo("Elvallie")));
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(enemy);
        player.IsHuman = false;
        player.AiDifficulty = AiDifficultyTier.Lord;
        var map = new Tile[9, 9];
        for (var x = 0; x < map.GetLength(0); x++)
            for (var y = 0; y < map.GetLength(1); y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds["Grass"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        var city = AddCity(enemy, "Objective", map[5, 5]);
        var tiles = city.GetTiles();
        // The weak terrain comes first, so reusing one estimate per city would hide the strong tile.
        var terrains = new[] { "Hill", "Forest", "Forest", "Hill" };
        for (var i = 0; i < tiles.Length; i++) tiles[i].Terrain = MapBuilder.TerrainKinds[terrains[i]];
        var defender = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), tiles[0]);
        defender.Strength = 4;
        var attacker = player.ConscriptArmy(ArmyInfo.GetArmyInfo("ElvenArchers"), map[1, 1]);
        attacker.Strength = 4;
        var armies = new List<Army> { attacker };
        var module = new CaptureModule(controllers.ArmyController, controllers.CityController,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var threshold = (double)typeof(CaptureModule).GetMethod("GetMinimumCityAttackWinProbability", flags)!
            .Invoke(null, new object[] { armies, city, new CombatEstimator().EstimateAttack(armies, tiles[0]) })!;
        var weak = new CombatEstimator().EstimateAttack(armies, tiles[0]).WinProbability;
        var best = tiles.Max(tile => new CombatEstimator().EstimateAttack(armies, tile).WinProbability);
        Assert.That(weak, Is.LessThan(threshold), "setup: the first city tile alone must not justify pursuit");
        Assert.That(best, Is.GreaterThanOrEqualTo(threshold), "setup: a later terrain must justify pursuit");

        var canPursue = (bool)typeof(CaptureModule).GetMethod("CanPursueCity", flags)!
            .Invoke(module, new object[] { armies, city })!;

        Assert.That(canPursue, Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void BlockerProbeMatchesDirectSearchesAndSkipsCombatSearchWithoutAdjacentHostiles(bool adjacentHostile)
    {
        var controllers = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(controllers), Is.EqualTo(ActionState.Succeeded));
        var player = Player.Create(Clan.Create(ModFactory.FindClanInfo("Sirians")));
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(enemy);
        var map = new Tile[11, 11];
        for (var x = 0; x < map.GetLength(0); x++)
            for (var y = 0; y < map.GetLength(1); y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds["Grass"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        var attacker = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[2, 2]);
        attacker.MovesRemaining = 30;
        // Hostiles sit on the diagonal route either next to the stack or farther along it.
        enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), adjacentHostile ? map[3, 3] : map[5, 5]);
        var armies = new List<Army> { attacker };
        var destination = map[8, 8];

        Game.Current.PathingStrategy.FindShortestRoute(World.Current.Map, armies, destination,
            out var combatRoute, out _, ignoreClan: true);
        Game.Current.PathingStrategy.FindShortestRoute(World.Current.Map, armies, destination,
            out var ordinaryRoute, out _, ignoreClan: false);
        Assert.That(combatRoute.Count, Is.GreaterThan(1));
        var expectedBlocker = adjacentHostile ? combatRoute[1] : null;
        if (adjacentHostile) Assert.That(expectedBlocker, Is.SameAs(map[3, 3]), "setup: the hostile must be the next step");

        var module = new CaptureModule(controllers.ArmyController, controllers.CityController,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        var find = typeof(CaptureModule).GetMethod("FindEnemyBlockerOnRoute", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var args = new object[] { armies, destination, null };
        var probe = new Wism.Client.Diagnostics.PerformanceProbe(_ => { });
        var prior = Wism.Client.Diagnostics.PerformanceProbe.Current;
        Wism.Client.Diagnostics.PerformanceProbe.Current = probe;
        object blocker;
        try
        {
            blocker = find.Invoke(module, args);
        }
        finally
        {
            Wism.Client.Diagnostics.PerformanceProbe.Current = prior;
        }

        Assert.That(blocker, Is.SameAs(expectedBlocker));
        if (adjacentHostile)
        {
            Assert.That(args[2], Is.Null);
            Assert.That(probe.PathQueries, Is.EqualTo(1));
        }
        else
        {
            Assert.That((IList<Tile>)args[2], Is.EqualTo(ordinaryRoute));
            Assert.That(probe.PathQueries, Is.EqualTo(1), "The combat route cannot matter without an adjacent hostile.");
        }
    }

    private static Fixture CreateFixture(string blockerTerrain, bool favorable)
    {
        var controllers = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(controllers), Is.EqualTo(ActionState.Succeeded));
        var player = Player.Create(Clan.Create(ModFactory.FindClanInfo("Sirians")));
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(enemy);
        player.IsHuman = false;
        player.AiDifficulty = AiDifficultyTier.Lord;
        var map = new Tile[13, 9];
        for (var x = 0; x < map.GetLength(0); x++)
            for (var y = 0; y < map.GetLength(1); y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds[y == 4 ? "Road" : "Water"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        AddCity(player, "Home", map[1, 7]);
        var target = AddCity(enemy, "Objective", map[9, 4]);
        var origin = map[3, 4];
        var blocker = map[4, 4];
        blocker.Terrain = MapBuilder.TerrainKinds[blockerTerrain];
        var attackers = Enumerable.Range(0, favorable ? 4 : 1).Select(_ =>
            player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin)).ToList();
        foreach (var army in attackers) army.Strength = favorable ? 8 : 1;
        foreach (var unused in Enumerable.Range(0, favorable ? 1 : 4))
        {
            var defender = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), blocker);
            defender.Strength = favorable ? 1 : 8;
        }
        int required = attackers.Max(army => Math.Max(2, army.GetEffectiveMovementCost(blocker)));
        if (blockerTerrain == "Road") Assert.That(required, Is.EqualTo(2));
        else Assert.That(required, Is.GreaterThan(2), "The forest case must exercise terrain cost, not only the two-move minimum.");
        foreach (var army in attackers) army.MovesRemaining = required;
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(player));
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready));
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        Assert.That(Game.Current.PathingStrategy, Is.TypeOf<AStarPathingStrategy>());
        Assert.That(World.Current.GetCities().Count(city => city.Clan != player.Clan), Is.EqualTo(1));
        Assert.That(target.MusterArmies(), Is.Empty);
        Assert.That(origin.GetAllArmies(), Is.EquivalentTo(attackers));
        Assert.That(attackers.All(army => army.Tile == origin && player.GetArmies().Contains(army)), Is.True);
        Assert.That(blocker.HasCity(), Is.False);
        Assert.That(blocker.GetAllArmies().All(army => army.Player == enemy && army.Tile == blocker), Is.True);
        Assert.That(map[3, 3].CanTraverseHere(attackers, true), Is.False);
        Assert.That(map[3, 5].CanTraverseHere(attackers, true), Is.False);
        var module = new CaptureModule(controllers.ArmyController, controllers.CityController,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        return new Fixture(module, attackers, origin, blocker, target, required);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RankedPressureSkipsOverwhelmingGarrisonAndBreaksEqualScoresByName(bool reverse)
    {
        var controllers = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(controllers), Is.EqualTo(ActionState.Succeeded));
        var player = Player.Create(Clan.Create(ModFactory.FindClanInfo("Sirians")));
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(enemy);
        player.IsHuman = false;
        player.AiDifficulty = AiDifficultyTier.Lord;
        var map = new Tile[21, 21];
        for (var x = 0; x < 21; x++)
            for (var y = 0; y < 21; y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds["Grass"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        var attacker = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[2, 2]);
        attacker.Strength = 1;
        attacker.MovesRemaining = 30;
        var armies = new List<Army> { attacker };
        var strong = AddCity(enemy, "Citadel", map[4, 4]);
        var alpha = AddCity(enemy, "Alpha", map[2, 18]);
        var beta = AddCity(enemy, "Beta", map[17, 2]);
        for (var i = 0; i < 4; i++)
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), strong.Tile).Strength = 8;

        var scores = new CityTargetEvaluator();
        Assert.That(scores.Score(armies, strong), Is.GreaterThan(scores.Score(armies, alpha)));
        Assert.That(scores.Score(armies, alpha), Is.EqualTo(scores.Score(armies, beta)));
        var module = new CaptureModule(controllers.ArmyController, controllers.CityController,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        var choose = typeof(CaptureModule).GetMethod("FindBestCapturableCity",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var cities = new List<City> { beta, strong, alpha };
        if (reverse) cities.Reverse();
        Assert.That(choose.Invoke(module, new object[] { armies, cities }), Is.SameAs(alpha));
        Assert.That(choose.Invoke(module, new object[] { armies, new List<City> { strong } }), Is.Null);
    }

    private static City AddCity(Player player, string name, Tile tile)
    {
        var city = City.Create(new CityInfo
        {
            ShortName = name, DisplayName = name, Income = 20,
            ProductionInfos = Array.Empty<ProductionInfo>()
        });
        World.Current.AddCity(city, tile);
        player.ClaimCity(city);
        Assert.That(city.GetTiles().Distinct().Count(), Is.EqualTo(4));
        Assert.That(city.GetTiles().All(cell => cell.City == city), Is.True);
        return city;
    }

    private static void AssertRealRouteAndOdds(Fixture f, bool favorable)
    {
        Game.Current.PathingStrategy.FindShortestRoute(World.Current.Map, f.Attackers, f.Target.Tile,
            out var combatRoute, out _, ignoreClan: true);
        Assert.That(combatRoute, Is.Not.Null.And.Not.Empty);
        Assert.That(combatRoute.Count, Is.GreaterThan(3));
        Assert.That(combatRoute[0], Is.SameAs(f.Origin));
        Assert.That(combatRoute[1], Is.SameAs(f.Blocker), "The adjacent blocker must be the real route's next tile.");
        Assert.That(combatRoute.Last(), Is.SameAs(f.Target.Tile));
        var approach = combatRoute[combatRoute.Count - 2];
        Assert.That(approach, Is.Not.SameAs(f.Origin));
        Assert.That(approach.CanTraverseHere(f.Attackers), Is.True);
        Game.Current.PathingStrategy.FindShortestRoute(World.Current.Map, f.Attackers, approach,
            out var ordinaryRoute, out _, ignoreClan: false);
        Assert.That(ordinaryRoute, Is.Empty, "There must be no legal movement detour around the blocker.");
        var estimate = new CombatEstimator().EstimateAttack(f.Attackers, f.Blocker);
        Assert.That(estimate.DefenderCount, Is.GreaterThan(0));
        double threshold = AiDifficultyPolicy.ForCurrentPlayer().BlockerAttackWinProbability;
        if (favorable) Assert.That(estimate.WinProbability, Is.GreaterThanOrEqualTo(threshold));
        else Assert.That(estimate.WinProbability, Is.LessThan(threshold));
    }

    private sealed record Fixture(CaptureModule Module, List<Army> Attackers, Tile Origin,
        Tile Blocker, City Target, int RequiredMoves);
}
