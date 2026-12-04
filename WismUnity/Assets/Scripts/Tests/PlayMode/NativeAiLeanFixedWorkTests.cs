using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using Assets.Scripts.Managers;
using Assets.Scripts.Telemetry;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Wism.Client.CommandProcessors;
using Wism.Client.Commands;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Diagnostics;
using Wism.Client.Modules.Infos;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

// Separate optional mode. Never substitute this boundary/identity proof for the rich trace gate.
public sealed partial class GameSetupPointerMatrixTests
{
    [UnityTest, Timeout(330000), Category("NativeAiLeanFixedWorkWitness")]
    public IEnumerator NativeAiLeanFixedWork_Illuria400_ThreeCompletedTurns()
    {
        var entire = Stopwatch.StartNew();
        var args = Environment.GetCommandLineArgs();
        string output = NativeAiOutput(args);
        foreach (var name in new[] { "lean-summary.json", "lean-commands.jsonl", "lean-plans.jsonl",
            "lean-initial.json.gz", "lean-final.json.gz", "lean-ui-input.json" })
            Assert.That(File.Exists(Path.Combine(output, name)), Is.False, "Fresh admitted lean output only");
        Assert.That(args.Contains("-wism-profile") || args.Contains("-wism-autoplay"), Is.False);
        Assert.That(PlaytestPerformance.Instance, Is.Null);
        Assert.That(PerformanceProbe.Current, Is.Null);
        Assert.That(SystemInfo.graphicsDeviceType, Is.Not.EqualTo(UnityEngine.Rendering.GraphicsDeviceType.Null));
        float priorScale = Time.timeScale, priorFixed = Time.fixedDeltaTime;
        var priorProbe = PerformanceProbe.Current;
        UnityManager unity = null;
        NativeAiResponsivenessClock clock = null;
        GameObject observerObject = null;
        LeanNativeWork data = null;
        NativeAiUiAckProbe inputProbe = null;
        bool stopped = false;
        string stopReason = null;
        JObject initial = null, final = null;
        JArray identities = null;
        string dataIdentity = null;
        double boundarySnapshotMs = 0;
        var report = new JObject { ["Schema"] = 1, ["Mode"] = "LeanBoundaryAndCommandIdentityOnly",
            ["Status"] = "Incomplete", ["RequestedCompletedEndTurns"] = 3,
            ["WorkLimitMsIncludingSetup"] = 300000,
            ["InputMetric"] = "Scheduled scripted UI deadline to real EventSystem acknowledgment; censored verdict in lean-ui-input.json",
            ["DeepTraceEquivalenceAvailable"] = false, ["NoWarmupDiscarded"] = true };
        try
        {
            yield return SetViewport(1280, 720);
            Time.timeScale = 0;
            var settings = AutonomousPlaytest.Settings();
            settings.ObserveAiMovement = false;
            settings.ShowAiCombat = false;
            UnityManager.SetNewGameSettings(settings);
            SceneManager.LoadScene("Illuria");
            yield return WaitFor(() => SceneManager.GetActiveScene().name == "Illuria" &&
                Object.FindAnyObjectByType<UnityManager>() is UnityManager candidate &&
                candidate.ExecutionMode == ExecutionMode.Bootstrap, "Lean native bootstrap entry");
            unity = Object.FindAnyObjectByType<UnityManager>();
            observerObject = new GameObject("Lean native work boundary observer");
            clock = observerObject.AddComponent<NativeAiResponsivenessClock>();
#if UNITY_EDITOR
            Assert.That(UnityEditor.MonoImporter.GetExecutionOrder(UnityEditor.MonoScript.FromMonoBehaviour(clock)), Is.EqualTo(30000));
            Assert.That(UnityEditor.MonoImporter.GetExecutionOrder(UnityEditor.MonoScript.FromMonoBehaviour(unity)), Is.LessThan(30000));
#endif
            bool bootstrapped = false;
            clock.Observe = () => {
                if (unity.ExecutionMode != ExecutionMode.Starting) return;
                unity.enabled = false; Time.timeScale = 0; bootstrapped = true;
            };
            Time.fixedDeltaTime = .02f;
            Time.timeScale = 1;
            yield return WaitFor(() => bootstrapped || clock.Error != null, "Lean real bootstrap boundary");
            Assert.That(clock.Error, Is.Null);
            Assert.That(Game.IsInitialized(), Is.True);
            Assert.That(unity.ExecutionMode, Is.EqualTo(ExecutionMode.Starting));
            Assert.That(Game.Current.GetAllArmies(), Is.Empty);
            Assert.That(World.Current.Map.GetLength(0), Is.EqualTo(109));
            Assert.That(World.Current.Map.GetLength(1), Is.EqualTo(156));
            Assert.That(World.Current.GetCities(), Has.Count.EqualTo(80));
            var players = Game.Current.Players.ToArray();
            Assert.That(players.Length, Is.EqualTo(8));
            Assert.That(players.All(p => !p.IsHuman && p.Turn == 1 && p.AiDifficulty == AiDifficultyTier.Lord), Is.True);
            Assert.That(unity.ObserveAiMovement || unity.ShowAiCombat, Is.False);
            var armyManager = unity.GetComponent<ArmyManager>();
            var cityManager = unity.GetComponent<CityManager>();
            var inputManager = unity.GetComponent<InputManager>();
            Assert.That(armyManager.enabled && cityManager.enabled && inputManager.enabled, Is.True);

            // Same declared dense400 fixture, before the first real StartTurn, not evolved midgame.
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
            Assert.That(players.Sum(p => p.GetCities().Count), Is.EqualTo(80));
            Assert.That(World.Current.GetCities().All(c => c.Player.GetCities().Contains(c) && c.Tile.GetAllArmies().Count == 5), Is.True);

            // Reflection is setup/closeout only; no field reflection or world serialization during work.
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var providerField = typeof(UnityManager).GetField("adaptaProvider", flags);
            var publisherField = typeof(UnityManager).GetField("socketTelemetryPublisher", flags);
            Assert.That(providerField, Is.Not.Null); Assert.That(publisherField, Is.Not.Null);
            var provider = providerField.GetValue(unity);
            var publisher = publisherField.GetValue(unity) as UnitySocketTelemetryPublisher;
            Assert.That(provider, Is.Not.Null); Assert.That(publisher, Is.Not.Null);
            var clientField = typeof(UnitySocketTelemetryPublisher).GetField("nextClientId", flags);
            var disposedField = typeof(UnitySocketTelemetryPublisher).GetField("disposed", flags);
            var listeningField = typeof(UnitySocketTelemetryPublisher).GetField("listening", flags);
            Assert.That(clientField, Is.Not.Null); Assert.That(disposedField, Is.Not.Null); Assert.That(listeningField, Is.Not.Null);
            Assert.That((int)clientField.GetValue(publisher), Is.Zero);
            Assert.That(publisher.NeedsInfluenceSnapshot || (bool)disposedField.GetValue(publisher), Is.False);
            Assert.That((bool)listeningField.GetValue(publisher), Is.True);

            report["Settings"] = JObject.FromObject(settings);
            report["Fixture"] = new JObject { ["Seed"] = 1990, ["Armies"] = 400, ["Cities"] = 80, ["Clans"] = 8,
                ["SuppliedGoldPerClan"] = 5000, ["ViewportWidth"] = Screen.width, ["ViewportHeight"] = Screen.height,
                ["VSync"] = QualitySettings.vSyncCount, ["TargetFps"] = Application.targetFrameRate,
                ["StandardTime"] = unity.GameManager.StandardTime, ["WarTime"] = unity.GameManager.WarTime };
            identities = NativeAiIdentities(); dataIdentity = NativeAiDataIdentity();
            report["ManagedIdentities"] = identities; report["SceneAndModFilesSha256"] = dataIdentity;
            initial = NativeAiWorkState(unity);
            report["InitialFullOrderedStateAndRngSha256"] = NativeAiHash(initial.ToString(Formatting.None));
            data = new LeanNativeWork(unity);
            data.Install();
            inputProbe = NativeAiUiAckProbe.ForScene(mouse, unity);
            Assert.That(JToken.DeepEquals(initial, NativeAiWorkState(unity)), Is.True, "Setup observer must not alter state/RNG");
            var probe = new PerformanceProbe(data.Sample, name => { if (name == "ai-plan-total") { data.PlanStartQueries = PerformanceProbe.Current.PathQueries; data.PlanStartNodes = PerformanceProbe.Current.ExpandedNodes; } });
            PerformanceProbe.Current = probe;
            report["SetupIncludingSceneAndInitialIdentityMs"] = entire.Elapsed.TotalMilliseconds;

            Action stop = () => {
                if (stopped) return;
                stopped = true; unity.enabled = false; clock.Observe = null;
                data.Stop();
                inputProbe.Stop();
                if (PerformanceProbe.Current == probe) PerformanceProbe.Current = priorProbe;
                // Exact final boundary snapshot, OUTSIDE all measured work/observer clocks.
                var snapshotTimer = Stopwatch.StartNew();
                final = NativeAiWorkState(unity);
                boundarySnapshotMs = snapshotTimer.Elapsed.TotalMilliseconds;
            };
            clock.Observe = () => {
                if (stopped) return;
                data.AfterTick();
                if (!armyManager.enabled || !cityManager.enabled || !inputManager.enabled || PlaytestPerformance.Instance != null ||
                    PerformanceProbe.Current != probe || publisher.NeedsInfluenceSnapshot)
                    stopReason = "NativeConfigurationChanged";
                else if (data.Error != null) stopReason = data.Error;
                else if (entire.Elapsed.TotalMilliseconds >= 300000) stopReason = "WallTimeoutCensored";
                else if (Game.Current.GameState == GameState.GameOver) stopReason = "EngineGameOverCensored";
                else if (data.Complete) stopReason = "FixedWorkComplete";
                if (stopReason != null) stop();
            };
            data.Start(); inputProbe.Start(); unity.enabled = true; Time.fixedDeltaTime = .02f; Time.timeScale = 1;
            while (!stopped && clock.Error == null)
            {
                yield return null;
                if (stopped) break;
                if (clock.Error != null) { stopReason = "ObserverFailure"; stop(); break; }
                data.Frame();
                inputProbe.Frame();
                if (inputProbe.Error != null) { stopReason = "InputProbeFailure"; stop(); }
                if (entire.Elapsed.TotalMilliseconds >= 300000) { stopReason = "WallTimeoutCensored"; stop(); }
            }
            if (!stopped) { stopReason = "ObserverFailure"; stop(); }
            Assert.That(clock.Error, Is.Null);
            Assert.That(stopReason, Is.EqualTo("FixedWorkComplete"));
            Assert.That(data.Complete && data.EndTurns == 3 && data.Active == null, Is.True);
            Assert.That(data.Plans.Count, Is.GreaterThan(0));
            Assert.That(inputProbe.Error, Is.Null);
            Assert.That((int)clientField.GetValue(publisher), Is.Zero, "No client even if later disconnected");
            Assert.That((bool)disposedField.GetValue(publisher), Is.False);
            Assert.That((bool)listeningField.GetValue(publisher), Is.True);
            Assert.That(ReferenceEquals(providerField.GetValue(unity), provider), Is.True);
            Assert.That(ReferenceEquals(publisherField.GetValue(unity), publisher), Is.True);
            Assert.That(JToken.DeepEquals(identities, NativeAiIdentities()), Is.True);
            Assert.That(NativeAiDataIdentity(), Is.EqualTo(dataIdentity));
            Assert.That(JToken.DeepEquals(final, NativeAiWorkState(unity)), Is.True, "No state/RNG change after latched boundary");
            report["ProviderIdentityAtEntryAndExitEqual"] = true;
            report["Status"] = "CompletedLeanFixedWork";
        }
        finally
        {
            stopped = true;
            if (unity != null) unity.enabled = false;
            if (clock != null) clock.Observe = null;
            data?.Stop();
            inputProbe?.Stop();
            try { data?.Restore(); }
            finally
            {
                PerformanceProbe.Current = priorProbe;
                Time.timeScale = priorScale; Time.fixedDeltaTime = priorFixed;
                if (observerObject != null) Object.DestroyImmediate(observerObject);
                inputProbe?.Dispose();
            }
            if (inputProbe != null)
            {
                var inputReport = inputProbe.Report();
                NativeAiWriteNew(Path.Combine(output, "lean-ui-input.json"),
                    Encoding.UTF8.GetBytes(inputReport.ToString(Formatting.None)));
                // Acceptance uses only the censored verdict; never a completed-only p95.
                report["ScriptedInputVerdict"] = inputReport["Verdict"];
                report["ScriptedInputVerdictReason"] = inputReport["VerdictReason"];
                report["ScriptedInputDue"] = inputReport["Due"];
                report["ScriptedInputAcknowledged"] = inputReport["Acknowledged"];
                report["ScriptedInputPendingQueued"] = inputReport["PendingQueued"];
                report["ScriptedInputNeverQueued"] = inputReport["NeverQueued"];
                report["ScriptedInputCensoredDeadlineP95Ms"] = inputReport["CensoredDeadlineP95Ms"];
                report["ScriptedInputObservedModeFrames"] = inputReport["ObservedModeFrames"];
            }
            report["StopReason"] = stopReason ?? "SetupOrObserverFailure";
            report["FinalSnapshotMsExcludedFromWork"] = boundarySnapshotMs;
            report["WholeTestElapsedMsBeforeFileWrites"] = entire.Elapsed.TotalMilliseconds;
            if ((string)report["Status"] != "CompletedLeanFixedWork")
                report["Status"] = (stopReason ?? "").Contains("Censored") ? "Censored" : "Failed";
            if (data != null)
            {
                data.Write(output, report);
                if (data.Error != null) report["Status"] = "Failed";
            }
            if (initial != null) LeanWriteSnapshot(output, "lean-initial.json.gz", initial);
            if (final != null)
            {
                report["FinalFullOrderedStateAndRngSha256"] = NativeAiHash(final.ToString(Formatting.None));
                LeanWriteSnapshot(output, "lean-final.json.gz", final);
            }
            var summary = Encoding.UTF8.GetBytes(report.ToString(Formatting.None));
            Assert.That(summary.Length, Is.LessThanOrEqualTo(128 * 1024));
            NativeAiWriteNew(Path.Combine(output, "lean-summary.json"), summary);
            if (data != null && data.Error != null && data.Complete) Assert.Fail(data.Error);
        }
    }

