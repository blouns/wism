using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Tactical;
using Wism.Client.Common;
using Wism.Client.Core;
using Wism.Client.Controllers;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class RallyDecisionSnapshotTests
{
    [Test]
    public void EligibilityIsBoundedPerDecisionAndRefreshesAfterWorldChanges()
    {
        var cp = TestUtilities.CreateControllerProvider();
        TestUtilities.NewGame(cp, TestUtilities.DefaultTestWorld);
        TestUtilities.StartTurn(cp);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(p => p != player);
        foreach (var a in Game.Current.Players.SelectMany(p => p.GetArmies()).ToArray()) a.Kill();
        foreach (var tile in World.Current.Map) tile.Terrain = MapBuilder.TerrainKinds["Grass"];
        var home = player.Capitol.Tile;
        var guard = player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), home);
        var threat = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[10, 4]);
        var field = new List<Army>();
        foreach (var x in new[] { 6, 8, 10, 12, 14 })
            field.Add(player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[x, 8]));
        player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[14, 8]);
        var pathing = new CountingPathing(Game.Current.PathingStrategy, enemy);
        Game.Current.PathingStrategy = pathing;
        var policy = new GarrisonPolicy();
        Assert.That(policy.GetMobileArmies(new List<Army> { guard }), Is.Empty);
        var oneLookup = pathing.EnemyRouteCalls;
        Assert.That(oneLookup, Is.GreaterThan(0), "The control must exercise actual enemy reach queries.");
        pathing.EnemyRouteCalls = 0;
        var module = new RallyModule(cp.ArmyController, pathing, policy, TestUtilities.CreateLogFactory().CreateLogger());
        var first = module.GenerateBids(World.Current).Cast<StrategicBid>().ToList();
        var decisionLookups = pathing.EnemyRouteCalls;
        Assert.That(first, Is.Not.Empty);
        Assert.That(first.Any(b => b.Armies.Contains(guard)), Is.False);
        var signature = Snapshot("initial", first);
        first[0].Armies.Clear();
        Assert.That(Snapshot("repeat", module.GenerateBids(World.Current).Cast<StrategicBid>()), Is.EqualTo(signature),
            "Caller mutations must not contaminate the next decision.");
        var recruit = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[6, 8]);
        Assert.That(Snapshot("production", module.GenerateBids(World.Current).Cast<StrategicBid>()), Is.Not.EqualTo(signature));
        var mover = field[1];
        Assert.That(TestUtilities.Select(cp, new List<Army> { mover }), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.MoveUntilDone(cp.CommandController, cp.ArmyController,
            new List<Army> { mover }, 8, 9), Is.EqualTo(ActionState.Succeeded));
        Snapshot("movement", module.GenerateBids(World.Current).Cast<StrategicBid>());
        recruit.Kill();
        threat.Kill();
        var afterLoss = module.GenerateBids(World.Current).Cast<StrategicBid>().ToList();
        Assert.That(afterLoss.Any(b => b.Armies.Contains(guard)), Is.True,
            "Removing the threat must release the capital guard on the next decision.");
        Snapshot("casualties", afterLoss);
        TestContext.Progress.WriteLine($"RALLY_LOOKUPS single={oneLookup} decision={decisionLookups}");
        Assert.That(decisionLookups, Is.LessThanOrEqualTo(2 * oneLookup),
            "Receiving force eligibility must be calculated once per decision, not once per moving stack.");
    }

    private static string Snapshot(string phase, IEnumerable<StrategicBid> bids)
    {
        var value = JsonConvert.SerializeObject(bids.Select(b => new {
            armies = b.Armies.Select(a => a.Id).ToArray(), b.Utility, b.TargetX, b.TargetY
        }).ToArray());
        TestContext.Progress.WriteLine("RALLY_SNAPSHOT " + phase + " " + value);
        return value;
    }

    private sealed class CountingPathing : IPathingStrategy
    {
        private readonly IPathingStrategy inner;
        private readonly Player enemy;
        public int EnemyRouteCalls;
        public CountingPathing(IPathingStrategy inner, Player enemy) { this.inner = inner; this.enemy = enemy; }
        public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target, out IList<Tile> path,
            out float distance, bool ignoreClan = false)
        {
            if (armies[0].Player == enemy) EnemyRouteCalls++;
            inner.FindShortestRoute(map, armies, target, out path, out distance, ignoreClan);
        }
    }
}
