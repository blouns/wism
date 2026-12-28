using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.MapObjects;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator CampaignSave_TurnStartsCancelAndRestorePreviousWithoutRotating()
    {
        using (var saves = new SaveDirectoryScope("normal-turn-starts"))
        {
            yield return SavePermitTestWait.Until(unity, "Turn start");
            var first = Game.Current.GetCurrentPlayer();
            var gold = first.Gold;
            Assert.That(PersistanceManager.SaveHumanTurnStart(unity), Is.True);
            PersistanceManager.Save("WISM8.SAV", "Manual save", unity);
            var manual = Path.Combine(saves.Directory, "WISM8.SAV");
            var original = File.ReadAllBytes(manual);
            manager.EndTurn();
            yield return WaitFor(() => Game.Current.GetCurrentPlayer() != first);
            var second = Game.Current.GetCurrentPlayer();
            yield return DriveStartupUntil(() => unity.HasCurrentSavePermit(), null);
            var path = AutosavePath(saves.Directory);
            var pair = File.ReadAllBytes(path);
            unity.InteractiveUI = true;
            yield return null;
            yield return Click(MenuPoint("OpenGameMenu"));
            yield return Click(MenuPoint("LoadGame"));
            var picker = unity.SaveLoadPicker;
            yield return WaitFor(() => input.InputMode == InputMode.LoadGamePicker && picker.IsInitialized());
            Button ButtonNamed(string name) => picker.transform.Find(name).GetComponent<Button>();
            yield return PressJourneyButton(ButtonNamed("Autosaves"));
            Assert.That(ButtonNamed("LatestTurn").GetComponentInChildren<Text>().text, Does.Contain(second.Clan.ShortName));
            Assert.That(ButtonNamed("PreviousTurn").GetComponentInChildren<Text>().text, Does.Contain(first.Clan.ShortName));
            Assert.That(ButtonNamed("LoadButton").interactable, Is.False);
            yield return PressJourneyButton(ButtonNamed("LatestTurn"));
            yield return PressJourneyButton(ButtonNamed("CancelButton"));
            Assert.That(ButtonNamed("Button8").gameObject.activeInHierarchy, Is.True);
            Assert.That(ButtonNamed("LoadButton").interactable, Is.False);
            Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(second));
            yield return PressJourneyKey(Key.A);
            yield return PressJourneyKey(Key.Digit2);
            Assert.That(ButtonNamed("LoadButton").interactable, Is.True);
            yield return PressJourneyKey(Key.R);
            yield return WaitFor(() => Game.Current.GetCurrentPlayer().Clan.ShortName == first.Clan.ShortName &&
                input.InputMode == InputMode.Game && unity.HasCurrentSavePermit());
            Assert.That(Game.Current.GetCurrentPlayer().Gold, Is.EqualTo(gold));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(pair));
            Assert.That(File.ReadAllBytes(manual), Is.EqualTo(original));
        }
    }

    [UnityTest]
    public IEnumerator CampaignSave_EditingLastFieldCannotOverwriteThePreviouslySelectedSlot()
    {
        var directory = Path.Combine(Application.temporaryCachePath, "SlotTarget-" + Guid.NewGuid().ToString("N"));
        var previousDirectory = PersistanceManager.SaveDirectory;
        var previousSnapshot = PersistanceManager.GetLastSnapshot();
        try
        {
            PersistanceManager.SaveDirectory = directory;
            yield return SavePermitTestWait.Until(unity, "Existing second slot");
            PersistanceManager.Save("WISM2.SAV", "Keep this save", unity);
            var secondPath = Path.Combine(directory, "WISM2.SAV");
            var original = File.ReadAllBytes(secondPath);
            unity.InteractiveUI = true;
            yield return null;
            yield return PressJourneyKey(Key.S);
            var picker = unity.SaveLoadPicker;
            yield return WaitFor(() => input.InputMode == InputMode.SaveGamePicker && picker.IsInitialized());
            Assert.That(picker.SelectedIndex, Is.EqualTo(-1));
            yield return PressJourneyButton(picker.transform.Find("Button2").GetComponent<Button>());
            Assert.That(picker.SelectedIndex, Is.EqualTo(1));
            var previous = picker.transform.Find("Filename2").GetComponent<InputField>();
            var last = picker.transform.Find("Filename8").GetComponent<InputField>();
            EventSystem.current.SetSelectedGameObject(last.gameObject);
            yield return null;
            Assert.That(picker.SelectedIndex, Is.EqualTo(7), "Focus must work before the first edit.");
            last.text = "New eighth save";
            previous.onEndEdit.Invoke(previous.text);
            Assert.That(picker.SelectedIndex, Is.EqualTo(7), "Late blur must not re-arm the old slot.");
            yield return PressJourneyButton(picker.GetComponentsInChildren<Button>().Single(button => button.GetComponentInChildren<Text>()?.text == "Save 8"));
            yield return WaitFor(() => input.InputMode == InputMode.Game);
            Assert.That(File.ReadAllBytes(secondPath), Is.EqualTo(original));
            Assert.That(File.ReadAllText(Path.Combine(directory, "WISM8.SAV")), Does.Contain("New eighth save"));
        }
        finally
        {
            PersistanceManager.SaveDirectory = previousDirectory;
            typeof(PersistanceManager).GetMethod("SetLastSnapshot", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                .Invoke(null, new object[] { previousSnapshot });
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [UnityTest]
    public IEnumerator CampaignSave_RejectedLoadPreservesActiveGameAndReturnsControl()
        => RejectedLoadJourney(new[] { "malformed", "missing-core", "camera", "world", "deleted", "tampered", "future-format", "invalid-format" }, true);

    [UnityTest]
    public IEnumerator CampaignSave_InvalidRandomRefusedBeforeMutation()
        => RejectedLoadJourney(new[] { "deep-random" }, false);

    [UnityTest]
    public IEnumerator CampaignSave_InvalidCityRefusedBeforeMutation()
        => RejectedLoadJourney(new[] { "deep-city" }, false);

    private IEnumerator RejectedLoadJourney(string[] failures, bool loadLegacy)
    {
        var directory = Path.Combine(Application.temporaryCachePath, "LoadRecovery-" + Guid.NewGuid().ToString("N"));
        var previousDirectory = PersistanceManager.SaveDirectory;
        var previousSnapshot = PersistanceManager.GetLastSnapshot();
        var previousModPath = Wism.Client.Modules.ModFactory.ModPath;
        var previousManagerModPath = manager.ModPath;
        var previousReport = Assets.Scripts.UnityGame.ModKit.UnityModKitRuntimeSelection.LastReport;
        try
        {
            Wism.Client.Modules.ModFactory.ModPath = Path.GetFullPath(previousModPath);
            manager.ModPath = Wism.Client.Modules.ModFactory.ModPath;
            var runningReport = new Assets.Scripts.UnityGame.ModKit.UnityModKitSelectionReport();
            Assets.Scripts.UnityGame.ModKit.UnityModKitRuntimeSelection.Set(runningReport);
            PersistanceManager.SaveDirectory = directory;
            yield return SavePermitTestWait.Until(unity, "Load recovery fixture save");
            PersistanceManager.Save("WISM1.SAV", "Load recovery", unity);
            var path = Path.Combine(directory, "WISM1.SAV");
            var valid = File.ReadAllText(path);
            var game = Game.Current;
            var modPath = Wism.Client.Modules.ModFactory.ModPath;
            var worldPath = Wism.Client.Modules.ModFactory.WorldPath;
            var packs = Wism.Client.Modules.ModFactory.ActiveFeaturePackIds.ToArray();
            yield return new WaitForLastCommand(manager.ControllerProvider);
            unity.InteractiveUI = true;
            yield return null;
            var camera = Camera.main.transform.position;
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
            foreach (var failure in failures)
            {
                var json = Wism.Client.Data.SaveFileFormat.Read(valid);
                if (failure == "tampered")
                {
                    json = Newtonsoft.Json.Linq.JObject.Parse(valid);
                    json["Payload"] = "X" + (string)json["Payload"];
                }
                if (failure == "missing-core") json["WismGameEntity"] = null;
                if (failure == "future-format") json["SaveFormat"]["SchemaVersion"] = Wism.Client.Data.SaveFileFormat.CurrentVersion + 1;
                if (failure == "invalid-format") json["SaveFormat"]["SchemaVersion"] = "one";
                if (failure == "camera") json["CameraPosition"] = new Newtonsoft.Json.Linq.JArray(1);
                if (failure == "deep-random") json["WismGameEntity"]["Random"] = null;
                if (failure == "deep-city") json["WismGameEntity"]["World"]["Cities"][0]["X"] = -1;
                if (failure == "world")
                {
                    json["ModKitSelection"] = null;
                    json["WismGameEntity"]["ModKitSelection"] = null;
                    json["WorldName"] = "UnavailableSaveWorld";
                    json["WismGameEntity"]["World"]["Name"] = "UnavailableSaveWorld";
                }
                File.WriteAllText(path, failure == "malformed"
                    ? "{\"DisplayName\":\"Broken save\",\"WismGameEntity\":" : json.ToString());
                var originalBytes = File.ReadAllBytes(path);
                yield return Click(MenuPoint("OpenGameMenu"));
                yield return Click(MenuPoint("LoadGame"));
                yield return WaitFor(() => input.InputMode == InputMode.LoadGamePicker && unity.SaveLoadPicker.IsInitialized());
                var picker = unity.SaveLoadPicker;
                yield return PressJourneyButton(picker.GetComponentsInChildren<Button>().Single(button => button.name == "Button1"));
                if (failure == "deleted") File.Delete(path);
                yield return PressJourneyButton(picker.GetComponentsInChildren<Button>().Single(button => button.GetComponentInChildren<Text>()?.text == "Load 1"));
                yield return WaitFor(() => input.InputMode == InputMode.Game && input.CanAcceptGameplayInput,
                        () => $"Load rejection={failure}; mode={input.InputMode}; picker={picker.OkCancelResult}");
                Assert.That(Game.Current, Is.SameAs(game), failure);
                Assert.That(PersistanceManager.GetLastSnapshot(), Is.SameAs(previousSnapshot), failure);
                Assert.That(Camera.main.transform.position, Is.EqualTo(camera), failure);
                Assert.That(UnityEngine.SceneManagement.SceneManager.GetActiveScene().path, Is.EqualTo(scene), failure);
                Assert.That(Wism.Client.Modules.ModFactory.ModPath, Is.EqualTo(modPath), failure);
                Assert.That(manager.ModPath, Is.EqualTo(modPath), failure);
                Assert.That(Assets.Scripts.UnityGame.ModKit.UnityModKitRuntimeSelection.LastReport, Is.SameAs(runningReport), failure);
                Assert.That(Wism.Client.Modules.ModFactory.WorldPath, Is.EqualTo(worldPath), failure);
                Assert.That(Wism.Client.Modules.ModFactory.ActiveFeaturePackIds, Is.EqualTo(packs), failure);
                if (failure != "deleted") Assert.That(File.ReadAllBytes(path), Is.EqualTo(originalBytes), failure);
                var messagePrefix = failure == "tampered" ? "Save integrity or format check failed." :
                    failure == "deep-random" ? "Invalid campaign state" :
                    failure == "deep-city" ? "Invalid city position" :
                    failure == "world" ? "This build lacks the scene for UnavailableSaveWorld. Use a build with that world or choose another save." :
                    failure == "future-format" ? "This save requires a newer WISM save reader." :
                    failure == "invalid-format" ? "This save has an invalid compatibility version." :
                    failure == "missing-core" ? "This save is missing its campaign data." : "Could not load the game.";
                Assert.That(GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>().text,
                    Does.StartWith(messagePrefix), failure);
                Assert.That(unity.IsExecutionHalted, Is.False, failure + ": a preflight refusal must not fault.");
                Assert.That(PersistanceManager.SaveAuthorization.IsFaulted, Is.False, failure);
                yield return WaitFor(() => unity.HasCurrentSavePermit(),
                    () => failure + ": a preflight refusal must keep the game saveable; " + SavePermitTestWait.Describe(unity));
                PersistanceManager.Save("WISM2.SAV", "Recovery check", unity);
                Assert.That(Wism.Client.Data.SaveFileFormat.Read(File.ReadAllText(Path.Combine(directory, "WISM2.SAV")))["WismGameEntity"],
                    Is.Not.Null, failure);
            }
            if (!loadLegacy) yield break;
            var legacy = Wism.Client.Data.SaveFileFormat.Read(valid);
            legacy.Remove("SaveFormat");
            // Unversioned saves predate the persisted recruitment order.
            ((Newtonsoft.Json.Linq.JObject)legacy["WismGameEntity"]).Remove("HeroRecruitment");
            File.WriteAllText(path, legacy.ToString());
            var legacyBytes = File.ReadAllBytes(path);
            yield return Click(MenuPoint("OpenGameMenu"));
            yield return Click(MenuPoint("LoadGame"));
            yield return WaitFor(() => input.InputMode == InputMode.LoadGamePicker && unity.SaveLoadPicker.IsInitialized());
            yield return PressJourneyButton(unity.SaveLoadPicker.GetComponentsInChildren<Button>().Single(button => button.name == "Button1"));
            yield return PressJourneyButton(unity.SaveLoadPicker.GetComponentsInChildren<Button>().Single(button => button.GetComponentInChildren<Text>()?.text == "Load 1"));
            yield return WaitFor(() => !ReferenceEquals(Game.Current, game) && input.InputMode == InputMode.Game && input.CanAcceptGameplayInput);
            Assert.That(PersistanceManager.GetLastSnapshot().DisplayName, Is.EqualTo("Load recovery"));
            Assert.That(PersistanceManager.GetLastSnapshot().SaveFormat.SchemaVersion, Is.EqualTo(Wism.Client.Data.SaveFileFormat.CurrentVersion));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(legacyBytes), "Loading must not rewrite legacy saves.");
        }
        finally
        {
            PersistanceManager.SaveDirectory = previousDirectory;
            Wism.Client.Modules.ModFactory.ModPath = previousModPath;
            Wism.Client.Modules.ModFactory.ResetCache();
            manager.ModPath = previousManagerModPath;
            Assets.Scripts.UnityGame.ModKit.UnityModKitRuntimeSelection.Set(previousReport);
            typeof(PersistanceManager).GetMethod("SetLastSnapshot", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                .Invoke(null, new object[] { previousSnapshot });
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [UnityTest, UnityPlatform(RuntimePlatform.WindowsEditor)]
    public IEnumerator CampaignSave_StorageFailureReturnsControlAndCanRetryFromPicker()
    {
        var directory = Path.Combine(Application.temporaryCachePath, "SaveRecovery-" + Guid.NewGuid().ToString("N"));
        var previousDirectory = PersistanceManager.SaveDirectory;
        try
        {
            PersistanceManager.SaveDirectory = directory;
            yield return SavePermitTestWait.Until(unity, "Storage failure fixture save");
            PersistanceManager.Save("WISM1.SAV", "Original save", unity);
            var path = Path.Combine(directory, "WISM1.SAV");
            var original = File.ReadAllBytes(path);
            var game = Game.Current;
            yield return new WaitForLastCommand(manager.ControllerProvider);
            unity.InteractiveUI = true;
            yield return null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using (var reader = attempt == 0
                    ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null)
                {
                    yield return Click(MenuPoint("OpenGameMenu"));
                    Assert.That(MenuButton("SaveGame").interactable, Is.True);
                    yield return Click(MenuPoint("SaveGame"));
                    yield return WaitFor(() => input.InputMode == InputMode.SaveGamePicker && unity.SaveLoadPicker.IsInitialized(),
                        () => $"Open save picker attempt={attempt}; mode={input.InputMode}; canInput={input.CanAcceptGameplayInput}");
                    var picker = unity.SaveLoadPicker;
                    yield return PressJourneyButton(picker.GetComponentsInChildren<Button>().Single(button => button.name == "Button1"));
                    picker.transform.Find("Filename1").GetComponent<InputField>().text = "Recovered save";
                    yield return PressJourneyButton(picker.GetComponentsInChildren<Button>().Single(button => button.GetComponentInChildren<Text>()?.text == "Save 1"));
                    yield return WaitFor(() => input.InputMode == InputMode.Game && input.CanAcceptGameplayInput,
                        () => $"Recover from save attempt={attempt}; mode={input.InputMode}; picker={picker.OkCancelResult}");
                    Assert.That(Game.Current, Is.SameAs(game));
                    Assert.That(picker.gameObject.activeSelf, Is.False);
                    if (attempt == 0)
                    {
                        Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
                        Assert.That(GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>().text,
                            Does.StartWith("Could not save the game."));
                    }
                }
            }
            Assert.That(File.ReadAllText(path), Does.Contain("Recovered save"));
            Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1));
        }
        finally
        {
            PersistanceManager.SaveDirectory = previousDirectory;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [UnityTest, UnityPlatform(RuntimePlatform.WindowsEditor)]
    public IEnumerator CampaignSave_BlockedReplacementPreservesPreviousSaveAndRecovers()
    {
        var directory = Path.Combine(Application.temporaryCachePath, "SaveSafety-" + Guid.NewGuid().ToString("N"));
        var previousDirectory = PersistanceManager.SaveDirectory;
        try
        {
            PersistanceManager.SaveDirectory = directory;
            yield return SavePermitTestWait.Until(unity, "Blocked replacement fixture save");
            PersistanceManager.Save("WISM1.SAV", "Before replacement", unity);
            var path = Path.Combine(directory, "WISM1.SAV");
            var original = File.ReadAllBytes(path);
            // Writing is allowed, but replacement is blocked by this open reader.
            using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Assert.Throws<IOException>(() => PersistanceManager.Save("WISM1.SAV", "After replacement", unity));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(original), "A failed commit must preserve the previous save byte for byte.");
            }
            Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1), "Failed temporary writes must be cleaned up.");
            PersistanceManager.Save("WISM1.SAV", "After replacement", unity);
            Assert.That(File.ReadAllBytes(path), Is.Not.EqualTo(original));
            Assert.That(File.ReadAllText(path), Does.Contain("After replacement"));
            Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1));
        }
        finally
        {
            PersistanceManager.SaveDirectory = previousDirectory;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        yield return null;
    }

    [UnityTest] public IEnumerator CampaignSave_ResumeRedirectBattle1024() => SaveResumeRedirectBattle(1024, 768);
    [UnityTest] public IEnumerator CampaignSave_ResumeRedirectBattle1280() => SaveResumeRedirectBattle(1280, 720);
    [UnityTest] public IEnumerator CampaignSave_ResumeRedirectBattle1920() => SaveResumeRedirectBattle(1920, 1080);

    private IEnumerator SaveResumeRedirectBattle(int width, int height)
    {
        var directory = Path.Combine(Application.temporaryCachePath, "SaveJourney-" + Guid.NewGuid().ToString("N"));
        var previousDirectory = PersistanceManager.SaveDirectory;
        var previousSnapshot = PersistanceManager.GetLastSnapshot();
        int originalWidth = Screen.width, originalHeight = Screen.height;
        try
        {
            PersistanceManager.SaveDirectory = directory;
            ApplyViewport(width, height);
            yield return WaitFor(() => Screen.width == width && Screen.height == height);
            AssertBatchWindowless();
            // Seed a two-city realm and a bounded battle; all journey actions use devices.
            var seededCity = World.Current.GetCities().Single(city => city.ShortName == "Deserton");
            foreach (var defender in seededCity.MusterArmies().ToArray()) defender.Kill();
            hero.Player.ClaimCity(seededCity);
            Assert.That(hero.Player.GetCities(), Does.Contain(seededCity));
            var enemy = Game.Current.Players[1];
            enemy.HireHero(enemy.Capitol.Tile);
            enemy.GetArmies().OfType<Hero>().Single().Strength = 1;
            enemy.Capitol.Defense = 0;
            hero.Strength = 9;
            yield return OpenProductionWithDevice(false);
            var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
            yield return PressProductionControl(picker, "ArmyButton1");
            yield return PressProductionControl(picker, "ProdButton");
            yield return WaitFor(() => input.CanAcceptGameplayInput && input.InputMode == InputMode.Game &&
                Game.Current.GetCurrentPlayer().Capitol.Barracks.ProducingArmy());
            var training = Game.Current.GetCurrentPlayer().Capitol.Barracks.ArmyInTraining.ArmyInfo.ShortName;
            // The production commands invalidated the permit; the picker save needs the next committed idle.
            yield return SavePermitTestWait.Until(unity, "Journey picker save");

            yield return PressJourneyKey(Key.S);
            yield return WaitFor(() => input.InputMode == InputMode.SaveGamePicker && unity.SaveLoadPicker.IsInitialized());
            var savePicker = unity.SaveLoadPicker;
            var rows = savePicker.GetComponentsInChildren<Button>().Where(button => button.name.StartsWith("Button", StringComparison.Ordinal)).ToArray();
            Assert.That(rows.Length, Is.EqualTo(8));
            Assert.That(rows.All(button => button.IsInteractable()), Is.True, "Every empty slot must allow the first save.");
            yield return PressJourneyButton(rows.Single(button => button.name == "Button3"));
            yield return PressJourneyButton(savePicker.GetComponentsInChildren<Button>().Single(button => button.GetComponentInChildren<Text>()?.text == "Save 3"));
            var savePath = Path.Combine(directory, "WISM3.SAV");
            yield return WaitFor(() => File.Exists(savePath) && input.InputMode == InputMode.Game);
            Assert.That(Directory.GetFiles(directory).Select(Path.GetFileName), Is.EqualTo(new[] { "WISM3.SAV" }));

            yield return OpenProductionWithDevice(false);
            yield return PressProductionControl(picker, "StopButton");
            yield return WaitFor(() => !Game.Current.GetCurrentPlayer().Capitol.Barracks.ProducingArmy());
            yield return PressProductionControl(picker, "ExitButton");
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.LeftShift, Key.L));
            yield return null;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return WaitFor(() => input.InputMode == InputMode.LoadGamePicker && savePicker.IsInitialized());
            rows = savePicker.GetComponentsInChildren<Button>().Where(button => button.name.StartsWith("Button", StringComparison.Ordinal)).ToArray();
            Assert.That(rows.Where(button => button.IsInteractable()).Select(button => button.name), Is.EqualTo(new[] { "Button3" }));
            yield return PressJourneyButton(rows.Single(button => button.name == "Button3"));
            yield return PressJourneyButton(savePicker.GetComponentsInChildren<Button>().Single(button => button.GetComponentInChildren<Text>()?.text == "Load 3"));
            yield return WaitFor(() => Game.IsInitialized() && Game.Current.GetCurrentPlayer().Capitol.Barracks.ProducingArmy() && input.CanAcceptGameplayInput);
            Assert.That(Game.Current.GetCurrentPlayer().Capitol.Barracks.ArmyInTraining.ArmyInfo.ShortName, Is.EqualTo(training));
            hero = Game.Current.GetCurrentPlayer().GetArmies().OfType<Hero>().Single();

            yield return OpenProductionWithDevice(false);
            var destination = World.Current.GetCities().Single(city => city.ShortName == "Deserton");
            yield return PressProductionControl(picker, "ArmyButton1");
            yield return PressProductionControl(picker, "LocButton");
            Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.SelectDestination));
            var worldPoint = ScreenPoint(destination.Tile);
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = worldPoint }, hits);
            TestContext.Progress.WriteLine($"Redirect world point={worldPoint}; screen={Screen.width}x{Screen.height}; hits={string.Join(",", hits.Select(hit => hit.gameObject.name))}");
            // Retain direct-map coverage at larger resolutions; exercise the
            // minimap destination workflow in the compact layout.
            var destinationPoint = Screen.width == 1024 ? ProductionMinimapPoint(destination) : worldPoint;
            hits.Clear();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = destinationPoint }, hits);
            if (Screen.width == 1024)
            {
                Assert.That(hits, Is.Not.Empty, "Destination marker must have a UI recipient.");
                Assert.That(ExecuteEvents.GetEventHandler<IPointerDownHandler>(hits[0].gameObject)
                    ?.GetComponent<MinimapInteraction>(), Is.Not.Null,
                    "The winning pointer recipient must be the minimap.");
            }
            yield return Click(destinationPoint);
            yield return WaitFor(() => input.InputMode == InputMode.UI,
                () => $"Redirect destination={ScreenPoint(destination.Tile)} screen={Screen.width}x{Screen.height}; mode={input.InputMode}; action={input.LastPrimaryAction}");
            yield return WaitFor(() => Game.Current.GetCurrentPlayer().Capitol.Barracks.ArmyInTraining?.DestinationCity == destination);
            yield return PressProductionControl(picker, "ExitButton");
            yield return AttackCapitalWithDevice();
            Trace("campaign.save-resume-redirect-battle", ScreenPoint(hero.Tile));
            Capture("campaign-save-resume-redirect-battle");
        }
        finally
        {
            PersistanceManager.SaveDirectory = previousDirectory;
            typeof(PersistanceManager).GetMethod("SetLastSnapshot", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                .Invoke(null, new object[] { previousSnapshot });
            ApplyViewport(originalWidth, originalHeight);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private IEnumerator PressJourneyButton(Button button)
    {
        Assert.That(button.IsInteractable(), Is.True, button.name);
        Canvas.ForceUpdateCanvases();
        var canvas = button.GetComponentInParent<Canvas>();
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var rect = button.GetComponent<RectTransform>();
        yield return Click(RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center)));
        yield return null;
    }

    private IEnumerator AttackCapitalWithDevice()
    {
        // Let LateUpdate apply the resized viewport before computing device coordinates.
        yield return null;
        var city = Game.Current.Players[1].Capitol;
        if (!Game.Current.ArmiesSelected())
        {
            yield return Click(ScreenPoint(hero.Tile));
            yield return WaitFor(() => Game.Current.ArmiesSelected(),
                () => $"Select hero after viewport layout: {input.LastPrimaryAction}; mode={input.InputMode}");
        }
        var adjacent = World.Current.Map[city.X - 1, city.Y];
        var follow = Camera.main.GetComponent<CameraFollow>();
        var selectionFocus = typeof(CameraFollow).GetField("selectionFocus",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.That(selectionFocus, Is.Not.Null);
        // Selection starts a smooth pan; map coordinates must use the settled view.
        yield return null;
        yield return WaitFor(() => selectionFocus.GetValue(follow) == null,
            () => "Selection camera pan must finish before the next map click.");
        yield return Click(ScreenPoint(adjacent));
        yield return WaitFor(() => hero.Tile == adjacent);
        yield return new WaitForLastCommand(manager.ControllerProvider);
        yield return null;
        yield return Click(ScreenPoint(city.Tile));
        Assert.That(input.LastPrimaryAction, Is.EqualTo("army.attack"),
            $"mode={input.InputMode}; moves={hero.MovesRemaining}; hero={hero.X},{hero.Y}; city={city.X},{city.Y}; selected={Game.Current.ArmiesSelected()}");
        yield return WaitFor(() => city.Player == hero.Player);
        Assert.That(hero.IsDead, Is.False);
        yield return new WaitForLastCommand(manager.ControllerProvider);
        yield return WaitFor(() => input.InputMode == InputMode.UI &&
            GameObject.FindGameObjectWithTag("CityProductionPanel") != null,
            () => "Captured city must offer its production picker.");
        var capturedPicker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        yield return PressProductionControl(capturedPicker, "ExitButton");
        yield return WaitFor(() => input.InputMode == InputMode.Game, () => "Captured-city picker Exit must return map control.");
    }
}