    private static void LeanWriteSnapshot(string output, string name, JObject state)
    {
        using (var buffer = new MemoryStream())
        {
            using (var gzip = new GZipStream(buffer, System.IO.Compression.CompressionLevel.Fastest, true))
            {
                var bytes = Encoding.UTF8.GetBytes(state.ToString(Formatting.None));
                gzip.Write(bytes, 0, bytes.Length);
            }
            Assert.That(buffer.Length, Is.LessThanOrEqualTo(1024 * 1024));
            NativeAiWriteNew(Path.Combine(output, name), buffer.ToArray());
        }
    }

    private sealed class LeanNativeWork
    {
        private readonly UnityManager unity;
        private readonly NativeLeanTerminalLedger terminalLedger;
        private readonly FieldInfo processors;
        private List<ICommandProcessor> original, wrapped;
        private readonly Stopwatch work = new Stopwatch();
        private readonly List<JObject> commands = new List<JObject>();
        public readonly List<JObject> Plans = new List<JObject>();
        public long PlanStartQueries, PlanStartNodes;
        private readonly Dictionary<Type, string> typeNames = new Dictionary<Type, string>();
        private long observerTicks, attempts, frames, over250;
        private double priorFrameMs, maxFrameMs, partialFrameMs;
        private int commandBytes, planBytes, lastId, actorTurn, actorIndex, totalsThisTick;
        private bool planningSubscopeThisTick;
        private Command lastTerminal;
        private ActionState lastResult;
        private bool halted;
        public Command Active { get; private set; }
        public int EndTurns { get; private set; }
        public bool Complete { get; private set; }
        public string Error { get; private set; }
        public JArray PendingStartup { get; private set; }

