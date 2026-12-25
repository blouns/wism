using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Assets.Scripts.Managers;
using Assets.Scripts.Telemetry;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.Diagnostics;
using Wism.Client.Modules.Infos;
using Object = UnityEngine.Object;
using Recorder = NativeAiResponsivenessRecorder;

public sealed partial class GameSetupPointerMatrixTests
{
    [UnityTest, Category("NativeAiResponsivenessWitness")]
    public IEnumerator NativeAiWitness_Illuria400_RetainedLoopAndSyntheticUiDispatch()
    {
        return NativeAiWitnessRun(false, false);
    }

    [UnityTest, Timeout(330000), Category("NativeAiFixedWorkWitness")]
    public IEnumerator NativeAiFixedWork_Illuria400_ThreeCompletedTurns() => NativeAiWitnessRun(true, false);

    [UnityTest, Timeout(330000), Category("NativeAiFixedWorkWitness")]
    public IEnumerator NativeAiFixedWork_MidgameSave_ThreeCompletedTurns() => NativeAiWitnessRun(true, true);

    private IEnumerator NativeAiWitnessRun(bool fixedWork, bool midgame)
    {
        var setupWall = System.Diagnostics.Stopwatch.StartNew();
        var args = Environment.GetCommandLineArgs();
        string output = NativeAiOutput(args);
        string rawPath = Path.Combine(output, "native-ai-raw.jsonl");
        string reportPath = Path.Combine(output, "native-ai-summary.json");
        Assert.That(File.Exists(rawPath) || File.Exists(reportPath), Is.False, "Fresh admitted output only");
        Assert.That(args.Contains("-wism-profile") || args.Contains("-wism-autoplay"), Is.False);
        Assert.That(PlaytestPerformance.Instance, Is.Null);
        Assert.That(PerformanceProbe.Current, Is.Null, "Do not displace another observer");
        Assert.That(SystemInfo.graphicsDeviceType, Is.Not.EqualTo(UnityEngine.Rendering.GraphicsDeviceType.Null));
        var previousProbe = PerformanceProbe.Current;
        var data = new Recorder();
        NativeAiFixedWorkEvidence fixedEvidence = null;
        var probe = new PerformanceProbe(sample => {
            data.Scope(sample);
            if (sample.Name == "ai-plan-total") fixedEvidence?.EndPlan();
        }, name => { if (name == "ai-plan-total") fixedEvidence?.BeginPlan(); });
        var report = new JObject { ["Status"] = "Incomplete", ["Schema"] = 1,
            ["Scope"] = "Synthetic dense Illuria; real native startup, retained AI and commands; synthetic EventSystem UI target",
            ["WholePlanTotalAvailable"] = false,
            ["InputScope"] = "Main-thread scheduled virtual mouse; not hardware arrival, map command or product-control latency",
            ["ObservationLimitSeconds"] = fixedWork ? 300 : 120,
            ["UnityVersion"] = Application.unityVersion,
            ["GraphicsDevice"] = SystemInfo.graphicsDeviceName,
            ["GraphicsApi"] = SystemInfo.graphicsDeviceType.ToString() };
        NativeAiFixedWorkBeforeClock beforeClock = null;
        FileStream inputGuard = null;
        JObject loadedExpected = null;
        string midgamePath = null, midgameHash = null;
        int loadCommandId = -1;
        report["FixedWork"] = fixedWork;
        report["RequestedCompletedEndTurns"] = fixedWork ? 3 : 0;
        report["Scenario"] = midgame ? "Pinned native midgame tail (first turn may be partial)" : "Dense synthetic400";
        report["PlanningContract"] = "Fixed work requires one ai-plan-total scope per decision. Nested span/tick never substitute; controller cleanup included, provider queueing excluded.";
        float oldScale = Time.timeScale, oldFixed = Time.fixedDeltaTime;
        UnityManager unity = null;
        NativeAiResponsivenessClock clock = null;
        GameObject observerObject = null, overlay = null;
        int attempted = 0, callbacks = 0, pending = 0;
        bool observationStopped = false;
        int pressFrame = 0, releaseFrame = -1;
        double pressAt = 0, releaseAt = 0, intendedAt = 0;
        JArray identities = null;
        string dataIdentity = null;
        var gcBefore = Enumerable.Range(0, GC.MaxGeneration + 1).Select(GC.CollectionCount).ToArray();
        try
        {
            yield return SetViewport(1280, 720);
            Time.timeScale = 0;
            var settings = AutonomousPlaytest.Settings();
            settings.ObserveAiMovement = false;
            settings.ShowAiCombat = false;
            if (midgame)
            {
                midgamePath = Environment.GetEnvironmentVariable("WISM_FIXED_WORK_SAVE");
                midgameHash = Environment.GetEnvironmentVariable("WISM_FIXED_WORK_SAVE_SHA256");
                Assert.That(!string.IsNullOrWhiteSpace(midgamePath) && Path.IsPathRooted(midgamePath), Is.True);
                Assert.That(!string.IsNullOrWhiteSpace(midgameHash) && midgameHash.Length == 64, Is.True);
                midgamePath = Path.GetFullPath(midgamePath);
                Assert.That(midgamePath.StartsWith(Path.GetFullPath(Application.persistentDataPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase), Is.False, "Only an admitted artifact copy, never a human save");
                for (FileSystemInfo item = new FileInfo(midgamePath); item != null;
                    item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
                    Assert.That((item.Attributes & FileAttributes.ReparsePoint) == 0, Is.True, "Plain artifact input only");
                inputGuard = new FileStream(midgamePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                Assert.That(NativeAiFileHash(midgamePath), Is.EqualTo(midgameHash).IgnoreCase);
                loadedExpected = Wism.Client.Data.SaveFileFormat.Read(File.ReadAllText(midgamePath));
                Assert.That(loadedExpected["SaveFormat"], Is.TypeOf<JObject>(), "Real production save required; no diagnostic envelope repair");
                Assert.That(loadedExpected["PendingPlayerControls"], Is.TypeOf<JArray>());
                Assert.That(((JArray)loadedExpected["PendingPlayerControls"]).Count, Is.Zero);
                var savedCore = (JObject)loadedExpected["WismGameEntity"];
                Assert.That((int)savedCore["GameState"], Is.EqualTo((int)GameState.Ready), "Ready, deselected native tail only");
                Assert.That(savedCore["SelectedArmyIds"].Type, Is.EqualTo(JTokenType.Null));
                Assert.That(((JArray)savedCore["Players"]).All(p => !(bool)p["IsHuman"]), Is.True);
                Assert.That((int)savedCore["Players"][(int)savedCore["CurrentPlayerIndex"]]["Turn"], Is.GreaterThanOrEqualTo(10));
                settings.IsNewGame = false;
                settings.LoadFilename = midgamePath;
                report["InputSave"] = midgamePath; report["InputSaveSha256"] = midgameHash;
                report["InputScope"] = "Pinned actual native midgame save; no supplied armies, control conversion, turn or RNG reset; synthetic UI dispatch only";
            }
            UnityManager.SetNewGameSettings(settings);
            SceneManager.LoadScene("Illuria");
            yield return WaitFor(() => SceneManager.GetActiveScene().name == "Illuria" &&
                Object.FindAnyObjectByType<UnityManager>() is UnityManager candidate &&
                candidate.ExecutionMode == ExecutionMode.Bootstrap, "Native Illuria Start before bootstrap");
            unity = Object.FindAnyObjectByType<UnityManager>();
            observerObject = new GameObject("Native AI witness clock");
            clock = observerObject.AddComponent<NativeAiResponsivenessClock>();
#if UNITY_EDITOR
            Assert.That(UnityEditor.MonoImporter.GetExecutionOrder(UnityEditor.MonoScript.FromMonoBehaviour(clock)),
                Is.EqualTo(30000), "Install the explicit observer execution-order metadata");
            Assert.That(UnityEditor.MonoImporter.GetExecutionOrder(UnityEditor.MonoScript.FromMonoBehaviour(unity)),
                Is.LessThan(30000), "Observer must follow the unmodified native driver");
#endif
            bool bootstrapped = false;
            clock.Observe = () => {
                if (midgame)
                {
                    if (unity.AwaitingInitialLoad || unity.ExecutionMode != ExecutionMode.Running) return;
                    var loaded = unity.GameManager.ControllerProvider.CommandController.GetCommand(unity.LastCommandId);
                    if (!(loaded is Wism.Client.Commands.Games.LoadGameCommand) ||
                        loaded.Result != Wism.Client.Controllers.ActionState.Succeeded) return;
                    loadCommandId = loaded.Id;
                }
                else if (unity.ExecutionMode != ExecutionMode.Starting) return;
                // Stop after the real bootstrap tick, before StartTurn. No manual FixedUpdate.
                unity.enabled = false;
                Time.timeScale = 0;
                bootstrapped = true;
            };
            Time.fixedDeltaTime = .02f;
            Time.timeScale = 1;
            yield return WaitFor(() => bootstrapped || clock.Error != null, "Native bootstrap boundary");
            Assert.That(clock.Error, Is.Null);
            Assert.That(Game.IsInitialized(), Is.True);
            Assert.That(unity.ExecutionMode, Is.EqualTo(midgame ? ExecutionMode.Running : ExecutionMode.Starting));
            if (!midgame) Assert.That(Game.Current.GetAllArmies(), Is.Empty, "No AI/startup before deterministic seeding");
            else
            {
                var expected = (JObject)loadedExpected["WismGameEntity"].DeepClone(); expected.Remove("Timestamp");
                Assert.That(JToken.DeepEquals(expected, NativeAiState()), Is.True, "Exact normal native load, Timestamp only");
                Assert.That(unity.GetPendingPlayerControls(), Is.Empty);
                Assert.That(NativeAiFileHash(midgamePath), Is.EqualTo(midgameHash).IgnoreCase);
                report["InitialNativeLoadCommandId"] = loadCommandId;
                report["InitialNativeLoadExact"] = true;
            }
            Assert.That(World.Current.Map.GetLength(0), Is.EqualTo(109));
            Assert.That(World.Current.Map.GetLength(1), Is.EqualTo(156));
            Assert.That(World.Current.GetCities(), Has.Count.EqualTo(80));
            var players = Game.Current.Players.ToArray();
            Assert.That(players.Length, Is.EqualTo(8));
            Assert.That(players.All(player => !player.IsHuman && (midgame || player.Turn == 1) &&
                (midgame || player.AiDifficulty == AiDifficultyTier.Lord)), Is.True);
            Assert.That(unity.ObserveAiMovement || unity.ShowAiCombat, Is.False);
            Assert.That(unity.GetComponent<ArmyManager>().enabled && unity.GetComponent<CityManager>().enabled &&
                unity.GetComponent<InputManager>().enabled, Is.True, "Native rendering/input must remain active");
            // Existing Performance_IlluriaSeeded400Armies recipe, now at an exact pre-startup boundary.
            if (!midgame)
            {
            foreach (var city in World.Current.GetCities())
            {
                var owner = players.Contains(city.Player) ? city.Player : players.OrderBy(player =>
                    Math.Abs(player.Capitol.X - city.X) + Math.Abs(player.Capitol.Y - city.Y))
                    .ThenBy(player => player.Clan.ShortName, StringComparer.Ordinal).First();
                foreach (var army in city.MusterArmies().ToArray()) army.Kill();
                if (city.Player != owner) owner.ClaimCity(city);
                for (int i = 0; i < 5; i++) owner.ConscriptArmy(ArmyInfo.GetArmyInfo(
                    i % 2 == 0 ? "LightInfantry" : "HeavyInfantry"), city.Tile);
            }
            foreach (var player in players) player.Gold = 5000;
            Assert.That(Game.Current.GetAllArmies(), Has.Count.EqualTo(400));
            Assert.That(players.Sum(player => player.GetCities().Count), Is.EqualTo(80));
            Assert.That(World.Current.GetCities().All(city => city.Player.GetCities().Contains(city) &&
                city.Tile.GetAllArmies().Count == 5), Is.True);
            }
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var providerField = typeof(UnityManager).GetField("adaptaProvider", flags);
            var publisherField = typeof(UnityManager).GetField("socketTelemetryPublisher", flags);
            Assert.That(providerField, Is.Not.Null);
            Assert.That(publisherField, Is.Not.Null);
            var provider = providerField.GetValue(unity);
            var publisher = publisherField.GetValue(unity) as UnitySocketTelemetryPublisher;
            Assert.That(provider, Is.Not.Null);
            Assert.That(publisher, Is.Not.Null);
            Assert.That(publisher.NeedsInfluenceSnapshot, Is.False, "No Companion client or fallback transport");
            // Detect any client that connects even briefly between sampled fixed ticks.
            var clientCounter = typeof(UnitySocketTelemetryPublisher).GetField("nextClientId", flags);
            Assert.That(clientCounter, Is.Not.Null);
            Assert.That((int)clientCounter.GetValue(publisher), Is.Zero);
            var disposedField = typeof(UnitySocketTelemetryPublisher).GetField("disposed", flags);
            var listeningField = typeof(UnitySocketTelemetryPublisher).GetField("listening", flags);
            Assert.That(disposedField, Is.Not.Null);
            Assert.That(listeningField, Is.Not.Null);
            Assert.That((bool)disposedField.GetValue(publisher), Is.False);
            Assert.That((bool)listeningField.GetValue(publisher), Is.True);

            report["Settings"] = JObject.FromObject(settings);
            report["Fixture"] = new JObject { ["Seed"] = 1990, ["Clans"] = 8, ["Cities"] = 80,
                ["InitialArmies"] = Game.Current.GetAllArmies().Count, ["ArmiesPerCity"] = midgame ? 0 : 5, ["SyntheticNotEvolvedMidgame"] = !midgame,
                ["ViewportWidth"] = Screen.width, ["ViewportHeight"] = Screen.height,
                ["FixedDeltaAtAdmission"] = .02, ["VSync"] = QualitySettings.vSyncCount,
                ["TargetFps"] = Application.targetFrameRate, ["InputUpdateMode"] = InputSystem.settings.updateMode.ToString(),
                ["StandardTime"] = unity.GetComponent<GameManager>().StandardTime,
                ["WarTime"] = unity.GetComponent<GameManager>().WarTime };
            identities = NativeAiIdentities();
            dataIdentity = NativeAiDataIdentity();
            report["ManagedIdentities"] = identities;
            report["SceneAndModFilesSha256"] = dataIdentity;
            report["InitialPlayers"] = NativeAiPlayers();
            var initial = fixedWork ? NativeAiWorkState(unity) : NativeAiState();
            report["InitialFullOrderedStateAndRngSha256"] = NativeAiHash(initial.ToString(Formatting.None));

            // A test-owned, visible EventSystem target: never calls a gameplay/UI product command.
            overlay = new GameObject("Native AI synthetic latency target", typeof(Canvas), typeof(GraphicRaycaster));
            var canvas = overlay.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32760;
            var buttonObject = new GameObject("Synthetic callback", typeof(RectTransform), typeof(Image), typeof(Button));
            buttonObject.transform.SetParent(overlay.transform, false);
            var rect = (RectTransform)buttonObject.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
            rect.sizeDelta = new Vector2(64, 64);
            var button = buttonObject.GetComponent<Button>();
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() => {
                if (observationStopped) return;
                if (pending == 0 || releaseFrame < 0) { data.StopReason = "UnexpectedSyntheticCallback"; return; }
                if (Game.Current.GetCurrentPlayer().IsHuman || Game.Current.GameState == GameState.GameOver ||
                    unity.InputManager.InputMode != InputMode.AITurn)
                { data.StopReason = "SyntheticCallbackOutsideAiTurn"; return; }
                double now = data.Now;
                data.Row("input-callback", Recorder.Rounded(now), pending, Time.frameCount,
                    Recorder.Rounded(now - releaseAt), Recorder.Rounded(now - intendedAt),
                    Game.Current.GetCurrentPlayer().Clan.ShortName, unity.InputManager.InputMode.ToString());
                data.Metric("synthetic-release-to-callback", now - releaseAt);
                data.Metric("scheduled-intent-to-callback", now - intendedAt);
                callbacks++;
                pending = 0;
            });
            yield return null;
            Canvas.ForceUpdateCanvases();
            Assert.That(buttonObject.GetComponent<Image>().depth, Is.GreaterThanOrEqualTo(0));
            Vector2 point = RectTransformUtility.WorldToScreenPoint(null, rect.position);
            Assert.That(EventSystem.current, Is.Not.Null);
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
            Assert.That(hits.Count, Is.GreaterThan(0));
            Assert.That(hits[0].gameObject, Is.SameAs(buttonObject));
            PerformanceProbe.Current = probe;
            Assert.That(JToken.DeepEquals(initial, fixedWork ? NativeAiWorkState(unity) : NativeAiState()), Is.True,
                "Observer installation must not change game state/RNG (Timestamp only excluded)");
            report["ObserverInstallationStateAndRngUnchanged"] = true;

            var commands = unity.GetComponent<GameManager>().ControllerProvider.CommandController;
            int lastProcessed = unity.LastCommandId;
            int entryCommandId = lastProcessed;
            var firstPlayer = Game.Current.GetCurrentPlayer();
            int initialTurns = players.Sum(player => player.Turn);
            report["InitialLastCommandId"] = lastProcessed;
            if (fixedWork)
            {
                fixedEvidence = new NativeAiFixedWorkEvidence(unity, output, () => NativeAiWorkState(unity), initial);
                fixedEvidence.Install();
                beforeClock = observerObject.AddComponent<NativeAiFixedWorkBeforeClock>();
#if UNITY_EDITOR
                Assert.That(UnityEditor.MonoImporter.GetExecutionOrder(UnityEditor.MonoScript.FromMonoBehaviour(beforeClock)),
                    Is.EqualTo(-30000), "Install before-clock metadata");
#endif
                beforeClock.Observe = fixedEvidence.BeforeTick;
                report["SetupIncludingSceneLoadAndFixtureMs"] = setupWall.Elapsed.TotalMilliseconds;
                report["SetupExcludedFromWorkOnlyNotHidden"] = true;
            }
            Action stopObservation = () => {
                if (observationStopped) return;
                observationStopped = true;
                unity.enabled = false;
                clock.Observe = null;
                if (beforeClock != null) beforeClock.Observe = null;
                data.Wall.Stop();
                if (PerformanceProbe.Current == probe) PerformanceProbe.Current = previousProbe;
            };
            clock.Observe = () => {
                if (observationStopped) return;
                fixedEvidence?.EndTick();
                data.FixedTicks++;
                if (beforeClock != null && beforeClock.Error != null) data.StopReason = "BeforeClockError";
                if (!ReferenceEquals(providerField.GetValue(unity), provider) || PerformanceProbe.Current != probe)
                    data.StopReason = "ProviderOrProbeChanged";
                if (publisher.NeedsInfluenceSnapshot || (int)clientCounter.GetValue(publisher) != 0 ||
                    (bool)disposedField.GetValue(publisher) || !(bool)listeningField.GetValue(publisher))
                    data.StopReason = "CompanionOrFallbackObserved";
                if (PlaytestPerformance.Instance != null || !unity.GetComponent<InputManager>().enabled ||
                    !unity.GetComponent<ArmyManager>().enabled || !unity.GetComponent<CityManager>().enabled)
                    data.StopReason = "RecorderOrDisabledNativeComponent";
                fixedEvidence?.Plan(data.PlanScopes, data.WholePlansThisTick, data.WholePlanMs, probe, data.WholePlans);
                data.FinishPlan(probe, unity.LastCommandId);
                while (lastProcessed < unity.LastCommandId)
                {
                    var command = commands.GetCommand(++lastProcessed);
                    string name = command.GetType().Name;
                    data.Row("command", Recorder.Rounded(data.Now), data.FixedTicks, command.Id, name,
                        command.Player?.Clan.ShortName, command.Result.ToString(), Game.Current.GameState.ToString(),
                        Recorder.Rounded(Time.fixedDeltaTime));
                    data.Commands++;
                    if (name == "EndTurnCommand" && command.Result == Wism.Client.Controllers.ActionState.Succeeded) data.EndTurns++;
                    if (name == "StartTurnCommand" && command.Result == Wism.Client.Controllers.ActionState.Succeeded) data.StartTurns++;
                }
                if (fixedWork)
                {
                    fixedEvidence.AfterTick();
                    if (fixedEvidence.Error != null) data.StopReason = fixedEvidence.Error;
                    else if (setupWall.Elapsed.TotalMilliseconds >= 300000) data.StopReason = "WallTimeoutCensored";
                    else if (fixedEvidence.Complete && data.StopReason == null) data.StopReason = "FixedWorkComplete";
                }
                if (data.Full) data.StopReason = "EvidenceQuota";
                if (data.StopReason == null && Game.Current.GameState == GameState.GameOver) data.StopReason = "EngineGameOver";
                if (!fixedWork && data.StopReason == null && data.Now >= 120000) data.StopReason = "WindowElapsed";
                if (data.StopReason != null)
                {
                    if (fixedWork) stopObservation();
                    else unity.enabled = false;
                }
            };
            data.Row("schema", 1, "ms are Stopwatch; commands observed after native fixed step, not processor timings");
            data.Wall.Start();
            probe.ResetPaths();
            unity.enabled = true;
            Time.fixedDeltaTime = .02f;
            Time.timeScale = 1;
            double previousFrame = 0, nextIntent = 2000;
            while (data.StopReason == null && clock.Error == null)
            {
                yield return null;
                if (fixedWork && (observationStopped || data.StopReason != null || clock.Error != null))
                {
                    stopObservation();
                    break;
                }
                double now = data.Now;
                if (data.Row("frame", Recorder.Rounded(now), Time.frameCount, Recorder.Rounded(now - previousFrame), data.FixedTicks))
                    data.Metric("native-frame-gap", now - previousFrame);
                fixedEvidence?.Frame(now - previousFrame);
                previousFrame = now;
                if (data.StopReason != null) break;
                if (pending != 0 && releaseFrame < 0 && Time.frameCount > pressFrame)
                {
                    releaseAt = now;
                    releaseFrame = Time.frameCount;
                    data.Row("input-release", Recorder.Rounded(now), pending, releaseFrame);
                    InputSystem.QueueStateEvent(mouse, new MouseState { position = point });
                }
                else if (pending != 0 && now - pressAt > 10000)
                    data.StopReason = "SyntheticInputUndelivered";
                else if (pending == 0 && now >= nextIntent && (fixedWork || now < 118000) && unity.ExecutionMode == ExecutionMode.Running &&
                    unity.InputManager.InputMode == InputMode.AITurn)
                {
                    pending = ++attempted;
                    intendedAt = nextIntent;
                    pressAt = now;
                    pressFrame = Time.frameCount;
                    releaseFrame = -1;
                    data.Row("input-press", Recorder.Rounded(now), pending, pressFrame, Recorder.Rounded(intendedAt),
                        Recorder.Rounded(now - intendedAt), Game.Current.GetCurrentPlayer().Clan.ShortName);
                    data.Metric("main-thread-scheduler-lateness", now - intendedAt);
                    // No burst of catch-up clicks after a stall. Lateness remains recorded.
                    nextIntent = now + 2000;
                    InputSystem.QueueStateEvent(mouse, new MouseState { position = point }.WithButton(MouseButton.Left));
                }
                if (data.Full) data.StopReason = "EvidenceQuota";
                if (fixedWork && setupWall.Elapsed.TotalMilliseconds >= 300000 && data.StopReason == null)
                    data.StopReason = "WallTimeoutCensored";
                if (data.StopReason != null)
                {
                    if (fixedWork) stopObservation();
                    else unity.enabled = false;
                }
            }
            unity.enabled = false;
            clock.Observe = null;
            data.Wall.Stop();
            report["FinalPlayers"] = NativeAiPlayers();
            report["FinalFullOrderedStateAndRngSha256"] = NativeAiHash((fixedWork ? NativeAiWorkState(unity) : NativeAiState()).ToString(Formatting.None));
            report["FinalState"] = Game.Current.GameState.ToString();
            report["FinalArmyCount"] = Game.Current.GetAllArmies().Count;
            report["ProviderRetained"] = ReferenceEquals(providerField.GetValue(unity), provider);
            var startup = commands.GetCommandsAfterId(entryCommandId)
                .Where(command => command.Id <= unity.LastCommandId && command.Player == firstPlayer)
                .Take(5).Select(command => command.GetType().Name).ToArray();
            report["FirstNativeStartupTasks"] = JArray.FromObject(startup);
            if (!midgame) CollectionAssert.AreEqual(new[] { "StartTurnCommand", "RecruitHeroCommand", "HireHeroCommand",
                "ReviewProductionCommand", "RenewProductionCommand" }, startup);
            Assert.That(clock.Error, Is.Null);
            Assert.That(beforeClock == null || beforeClock.Error == null, Is.True);
            Assert.That(fixedWork ? data.StopReason == "FixedWorkComplete" : data.StopReason == "WindowElapsed" || data.StopReason == "EngineGameOver", Is.True, data.StopReason);
            Assert.That(data.DroppedRows, Is.Zero);
            Assert.That(data.Plans, Is.GreaterThan(0));
            Assert.That(data.StartTurns, Is.GreaterThan(0));
            Assert.That(data.EndTurns, Is.GreaterThan(0));
            Assert.That(players.Sum(player => player.Turn), Is.GreaterThan(initialTurns), "Real native turn progress required");
            // Never extend a fixed-work boundary to obtain more UI samples.
            if (!fixedWork)
            {
                Assert.That(callbacks, Is.GreaterThanOrEqualTo(2), "At least two real EventSystem callbacks during AI");
                Assert.That(pending, Is.Zero, "Pending input at horizon is censored, not a successful dispatch");
            }
            report["SyntheticUiCoverage"] = pending != 0 ? "PendingAtWorkBoundaryCensored" : callbacks == 0 ? "NoCallbackObserved" : "SyntheticCallbacksObserved";
            Assert.That(JToken.DeepEquals(identities, NativeAiIdentities()), Is.True);
            Assert.That(NativeAiDataIdentity(), Is.EqualTo(dataIdentity));
            report["Status"] = fixedWork ? "CompletedFixedWork" : "Observed";
        }
        finally
        {
            observationStopped = true;
            if (unity != null) unity.enabled = false;
            if (clock != null) clock.Observe = null;
            data.Wall.Stop();
            if (clock != null && clock.Error != null) report["ObserverError"] = clock.Error.ToString();
            if (beforeClock != null) beforeClock.Observe = null;
            try
            {
                fixedEvidence?.Restore();
            }
            finally
            {
                PerformanceProbe.Current = previousProbe;
                Time.timeScale = oldScale;
                Time.fixedDeltaTime = oldFixed;
                inputGuard?.Dispose();
                if (overlay != null) Object.DestroyImmediate(overlay);
                if (observerObject != null) Object.DestroyImmediate(observerObject);
                InputSystem.QueueStateEvent(mouse, new MouseState());
            }
            report["WallIncludingSetupAndCloseoutSoFarMs"] = setupWall.Elapsed.TotalMilliseconds;
            report["WholePlanTotalAvailable"] = data.WholePlans > 0;
            if (fixedWork && (string)report["Status"] != "CompletedFixedWork")
                report["Status"] = data.StopReason == "WallTimeoutCensored" || data.StopReason == "EngineGameOver" ||
                    (data.StopReason ?? "").Contains("Quota") ? "Censored" : "Failed";
            report["StopReason"] = data.StopReason ?? "SetupOrObserverAssertion";
            report["ElapsedObservationMs"] = Recorder.Rounded(data.Now);
            report["FixedTicks"] = data.FixedTicks;
            report["InstrumentedPlans"] = data.Plans;
            report["ProcessedCommands"] = data.Commands;
            report["SuccessfulStartTurns"] = data.StartTurns;
            report["SuccessfulEndTurns"] = data.EndTurns;
            report["InputAttempts"] = attempted;
            report["InputCallbacks"] = callbacks;
            report["CensoredPendingInput"] = pending;
            report["DroppedRawRows"] = data.DroppedRows;
            report["IgnoredNonPlanningScopes"] = data.IgnoredScopes;
            report["Metrics"] = data.Summaries();
            if (fixedEvidence != null && fixedEvidence.Error != null && (string)report["Status"] == "CompletedFixedWork")
                report["Status"] = "Failed";
            fixedEvidence?.Write(report);
            report["GcCollectionsIncludingSetupAndCloseout"] = JArray.FromObject(Enumerable.Range(0, gcBefore.Length)
                .Select(i => GC.CollectionCount(i) - gcBefore[i]));
            byte[] raw = Encoding.UTF8.GetBytes(data.Raw.ToString());
            byte[] summary = Encoding.UTF8.GetBytes(report.ToString(Formatting.None));
            Assert.That(summary.Length, Is.LessThanOrEqualTo(128 * 1024));
            Assert.That(raw.Length + summary.Length, Is.LessThanOrEqualTo(4 * 1024 * 1024));
            NativeAiWriteNew(rawPath, raw);
            NativeAiWriteNew(reportPath, summary);
            TestContext.Out.WriteLine("Native AI witness: " + report["Status"] + "; " + report["StopReason"] +
                "; compact bytes=" + (raw.Length + summary.Length));
            if (fixedEvidence != null && fixedEvidence.Error != null && fixedEvidence.Complete)
                Assert.Fail("Observer restoration/completion failure: " + fixedEvidence.Error);
        }
    }

    private static string NativeAiOutput(string[] args)
    {
        const string key = "-native-ai-witness-output";
        Assert.That(args.Count(value => value == key), Is.EqualTo(1));
        int index = Array.IndexOf(args, key);
        Assert.That(index + 1, Is.LessThan(args.Length));
        Assert.That(Path.IsPathRooted(args[index + 1]), Is.True);
        var path = Path.GetFullPath(args[index + 1]);
        Assert.That(Directory.Exists(path), Is.True);
        for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
            Assert.That((directory.Attributes & FileAttributes.ReparsePoint) == 0, Is.True);
        return path;
    }

    private static JObject NativeAiState()
    {
        var state = JObject.Parse(JsonConvert.SerializeObject(Game.Current.Snapshot()));
        state.Remove("Timestamp");
        return state;
    }
    private static JObject NativeAiWorkState(UnityManager unity) => new JObject {
        ["Core"] = NativeAiState(), ["PendingPlayerControls"] = JArray.FromObject(unity.GetPendingPlayerControls()) };
    private static JArray NativeAiPlayers() => JArray.FromObject(Game.Current.Players.Select(player => new {
        Clan = player.Clan.ShortName, player.Turn, player.IsDead, player.IsHuman, player.AiDifficulty,
        player.Gold, Cities = player.GetCities().Count, Armies = player.GetArmies().Count }));
    private static JArray NativeAiIdentities() => JArray.FromObject(new[] { typeof(UnityManager).Assembly,
        typeof(Game).Assembly, typeof(Wism.Client.Commands.Command).Assembly,
        typeof(Wism.Client.AI.CommandProviders.AdaptaCommandProvider).Assembly,
        typeof(Wism.Companion.Shared.Events.CommandExecutedEvent).Assembly, typeof(JObject).Assembly,
        typeof(GameSetupPointerMatrixTests).Assembly, typeof(InputSystem).Assembly }.Distinct()
        .OrderBy(assembly => assembly.FullName, StringComparer.Ordinal).Select(assembly => new {
            assembly.FullName, Location = assembly.GetLoadedAssemblyPath(),
            Sha256 = NativeAiFileHash(assembly.GetLoadedAssemblyPath()) }));
    private static string NativeAiDataIdentity()
    {
        var root = Path.Combine(Application.dataPath, "Plugins/WismClient/Mods");
        var paths = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            .Concat(new[] { Path.Combine(Application.dataPath, "Scenes/Illuria.unity") })
            .OrderBy(path => path, StringComparer.Ordinal);
        return NativeAiHash(string.Join("\n", paths.Select(path =>
            path.Substring(Application.dataPath.Length).Replace('\\', '/') + ":" + NativeAiFileHash(path))));
    }
    private static string NativeAiFileHash(string path)
    {
        using (var hash = SHA256.Create())
        using (var stream = File.OpenRead(path))
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
    }
    private static string NativeAiHash(string value)
    {
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
    }
    private static void NativeAiWriteNew(string path, byte[] bytes)
    {
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(bytes, 0, bytes.Length);
    }
}
