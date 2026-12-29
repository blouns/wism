using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Strategic;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands.Armies;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture]
public class RallyRouteCapacityRegressionTests
{
    private Player player;
    private Army mover;

    [SetUp]
    public void SetUp()
    {
        System.Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame();
        var map = new Tile[20, 12];
        for (var x = 0; x < 20; x++)
            for (var y = 0; y < 12; y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds["Grass"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        player = Game.Current.Players[0];
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("Elvallie")));
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(enemy);
        mover = AddArmy(8, 3);
        AddArmy(4, 3).MovesRemaining = 0;
        AddArmy(4, 3).MovesRemaining = 0;
    }

    [TestCase(Army.MaxArmies)]
    [TestCase(Army.MaxArmies - 1)]
    public void DownstreamCapacityControlsBidAndCommand(int occupants)
    {
        FillBottleneck(occupants);
        var module = CreateModule();
        var bids = module.GenerateBids(World.Current).Where(b => b.Armies.Contains(mover)).ToList();
        var moves = module.GenerateCommands(new List<Army> { mover }, World.Current)
            .OfType<MoveOnceCommand>().ToList();

        Assert.That(bids.Count, Is.EqualTo(occupants == Army.MaxArmies ? 0 : 1));
        Assert.That(moves.Count, Is.EqualTo(occupants == Army.MaxArmies ? 0 : 1));
        if (moves.Count > 0)
        {
            Assert.That(moves[0].Path[1], Is.SameAs(World.Current.Map[7, 3]));
            Assert.That(moves[0].X, Is.EqualTo(4));
        }
    }

    [Test]
    public void NewlyFullDownstreamTileInvalidatesPreviouslyEligibleRally()
    {
        var module = CreateModule();
        Assert.That(module.GenerateBids(World.Current).Any(b => b.Armies.Contains(mover)), Is.True);
        FillBottleneck(Army.MaxArmies);

        Assert.That(module.GenerateCommands(new List<Army> { mover }, World.Current), Is.Empty);
        Assert.That(module.GenerateBids(World.Current).Any(b => b.Armies.Contains(mover)), Is.False);
    }

    [Test]
    public void BlockedPreferredRouteStillAllowsReachableRendezvous()
    {
        FillBottleneck(Army.MaxArmies);
        AddArmy(7, 4).MovesRemaining = 0;
        var module = CreateModule();
        var move = module.GenerateCommands(new List<Army> { mover }, World.Current)
            .OfType<MoveOnceCommand>().Single();

        Assert.That(move.X, Is.EqualTo(7));
        Assert.That(move.Y, Is.EqualTo(4));
    }

    [TestCase(false, 4, 1)]
    [TestCase(true, 4, 1)]
    [TestCase(false, 2, 2)]
    [TestCase(true, 2, 2)]
    public void AdjacentRallyClaimsOnlyItsOwnPlacesInThisBatch(bool useAStar, int firstCount, int expectedOrders)
    {
        player.IsHuman = false;
        mover.MovesRemaining = 0;
        var target = World.Current.Map[4, 3];
        AddArmy(4, 3).MovesRemaining = 0;
        AddArmy(4, 3).MovesRemaining = 0;
        var first = Enumerable.Range(0, firstCount).Select(_ => AddArmy(5, 3)).ToList();
        var second = new List<Army> { AddArmy(3, 1), AddArmy(3, 1) };
        foreach (var army in first.Concat(second)) army.MovesRemaining = 10;
        Game.Current.PathingStrategy = useAStar ? new AStarPathingStrategy() : new DijkstraPathingStrategy();
        var rally = new RallyModule(TestUtilities.CreateArmyController(), Game.Current.PathingStrategy,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        var allocator = new SimpleStrategicModule();
        var ai = new AiController(allocator, new List<ITacticalModule> { rally });
        var commands = ai.ExecuteTurnAndReturnCommands(World.Current).ToList();
        Assert.That(allocator.GetAcceptedBids().Count(), Is.EqualTo(2));
        var moves = commands.OfType<MoveOnceCommand>().ToList();
        Assert.That(moves.Count, Is.EqualTo(expectedOrders));
        Assert.That(moves[0].Armies, Is.EquivalentTo(first));
        Assert.That(moves[0].Path.Count, Is.EqualTo(2));
        Assert.That(moves.All(m => m.X == 4 && m.Y == 3), Is.True);
        if (expectedOrders == 2)
        {
            Assert.That(moves[1].Armies, Is.EquivalentTo(second));
            Assert.That(target.HasRoom(firstCount + second.Count), Is.True);
        }
        else
        {
            Assert.That(commands.OfType<ArmyCommand>().Any(c => c.Armies.Any(second.Contains)), Is.False);
            Assert.That(target.HasRoom(firstCount + second.Count), Is.False);
        }

        // Replan on the same controller after the first group is unable to leave.
        // No queued arrival from the abandoned decision should occupy places now.
        foreach (var army in first) army.MovesRemaining = 0;
        // The fitting batch already issued this pair's order. A fresh third
        // member distinguishes its new bid from an identical suppressed retry.
        if (expectedOrders == 2)
        {
            var reinforcement = AddArmy(3, 1);
            reinforcement.MovesRemaining = 10;
            second.Add(reinforcement);
        }
        var retry = ai.ExecuteTurnAndReturnCommands(World.Current).OfType<MoveOnceCommand>().Single();
        Assert.That(retry.Armies, Is.EquivalentTo(second));
        Assert.That(retry.X, Is.EqualTo(4));
        Assert.That(retry.Y, Is.EqualTo(3));
    }

    private void FillBottleneck(int count)
    {
        for (var i = 0; i < count; i++) AddArmy(6, 3).MovesRemaining = 0;
    }

    private Army AddArmy(int x, int y)
    {
        var army = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[x, y]);
        army.Strength = 3;
        return army;
    }

    private static RallyModule CreateModule() => new RallyModule(
        TestUtilities.CreateArmyController(), new CorridorRoute(), GarrisonPolicy.None,
        TestUtilities.CreateLogFactory().CreateLogger());

    private sealed class CorridorRoute : IPathingStrategy
    {
        public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target,
            out IList<Tile> fastestRoute, out float distance, bool ignoreClan = false)
        {
            fastestRoute = null;
            distance = float.PositiveInfinity;
            if (armies[0].Tile != map[8, 3]) return;
            if (target == map[4, 3])
                fastestRoute = new[] { map[8, 3], map[7, 3], map[6, 3], map[5, 3], target };
            else if (target == map[7, 4])
                fastestRoute = new[] { map[8, 3], target };
            if (fastestRoute != null) distance = fastestRoute.Count - 1;
        }
    }
}