        public LeanNativeWork(UnityManager unity)
        {
            this.unity = unity; lastId = unity.LastCommandId;
            terminalLedger = new NativeLeanTerminalLedger(lastId);
            processors = typeof(UnityManager).GetField("commandProcessors", BindingFlags.Instance | BindingFlags.NonPublic);
            if (processors == null) throw new InvalidOperationException("Native processor API changed");
        }
        public void Install()
        {
            original = (List<ICommandProcessor>)processors.GetValue(unity);
            if (original == null || original.Count == 0) throw new InvalidOperationException("Missing native processors");
            wrapped = original.Select(p => (ICommandProcessor)new LeanTap(p, this)).ToList();
            processors.SetValue(unity, wrapped);
        }
        public void Restore()
        {
            if (original == null) return;
            if (!ReferenceEquals(processors.GetValue(unity), wrapped)) Error = "NativeProcessorsChanged";
            else processors.SetValue(unity, original);
        }
        public void Start() => work.Start();
        public void Stop()
        {
            if (halted) return;
            halted = true; work.Stop(); partialFrameMs = work.Elapsed.TotalMilliseconds - priorFrameMs;
        }
        public void Frame()
        {
            if (halted) return;
            long start = Stopwatch.GetTimestamp();
            try
            {
                double now = work.Elapsed.TotalMilliseconds, gap = now - priorFrameMs;
                priorFrameMs = now; frames++; if (gap > 250) over250++;
                maxFrameMs = Math.Max(maxFrameMs, gap);
            }
            finally { observerTicks += Stopwatch.GetTimestamp() - start; }
        }
        public void Sample(PerformanceSample sample)
        {
            if (halted) return;
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (sample.Name == "spatial-advisor-update") planningSubscopeThisTick = true;
                if (sample.Name != "ai-plan-total") return;
                if (!sample.DurationMs.HasValue || double.IsNaN(sample.DurationMs.Value) || double.IsInfinity(sample.DurationMs.Value) || sample.DurationMs.Value < 0)
                    throw new InvalidOperationException("Invalid whole-plan duration");
                totalsThisTick++;
                var player = Game.Current.GetCurrentPlayer();
                var row = new JObject { ["Ordinal"] = Plans.Count + 1, ["BeforeCommandId"] = unity.LastCommandId,
                    ["Clan"] = player.Clan.ShortName, ["Turn"] = player.Turn, ["WholePlanDurationMs"] = sample.DurationMs.Value };
                row["PathQueries"] = PerformanceProbe.Current.PathQueries - PlanStartQueries; row["ExpandedNodes"] = PerformanceProbe.Current.ExpandedNodes - PlanStartNodes;
                planBytes += Encoding.UTF8.GetByteCount(row.ToString(Formatting.None)) + 1;
                if (planBytes > 128 * 1024) throw new IOException("LeanPlanQuotaCensored");
                Plans.Add(row);
            }
            finally { observerTicks += Stopwatch.GetTimestamp() - start; }
        }
        private string TypeName(Command command)
        {
            var type = command.GetType();
            if (!typeNames.TryGetValue(type, out var name)) typeNames.Add(type, name = type.FullName);
            return name;
        }
        private void Begin(Command command)
        {
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (halted) throw new InvalidOperationException("Native command after frozen boundary");
                if (Active != null && !ReferenceEquals(Active, command)) throw new InvalidOperationException("Overlapping native commands");
                terminalLedger.Begin(command.Id);
                if (Active == null)
                {
                    Active = command; actorTurn = command.Player?.Turn ?? -1;
                    actorIndex = Game.Current.Players.IndexOf(Game.Current.GetCurrentPlayer());
                }
                attempts++;
            }
            finally { observerTicks += Stopwatch.GetTimestamp() - start; }
        }
        private void End(Command command, ActionState result)
        {
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (!terminalLedger.ObserveResult(command.Id, result)) return;
                var row = new JObject { ["Ordinal"] = commands.Count + 1, ["CommandId"] = command.Id,
                    ["Type"] = TypeName(command), ["Clan"] = command.Player?.Clan.ShortName, ["ActorTurnBefore"] = actorTurn,
                    ["NativeResult"] = result.ToString(), ["CoreResult"] = command.Result.ToString() };
                commandBytes += Encoding.UTF8.GetByteCount(row.ToString(Formatting.None)) + 1;
                if (commandBytes > 512 * 1024) throw new IOException("LeanCommandQuotaCensored");
                commands.Add(row);
                if (command is EndTurnCommand && result == ActionState.Succeeded)
                {
                    if (Game.Current.GameState == GameState.GameOver) Error = "EngineGameOverCensored";
                    else if (command.Result != ActionState.Succeeded || command.Player == null || command.Player.Turn != actorTurn + 1 ||
                        Game.Current.Players.IndexOf(Game.Current.GetCurrentPlayer()) == actorIndex || Game.Current.GameState != GameState.StartingTurn)
                        throw new InvalidOperationException("EndTurn transition mismatch");
                    else
                    {
                        EndTurns++;
                        if (EndTurns == 3) terminalLedger.Seal();
                    }
                }
                lastTerminal = command; lastResult = result; Active = null;
            }
            finally { observerTicks += Stopwatch.GetTimestamp() - start; }
        }
        public void AfterTick()
        {
            if (halted || Complete || Error != null) return;
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (totalsThisTick > 1) throw new InvalidOperationException("Multiple whole plans in one native tick");
                if (planningSubscopeThisTick && totalsThisTick != 1) throw new InvalidOperationException("Missing whole-plan total");
                totalsThisTick = 0;
                planningSubscopeThisTick = false;
                terminalLedger.ValidateWatermark(unity.LastCommandId, Active?.Id);
                if (commands.Count != terminalLedger.TerminalCount)
                    throw new InvalidOperationException("Terminal ledger/row count mismatch");
                lastId = unity.LastCommandId;
                if (EndTurns != 3) return;
                if (!(lastTerminal is EndTurnCommand) || lastResult != ActionState.Succeeded || Active != null || Game.Current.GameState != GameState.StartingTurn)
                    throw new InvalidOperationException("Wrong completed-work boundary");
                var queued = unity.GameManager.ControllerProvider.CommandController.GetCommandsAfterId(lastId).ToArray();
                var names = new[] { "StartTurnCommand", "RecruitHeroCommand", "HireHeroCommand", "ReviewProductionCommand", "RenewProductionCommand" };
                if (!queued.Select(c => c.GetType().Name).SequenceEqual(names) ||
                    queued.Any(c => c.Result != ActionState.NotStarted || c.Player != Game.Current.GetCurrentPlayer()))
                    throw new InvalidOperationException("Next native startup queue mismatch");
                PendingStartup = new JArray(queued.Select(c => new JObject { ["Id"] = c.Id, ["Type"] = TypeName(c),
                    ["Clan"] = c.Player.Clan.ShortName, ["CoreResult"] = c.Result.ToString() }));
                Complete = true;
            }
            catch (Exception error) { Error = error.Message; }
            finally { observerTicks += Stopwatch.GetTimestamp() - start; }
        }
        public void Write(string output, JObject report)
        {
            var durations = Plans.Select(p => (double)p["WholePlanDurationMs"]).ToArray();
            report["Complete"] = Complete; report["Error"] = Error;
            report["CompletedCommands"] = commands.Count; report["CompletedEndTurns"] = EndTurns;
            report["ProcessorAttempts"] = attempts;
            report["CensoredActiveCommandId"] = Active == null ? (JToken)JValue.CreateNull() : new JValue(Active.Id);
            report["ElapsedWorkMs"] = work.Elapsed.TotalMilliseconds;
            report["MeasuredObserverCallbackMs"] = observerTicks * 1000d / Stopwatch.Frequency;
            report["ObserverCostScope"] = "Measured sample/command/frame/boundary callbacks; probe dispatch/Stopwatch overhead remains in work, not fully separable";
            report["CompletedRenderFrames"] = frames; report["CompletedFramesOver250Ms"] = over250;
            report["FramesOver250PerCompletedCommand"] = commands.Count == 0 ? 0 : (double)over250 / commands.Count;
            report["MaxCompletedFrameMs"] = maxFrameMs; report["FinalPartialFrameToBoundaryMs"] = partialFrameMs;
            report["PartialFrameNotCountedAsCompleted"] = true;
            report["DecisionCount"] = durations.Length; report["RawWholePlanDurationsMs"] = JArray.FromObject(durations);
            report["PlanningP95Ms"] = durations.Length == 0 ? 0 : durations.OrderBy(v => v).ElementAt((int)Math.Ceiling(durations.Length * .95) - 1);
            report["PendingStartup"] = PendingStartup;
            NativeAiWriteNew(Path.Combine(output, "lean-commands.jsonl"), Encoding.UTF8.GetBytes(string.Join("\n", commands.Select(c => c.ToString(Formatting.None))) + "\n"));
            NativeAiWriteNew(Path.Combine(output, "lean-plans.jsonl"), Encoding.UTF8.GetBytes(string.Join("\n", Plans.Select(c => c.ToString(Formatting.None))) + "\n"));
        }
        private sealed class LeanTap : ICommandProcessor
        {
            private readonly ICommandProcessor inner;
            private readonly LeanNativeWork owner;
            public LeanTap(ICommandProcessor inner, LeanNativeWork owner) { this.inner = inner; this.owner = owner; }
            public bool CanExecute(ICommandAction action) => inner.CanExecute(action);
            public ActionState Execute(ICommandAction action)
            {
                var command = action as Command;
                if (command == null) throw new InvalidOperationException("Non-Command native action");
                owner.Begin(command);
                ActionState result;
                try { result = inner.Execute(action); }
                catch (Exception error) { owner.Error = "NativeProcessorException:" + error.GetType().FullName; throw; }
                // Observer failure must not prevent native AdvanceCommand after a real side effect.
                try { owner.End(command, result); }
                catch (Exception error) { owner.Error = "Observer:" + error.Message; }
                return result;
            }
        }
    }
}

