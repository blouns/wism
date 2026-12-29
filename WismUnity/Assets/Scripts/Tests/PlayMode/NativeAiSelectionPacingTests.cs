using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Assets.Scripts.Managers;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

// AI selection pacing. Real queued AI-shaped commands (Select, MoveOnce, Deselect; Select,
// PrepareForBattle, AttackOnce, CompleteBattle, Deselect) run through the scene's own
// processors. The driver is paused and UnityManager.FixedUpdate is called directly, so a
// "tick" is one native FixedUpdate call: no private timer field is read. This proves tick
// counts and ordering only; it does not measure scheduled animation duration or exercise the
// human LateUpdate path. Baseline-compatible: only APIs present before the change.
// Baseline symptoms: UnobservedMoveSpendsTwoTicks and SharedAllowanceBoundsBookkeeping.
public sealed partial class ArmyUiInputTests
{
    [UnityTest] public IEnumerator AiMarch_HiddenRouteKeepsArrivalTick() => CheckMarch(false, false, false);
    [UnityTest] public IEnumerator AiMarch_ObserveEachStep() => CheckMarch(false, true, false);
    [UnityTest] public IEnumerator AiMarch_CombatVisibleKeepsTicks() => CheckMarch(false, false, true);
    [UnityTest] public IEnumerator AiMarch_HumanKeepsTicks() => CheckMarch(true, false, false);
    [UnityTest] public IEnumerator AiMarch_HiddenStopsOnFailure() => CheckMarch(false, false, false, exhaust: true);
    [UnityTest] public IEnumerator AiMarch_ObservationResumesMidRoute() => CheckMarch(false, false, false, follow: true);

