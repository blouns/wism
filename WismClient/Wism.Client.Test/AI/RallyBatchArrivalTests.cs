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