// Test-only contiguous prefix ledger; each terminal result still has its full row above.
internal sealed class NativeLeanTerminalLedger
{
    private int terminalId;
    private int? activeId;
    private bool sealedBoundary;
    internal int TerminalCount { get; private set; }

    internal NativeLeanTerminalLedger(int initialWatermark) => terminalId = initialWatermark;

    internal void Begin(int id)
    {
        if (sealedBoundary) throw new InvalidOperationException("Native command after completed-work boundary");
        if (id != checked(terminalId + 1) || (activeId.HasValue && activeId.Value != id))
            throw new InvalidOperationException("Missing, duplicate or overlapping native command");
        activeId = id;
    }

    internal bool ObserveResult(int id, ActionState result)
    {
        if (sealedBoundary || activeId != id || id != checked(terminalId + 1))
            throw new InvalidOperationException("Unbegun or duplicate native result");
        if (result == ActionState.NotStarted || result == ActionState.InProgress) return false;
        if (result != ActionState.Succeeded && result != ActionState.Failed)
            throw new InvalidOperationException("Unknown native result");
        terminalId = id;
        activeId = null;
        TerminalCount++;
        return true;
    }

    internal void ValidateWatermark(int managerWatermark, int? observedActiveId)
    {
        if (managerWatermark != terminalId || observedActiveId != activeId ||
            (activeId.HasValue && activeId.Value != checked(terminalId + 1)))
            throw new InvalidOperationException("Unobserved/nonterminal native command advance");
    }

