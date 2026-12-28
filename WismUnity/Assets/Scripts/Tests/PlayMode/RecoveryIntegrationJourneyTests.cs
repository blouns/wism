using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands;
using Wism.Client.Commands.Games;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Persistence;

// Recovery journeys reuse the two-human TestWorld fixture (hotseat) from ArmyUiInputTests.
// Saves go to PlayModeSaveIsolation directories; nothing here touches the player's folder.
public sealed partial class ArmyUiInputTests
{
    private sealed class ThrowingCommand : Command
    {
        private readonly Action mutate;
        public int Executions { get; private set; }

        public ThrowingCommand(Player player, Action mutate) : base(player)
        {
            this.mutate = mutate;
        }

        protected override ActionState ExecuteInternal()
        {
            Executions++;
            mutate?.Invoke();
            throw new InvalidOperationException("synthetic recovery fault");
        }
    }

    // An expected, ordinary rejection: returns Failed without throwing.
    private sealed class RejectedCommand : Command
    {
        public int Executions { get; private set; }

        public RejectedCommand(Player player) : base(player) { }

        protected override ActionState ExecuteInternal()
        {
            Executions++;
            return ActionState.Failed;
        }
    }

    private sealed class CountingCommand : Command
    {
        public int Executions { get; private set; }

        public CountingCommand(Player player) : base(player) { }

        protected override ActionState ExecuteInternal()
        {
            Executions++;
            return ActionState.Succeeded;
        }
    }

    [UnityTest]
    public IEnumerator Recovery_FaultBeforeMutationHaltsOnceAndStopsTheQueue()
    {
        yield return WaitForDrainedQueue();
        var player = Game.Current.GetCurrentPlayer();
        int gold = player.Gold;
        var game = Game.Current;
        int before = unity.LastCommandId;
        var fault = new ThrowingCommand(player, null);
        var after = new CountingCommand(player);
        LogAssert.Expect(LogType.Error, new Regex("WISM execution halted"));
        manager.ControllerProvider.CommandController.AddCommand(fault);
        manager.ControllerProvider.CommandController.AddCommand(after);
        yield return WaitFor(() => unity.IsExecutionHalted);
        for (int i = 0; i < 30; i++) yield return new WaitForFixedUpdate();

        Assert.That(fault.Id, Is.GreaterThan(before));
        Assert.That(after.Id, Is.GreaterThan(fault.Id));
        Assert.That(fault.Executions, Is.EqualTo(1), "A halted context must not retry the failed command.");
        Assert.That(after.Executions, Is.Zero, "Commands behind the fault must not run.");
        Assert.That(unity.LastCommandId, Is.EqualTo(before), "The faulting command is never committed.");
        Assert.That(Game.Current, Is.SameAs(game));
        Assert.That(player.Gold, Is.EqualTo(gold), "Nothing was mutated before the fault.");
        Assert.That(PersistanceManager.SaveAuthorization.IsFaulted, Is.True);
        Assert.That(unity.HasCurrentSavePermit(), Is.False);
        Assert.That(input.CanAcceptGameplayInput, Is.False);
        Assert.That(unity.GetComponent<RecoveryPanel>().IsShown, Is.True);
        Canvas.ForceUpdateCanvases();
        var recoveryButtons = unity.GetComponent<RecoveryPanel>().GetComponentsInChildren<Button>();
        foreach (var name in new[] { "RecoveryLatestAutosave", "RecoveryPreviousAutosave" })
        {
            var button = recoveryButtons.Single(candidate => candidate.name == name);
            var label = button.GetComponentInChildren<Text>();
            var labelRect = (RectTransform)label.transform;
            Assert.That(((RectTransform)button.transform).rect.width, Is.EqualTo(200f).Within(0.1f), name);
            Assert.That(label.preferredWidth, Is.LessThanOrEqualTo(labelRect.rect.width + 0.1f), name);
            Assert.That(label.preferredHeight, Is.LessThanOrEqualTo(labelRect.rect.height + 0.1f), name);
        }
        for (int slot = 1; slot <= UnityManager.SaveLoadPickerSlotCount; slot++)
        {
            var button = recoveryButtons.Single(candidate => candidate.name == "RecoverySlot" + slot);
            Assert.That(((RectTransform)button.transform).rect.width, Is.EqualTo(72f).Within(0.1f), button.name);
        }
    }

    [UnityTest]
    public IEnumerator Recovery_FaultAfterPartialMutationHaltsOnceAndStopsTheQueue()
    {
        yield return WaitForDrainedQueue();
        var player = Game.Current.GetCurrentPlayer();
        int gold = player.Gold;
        int before = unity.LastCommandId;
        var fault = new ThrowingCommand(player, () => player.Gold += 7);
        var after = new CountingCommand(player);
        LogAssert.Expect(LogType.Error, new Regex("WISM execution halted"));
        manager.ControllerProvider.CommandController.AddCommand(fault);
        manager.ControllerProvider.CommandController.AddCommand(after);
        yield return WaitFor(() => unity.IsExecutionHalted);
        for (int i = 0; i < 30; i++) yield return new WaitForFixedUpdate();

        Assert.That(fault.Id, Is.GreaterThan(before));
        Assert.That(after.Id, Is.GreaterThan(fault.Id));
        Assert.That(fault.Executions, Is.EqualTo(1), "A halted context must not retry the failed command.");
        Assert.That(after.Executions, Is.Zero, "Commands behind the fault must not run.");
        Assert.That(unity.LastCommandId, Is.EqualTo(before), "The faulting command is never committed.");
        Assert.That(player.Gold, Is.EqualTo(gold + 7), "The partial mutation is visible but never committed.");
        Assert.That(PersistanceManager.SaveAuthorization.IsFaulted, Is.True);
        Assert.That(unity.HasCurrentSavePermit(), Is.False);
        Assert.That(unity.FaultSummary, Does.Contain(fault.Id + ":ThrowingCommand").And.Contain(unity.FaultDiagnosticId));
        Assert.That(input.CanAcceptGameplayInput, Is.False);
        Assert.That(input.InputMode, Is.EqualTo(InputMode.UI));
        Assert.That(unity.GetComponent<RecoveryPanel>().IsShown, Is.True);
    }

