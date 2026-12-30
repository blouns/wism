using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.InfluenceMaps;
using Wism.Client.AI.Services;
using Wism.Client.AI.Strategic;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class RallyBatchArrivalTests
{
    private Player player;
    private string priorDirectory;
    private ArmyController armies;

    [SetUp]
    public void SetUp()
    {
        priorDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var map = new Tile[24, 12];
        for (var x = 0; x < 24; x++)
        for (var y = 0; y < 12; y++)
            map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds["Road"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        player = Game.Current.Players[0];
        armies = TestUtilities.CreateArmyController();
    }

    [TearDown]
    public void TearDown() => Environment.CurrentDirectory = priorDirectory;

    [Test]
    public void AdjacentArrivalReservesReceiverAndKeepsUnrelatedOrders() => CheckReservation(13, true);

    [Test]
    public void DistantTravelDoesNotReserveReceiver() => CheckReservation(11, false);

    private void CheckReservation(int receiverX, bool reserve)
    {
        var recruit = Add(14, 5);
        var receiver = Add(receiverX, 5); Add(receiverX, 5);
        var unrelated = Add(20, 10);
        var controller = Controller(receiverX, 1, unrelated);
        var moves = controller.ExecuteTurnAndReturnCommands(World.Current).OfType<MoveOnceCommand>().ToArray();
        Assert.That(moves.Any(m => m.Armies.Contains(recruit)), Is.True);
        Assert.That(moves.Any(m => m.Armies.Contains(unrelated)), Is.True, "Keep independent work in the same batch.");
        Assert.That(moves.Any(m => m.Armies.Contains(receiver)), Is.EqualTo(!reserve),
            "Do not issue pre-arrival departure orders for an immediate receiver; distant travel must not freeze it.");
    }

    [Test]
    public void HigherPriorityReceiverOrderDoesNotLeaveAnIncomingRallyBehind()
    {
        var recruit = Add(14, 5);
        var receiver = Add(13, 5); Add(13, 5);
        var moves = Controller(13, 9).ExecuteTurnAndReturnCommands(World.Current).OfType<MoveOnceCommand>().ToArray();
        Assert.That(moves.Any(m => m.Armies.Contains(receiver)), Is.True);
        Assert.That(moves.Any(m => m.Armies.Contains(recruit)), Is.False,
            "The higher-priority recipient departure wins; do not chase its already committed old position.");
    }

    [Test]
    public void ExecutedArrivalIsReplannedAsACombinedGroup()
    {
        var recruit = Add(14, 5);
        var first = Add(13, 5); var second = Add(13, 5);
        var controller = Controller(13, 1);
        foreach (var command in controller.ExecuteTurnAndReturnCommands(World.Current))
        {
            var result = command.Execute();
            for (var i = 0; result == ActionState.InProgress && i < 32; i++) result = command.Execute();
            Assert.That(result, Is.EqualTo(ActionState.Succeeded));
        }
        Assert.That(new[] { recruit.Tile, first.Tile, second.Tile }.Distinct().Count(), Is.EqualTo(1));
        var next = controller.ExecuteTurnAndReturnCommands(World.Current).OfType<MoveOnceCommand>().ToArray();
        Assert.That(next, Has.Length.EqualTo(1));
        Assert.That(next[0].Armies, Is.EquivalentTo(new[] { recruit, first, second }),
            "The next real planning call must see the completed merge, with no fixture movement reset.");
    }

    [TestCase(false, false, false)]
    [TestCase(true, false, true)]
    [TestCase(false, true, true)]
    [TestCase(false, false, true, true)]
    public void RallyReconsidersAReceiverWithoutRetracingAnExhaustedApproach(
        bool receiverLeft, bool immediateMerge, bool allowReturn, bool fill = false)
    {
        var map = World.Current.Map;
        for (var x = 0; x < 24; x++)
        for (var y = 0; y < 12; y++)
            if (y != 5) map[x, y].Terrain = MapBuilder.TerrainKinds["Hill"];
        map[9, 5].Terrain = MapBuilder.TerrainKinds["Tower"];
        var traveler = Add(14, 5);
        traveler.MovesRemaining = 5;
        var hosts = Enumerable.Range(0, 3).Select(_ => Add(6, 5)).ToList();
        var alternative = new[] { Add(21, 5), Add(21, 5) };
        foreach (var host in hosts.Concat(alternative)) host.MovesRemaining = 0;
        var rally = new RallyModule(armies, Game.Current.PathingStrategy, GarrisonPolicy.None,
            TestUtilities.CreateLogFactory().CreateLogger());
        var controller = new AiController(new OrderedBids(), new List<ITacticalModule> { rally },
            new List<ITurnModule>(), null, new NoOpSpatialAdvisor());
        var initial = controller.ExecuteTurnAndReturnCommands(World.Current);
        Assert.That(initial.OfType<MoveOnceCommand>().Single().X, Is.EqualTo(6));
        ExecuteTravel(initial);
        Assert.That((traveler.X, traveler.Y, traveler.MovesRemaining), Is.EqualTo((10, 5, 1)));
        if (fill)
            for (var i = hosts.Count; i < Army.MaxArmies; i++) Add(6, 5).MovesRemaining = 0;
        if (receiverLeft) foreach (var host in hosts) host.Kill();
        if (immediateMerge) for (var i = 0; i < 2; i++) Add(11, 5).MovesRemaining = 0;
        var next = controller.ExecuteTurnAndReturnCommands(World.Current).OfType<MoveOnceCommand>().ToArray();
        Assert.That(next.Length, Is.EqualTo(allowReturn ? 1 : 0));
        if (allowReturn)
        {
            Assert.That(next.Single().X, Is.EqualTo(immediateMerge ? 11 : 21));
            return;
        }
        player.Turn++;
        traveler.MovesRemaining = traveler.Moves;
        ExecuteTravel(controller.ExecuteTurnAndReturnCommands(World.Current));
        Assert.That(traveler.Tile, Is.SameAs(hosts[0].Tile));
    }

    private static void ExecuteTravel(IEnumerable<ICommandAction> commands)
    {
        foreach (var command in commands)
        {
            var result = command.Execute();
            for (var i = 0; result == ActionState.InProgress && i < 32; i++)
                result = command.Execute();
            Assert.That(result == ActionState.Succeeded ||
                (command is MoveOnceCommand && result == ActionState.Failed), Is.True);
        }
    }

    [TestCase(18, 4, false, false, true)]
    [TestCase(18, 4, true, false, false)]
    [TestCase(18, 4, false, true, false)]
    [TestCase(18, 1, false, false, false)]
    [TestCase(6, 4, false, false, false)]
    [TestCase(18, 4, false, false, true, 19)]
    [TestCase(18, 4, false, false, false, 19, true)]
    public void DefendedTownNeedsAReadySecondForceBeforeCommitting(
        int owned, int support, bool exhausted, bool defending, bool attack, int approach = 0, bool blocked = false)
    {
        var map = World.Current.Map;
        player.IsHuman = false;
        player.AiDifficulty = AiDifficultyTier.Knight;
        var rival = Game.Current.Players[1];
        City Place(Player owner, int x, int y)
        {
            string name = "Town" + x + "_" + y;
            var town = City.Create(new CityInfo { ShortName = name, DisplayName = name,
                Income = 20, Defense = 0, ProductionInfos = Array.Empty<ProductionInfo>() });
            World.Current.AddCity(town, map[x, y]);
            owner.ClaimCity(town);
            town.Defense = 0;
            return town;
        }
        for (var i = 0; i < owned; i++) Place(player, (i % 6) * 2, 1 + (i / 6) * 2);
        var objective = Place(rival, 15, 5);
        var remote = Place(rival, 21, 9);
        var infantry = ArmyInfo.GetArmyInfo("LightInfantry");
        for (int i = 0; i < 4; i++)
        {
            rival.ConscriptArmy(infantry, objective.Tile).Strength = 3;
            rival.ConscriptArmy(infantry, remote.Tile).Strength = 3;
            Add(14, 5).Strength = 3;
        }
        for (int i = 0; i < support; i++)
        {
            var unit = approach == 0 ? Add(15, 6) : Add(approach, 5);
            unit.Strength = 3;
            if (exhausted) unit.MovesRemaining = 1;
            if (defending) unit.Defend();
        }
        if (blocked)
            for (int y = 0; y < 12; y++) map[18, y].Terrain = MapBuilder.TerrainKinds["Water"];
        var force = map[14, 5].GetAllArmies().ToList();
        Assert.That(new CombatEstimator().EstimateAttack(force, objective.Tile).WinProbability,
            Is.EqualTo(.5).Within(.001));
        var capture = new CaptureModule(armies, TestUtilities.CreateLogFactory().CreateLogger());
        var controller = new AiController(new OrderedBids(), new List<ITacticalModule> { capture },
            new List<ITurnModule>(), null, new NoOpSpatialAdvisor());
        var orders = controller.ExecuteTurnAndReturnCommands(World.Current);
        if (approach != 0)
        {
            Assert.That(orders.OfType<AttackOnceCommand>(), Is.Empty);
            if (blocked)
            {
                Assert.That(orders.OfType<MoveOnceCommand>(), Is.Empty);
                return;
            }
            var advance = orders.OfType<MoveOnceCommand>().Single();
            Assert.That(advance.Armies.All(a => a.X == approach), Is.True);
            ExecuteTravel(orders);
            Assert.That(objective.GetTiles().Any(t => t.IsNeighbor(advance.Armies[0].Tile)), Is.True);
            orders = controller.ExecuteTurnAndReturnCommands(World.Current);
        }
        var attacks = orders.OfType<AttackOnceCommand>().ToList();
        Assert.That(attacks.Count, Is.EqualTo(attack ? 1 : 0));
        if (!attack) return;
        var wave = attacks.Single();
        Assert.That(wave.Armies.Count, Is.EqualTo(4));
        Assert.That(map[wave.X, wave.Y].City, Is.SameAs(objective));
        Assert.That(map[wave.X, wave.Y].CanAttackHere(wave.Armies), Is.True);
        Assert.That(orders.OfType<CompleteBattleCommand>().Count(), Is.EqualTo(1));
    }

    private Army Add(int x, int y) => player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[x, y]);

    private AiController Controller(int receiverX, double receiverPriority, Army unrelated = null)
    {
        var modules = new List<ITacticalModule> {
            new RallyModule(armies, Game.Current.PathingStrategy, GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger()),
            new ReceiverOrder(armies, () => World.Current.Map[receiverX, 5].GetAllArmies().Where(a => a.Player == player).ToList(), receiverX - 1, 5, receiverPriority)
        };
        if (unrelated != null)
            modules.Add(new ReceiverOrder(armies, () => new List<Army> { unrelated }, 20, 11, 2));
        return new AiController(new OrderedBids(), modules, new List<ITurnModule>(), null, new NoOpSpatialAdvisor());
    }

    private sealed class OrderedBids : IStrategicModule, IAcceptedBidProvider
    {
        private List<IBid> accepted;
        public void UpdateGoals(World world) { }
        public void AllocateAssets(IEnumerable<IBid> bids) => accepted = bids.OrderByDescending(b => b.Utility).ToList();
        public IEnumerable<IBid> GetAcceptedBids() => accepted;
    }

    private sealed class ReceiverOrder : ITacticalModule
    {
        private readonly ArmyController controller;
        private readonly Func<List<Army>> group;
        private readonly int x, y;
        private readonly double utility;
        public ReceiverOrder(ArmyController controller, Func<List<Army>> group, int x, int y, double utility)
        { this.controller = controller; this.group = group; this.x = x; this.y = y; this.utility = utility; }
        public IEnumerable<IBid> GenerateBids(World world)
        {
            var members = group();
            if (members.Count > 0) yield return new StrategicBid(members, this, utility, "Capture", targetX: x, targetY: y);
        }
        public IEnumerable<ICommandAction> GenerateCommands(List<Army> members, World world) => new ICommandAction[] {
            new SelectArmyCommand(controller, members), new MoveOnceCommand(controller, members, x, y), new DeselectArmyCommand(controller, members)
        };
    }
}