    internal void Seal()
    {
        if (activeId.HasValue) throw new InvalidOperationException("Active command at completed-work boundary");
        sealedBoundary = true;
    }
}

// Pure observer controls: no scene, provider, game state or command execution.
public sealed class NativeLeanTerminalLedgerTests
{
    [Test]
    public void BatchRecordsEveryTerminalOnce()
    {
        var ledger = new NativeLeanTerminalLedger(10);
        for (int id = 11; id <= 14; id++)
        {
            ledger.Begin(id);
            Assert.That(ledger.ObserveResult(id, id == 12 ? ActionState.Failed : ActionState.Succeeded), Is.True);
        }
        Assert.That(ledger.TerminalCount, Is.EqualTo(4));
        Assert.DoesNotThrow(() => ledger.ValidateWatermark(14, null));
    }

    [Test]
    public void MissingCommandIsRejected()
    {
        var ledger = new NativeLeanTerminalLedger(10);
        Assert.Throws<InvalidOperationException>(() => ledger.Begin(12));
        Assert.Throws<InvalidOperationException>(() => ledger.ValidateWatermark(11, null));
        Assert.That(ledger.TerminalCount, Is.Zero);
    }

    [Test]
    public void DuplicateTerminalIsRejected()
    {
        var ledger = new NativeLeanTerminalLedger(10);
        ledger.Begin(11);
        Assert.That(ledger.ObserveResult(11, ActionState.Succeeded), Is.True);
        Assert.Throws<InvalidOperationException>(() => ledger.ObserveResult(11, ActionState.Succeeded));
        Assert.Throws<InvalidOperationException>(() => ledger.Begin(11));
        Assert.That(ledger.TerminalCount, Is.EqualTo(1));
    }