    [UnityTest]
    public IEnumerator Recovery_OrdinaryFailedCommandIsCommittedWithoutFault()
    {
        yield return WaitForDrainedQueue();
        var player = Game.Current.GetCurrentPlayer();
        var rejected = new RejectedCommand(player);
        var after = new CountingCommand(player);
        manager.ControllerProvider.CommandController.AddCommand(rejected);
        manager.ControllerProvider.CommandController.AddCommand(after);
        yield return WaitFor(() => unity.LastCommandId >= after.Id, () => "Queue did not pass the rejected command.");

        Assert.That(rejected.Executions, Is.EqualTo(1));
        Assert.That(after.Executions, Is.EqualTo(1), "An expected Failed result advances the queue.");
        Assert.That(unity.IsExecutionHalted, Is.False);
        Assert.That(PersistanceManager.SaveAuthorization.IsFaulted, Is.False);
        yield return WaitFor(() => unity.HasCurrentSavePermit(), () => "Committed idle not regained after a rejected command.");
        Assert.That(unity.GetComponent<RecoveryPanel>() == null || !unity.GetComponent<RecoveryPanel>().IsShown, Is.True);
    }

    [UnityTest]
    public IEnumerator Recovery_InvalidSaveBeforeMutationKeepsTheHealthyGame()
    {
        yield return WaitForDrainedQueue();
        using (var saves = new SaveDirectoryScope("load-preflight"))
        {
            var directory = saves.Directory;
            yield return WaitFor(() => unity.HasCurrentSavePermit(), () => "No committed-idle permit at human turn.");
            var path = Path.Combine(directory, "WISM5.SAV");
            File.WriteAllText(path, "{ not json");
            var game = Game.Current;
            int before = unity.LastCommandId;
            int lastQueued = manager.ControllerProvider.CommandController.GetLastCommand().Id;

            var error = Assert.Catch<Exception>(() => InvokeRecoveryFixture(() => typeof(GameManager)
                .GetMethod("LoadGame", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(manager, new object[] { path })));
            Assert.That(error is IOException || error is InvalidDataException || error is Newtonsoft.Json.JsonException,
                Is.True, error.GetType().Name);
            var mutationFailure = typeof(GameManager).GetNestedType("LoadMutationFailedException",
                System.Reflection.BindingFlags.NonPublic);
            Assert.That(mutationFailure, Is.Not.Null, "The load-mutation exception type must exist.");
            Assert.That(mutationFailure.IsInstanceOfType(error), Is.False);
            for (int i = 0; i < 5; i++) yield return new WaitForFixedUpdate();

            Assert.That((bool)InvokeRecoveryFixture(() => typeof(GameManager)
                .GetProperty("HasPendingLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(manager)), Is.False);
            Assert.That(manager.ControllerProvider.CommandController.GetLastCommand().Id, Is.EqualTo(lastQueued), "Nothing was queued.");
            Assert.That(unity.LastCommandId, Is.EqualTo(before));
            Assert.That(Game.Current, Is.SameAs(game));
            Assert.That(unity.IsExecutionHalted, Is.False);
            Assert.That(unity.HasCurrentSavePermit(), Is.True, "A refused read leaves the healthy game saveable.");
            Assert.That(File.ReadAllText(path), Is.EqualTo("{ not json"));
        }
    }

    [UnityTest]
    public IEnumerator Recovery_LoadFailingAfterMutationHaltsAndDeniesSaves()
    {
        yield return WaitForDrainedQueue();
        using (var saves = new SaveDirectoryScope("load-mutation"))
        {
            var directory = saves.Directory;
            yield return WaitFor(() => unity.HasCurrentSavePermit(), () => "No committed-idle permit at human turn.");
            PersistanceManager.Save("WISM1.SAV", "Load mutation", unity);
            var snapshot = (Assets.Scripts.Persistance.Entities.UnityGameEntity)InvokeRecoveryFixture(() =>
                typeof(PersistanceManager).GetMethod("ReadEntities",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(null, new object[] { Path.Combine(directory, "WISM1.SAV"), unity }));
            // A missing roster on disk must fail before any change to the live game.
            var players = snapshot.WismGameEntity.Players;
            snapshot.WismGameEntity.Players = null;
            Assert.Throws<Wism.Client.Data.SaveCompatibilityException>(() => InvokeRecoveryFixture(() => typeof(GameManager)
                .GetMethod("PreflightLoadSnapshot",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic, null,
                    new[] { typeof(Assets.Scripts.Persistance.Entities.UnityGameEntity) }, null)
                .Invoke(null, new object[] { snapshot })));
            Assert.That(unity.HasCurrentSavePermit(), Is.True);
            snapshot.WismGameEntity.Players = players;

            bool ignored = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            try
            {
                InvokeRecoveryFixture(() => typeof(GameManager)
                    .GetMethod("LoadPreparedGame", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(manager, new object[] { snapshot }));
                // Only inject the fault after the validated snapshot is queued for reconstruction.
                var load = manager.ControllerProvider.CommandController.GetLastCommand() as LoadGameCommand;
                Assert.That(load, Is.Not.Null);
                Assert.That(load.Snapshot, Is.SameAs(snapshot.WismGameEntity));
                load.Snapshot.Players = null;
                yield return WaitFor(() => unity.IsExecutionHalted, () => "Post-mutation load failure did not halt.");
                Assert.That(PersistanceManager.SaveAuthorization.IsFaulted, Is.True);
                Assert.That(unity.HasCurrentSavePermit(), Is.False, "A failed partial load is never saveable.");
                Assert.Throws<InvalidOperationException>(() => PersistanceManager.Save("WISM2.SAV", "After failed load", unity));
                Assert.That(File.Exists(Path.Combine(directory, "WISM2.SAV")), Is.False);
                Assert.That(unity.FaultSummary, Does.Contain("LoadGameCommand"));
            }
            finally
            {
                LogAssert.ignoreFailingMessages = ignored;
            }
        }
    }

    [UnityTest]
    public IEnumerator Recovery_TurnStartCheckpointCommitsBeforeTheFirstOrder()
    {
        yield return WaitForDrainedQueue();
        bool interactive = unity.InteractiveUI;
        using (var saves = new SaveDirectoryScope("checkpoint-gate"))
        {
            try
            {
                var directory = saves.Directory;
                var first = Game.Current.GetCurrentPlayer();
                yield return WaitFor(() => input.CanAcceptGameplayInput, () => "First human never released.");
                // Interactive startup has a pending human interaction (the free turn-1 hero naming dialog)
                // that holds the queue until answered: the gate is asserted there, not by frame sampling.
                unity.InteractiveUI = true;
                manager.EndTurn();
                yield return WaitFor(() => Game.Current.GetCurrentPlayer() != first);
                var second = Game.Current.GetCurrentPlayer();
                Assert.That(second.IsHuman && second.Turn == 1 && second.GetCities().Count > 0, Is.True,
                    "Fixture: the second human starts turn 1 with a city, so a free hero is always offered.");

                yield return AssertGateAtHeroNamingBoundary(second, directory, null);

                // Diagnostic only: how many sampled frames were gated depends on scheduling.
                int gatedFrames = 0;
                yield return DriveStartupUntil(() => input.CanAcceptGameplayInput, () =>
                {
                    if (!unity.AwaitingTurnCheckpoint) return;
                    gatedFrames++;
                    Assert.That(input.CanAcceptGameplayInput, Is.False, "Orders are refused while the checkpoint is pending.");
                    Assert.That(input.TryExecuteGameplayAction(GameplayAction.NextArmy), Is.False);
                });

                // Read at the first frame input is accepted: the checkpoint must already be durable.
                Assert.That(unity.AwaitingTurnCheckpoint, Is.False, () => "gatedFrames=" + gatedFrames);
                var latest = new HumanTurnAutosave(directory, PersistanceManager.SaveAuthorization).ReadGeneration(false);
                Assert.That(latest.HumanId, Is.EqualTo(second.Clan.ShortName), () => "gatedFrames=" + gatedFrames);
                Assert.That(latest.Turn, Is.EqualTo(second.Turn));
            }
            finally
            {
                unity.InteractiveUI = interactive;
            }
        }
    }

    // Turn-1 startup production is a player order: the management panel must not open, and no
    // production command may be queued, until the turn-start checkpoint completes or visibly fails.
    [UnityTest]
    public IEnumerator Recovery_StartupProductionPanelOpensOnlyAfterCheckpoint()
    {
        yield return WaitForDrainedQueue();
        bool interactive = unity.InteractiveUI;
        var production = (GameObject)typeof(UnityManager).GetField("productionPanel",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(unity);
        Assert.That(production, Is.Not.Null, "Fixture: the scene has a CityProductionPanel.");
        using (var saves = new SaveDirectoryScope("checkpoint-production"))
        {
            try
            {
                var directory = saves.Directory;
                var first = Game.Current.GetCurrentPlayer();
                yield return WaitFor(() => input.CanAcceptGameplayInput, () => "First human never released.");
                unity.InteractiveUI = true;
                manager.EndTurn();
                yield return WaitFor(() => Game.Current.GetCurrentPlayer() != first);
                var second = Game.Current.GetCurrentPlayer();
                Assert.That(second.IsHuman && second.Turn == 1 && second.Capitol != null, Is.True,
                    "Fixture: the second human starts turn 1 with a capitol, so renewal opens the panel.");

                yield return AssertGateAtHeroNamingBoundary(second, directory, production);

                // Diagnostic only: how many sampled frames were gated depends on scheduling.
                int gatedFrames = 0;
                var deadline = Time.realtimeSinceStartup + 30f;
                while (!production.activeInHierarchy)
                {
                    Assert.That(unity.IsExecutionHalted, Is.False, () => "Halted during startup: " + unity.FaultSummary);
                    Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "Startup production panel never opened.");
                    if (unity.AwaitingTurnCheckpoint)
                    {
                        gatedFrames++;
                        int lastQueued = manager.ControllerProvider.CommandController.GetLastCommand().Id;
                        Assert.That(input.CanAcceptGameplayInput, Is.False);
                        Assert.That(input.TryExecuteGameplayAction(GameplayAction.ManageProduction), Is.False,
                            "Production management is refused before the checkpoint.");
                        Assert.That(production.activeInHierarchy, Is.False, "No production panel before the checkpoint.");
                        Assert.That(unity.ProductionMode, Is.Not.EqualTo(ProductionMode.SelectDestination));
                        Assert.That(manager.ControllerProvider.CommandController.GetLastCommand().Id, Is.EqualTo(lastQueued),
                            "No order was queued while the checkpoint is pending.");
                    }
                    Assets.Scripts.Tests.PlayMode.Common.WismTestAction.AcknowledgeTurnAnnouncementIfPending(input);
                    var hero = GameObject.FindGameObjectWithTag("SolicitInputPanel")?.GetComponent<SolicitInput>();
                    if (hero != null && hero.IsInitialized())
                    {
                        hero.SetInputText("Lowenbrau");
                        hero.Ok();
                    }
                    yield return null;
                }

                // First frame the panel is visible: the checkpoint for this turn is already durable.
                Assert.That(unity.AwaitingTurnCheckpoint, Is.False, () => "gatedFrames=" + gatedFrames);
                var latest = new HumanTurnAutosave(directory, PersistanceManager.SaveAuthorization).ReadGeneration(false);
                Assert.That(latest.HumanId, Is.EqualTo(second.Clan.ShortName), () => "gatedFrames=" + gatedFrames);
                Assert.That(latest.Turn, Is.EqualTo(second.Turn));
                Assert.That(production.GetComponent<CityProduction>().isActiveAndEnabled, Is.True);

                // Positive control: once released, production orders queue normally.
                production.GetComponent<CityProduction>().OnExitClick();
                yield return WaitFor(() => input.CanAcceptGameplayInput, () => "Input not released after the panel closed.");
                int beforeOrder = manager.ControllerProvider.CommandController.GetLastCommand().Id;
                manager.StopProduction(second.Capitol);
                Assert.That(manager.ControllerProvider.CommandController.GetLastCommand().Id, Is.GreaterThan(beforeOrder));
                yield return new WaitForLastCommand(manager.ControllerProvider);
            }
            finally
            {
                unity.InteractiveUI = interactive;
                if (production != null && production.activeInHierarchy)
                    production.GetComponent<CityProduction>().OnExitClick();
            }
        }
    }

    [UnityTest]
    public IEnumerator Recovery_TurnStartAutosaveIoFailureReleasesWithWarningAndKeepsPriorBytes()
    {
        yield return WaitForDrainedQueue();
        using (var saves = new SaveDirectoryScope("checkpoint-io"))
        {
            var directory = saves.Directory;
            var first = Game.Current.GetCurrentPlayer();
            // A fresh directory has no checkpoint for turn 1 yet: write one for a prior generation.
            yield return WaitFor(() => input.CanAcceptGameplayInput, () => "First human never released.");
            if (!File.Exists(AutosavePath(directory))) PersistanceManager.SaveHumanTurnStart(unity);
            var prior = AutosaveBytes(directory);
            Assert.That(prior, Is.Not.Null);
            // The logged warning is the durable signal; the on-screen notice is transient and later text may replace it.
            LogAssert.Expect(LogType.Warning, new Regex("Turn-start autosave failed:.*IOException", RegexOptions.Singleline));

            // Windows sharing violation: every open of the container fails with IOException. Take the lock
            // before EndTurn so the next human's startup can never publish ahead of it.
            using (var hold = new FileStream(AutosavePath(directory), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                manager.EndTurn();
                yield return WaitFor(() => Game.Current.GetCurrentPlayer() != first);
                var second = Game.Current.GetCurrentPlayer();
                Assert.That(second.IsHuman, Is.True);
                yield return DriveStartupUntil(() => input.CanAcceptGameplayInput &&
                    ReferenceEquals(Game.Current.GetCurrentPlayer(), second), null);
                Assert.That(unity.IsExecutionHalted, Is.False, "Storage failure is not an invariant fault.");
                Assert.That(PersistanceManager.SaveAuthorization.IsFaulted, Is.False);
                Assert.That(unity.AwaitingTurnCheckpoint, Is.False, "A visibly failed checkpoint still releases input.");
            }
            Assert.That(AutosaveBytes(directory), Is.EqualTo(prior), "The prior autosave bytes are retained.");
            var latest = new HumanTurnAutosave(directory, PersistanceManager.SaveAuthorization).ReadGeneration(false);
            Assert.That(latest.HumanId, Is.EqualTo(first.Clan.ShortName), "No generation replaced the prior one.");
            Assert.That(Directory.GetFiles(directory).Where(file => !file.EndsWith(HumanTurnAutosave.Filename)), Is.Empty,
                "No temp file is left beside the container.");
        }
    }

    [UnityTest]
    public IEnumerator Recovery_ExitUsesSeamAndHaltedGameCannotBeSaved()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        using (var saves = new SaveDirectoryScope("recovery-exit"))
        {
            var directory = saves.Directory;
            int exits = 0;
            unity.GameMenu.ApplicationExit = () => exits++;
            yield return Fault();

            Assert.Throws<InvalidOperationException>(() => PersistanceManager.Save("WISM1.SAV", "Halted", unity));
            var saveGame = typeof(GameManager).GetMethod("SaveGame", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var wrapped = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
                saveGame.Invoke(manager, new object[] { "WISM2.SAV", "Halted" }));
            Assert.That(wrapped.InnerException, Is.TypeOf<InvalidOperationException>(), "SaveGame is guarded before the policy.");
            Assert.That(Directory.GetFiles(directory, "WISM*.SAV"), Is.Empty);

            yield return Press("RecoveryExit");
            Assert.That(exits, Is.EqualTo(1));
            Assert.That(Directory.GetFiles(directory, "WISM*.SAV"), Is.Empty, "Exit never saves.");
            Assert.That(unity.IsExecutionHalted, Is.True);
        }
    }

    [UnityTest]
    public IEnumerator Recovery_MissingOrInvalidSlotKeepsTheFaultedContext()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        using (var saves = new SaveDirectoryScope("recovery-invalid"))
        {
            var directory = saves.Directory;
            File.WriteAllText(Path.Combine(directory, "WISM3.SAV"), "{ not json");
            yield return Fault();
            var halted = unity;
            var game = Game.Current;

            foreach (var slot in new[] { "RecoverySlot3", "RecoverySlot4", "RecoveryLatestAutosave", "RecoveryPreviousAutosave" })
            {
                yield return Press(slot);
                for (int i = 0; i < 5; i++) yield return null;
                Assert.That(GameObject.FindGameObjectWithTag("UnityManager").GetComponent<UnityManager>(), Is.SameAs(halted), slot);
                Assert.That(Game.Current, Is.SameAs(game), slot);
                Assert.That(halted.IsExecutionHalted && PersistanceManager.SaveAuthorization.IsFaulted, Is.True, slot);
                Assert.That(halted.GetComponent<RecoveryPanel>().StatusText, Does.StartWith("Could not load"), slot);
            }
            Assert.That(File.ReadAllText(Path.Combine(directory, "WISM3.SAV")), Is.EqualTo("{ not json"), "Recovery never rewrites saves.");
        }
    }

    [UnityTest]
    public IEnumerator Recovery_SlotLoadRebuildsAFreshContextAtTheSavedTurn()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        using (var saves = new SaveDirectoryScope("recovery-slot"))
        {
            var directory = saves.Directory;
            yield return WaitFor(() => unity.HasCurrentSavePermit(), () => "No committed-idle permit at human turn.");
            var saved = Game.Current.GetCurrentPlayer().Clan.ShortName;
            int turn = Game.Current.GetCurrentPlayer().Turn;
            int gold = Game.Current.GetCurrentPlayer().Gold;
            int heroes = Game.Current.GetCurrentPlayer().GetArmies().Count(army => army is Wism.Client.MapObjects.Hero);
            PersistanceManager.Save("WISM1.SAV", "Recovery slot", unity);
            var autosaveBytes = AutosaveBytes(directory);

            yield return Fault();
            var halted = unity;
            var game = Game.Current;
            yield return Press("RecoverySlot1");
            yield return WaitFor(() => Game.IsInitialized() && Game.Current != game &&
                FindManager() != null && FindManager() != halted, () => "Recovery scene did not rebuild.");
            RebindManagers();
            yield return WaitForRestoredTurnRelease("slot load");

            Assert.That(unity.IsExecutionHalted, Is.False);
            Assert.That(PersistanceManager.SaveAuthorization.IsFaulted, Is.False);
            Assert.That(Game.Current.GetCurrentPlayer().Clan.ShortName, Is.EqualTo(saved));
            Assert.That(Game.Current.GetCurrentPlayer().Turn, Is.EqualTo(turn));
            AssertNoStartupReplayAfterLoad(gold, heroes);
            Assert.That(unity.LastCommandId, Is.EqualTo(manager.ControllerProvider.CommandController.GetLastCommand().Id));
            Assert.That(unity.GetComponent<RecoveryPanel>() == null || !unity.GetComponent<RecoveryPanel>().IsShown, Is.True);
            Assert.That(AutosaveGenerationTurn(directory, false), Is.EqualTo(AutosaveGenerationTurnFromBytes(autosaveBytes)),
                "Restoring a turn must not write a new turn-start generation.");
            // The rebuild opened a new session, so only the restored-turn suppression marks this turn complete.
            Assert.That(PersistanceManager.SaveHumanTurnStart(unity), Is.False,
                "The checkpoint attested and suppressed the restored turn before releasing input.");
            Assert.That(AutosaveGenerationTurn(directory, false), Is.EqualTo(AutosaveGenerationTurnFromBytes(autosaveBytes)));
            PersistanceManager.Save("WISM2.SAV", "After recovery", unity);
            Assert.That(File.Exists(Path.Combine(directory, "WISM2.SAV")), Is.True);
        }
    }

    [UnityTest]
    public IEnumerator Recovery_HotseatTurnStartAutosaveRecoversFromLatestCheckpoint()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        using (var saves = new SaveDirectoryScope("recovery-hotseat"))
        {
            var directory = saves.Directory;
            var first = Game.Current.GetCurrentPlayer();
            manager.EndTurn();
            yield return WaitFor(() => Game.Current.GetCurrentPlayer() != first);
            var second = Game.Current.GetCurrentPlayer();
            Assert.That(second.IsHuman, Is.True);
            // A hero offer is possible but not guaranteed; answer whatever startup dialogs appear.
            yield return DriveStartupUntil(() => unity.HasCurrentSavePermit() && File.Exists(AutosavePath(directory)), null);
            var latest = new HumanTurnAutosave(directory, PersistanceManager.SaveAuthorization).ReadGeneration(false);
            Assert.That(latest.HumanId, Is.EqualTo(second.Clan.ShortName));
            int gold = second.Gold;
            int heroes = second.GetArmies().Count(army => army is Wism.Client.MapObjects.Hero);

            yield return Fault();
            var halted = unity;
            yield return Press("RecoveryLatestAutosave");
            yield return WaitFor(() => FindManager() != null && FindManager() != halted && Game.IsInitialized());
            RebindManagers();
            yield return WaitForRestoredTurnRelease("latest autosave");
            Assert.That(Game.Current.GetCurrentPlayer().Clan.ShortName, Is.EqualTo(second.Clan.ShortName));
            Assert.That(PersistanceManager.SaveAuthorization.IsFaulted, Is.False);
            // Restoring the turn-start checkpoint must not hand out the free hero or production again.
            AssertNoStartupReplayAfterLoad(gold, heroes);
        }
    }

    [UnityTest, Explicit("Bounded physical CUA Editor proof; separate visible admission required."), Timeout(210000)]
    public IEnumerator Recovery_CuaHeldLoadSaveAndExitCounter()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var priorViewport = new Vector2Int(Screen.width, Screen.height);
        var priorScale = Time.timeScale;
        var priorInteractive = unity.InteractiveUI;
        var priorSnapshot = PersistanceManager.GetLastSnapshot();
        WismGameMenu exitMenu = null;
        Action priorExit = null;
        using (var saves = new SaveDirectoryScope("recovery-cua-held"))
        {
            var root = Path.GetFullPath(saves.Directory);
            var isolated = Path.GetFullPath(PlayModeSaveIsolation.ActiveRootOrThrow()).TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Assert.That(root.StartsWith(isolated, StringComparison.OrdinalIgnoreCase), Is.True);
            PlayModeSaveIsolation.AssertOutsideUserData(root);
            var slot1 = Path.Combine(root, "WISM1.SAV");
            var slot2 = Path.Combine(root, "WISM2.SAV");
            try
            {
                Assert.That(Application.isEditor, Is.True, "Editor proof only; never packaged Exit credit.");
                unity.InteractiveUI = true;
                Time.timeScale = 1f;
                yield return RecoveryCuaWait(clock, () => unity.HasCurrentSavePermit(), "Preparing isolated healthy save");
                var savedClan = Game.Current.GetCurrentPlayer().Clan.ShortName;
                var savedTurn = Game.Current.GetCurrentPlayer().Turn;
                PersistanceManager.Save("WISM1.SAV", "CUA healthy recovery slot", unity);
                var originalBytes = File.ReadAllBytes(slot1);
                Assert.That(File.Exists(slot2), Is.False);

                ApplyRecoveryCuaDockedViewport(1024, 768);
                yield return RecoveryCuaWait(clock, () => Screen.width == 1024 && Screen.height == 768, "1024x768 viewport");
                yield return RecoveryCuaFault(clock);
                Canvas.ForceUpdateCanvases();
                TestContext.WriteLine("CUA READY 1 root=" + root +
                    "; capture 1024x768 long diagnostic, try gameplay/Save shortcut, then physically click missing Slot 8.");
                var halted = unity;
                int stoppedAt = unity.LastCommandId;
                int queuedAt = manager.ControllerProvider.CommandController.GetLastCommand().Id;
                yield return RecoveryCuaWait(clock,
                    () => halted.GetComponent<RecoveryPanel>().StatusText.StartsWith("Could not load slot 8", StringComparison.Ordinal),
                    "Physical missing Slot 8 click");
                Assert.That(halted.IsExecutionHalted && !halted.HasCurrentSavePermit(), Is.True);
                Assert.That(halted.LastCommandId, Is.EqualTo(stoppedAt));
                Assert.That(manager.ControllerProvider.CommandController.GetLastCommand().Id, Is.EqualTo(queuedAt));
                Assert.That(File.ReadAllBytes(slot1), Is.EqualTo(originalBytes));
                Assert.That(Directory.GetFiles(root, "WISM*.SAV").Length, Is.EqualTo(1));

                ApplyRecoveryCuaDockedViewport(1280, 720);
                yield return RecoveryCuaWait(clock, () => Screen.width == 1280 && Screen.height == 720, "1280x720 viewport");
                Canvas.ForceUpdateCanvases();
                TestContext.WriteLine("CUA READY 2; capture 1280x720 diagnostic and refusal; physically click Slot 1.");
                var previousGame = Game.Current;
                yield return RecoveryCuaWait(clock, () => Game.IsInitialized() && Game.Current != previousGame &&
                    FindManager() != null && FindManager() != halted, "Physical Slot 1 recovery load");
                RebindManagers();
                yield return RecoveryCuaWait(clock, () => unity.HasCurrentSavePermit() && input.CanAcceptGameplayInput,
                    "Fresh restored context");
                Assert.That(unity.IsExecutionHalted, Is.False);
                Assert.That(Game.Current.GetCurrentPlayer().Clan.ShortName, Is.EqualTo(savedClan));
                Assert.That(Game.Current.GetCurrentPlayer().Turn, Is.EqualTo(savedTurn));
                Assert.That(unity.GetComponent<RecoveryPanel>() == null || !unity.GetComponent<RecoveryPanel>().IsShown, Is.True);
                Assert.That(File.ReadAllBytes(slot1), Is.EqualTo(originalBytes));

                TestContext.WriteLine("CUA READY 3; physically open Game Menu / Save; select Slot 2, name it CUA recovered, and confirm Save.");
                yield return RecoveryCuaWait(clock, () => File.Exists(slot2) && input.InputMode == InputMode.Game &&
                    unity.HasCurrentSavePermit(), "Physical normal picker Save to Slot 2");
                var recoveredBytes = File.ReadAllBytes(slot2);
                var saved = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(slot2));
                Assert.That((string)saved["DisplayName"], Is.EqualTo("CUA recovered"));
                Assert.That(File.ReadAllBytes(slot1), Is.EqualTo(originalBytes));

                exitMenu = unity.GameMenu;
                priorExit = exitMenu.ApplicationExit;
                int exits = 0;
                exitMenu.ApplicationExit = () => exits++;
                yield return RecoveryCuaFault(clock);
                Canvas.ForceUpdateCanvases();
                var filesBeforeExit = Directory.GetFiles(root).OrderBy(path => path, StringComparer.Ordinal).ToArray();
                TestContext.WriteLine("CUA READY 4; physically click Recovery Exit. Counter seam only: the Editor/process will not exit.");
                yield return RecoveryCuaWait(clock, () => exits != 0, "Physical Recovery Exit click");
                Assert.That(exits, Is.EqualTo(1));
                Assert.That(unity.IsExecutionHalted && !unity.HasCurrentSavePermit(), Is.True);
                Assert.That(File.ReadAllBytes(slot1), Is.EqualTo(originalBytes));
                Assert.That(File.ReadAllBytes(slot2), Is.EqualTo(recoveredBytes));
                Assert.That(Directory.GetFiles(root).OrderBy(path => path, StringComparer.Ordinal), Is.EqualTo(filesBeforeExit));
                TestContext.WriteLine("CUA COMPLETE: Editor recovery Load / picker Save / Exit callback; no packaged process-exit proof. Retained root=" + root);
            }
            finally
            {
                if (exitMenu != null) exitMenu.ApplicationExit = priorExit;
                if (unity != null) { unity.enabled = false; unity.InteractiveUI = priorInteractive; }
                Time.timeScale = priorScale;
                ApplyRecoveryCuaDockedViewport(priorViewport.x, priorViewport.y);
                typeof(PersistanceManager).GetMethod("SetLastSnapshot",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(null, new object[] { priorSnapshot });
                // SaveDirectoryScope restores the still-isolated root; assembly teardown restores user state.
            }
        }
    }

    private static void ApplyRecoveryCuaDockedViewport(int width, int height)
    {
#if UNITY_EDITOR
        Assert.That(Application.isBatchMode, Is.False, "Physical CUA requires a visible Editor.");
        var editor = typeof(UnityEditor.EditorWindow);
        var gameType = EditorType("UnityEditor.GameView");
        // The shared setup may have floated Game View. Close only that Editor's
        // floating Game Views; GetWindow otherwise returns them without docking.
        foreach (var existing in Resources.FindObjectsOfTypeAll(gameType).Cast<UnityEditor.EditorWindow>())
            if (!existing.docked) existing.Close();
        Assert.That(Resources.FindObjectsOfTypeAll<UnityEditor.SceneView>().Any(sceneView => sceneView.docked),
            Is.True, "A docked Scene View is required; do not fall back to a floating window.");
        Assert.That(Resources.FindObjectsOfTypeAll(gameType).Length, Is.LessThanOrEqualTo(1),
            "Ambiguous existing docked Game Views.");
        var getDocked = editor.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Single(method => method.Name == "GetWindow" && method.IsGenericMethodDefinition &&
                method.GetParameters().Select(parameter => parameter.ParameterType)
                    .SequenceEqual(new[] { typeof(string), typeof(bool), typeof(Type[]) }));
        var view = (UnityEditor.EditorWindow)getDocked.MakeGenericMethod(gameType)
            .Invoke(null, new object[] { "Game", true, new[] { typeof(UnityEditor.SceneView) } });
        Assert.That(view.docked, Is.True, "Dock request must succeed before accepting physical input.");

        const System.Reflection.BindingFlags instanceFlags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var sizesType = EditorType("UnityEditor.GameViewSizes");
        var sizeType = EditorType("UnityEditor.GameViewSize");
        var sizeKind = EditorType("UnityEditor.GameViewSizeType");
        var singleton = typeof(UnityEditor.ScriptableSingleton<>).MakeGenericType(sizesType)
            .GetProperty("instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic).GetValue(null);
        var group = sizesType.GetMethod("GetGroup", instanceFlags).Invoke(singleton,
            new[] { Enum.Parse(EditorType("UnityEditor.GameViewSizeGroupType"), "Standalone") });
        var groupType = group.GetType();
        var builtin = (int)groupType.GetMethod("GetBuiltinCount", instanceFlags).Invoke(group, null);
        var custom = (int)groupType.GetMethod("GetCustomCount", instanceFlags).Invoke(group, null);
        var getSize = groupType.GetMethod("GetGameViewSize", instanceFlags);
        var fixedKind = Enum.Parse(sizeKind, "FixedResolution");
        int selected = -1;
        for (int index = 0; index < builtin + custom; index++)
        {
            var size = getSize.Invoke(group, new object[] { index });
            if ((int)sizeType.GetProperty("width").GetValue(size) == width &&
                (int)sizeType.GetProperty("height").GetValue(size) == height &&
                Equals(sizeType.GetProperty("sizeType").GetValue(size), fixedKind))
            { selected = index; break; }
        }
        if (selected < 0)
        {
            var size = Activator.CreateInstance(sizeType, fixedKind, width, height, "Recovery CUA");
            groupType.GetMethod("AddCustomSize", instanceFlags).Invoke(group, new[] { size });
            selected = builtin + custom;
        }
        gameType.GetProperty("selectedSizeIndex", instanceFlags).SetValue(view, selected);
        // Render resolution only: assigning position/minSize undocks or resizes the native window.
        view.Focus();
        view.Repaint();
        UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
        Assert.That(view.docked, Is.True);
#else
        throw new InvalidOperationException("Recovery CUA is Editor-only.");
#endif
    }

    private IEnumerator RecoveryCuaFault(System.Diagnostics.Stopwatch clock)
    {
        const string message = "Synthetic visual-proof failure: the pending operation could not finish safely. " +
            "The command queue is stopped and the existing save has not been overwritten. " +
            "Use a known healthy slot or checkpoint to rebuild the game, or choose Exit. " +
            "This deliberately long diagnostic is test-only and is not a report of lost player data.";
        LogAssert.Expect(LogType.Error, new Regex("WISM execution halted"));
        manager.ControllerProvider.CommandController.AddCommand(new ThrowingCommand(
            Game.Current.GetCurrentPlayer(), () => { throw new InvalidOperationException(message); }));
        yield return RecoveryCuaWait(clock, () => unity.IsExecutionHalted &&
            unity.GetComponent<RecoveryPanel>()?.IsShown == true, "Queued synthetic fault reaches recovery");
    }

    private static IEnumerator RecoveryCuaWait(System.Diagnostics.Stopwatch clock, Func<bool> ready, string stage)
    {
        while (true)
        {
            Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(180d), "CUA total hold expired at: " + stage);
            if (ready()) yield break;
            yield return null;
        }
    }

    private IEnumerator Fault()
    {
        LogAssert.Expect(LogType.Error, new Regex("WISM execution halted"));
        manager.ControllerProvider.CommandController.AddCommand(new ThrowingCommand(Game.Current.GetCurrentPlayer(), null));
        yield return WaitFor(() => unity.IsExecutionHalted && unity.GetComponent<RecoveryPanel>()?.IsShown == true);
    }

    private IEnumerator WaitForDrainedQueue()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        yield return DriveStartupUntil(() => input.CanAcceptGameplayInput &&
            unity.LastCommandId == manager.ControllerProvider.CommandController.GetLastCommand().Id, null);
    }

    private GameObject ProductionPanel() =>
        (GameObject)typeof(UnityManager).GetField("productionPanel",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(unity);

    private static SolicitInput OpenHeroNamingDialog()
    {
        var hero = GameObject.FindGameObjectWithTag("SolicitInputPanel")?.GetComponent<SolicitInput>();
        return hero != null && hero.IsInitialized() ? hero : null;
    }

    // Scheduling-independent startup gate: the interactive turn-1 hero naming dialog is a pending
    // human interaction. It opens only after this human's StartTurnCommand committed, and it holds
    // HireHeroCommand InProgress until answered, so the checkpoint cannot have run yet. The test
    // asserts the gate at that boundary, then answers the dialog and leaves the rest to the caller.
    private IEnumerator AssertGateAtHeroNamingBoundary(Player human, string directory, GameObject production)
    {
        var deadline = Time.realtimeSinceStartup + 30f;
        SolicitInput hero;
        while ((hero = OpenHeroNamingDialog()) == null)
        {
            Assert.That(unity.IsExecutionHalted, Is.False, () => "Halted during startup: " + unity.FaultSummary);
            Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "The free turn-1 hero naming dialog never opened.");
            Assets.Scripts.Tests.PlayMode.Common.WismTestAction.AcknowledgeTurnAnnouncementIfPending(input);
            yield return null;
        }

        var commands = manager.ControllerProvider.CommandController.GetCommands().ToList();
        var startTurn = commands.OfType<StartTurnCommand>().LastOrDefault(command => ReferenceEquals(command.Player, human));
        var hire = commands.OfType<HireHeroCommand>().LastOrDefault(command => startTurn != null && command.Id > startTurn.Id);
        Assert.That(startTurn, Is.Not.Null, "Fixture: this human's startup was queued.");
        Assert.That(startTurn.Result, Is.EqualTo(ActionState.Succeeded), "The dialog follows a committed turn start.");
        Assert.That(unity.LastCommandId, Is.GreaterThanOrEqualTo(startTurn.Id));
        Assert.That(hire, Is.Not.Null);
        Assert.That(unity.LastCommandId, Is.LessThan(hire.Id), "The hero hire is still pending at the dialog.");

        Assert.That(unity.AwaitingTurnCheckpoint, Is.True, "A committed human turn start awaits its checkpoint.");
        Assert.That(unity.HasCurrentSavePermit(), Is.False, "No Save permit while startup is pending.");
        Assert.That(input.CanAcceptGameplayInput, Is.False);
        Assert.That(input.TryExecuteGameplayAction(GameplayAction.NextArmy), Is.False, "No map order before the checkpoint.");
        Assert.That(input.TryExecuteGameplayAction(GameplayAction.ManageProduction), Is.False,
            "No production order before the checkpoint.");
        if (production != null) Assert.That(production.activeInHierarchy, Is.False, "No production panel before the checkpoint.");
        Assert.That(manager.ControllerProvider.CommandController.GetLastCommand().Id, Is.EqualTo(commands.Last().Id),
            "Refused orders queued nothing.");
        if (File.Exists(AutosavePath(directory)))
        {
            var latest = new HumanTurnAutosave(directory, PersistanceManager.SaveAuthorization).ReadGeneration(false);
            Assert.That(latest.HumanId == human.Clan.ShortName && latest.Turn == human.Turn, Is.False,
                "This turn's checkpoint is not written before startup completes.");
        }

        hero.SetInputText("Lowenbrau");
        hero.Ok();
    }

    // A restored turn has no startup interaction. Until the checkpoint attests the rebuilt context and
    // suppresses the restored turn, every frame must refuse orders and show no replayed startup UI.
    // Dialogs are deliberately not answered here: a replayed one would hang and fail with a diagnosis.
    private IEnumerator WaitForRestoredTurnRelease(string context, float seconds = 30f)
    {
        var deadline = Time.realtimeSinceStartup + seconds;
        int refusedFrames = 0;
        while (!unity.HasCurrentSavePermit())
        {
            Assert.That(unity.IsExecutionHalted, Is.False, () => context + " halted: " + unity.FaultSummary);
            Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline),
                () => $"{context}: restored turn never reached committed idle (mode {input.InputMode}, " +
                    $"awaiting {unity.AwaitingTurnCheckpoint}, refusedFrames {refusedFrames}).");
            Assert.That(input.CanAcceptGameplayInput, Is.False, context + ": no order before suppression/attestation.");
            Assert.That(input.TryExecuteGameplayAction(GameplayAction.NextArmy), Is.False, context);
            Assert.That(OpenHeroNamingDialog(), Is.Null, context + ": the hero dialog is not replayed.");
            var production = ProductionPanel();
            Assert.That(production == null || !production.activeInHierarchy, Is.True, context + ": no replayed production panel.");
            refusedFrames++;
            yield return null;
        }
        Assert.That(unity.AwaitingTurnCheckpoint, Is.False, context);
        Assert.That(input.CanAcceptGameplayInput, Is.True, context + ": the first order is accepted after attestation.");
    }

    private void AssertNoStartupReplayAfterLoad(int gold, int heroes)
    {
        // Later ordinary commands may follow the load; only a rerun of turn startup or its rewards is forbidden.
        var commands = manager.ControllerProvider.CommandController.GetCommands().ToList();
        var load = commands.LastOrDefault(command => command is LoadGameCommand);
        Assert.That(load, Is.Not.Null, "The recovery load was not committed.");
        var replayed = commands.Where(command => command.Id > load.Id && (command is StartTurnCommand ||
            command is RecruitHeroCommand || command is HireHeroCommand || command is ReviewProductionCommand ||
            command is RenewProductionCommand)).Select(command => command.GetType().Name).ToList();
        Assert.That(replayed, Is.Empty, "A restored turn must not rerun turn startup.");
        var player = Game.Current.GetCurrentPlayer();
        Assert.That(player.Gold, Is.EqualTo(gold), "No startup income or hero cost was replayed.");
        Assert.That(player.GetArmies().Count(army => army is Wism.Client.MapObjects.Hero), Is.EqualTo(heroes), "No startup hero was replayed.");
        var production = ProductionPanel();
        Assert.That(production == null || !production.activeInHierarchy, Is.True, "No replayed production panel.");
    }

    // Answers startup dialogs (announcement, optional hero offer, production panel) every frame
    // until the condition holds. Fails on halt or after a bounded wall-clock deadline.
    private IEnumerator DriveStartupUntil(Func<bool> until, Action perFrame, float seconds = 30f)
    {
        var deadline = Time.realtimeSinceStartup + seconds;
        while (!until())
        {
            Assert.That(unity.IsExecutionHalted, Is.False, () => "Halted during startup: " + unity.FaultSummary);
            Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "Turn startup did not settle.");
            perFrame?.Invoke();
            Assets.Scripts.Tests.PlayMode.Common.WismTestAction.AcknowledgeTurnAnnouncementIfPending(input);
            var hero = GameObject.FindGameObjectWithTag("SolicitInputPanel")?.GetComponent<SolicitInput>();
            if (hero != null && hero.IsInitialized())
            {
                hero.SetInputText("Lowenbrau");
                hero.Ok();
            }
            var production = GameObject.FindGameObjectWithTag("CityProductionPanel");
            if (production != null && production.activeInHierarchy)
                production.GetComponent<CityProduction>().OnExitClick();
            yield return null;
        }
    }

    // Each test returns saves to the isolated root itself, including on assertion failure; the
    // static field survives a recovery scene reload, so restoring it after reload is correct.
    private sealed class SaveDirectoryScope : IDisposable
    {
        private readonly string previous;
        private bool disposed;

        public SaveDirectoryScope(string name)
        {
            previous = PlayModeSaveIsolation.ActiveRootOrThrow();
            Directory = PlayModeSaveIsolation.CreateTestDirectory(name);
            PersistanceManager.SaveDirectory = Directory;
        }

        public string Directory { get; }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            PersistanceManager.SaveDirectory = previous;
        }
    }

    private static IEnumerator Press(string buttonName)
    {
        var button = GameObject.Find(buttonName)?.GetComponent<Button>();
        Assert.That(button, Is.Not.Null, buttonName);
        Assert.That(button.interactable, Is.True, buttonName);
        ExecuteEvents.Execute(button.gameObject, new PointerEventData(EventSystem.current), ExecuteEvents.pointerClickHandler);
        yield return null;
    }

    private static UnityManager FindManager() =>
        GameObject.FindGameObjectWithTag("UnityManager")?.GetComponent<UnityManager>();

    private void RebindManagers()
    {
        unity = FindManager();
        manager = unity.GetComponent<GameManager>();
        input = unity.GetComponent<InputManager>();
    }

    private static string AutosavePath(string directory) => Path.Combine(directory, HumanTurnAutosave.Filename);

    private static byte[] AutosaveBytes(string directory) =>
        File.Exists(AutosavePath(directory)) ? File.ReadAllBytes(AutosavePath(directory)) : null;

    private static long? AutosaveGenerationTurn(string directory, bool previous)
    {
        if (!File.Exists(AutosavePath(directory))) return null;
        return new HumanTurnAutosave(directory, PersistanceManager.SaveAuthorization).ReadGeneration(previous)?.Turn;
    }

    private static long? AutosaveGenerationTurnFromBytes(byte[] bytes)
    {
        if (bytes == null) return null;
        var copy = PlayModeSaveIsolation.CreateTestDirectory("autosave-before");
        File.WriteAllBytes(AutosavePath(copy), bytes);
        return AutosaveGenerationTurn(copy, false);
    }

    // Test assembly access only: preserve the production exception type and stack for assertions.
    private static object InvokeRecoveryFixture(Func<object> invoke)
    {
        try { return invoke(); }
        catch (System.Reflection.TargetInvocationException error) when (error.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }
}