    private IEnumerator CheckMarch(bool human, bool observe, bool showCombat, bool exhaust = false, bool follow = false)
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe, human, queue: false);
        var combat = unity.ShowAiCombat;
        try
        {
            unity.ShowAiCombat = showCombat;
            var map = World.Current.Map;
            var info = ArmyInfo.GetArmyInfo("LightInfantry");
            var route = map.Cast<Tile>().Where(t => t.X + 6 < map.GetLength(0))
                .Select(t => Enumerable.Range(0, 7).Select(i => map[t.X + i, t.Y]).ToList())
                .First(path => path.All(t => !t.HasCity() && !t.HasArmies() && t.Location == null &&
                    t.CanTraverseHere(run.Player.Clan, info)));
            var army = run.Player.ConscriptArmy(info, route[0]);
            var group = new List<Army> { army };
            var costs = route.Skip(1).Select(t => Game.Current.MovementCoordinator.GetMovementCost(group, army, t)).ToArray();
            Assert.That(costs, Is.All.GreaterThan(0));
            int initial = exhaust ? costs[0] : costs.Sum() + 2;
            army.MovesRemaining = initial;
            var random = JObject.FromObject(Game.Current.Snapshot())["Random"];
            var controller = manager.ControllerProvider.ArmyController;
            var queue = manager.ControllerProvider.CommandController;
            var select = new SelectArmyCommand(controller, group);
            var move = new MoveOnceCommand(controller, group, route[6].X, route[6].Y) { Path = route.ToList() };
            var deselect = new DeselectArmyCommand(controller, group);
            queue.AddCommand(select);
            queue.AddCommand(move);
            queue.AddCommand(deselect);

            if (human || observe)
            {
                unity.FixedUpdate();
                Assert.That(army.Tile, Is.SameAs(route[0]));
                Assert.That(move.Result, Is.EqualTo(ActionState.NotStarted));
            }
            unity.FixedUpdate();
            Assert.That(select.Result, Is.EqualTo(ActionState.Succeeded));
            if (exhaust)
            {
                Assert.That(army.Tile, Is.SameAs(route[1]));
                Assert.That(move.Result, Is.EqualTo(ActionState.Failed));
                Assert.That(army.MovesRemaining, Is.Zero);
                Assert.That(unity.LastCommandId, Is.GreaterThanOrEqualTo(move.Id));
                Assert.That(JToken.DeepEquals(JObject.FromObject(Game.Current.Snapshot())["Random"], random), Is.True);
                yield break;
            }

            int index = human || observe || showCombat ? 1 : 4;
            Assert.That(army.Tile, Is.SameAs(route[index]), "Unexpected steps per tick.");
            Assert.That(army.MovesRemaining, Is.EqualTo(initial - costs.Take(index).Sum()));
            Assert.That(move.Result, Is.EqualTo(ActionState.InProgress));
            if (follow) unity.ObserveAiMovement = true;
            while (index < 6)
            {
                unity.FixedUpdate();
                index = human || observe || showCombat || follow ? index + 1 : 6;
                Assert.That(army.Tile, Is.SameAs(route[index]));
                Assert.That(move.Result, Is.EqualTo(ActionState.InProgress));
                Assert.That(deselect.Result, Is.EqualTo(ActionState.NotStarted));
                Assert.That(unity.LastCommandId, Is.EqualTo(select.Id));
            }
            Assert.That(army.MovesRemaining, Is.EqualTo(2));
            unity.FixedUpdate();
            Assert.That(move.Result, Is.EqualTo(ActionState.Succeeded));
            if (human || observe || follow) unity.FixedUpdate();
            Assert.That(deselect.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(unity.LastCommandId, Is.EqualTo(deselect.Id));
            Assert.That(army.MovesRemaining, Is.EqualTo(2));
            Assert.That(JToken.DeepEquals(JObject.FromObject(Game.Current.Snapshot())["Random"], random), Is.True);
        }
        finally { unity.ShowAiCombat = combat; RestorePacing(run); }
    }

    [UnityTest]
    public IEnumerator AiProduction_HiddenCatchUpRespectsFrameBudget()
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe: false, human: false, queue: false);
        var combat = unity.ShowAiCombat;
        var priorStep = Time.fixedDeltaTime;
        var priorStandard = manager.StandardTime;
        try
        {
            // The shared fixture sets the standard interval to zero for manual stepping.
            manager.StandardTime = 0.25f;
            unity.ShowAiCombat = false;
            unity.SetTime(manager.StandardTime);
            Assert.That(Time.fixedDeltaTime, Is.EqualTo(0.05f).Within(0.001f));
            var city = CreateUiRoutingCity("CatchUpSource", "LightInfantry");
            run.Player.Gold = 0;
            var orders = Enumerable.Range(0, 9).Select(i => QueueProductionStart(city)).ToArray();
            unity.enabled = true;
            unity.FixedUpdate();
            Assert.That(unity.LastCommandId, Is.EqualTo(orders[7].Id));
            run.Player.Gold = 4;
            unity.FixedUpdate();
            Assert.That(orders[8].Result, Is.EqualTo(ActionState.NotStarted));
            Assert.That(run.Player.Gold, Is.EqualTo(4));

            unity.enabled = false;
            yield return null;
            unity.enabled = true;
            unity.FixedUpdate();
            Assert.That(orders[8].Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(run.Player.Gold, Is.Zero);
        }
        finally
        {
            unity.enabled = false;
            unity.ShowAiCombat = combat;
            RestorePacing(run);
            manager.StandardTime = priorStandard;
            unity.SetTime(priorStep);
        }
    }

    [UnityTest]
    public IEnumerator AiProduction_BoundsFailuresAndRechecksGold()
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe: false, human: false, queue: false);
        var combat = unity.ShowAiCombat;
        try
        {
            unity.ShowAiCombat = false;
            var city = CreateUiRoutingCity("PacingSource", "LightInfantry");
            run.Player.Gold = 0;
            var orders = Enumerable.Range(0, 10).Select(i => QueueProductionStart(city)).ToArray();
            unity.FixedUpdate();
            Assert.That(orders.Take(8).Select(x => x.Result), Is.All.EqualTo(ActionState.Failed));
            Assert.That(unity.LastCommandId, Is.EqualTo(orders[7].Id));
            Assert.That(orders.Skip(8).Select(x => x.Result), Is.All.EqualTo(ActionState.NotStarted));
            Assert.That(city.Barracks.ArmyInTraining, Is.Null);
            run.Player.Gold = 4;
            unity.FixedUpdate();
            Assert.That(orders[8].Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(city.Barracks.ArmyInTraining, Is.Not.Null);
            Assert.That(run.Player.Gold, Is.Zero);
            Assert.That(orders[9].Result, Is.EqualTo(ActionState.NotStarted));
            unity.FixedUpdate();
            Assert.That(orders[9].Result, Is.EqualTo(ActionState.Failed));
            Assert.That(city.Barracks.GetProductionNumber("LightInfantry"), Is.EqualTo(1));
        }
        finally { unity.ShowAiCombat = combat; RestorePacing(run); }
    }

    [UnityTest] public IEnumerator AiProduction_NoGoldStillStartsFreeUnit() => CheckMixedStarts(0);
    [UnityTest] public IEnumerator AiProduction_LaterAffordableDeliverySucceeds() => CheckMixedStarts(2);

    private IEnumerator CheckMixedStarts(int price)
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe: false, human: false, queue: false);
        var combat = unity.ShowAiCombat;
        try
        {
            unity.ShowAiCombat = false;
            var costly = CreateUiRoutingCity("PacingCostly", "LightInfantry");
            var cheap = CreateUiRoutingCity("PacingCheap", "LightInfantry");
            cheap.Barracks.GetProductionKinds().Single().Upkeep = price;
            run.Player.Gold = price;
            var first = QueueProductionStart(costly);
            var second = QueueProductionStart(cheap, costly);
            var last = QueueProductionStart(costly);
            var rng = JObject.FromObject(Game.Current.Snapshot())["Random"];
            unity.FixedUpdate();
            Assert.That(first.Result, Is.EqualTo(ActionState.Failed));
            Assert.That(second.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(last.Result, Is.EqualTo(ActionState.NotStarted));
            Assert.That(unity.LastCommandId, Is.EqualTo(second.Id));
            Assert.That(costly.Barracks.ArmyInTraining, Is.Null);
            Assert.That(cheap.Barracks.ArmyInTraining.DestinationCity, Is.SameAs(costly));
            Assert.That(run.Player.Gold, Is.Zero);
            unity.FixedUpdate();
            Assert.That(last.Result, Is.EqualTo(ActionState.Failed));
            Assert.That(JToken.DeepEquals(JObject.FromObject(Game.Current.Snapshot())["Random"], rng), Is.True);
        }
        finally { unity.ShowAiCombat = combat; RestorePacing(run); }
    }

    [UnityTest] public IEnumerator AiProduction_WatchedStartsStaySeparate() => CheckIndividualStarts(false, true, false);
    [UnityTest] public IEnumerator AiProduction_CombatVisibleKeepsTicks() => CheckIndividualStarts(false, false, true);
    [UnityTest] public IEnumerator AiProduction_HumanKeepsTicks() => CheckIndividualStarts(true, false, false);

    private IEnumerator CheckIndividualStarts(bool human, bool observe, bool showCombat)
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe, human, queue: false);
        var combat = unity.ShowAiCombat;
        try
        {
            unity.ShowAiCombat = showCombat;
            var city = CreateUiRoutingCity("PacingControl", "LightInfantry");
            run.Player.Gold = 0;
            var first = QueueProductionStart(city);
            var second = QueueProductionStart(city);
            unity.FixedUpdate();
            Assert.That(first.Result, Is.EqualTo(ActionState.Failed));
            Assert.That(second.Result, Is.EqualTo(ActionState.NotStarted));
            unity.FixedUpdate();
            Assert.That(second.Result, Is.EqualTo(ActionState.Failed));
        }
        finally { unity.ShowAiCombat = combat; RestorePacing(run); }
    }

    private Wism.Client.Commands.Cities.StartProductionCommand QueueProductionStart(
        City source, City destination = null)
    {
        var order = new Wism.Client.Commands.Cities.StartProductionCommand(manager.ControllerProvider.CityController,
            source, ArmyInfo.GetArmyInfo("LightInfantry"), destination);
        manager.ControllerProvider.CommandController.AddCommand(order);
        return order;
    }

    [UnityTest]
    public IEnumerator AiPacing_UnobservedMoveSpendsTwoTicks()
        => RunAiMovePacing(observe: false, human: false, expectedTicks: 2);

    // Controls: these hold before and after the change.
    [UnityTest]
    public IEnumerator AiPacing_ObservedMoveKeepsFourTicks()
        => RunAiMovePacing(observe: true, human: false, expectedTicks: 4);

    [UnityTest]
    public IEnumerator AiPacing_HumanQueueKeepsOneCommandPerTick()
        => RunAiMovePacing(observe: true, human: true, expectedTicks: 4);

    [UnityTest]
    public IEnumerator AiPacing_ObservedSelectionStaysThroughTheMove()
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe: true, human: false);
        try
        {
            unity.FixedUpdate();
            Assert.That(run.Select.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(run.Move.Result, Is.EqualTo(ActionState.NotStarted), "The observed select keeps its own tick.");
            Assert.That(run.Army.Tile, Is.SameAs(run.Origin));
            Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { run.Army }), "The selection is drawn before the move.");
            yield return null;
            unity.FixedUpdate();
            AssertMoveArrivalPending(run);
            var movesAfterStep = run.Army.MovesRemaining;
            Assert.That(run.Deselect.Result, Is.EqualTo(ActionState.NotStarted), "Observed deselect keeps its own tick.");
            Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { run.Army }), "Selected at the destination.");
            // Draw the destination as the scene's ArmyManager does; the followed camera targets the moved army.
            var armies = unity.GetComponent<ArmyManager>();
            Assert.That(armies, Is.Not.Null, "Fixture: ArmyManager draws beside UnityManager.");
            armies.DrawArmyGameObjects();
            yield return null;
            var follow = Camera.main.GetComponent<CameraFollow>();
            var destination = unity.WorldTilemap.ConvertGameToUnityVector(run.Target.X, run.Target.Y);
            Assert.That(follow.target, Is.Not.Null, "The observed camera follows the moved army.");
            Assert.That(Vector2.Distance(follow.target.position, destination), Is.LessThan(0.75f),
                "The camera target is at the destination before the deselect tick.");
            Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { run.Army }));
            unity.FixedUpdate();
            Assert.That(run.Move.Result, Is.EqualTo(ActionState.Succeeded), "The third tick acknowledges arrival.");
            Assert.That(unity.LastCommandId, Is.EqualTo(run.Move.Id));
            Assert.That(run.Army.MovesRemaining, Is.EqualTo(movesAfterStep), "Acknowledging arrival spends no moves.");
            Assert.That(run.Deselect.Result, Is.EqualTo(ActionState.NotStarted));
            Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { run.Army }));
            yield return null;
            unity.FixedUpdate();
            Assert.That(run.Deselect.Result, Is.EqualTo(ActionState.Succeeded), "Deselect keeps its own fourth tick.");
            AssertMoveEffects(run);
        }
        finally { RestorePacing(run); }
    }

    [UnityTest]
    public IEnumerator AiPacing_ManualStepRunsOneCommandPerCall()
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe: false, human: false);
        try
        {
            var doTasks = typeof(UnityManager).GetMethod("DoTasks", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(doTasks, Is.Not.Null, "Fixture: the manual step drives UnityManager.DoTasks.");
            doTasks.Invoke(unity, null);
            Assert.That(unity.LastCommandId, Is.EqualTo(run.Select.Id));
            Assert.That(run.Select.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(run.Move.Result, Is.EqualTo(ActionState.NotStarted));
            Assert.That(run.Army.Tile, Is.SameAs(run.Origin));
            yield return null;
            doTasks.Invoke(unity, null);
            AssertMoveArrivalPending(run);
            var movesAfterStep = run.Army.MovesRemaining;
            yield return null;
            doTasks.Invoke(unity, null);
            Assert.That(unity.LastCommandId, Is.EqualTo(run.Move.Id), "Only the pending move completes.");
            Assert.That(run.Move.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(run.Army.MovesRemaining, Is.EqualTo(movesAfterStep));
            Assert.That(run.Deselect.Result, Is.EqualTo(ActionState.NotStarted));
            Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { run.Army }));
            yield return null;
            doTasks.Invoke(unity, null);
            Assert.That(unity.LastCommandId, Is.EqualTo(run.Deselect.Id));
            Assert.That(run.Deselect.Result, Is.EqualTo(ActionState.Succeeded));
            yield return null;
            AssertMoveEffects(run);
        }
        finally { RestorePacing(run); }
    }

    // Observed AI combat against a clan enemy (not neutral, whose war panel is suppressed).
    [UnityTest]
    public IEnumerator AiPacing_ObservedEnemyCombatKeepsEveryBattleTick()
        => RunAiCombatPacing(observe: true, showAiCombat: true, humanDefender: false);

    // Modal control: unobserved, but a human defender's battle is still presented and holds
    // every later command while it is in progress.
    [UnityTest]
    public IEnumerator AiPacing_PresentedBattleHoldsLaterCommands()
        => RunAiCombatPacing(observe: false, showAiCombat: false, humanDefender: true);

    [UnityTest]
    public IEnumerator AiPacing_FailedBookkeepingStopsTheTick()
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe: false, human: false, queue: false);
        try
        {
            var armyController = manager.ControllerProvider.ArmyController;
            var commands = manager.ControllerProvider.CommandController;
            // A selection spanning two tiles is rejected by SelectArmyCommand (Failed).
            var other = run.Player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), run.Target);
            var bad = new SelectArmyCommand(armyController, new List<Army> { run.Army, other });
            var good = new SelectArmyCommand(armyController, new List<Army> { run.Army });
            var release = new DeselectArmyCommand(armyController, new List<Army> { run.Army });
            commands.AddCommand(bad);
            commands.AddCommand(good);
            commands.AddCommand(release);
            unity.FixedUpdate();
            Assert.That(bad.Result, Is.EqualTo(ActionState.Failed), "Fixture: the split selection fails.");
            Assert.That(unity.LastCommandId, Is.EqualTo(bad.Id));
            Assert.That(good.Result, Is.EqualTo(ActionState.NotStarted), "No second poll in the failing tick.");
            Assert.That(Game.Current.ArmiesSelected(), Is.False);
            yield return null;
            for (int tick = 0; tick < 3 && unity.LastCommandId < release.Id; tick++) { unity.FixedUpdate(); yield return null; }
            Assert.That(good.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(release.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(commands.GetLastCommand().Id, Is.EqualTo(release.Id));
        }
        finally { RestorePacing(run); }
    }

    [UnityTest]
    public IEnumerator AiPacing_SharedAllowanceBoundsBookkeeping()
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe: false, human: false, queue: false);
        try
        {
            var armyController = manager.ControllerProvider.ArmyController;
            var commands = manager.ControllerProvider.CommandController;
            var armies = new List<Army> { run.Army };
            var queued = new List<Command>();
            for (int pair = 0; pair < 3; pair++)
            {
                queued.Add(new SelectArmyCommand(armyController, armies));
                queued.Add(new DeselectArmyCommand(armyController, armies));
            }
            foreach (var command in queued) commands.AddCommand(command);
            int first = queued[0].Id;
            unity.FixedUpdate();
            Assert.That(queued.All(command => command.Result != ActionState.Failed), Is.True);
            Assert.That(unity.LastCommandId, Is.EqualTo(first + 3), "Exactly four bookkeeping commands in one tick.");
            yield return null;
            unity.FixedUpdate();
            Assert.That(unity.LastCommandId, Is.EqualTo(first + 5), "The rest run in the next tick.");
            Assert.That(queued.All(command => command.Result == ActionState.Succeeded), Is.True);
            Assert.That(Game.Current.ArmiesSelected(), Is.False);
        }
        finally { RestorePacing(run); }
    }

    [UnityTest]
    public IEnumerator AiPacing_OpenMenuPausesTheQueue()
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe: false, human: false);
        try
        {
            unity.GameMenu.Open();
            Assert.That(unity.GameMenu.IsOpen, Is.True, "Fixture: the game menu opens during the AI turn.");
            int before = unity.LastCommandId;
            for (int tick = 0; tick < 3; tick++) { unity.FixedUpdate(); yield return null; }
            Assert.That(unity.LastCommandId, Is.EqualTo(before), "An open menu pauses every queued command.");
            Assert.That(run.Select.Result, Is.EqualTo(ActionState.NotStarted));
            unity.GameMenu.Close();
            Assert.That(unity.GameMenu.IsOpen, Is.False);
            input.SetInputMode(InputMode.AITurn);
            for (int tick = 0; tick < 4 && unity.LastCommandId < run.Deselect.Id; tick++) { unity.FixedUpdate(); yield return null; }
            AssertMoveEffects(run);
        }
        finally
        {
            if (unity.GameMenu.IsOpen) unity.GameMenu.Close();
            RestorePacing(run);
        }
    }

    private IEnumerator RunAiCombatPacing(bool observe, bool showAiCombat, bool humanDefender)
    {
        yield return new Assets.Tests.PlayMode.WaitForLastCommand(manager.ControllerProvider);
        var commands = manager.ControllerProvider.CommandController;
        var armyController = manager.ControllerProvider.ArmyController;
        unity.enabled = false;
        input.enabled = false;
        if (Game.Current.ArmiesSelected()) Game.Current.DeselectArmies();
        var attacker = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.Single(player => player != attacker);
        bool wasHuman = attacker.IsHuman, wasEnemyHuman = enemy.IsHuman, wasInteractive = unity.InteractiveUI;
        bool wasShow = unity.ShowAiCombat, wasObserve = unity.ObserveAiMovement;
        var originalStandard = manager.StandardTime;
        var originalWar = manager.WarTime;
        var originalStep = Time.fixedDeltaTime;
        try
        {
            var city = enemy.Capitol;
            Assert.That(city.MusterArmies(), Is.Empty, "Fixture: the enemy capital starts empty.");
            var defender = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), city.Tile);
            Assert.That(defender.Tile, Is.SameAs(city.Tile));
            var info = ArmyInfo.GetArmyInfo("LightInfantry");
            var origin = World.Current.Map.Cast<Tile>().First(tile =>
                Math.Abs(tile.X - city.X) + Math.Abs(tile.Y - city.Y) == 1 &&
                !tile.HasCity() && !tile.HasArmies() && tile.CanTraverseHere(attacker.Clan, info));
            var army = attacker.ConscriptArmy(info, origin);
            army.MovesRemaining = 8;
            var armies = new List<Army> { army };
            attacker.IsHuman = false;
            enemy.IsHuman = humanDefender;
            unity.InteractiveUI = true;
            unity.ShowAiCombat = showAiCombat;
            unity.ObserveAiMovement = observe;
            manager.StandardTime = 0.02f;
            manager.WarTime = 0.1f;
            input.SetInputMode(InputMode.AITurn);

            // The AI attack shape from AiUtilities.GenerateAttackCommands.
            var select = new SelectArmyCommand(armyController, armies);
            var prepare = new PrepareForBattleCommand(armyController, armies, city.X, city.Y);
            var attack = new AttackOnceCommand(armyController, armies, city.X, city.Y);
            var complete = new CompleteBattleCommand(armyController, attack);
            var deselect = new DeselectArmyCommand(armyController, armies);
            var battle = new Command[] { prepare, attack, complete };
            foreach (var command in new Command[] { select, prepare, attack, complete, deselect }) commands.AddCommand(command);
            Assert.That(unity.LastCommandId, Is.EqualTo(select.Id - 1), "Fixture: the queue starts at the select.");

            var watch = System.Diagnostics.Stopwatch.StartNew();
            bool sawPanel = false;
            while (unity.LastCommandId < deselect.Id)
            {
                Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(25), "Native queue did not finish.");
                int before = unity.LastCommandId;
                unity.FixedUpdate();
                sawPanel |= unity.WarPanel.gameObject.activeSelf;
                int completedBattle = battle.Count(command => command.Id > before && command.Id <= unity.LastCommandId);
                Assert.That(completedBattle, Is.LessThanOrEqualTo(1), "Battle commands are never batched into one tick.");
                if (unity.LastCommandId < complete.Id)
                    Assert.That(deselect.Result, Is.EqualTo(ActionState.NotStarted), "Nothing passes an in-progress battle.");
                if (unity.LastCommandId < deselect.Id) yield return null;
            }
            Assert.That(sawPanel, Is.True, "The battle is presented.");
            Assert.That(prepare.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(attack.Result, Is.EqualTo(ActionState.Succeeded).Or.EqualTo(ActionState.Failed));
            Assert.That(complete.Result, Is.EqualTo(attack.Result));
            Assert.That(commands.GetLastCommand().Id, Is.EqualTo(deselect.Id), "No commands were added or reordered.");
        }
        finally
        {
            attacker.IsHuman = wasHuman;
            enemy.IsHuman = wasEnemyHuman;
            unity.InteractiveUI = wasInteractive;
            unity.ShowAiCombat = wasShow;
            unity.ObserveAiMovement = wasObserve;
            manager.StandardTime = originalStandard;
            manager.WarTime = originalWar;
            Time.fixedDeltaTime = originalStep;
            // The driver and input stay disabled until the scene teardown unloads them.
        }
    }

    private sealed class PacingRun
    {
        public Player Player;
        public Army Army;
        public Tile Origin, Target;
        public SelectArmyCommand Select;
        public MoveOnceCommand Move;
        public DeselectArmyCommand Deselect;
        public JToken Random;
        public bool WasHuman, WasInteractive, WasObserve;
    }

    private IEnumerator RunAiMovePacing(bool observe, bool human, int expectedTicks)
    {
        var run = new PacingRun();
        yield return PreparePacing(run, observe, human);
        try
        {
            int ticks = 0;
            int arrivalPendingTicks = 0;
            var movesAfterStep = run.Army.MovesRemaining;
            while (unity.LastCommandId < run.Deselect.Id)
            {
                Assert.That(++ticks, Is.LessThanOrEqualTo(6), "Native queue did not finish.");
                int before = unity.LastCommandId;
                unity.FixedUpdate();
                if (run.Move.Result == ActionState.InProgress)
                {
                    Assert.That(++arrivalPendingTicks, Is.EqualTo(1), "An adjacent move has exactly one pending-arrival tick.");
                    AssertMoveArrivalPending(run);
                    movesAfterStep = run.Army.MovesRemaining;
                }
                else
                {
                    Assert.That(unity.LastCommandId, Is.GreaterThan(before), "Only the pending arrival may leave the queue ID unchanged.");
                    if (run.Move.Result == ActionState.NotStarted)
                        Assert.That(run.Army.Tile, Is.SameAs(run.Origin));
                    else
                    {
                        Assert.That(run.Move.Result, Is.EqualTo(ActionState.Succeeded));
                        Assert.That(run.Army.MovesRemaining, Is.EqualTo(movesAfterStep), "Completion and deselection spend no additional moves.");
                    }
                }
                yield return null;
            }
            // Effects first, so a baseline symptom failure still records the real outcome.
            Assert.That(arrivalPendingTicks, Is.EqualTo(1));
            AssertMoveEffects(run);
            Assert.That(ticks, Is.EqualTo(expectedTicks),
                "Ticks for Select, MoveOnce, Deselect (" + (human ? "human" : observe ? "observed AI" : "unobserved AI") + ").");
        }
        finally { RestorePacing(run); }
    }

    private IEnumerator PreparePacing(PacingRun run, bool observe, bool human, bool queue = true)
    {
        yield return new Assets.Tests.PlayMode.WaitForLastCommand(manager.ControllerProvider);
        var commands = manager.ControllerProvider.CommandController;
        Assert.That(commands.CommandExists(unity.LastCommandId + 1), Is.False, "Fixture: the queue is drained.");
        Assert.That(unity.ExecutionMode, Is.EqualTo(ExecutionMode.Running));
        unity.enabled = false;
        input.enabled = false;
        if (Game.Current.ArmiesSelected()) Game.Current.DeselectArmies();
        var player = Game.Current.GetCurrentPlayer();
        run.Player = player;
        run.WasHuman = player.IsHuman;
        run.WasInteractive = unity.InteractiveUI;
        run.WasObserve = unity.ObserveAiMovement;
        var info = ArmyInfo.GetArmyInfo("LightInfantry");
        run.Origin = World.Current.Map.Cast<Tile>().First(tile => !tile.HasCity() && !tile.HasArmies() &&
            tile.Location == null && tile.CanTraverseHere(player.Clan, info) && Neighbour(tile, player, info) != null);
        run.Target = Neighbour(run.Origin, player, info);
        run.Army = player.ConscriptArmy(info, run.Origin);
        run.Army.MovesRemaining = 8;
        player.IsHuman = human;
        unity.InteractiveUI = true;
        unity.ObserveAiMovement = observe;
        input.SetInputMode(human ? InputMode.Game : InputMode.AITurn);

        run.Random = JObject.FromObject(Game.Current.Snapshot())["Random"];
        if (!queue) yield break;

        // The AI move shape from AiUtilities.GenerateMoveCommands.
        var armyController = manager.ControllerProvider.ArmyController;
        var armies = new List<Army> { run.Army };
        run.Select = new SelectArmyCommand(armyController, armies);
        run.Move = new MoveOnceCommand(armyController, armies, run.Target.X, run.Target.Y);
        run.Deselect = new DeselectArmyCommand(armyController, armies);
        commands.AddCommand(run.Select);
        commands.AddCommand(run.Move);
        commands.AddCommand(run.Deselect);
        Assert.That(new[] { run.Select.Id, run.Move.Id, run.Deselect.Id },
            Is.EqualTo(new[] { unity.LastCommandId + 1, unity.LastCommandId + 2, unity.LastCommandId + 3 }));
        run.Random = JObject.FromObject(Game.Current.Snapshot())["Random"];
    }

    private static Tile Neighbour(Tile tile, Player player, ArmyInfo info)
    {
        var map = World.Current.Map;
        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            int x = tile.X + dx, y = tile.Y + dy;
            if (x < 0 || y < 0 || x >= map.GetLength(0) || y >= map.GetLength(1)) continue;
            var next = map[x, y];
            if (!next.HasCity() && !next.HasArmies() && next.Location == null && next.CanTraverseHere(player.Clan, info))
                return next;
        }
        return null;
    }

    private void AssertMoveArrivalPending(PacingRun run)
    {
        Assert.That(run.Select.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(run.Move.Result, Is.EqualTo(ActionState.InProgress));
        Assert.That(unity.LastCommandId, Is.EqualTo(run.Select.Id), "The movement command still owns the queue head.");
        Assert.That(run.Army.Tile, Is.SameAs(run.Target), "The physical step has already happened.");
        Assert.That(run.Army.MovesRemaining, Is.GreaterThan(0).And.LessThan(8));
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { run.Army }));
        Assert.That(run.Deselect.Result, Is.EqualTo(ActionState.NotStarted), "No later command passes the pending move.");
        Assert.That(manager.ControllerProvider.CommandController.GetLastCommand().Id, Is.EqualTo(run.Deselect.Id));
        Assert.That(JToken.DeepEquals(JObject.FromObject(Game.Current.Snapshot())["Random"], run.Random), Is.True);
    }

    private void AssertMoveEffects(PacingRun run)
    {
        Assert.That(run.Select.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(run.Move.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(run.Deselect.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(unity.LastCommandId, Is.EqualTo(run.Deselect.Id), "Ordered: nothing skipped or added.");
        Assert.That(manager.ControllerProvider.CommandController.GetLastCommand().Id, Is.EqualTo(run.Deselect.Id));
        Assert.That(run.Army.Tile, Is.SameAs(run.Target));
        Assert.That(run.Army.MovesRemaining, Is.LessThan(8));
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        Assert.That(JToken.DeepEquals(JObject.FromObject(Game.Current.Snapshot())["Random"], run.Random), Is.True,
            "A move consumes no RNG.");
    }

    private void RestorePacing(PacingRun run)
    {
        if (run.Player != null) run.Player.IsHuman = run.WasHuman;
        unity.InteractiveUI = run.WasInteractive;
        unity.ObserveAiMovement = run.WasObserve;
        // The driver and input stay disabled until the scene teardown unloads them.
    }
}