    [Test]
    public void ActiveNextAfterBatchCanContinueWithoutDuplicateRow()
    {
        var ledger = new NativeLeanTerminalLedger(10);
        for (int id = 11; id <= 14; id++)
        {
            ledger.Begin(id);
            Assert.That(ledger.ObserveResult(id, ActionState.Succeeded), Is.True);
        }
        ledger.Begin(15);
        Assert.That(ledger.ObserveResult(15, ActionState.InProgress), Is.False);
        Assert.DoesNotThrow(() => ledger.ValidateWatermark(14, 15));
        ledger.Begin(15);
        Assert.That(ledger.ObserveResult(15, ActionState.InProgress), Is.False);
        Assert.That(ledger.TerminalCount, Is.EqualTo(4));
        Assert.That(ledger.ObserveResult(15, ActionState.Succeeded), Is.True);
        Assert.DoesNotThrow(() => ledger.ValidateWatermark(15, null));
        Assert.That(ledger.TerminalCount, Is.EqualTo(5));
    }

    [TestCase(10)]
    [TestCase(12)]
    public void IncorrectManagerWatermarkIsRejected(int watermark)
    {
        var ledger = new NativeLeanTerminalLedger(10);
        ledger.Begin(11);
        Assert.That(ledger.ObserveResult(11, ActionState.Succeeded), Is.True);
        Assert.Throws<InvalidOperationException>(() => ledger.ValidateWatermark(watermark, null));
    }

