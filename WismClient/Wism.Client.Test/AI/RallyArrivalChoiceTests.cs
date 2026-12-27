using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

// Constructed mechanism diagnostic. This alone is not campaign improvement.
[TestFixture, NonParallelizable]
public class RallyArrivalChoiceTests
{
    private Player player;
    private string previousDirectory;

    [SetUp]
    public void SetUp()
    {
        previousDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var map = new Tile[24, 12];
        for (var x = 0; x < 24; x++)
        for (var y = 0; y < 12; y++)
            map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds["Road"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        player = Game.Current.Players[0];
    }

    [TearDown]
    public void TearDown() => Environment.CurrentDirectory = previousDirectory;

    [Test]
    public void AdjacentUsefulMergeIsNotDisplacedByRemoteLargerStack()
    {
        var recruit = Add(14, 5);
        Add(13, 5); Add(13, 5);
        Add(2, 5); Add(2, 5); Add(2, 5);
        var move = Move(recruit);
        Assert.That((move.X, move.Y), Is.EqualTo((13, 5)),
            "Diagnostic: a reachable adjacent merge should not send this unit twelve tiles away solely for one extra receiver.");
    }

    [Test]
    public void DistantReceiverRemainsAvailableWhenItIsTheOnlyMerge()
    {
        var recruit = Add(14, 5);
        Add(2, 5); Add(2, 5); Add(2, 5);
        var move = Move(recruit);
        Assert.That((move.X, move.Y), Is.EqualTo((2, 5)));
    }

    [Test]
    public void FullNearbyReceiverDoesNotSuppressReachableAlternative()
    {
        var recruit = Add(14, 5);
        for (var i = 0; i < Army.MaxArmies; i++) Add(14, 4);
        Add(2, 5); Add(2, 5); Add(2, 5);
        var move = Move(recruit);
        Assert.That((move.X, move.Y), Is.EqualTo((2, 5)));
    }

    [TestCase(true, false, true, false, false)]
    [TestCase(true, true, true, false, true)]
    [TestCase(false, false, true, false, true)]
    [TestCase(false, true, true, false, true)]
    [TestCase(true, false, false, false, true)]
    [TestCase(true, false, true, true, true)]
    public void RallyDoesNotUndoArrivalAtDefendedCity(bool justArrived, bool friendly,
        bool defended, bool localMerge, bool expectMove)
    {
        var recruit = Add(14, 5);
        if (justArrived) recruit.MovesRemaining -= 3;
        Add(2, 5); Add(2, 5);
        var city = City.Create(new CityInfo { ShortName = "Gate", DisplayName = "Gate",
            Income = 20, Defense = 0, ProductionInfos = Array.Empty<ProductionInfo>() });
        World.Current.AddCity(city, World.Current.Map[15, 5]);
        var owner = friendly ? player : Game.Current.Players[1];
        owner.ClaimCity(city);
        if (defended) owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), city.Tile);
        if (localMerge) Add(13, 5);
        var module = new RallyModule(TestUtilities.CreateArmyController(), Game.Current.PathingStrategy,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        var move = module.GenerateCommands(new List<Army> { recruit }, World.Current)
            .OfType<MoveOnceCommand>().SingleOrDefault();
        Assert.That(move != null, Is.EqualTo(expectMove));
        if (expectMove) Assert.That(move.X, Is.EqualTo(localMerge ? 13 : 2));
    }

    private Army Add(int x, int y) => player.ConscriptArmy(
        ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[x, y]);

    [Test]
    public void RegroupDoesNotImmediatelySplitFromExhaustedMobileReceiver()
    {
        var recruit = Add(14, 5);
        Add(14, 5).MovesRemaining = 0;
        Add(14, 5).MovesRemaining = 0;
        for (var i = 0; i < 4; i++) Add(2, 5);
        var module = new RallyModule(TestUtilities.CreateArmyController(), Game.Current.PathingStrategy,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        Assert.That(module.GenerateCommands(new List<Army> { recruit }, World.Current), Is.Empty,
            "Other specialists may act; regrouping alone must not tear this newly useful group apart.");
    }

    [Test]
    public void FullyReadyGroupCanStillRegroupAtLargerReceiver()
    {
        var ready = new List<Army> { Add(14, 5), Add(14, 5), Add(14, 5) };
        for (var i = 0; i < 4; i++) Add(2, 5);
        var module = new RallyModule(TestUtilities.CreateArmyController(), Game.Current.PathingStrategy,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        var move = module.GenerateCommands(ready, World.Current).OfType<MoveOnceCommand>().Single();
        Assert.That((move.X, move.Y), Is.EqualTo((2, 5)));
        Assert.That(move.Armies, Is.EquivalentTo(ready));
    }

    [Test]
    public void DeliberateSubsetOfReadyGroupIsNotMistakenForExhaustion()
    {
        var mover = Add(14, 5);
        Add(14, 5); Add(14, 5);
        for (var i = 0; i < 4; i++) Add(2, 5);
        Assert.That(Move(mover).X, Is.EqualTo(2));
    }

    [Test]
    public void ExecutedAdjacentMergeSurvivesRegeneratedRallyBids()
    {
        var recruit = Add(14, 5);
        Add(13, 5).MovesRemaining = 0;
        Add(13, 5).MovesRemaining = 0;
        for (var i = 0; i < 3; i++) Add(2, 5);
        var module = new RallyModule(TestUtilities.CreateArmyController(), Game.Current.PathingStrategy,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        var commands = module.GenerateCommands(new List<Army> { recruit }, World.Current).ToArray();
        Assert.That(commands.OfType<MoveOnceCommand>().Single().X, Is.EqualTo(13));
        foreach (var command in commands)
        {
            var result = command.Execute();
            for (var attempt = 0; result == ActionState.InProgress && attempt < 32; attempt++)
                result = command.Execute();
            Assert.That(result, Is.EqualTo(ActionState.Succeeded));
        }
        Assert.That(recruit.Tile, Is.SameAs(World.Current.Map[13, 5]));
        Assert.That(recruit.MovesRemaining, Is.GreaterThan(0));
        Assert.That(module.GenerateBids(World.Current).Any(bid => bid.Armies.Contains(recruit)), Is.False,
            "Use the same real module after the executed merge; do not exhaust the recruit by fixture mutation.");
    }

    private MoveOnceCommand Move(Army recruit) => new RallyModule(
        TestUtilities.CreateArmyController(), Game.Current.PathingStrategy,
        GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger())
        .GenerateCommands(new List<Army> { recruit }, World.Current)
        .OfType<MoveOnceCommand>().Single();
}