// Teardown fault controls: an unproven manager teardown must never restore the player's save folder.
// Only failure paths run here; the success path is the assembly's own OneTimeTearDown.
public sealed class PlayModeSaveIsolationTeardownTests
{
    [Test]
    public void Teardown_DestroyFailureKeepsSavesIsolatedAndFails()
    {
        var root = PlayModeSaveIsolation.ActiveRootOrThrow();
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() => PlayModeSaveIsolation.ReleaseIsolation(
                () => throw new IOException("synthetic destroy failure"), () => 0));
            Assert.That(error.InnerException, Is.TypeOf<IOException>());
            Assert.That(PersistanceManager.SaveDirectory, Is.EqualTo(root), "The redirect stays on the isolated root.");
            Assert.That(PlayModeSaveIsolation.ActiveRootOrThrow(), Is.EqualTo(root), "Isolation stays active.");
        }
        finally
        {
            PlayModeSaveIsolation.EnsureIsolated();
        }
    }

    [Test]
    public void Teardown_SurvivingManagerKeepsSavesIsolatedAndFails()
    {
        var root = PlayModeSaveIsolation.ActiveRootOrThrow();
        bool destroyed = false;
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() => PlayModeSaveIsolation.ReleaseIsolation(
                () => destroyed = true, () => 1));
            Assert.That(destroyed, Is.True);
            Assert.That(error.Message, Does.Contain("survived"));
            Assert.That(PersistanceManager.SaveDirectory, Is.EqualTo(root), "The redirect stays on the isolated root.");
            Assert.That(PlayModeSaveIsolation.ActiveRootOrThrow(), Is.EqualTo(root), "Isolation stays active.");
        }
        finally
        {
            PlayModeSaveIsolation.EnsureIsolated();
        }
    }
}