    [TestCase(ActionState.NotStarted)]
    [TestCase(ActionState.InProgress)]
    public void NonterminalCannotAdvanceWatermark(ActionState result)
    {
        var ledger = new NativeLeanTerminalLedger(10);
        ledger.Begin(11);
        Assert.That(ledger.ObserveResult(11, result), Is.False);
        Assert.DoesNotThrow(() => ledger.ValidateWatermark(10, 11));
        Assert.Throws<InvalidOperationException>(() => ledger.ValidateWatermark(11, 11));
        Assert.That(ledger.TerminalCount, Is.Zero);
    }

    [Test]
    public void IncorrectActiveIdentityIsRejected()
    {
        var ledger = new NativeLeanTerminalLedger(10);
        ledger.Begin(11);
        Assert.Throws<InvalidOperationException>(() => ledger.Begin(12));
        Assert.Throws<InvalidOperationException>(() => ledger.ValidateWatermark(10, null));
        Assert.Throws<InvalidOperationException>(() => ledger.ValidateWatermark(10, 12));
    }

    [Test]
    public void CompletedBoundaryRejectsExtraWorkAndCannotSealActiveCommand()
    {
        var ledger = new NativeLeanTerminalLedger(10);
        ledger.Begin(11);
        Assert.Throws<InvalidOperationException>(() => ledger.Seal());
        Assert.That(ledger.ObserveResult(11, ActionState.Succeeded), Is.True);
        ledger.Seal();
        Assert.DoesNotThrow(() => ledger.ValidateWatermark(11, null));
        Assert.Throws<InvalidOperationException>(() => ledger.Begin(12));
        Assert.Throws<InvalidOperationException>(() => ledger.ObserveResult(12, ActionState.Succeeded));
        Assert.That(ledger.TerminalCount, Is.EqualTo(1));
    }
}
