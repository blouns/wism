using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Assets.Scripts.Managers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wism.Client.CommandProcessors;
using Wism.Client.Commands;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Diagnostics;
using Wism.Client.MapObjects;
using Stopwatch = System.Diagnostics.Stopwatch;

// Test-only processor decorators delegate exactly once, without altering order or return values.
// State serialization/diff cost is retained in frame/work metrics, not billed as AI planning.
public sealed class NativeAiFixedWorkEvidence
{
    private readonly UnityManager unity;
    private readonly Func<JObject> snapshot;
    private readonly string output;
    private readonly JObject initial;
    private readonly FieldInfo processorField;
    private List<ICommandProcessor> original, decorated;
    private readonly StringBuilder raw = new StringBuilder();
    private readonly List<double> planTotals = new List<double>();
    private readonly Stopwatch observer = new Stopwatch();
    private JObject lastState, activePayload;
    private Command active, lastTerminal;
    private int actorTurn, actorIndex, completed, attempts, lastId, rawBytes;
    private long tickStart;
    private double tickMs;
    private long frames, framesOver250;
    private ActionState terminalResult;
    private string decisionBefore, decisionAfter, decisionClan;
    private int decisionTurn, plansBegun, plansEnded;
    public int EndTurns { get; private set; }
    public bool Complete { get; private set; }
    public string Error { get; private set; }

    public NativeAiFixedWorkEvidence(UnityManager unity, string output, Func<JObject> snapshot, JObject initial)
    {
        this.unity = unity; this.output = output; this.snapshot = snapshot;
        this.initial = (JObject)initial.DeepClone(); lastState = (JObject)initial.DeepClone();
        lastId = unity.LastCommandId;
        processorField = typeof(UnityManager).GetField("commandProcessors", BindingFlags.Instance | BindingFlags.NonPublic);
        if (processorField == null) throw new InvalidOperationException("Native processor list API changed");
        foreach (var name in new[] { "fixed-work.jsonl", "fixed-work-initial.json.gz", "fixed-work-final.json.gz" })
            if (File.Exists(Path.Combine(output, name))) throw new IOException("Fresh fixed-work output required");
    }
    public void Install()
    {
        original = (List<ICommandProcessor>)processorField.GetValue(unity);
        if (original == null || original.Count == 0) throw new InvalidOperationException("Missing native processors");
        decorated = original.Select(p => (ICommandProcessor)new Tap(p, this)).ToList();
        processorField.SetValue(unity, decorated);
        if (!JToken.DeepEquals(initial, snapshot())) throw new InvalidOperationException("Observer installation mutated state");
    }
    public void Restore()
    {
        if (original == null) return;
        if (!ReferenceEquals(processorField.GetValue(unity), decorated)) Error = "ProcessorListChanged";
        else processorField.SetValue(unity, original);
    }
    public void BeforeTick() { tickStart = Stopwatch.GetTimestamp(); }
    public void EndTick() { tickMs = (Stopwatch.GetTimestamp() - tickStart) * 1000d / Stopwatch.Frequency; }
    public void Frame(double gap) { frames++; if (gap > 250) framesOver250++; }
    public void BeginPlan()
    {
        observer.Start();
        try
        {
            plansBegun++;
            decisionBefore = Hash(snapshot().ToString(Formatting.None));
            decisionClan = Game.Current.GetCurrentPlayer().Clan.ShortName;
            decisionTurn = Game.Current.GetCurrentPlayer().Turn;
        }
        finally { observer.Stop(); }
    }
    public void EndPlan()
    {
        observer.Start();
        try { plansEnded++; decisionAfter = Hash(snapshot().ToString(Formatting.None)); }
        finally { observer.Stop(); }
    }
    public void Plan(int scopes, int totals, double duration, PerformanceProbe probe, long ordinal)
    {
        if (scopes == 0 && totals == 0 && plansBegun == 0 && plansEnded == 0) return;
        if (totals != 1 || plansBegun != 1 || plansEnded != 1)
            throw new InvalidOperationException("Exactly one whole-plan sample and balanced callbacks required per planning tick");
        planTotals.Add(duration);
        Emit(new JObject { ["Kind"] = "decision", ["Ordinal"] = ordinal,
            ["CompletedCommandIdAtTickEnd"] = unity.LastCommandId,
            ["Clan"] = decisionClan, ["Turn"] = decisionTurn,
            ["BeforeStateAndRngSha256"] = decisionBefore, ["AfterStateAndRngSha256"] = decisionAfter,
            ["WholePlanDurationMs"] = duration, ["NativeTickIncludingObserverMs"] = tickMs,
            ["ScopeCount"] = scopes, ["PathQueries"] = probe.PathQueries,
            ["ExpandedNodes"] = probe.ExpandedNodes, ["GraphCells"] = probe.GraphCells });
        plansBegun = plansEnded = 0;
    }
    private sealed class Tap : ICommandProcessor
    {
        private readonly ICommandProcessor inner;
        private readonly NativeAiFixedWorkEvidence owner;
        public Tap(ICommandProcessor inner, NativeAiFixedWorkEvidence owner) { this.inner = inner; this.owner = owner; }
        public bool CanExecute(ICommandAction command) => inner.CanExecute(command);
        public ActionState Execute(ICommandAction action)
        {
            var command = action as Command;
            if (command == null) throw new InvalidOperationException("Non-Command native action");
            owner.Begin(command);
            var timer = Stopwatch.StartNew();
            ActionState result;
            try { result = inner.Execute(action); }
            catch (Exception error) { owner.Error = "NativeProcessorException:" + error.GetType().FullName; throw; }
            timer.Stop();
            owner.End(command, result, timer.Elapsed.TotalMilliseconds);
            return result;
        }
    }
    private void Begin(Command command)
    {
        observer.Start();
        try
        {
            if (active != null && !ReferenceEquals(active, command)) throw new InvalidOperationException("Overlapping native commands");
            if (active == null)
            {
                active = command; activePayload = Payload(command);
                actorTurn = command.Player?.Turn ?? -1; actorIndex = CurrentIndex();
                StateRow("before-command", command.Id, snapshot());
            }
            attempts++;
        }
        finally { observer.Stop(); }
    }
    private void End(Command command, ActionState result, double processorMs)
    {
        observer.Start();
        try
        {
            // Retain each InProgress attempt, but only terminal results count as completed work.
            Emit(new JObject { ["Kind"] = "attempt", ["CommandId"] = command.Id,
                ["Result"] = result.ToString(), ["CoreResult"] = command.Result.ToString(), ["ProcessorMs"] = processorMs });
            if (result == ActionState.InProgress || result == ActionState.NotStarted) return;
            if (result != ActionState.Succeeded && result != ActionState.Failed) throw new InvalidOperationException("Unknown native result");
            var after = snapshot();
            var row = DeltaRow("command", command.Id, after);
            row["Ordinal"] = ++completed;
            row["PayloadBefore"] = activePayload;
            row["PayloadAfter"] = Payload(command);
            row["NativeResult"] = result.ToString(); row["CoreResult"] = command.Result.ToString();
            Emit(row); lastState = after;
            if (command is EndTurnCommand && result == ActionState.Succeeded)
            {
                if (Game.Current.GameState == GameState.GameOver) Error = "EngineGameOver";
                else if (command.Result != ActionState.Succeeded || command.Player == null || command.Player.Turn != actorTurn + 1 ||
                    CurrentIndex() == actorIndex || Game.Current.GameState != GameState.StartingTurn)
                    throw new InvalidOperationException("EndTurn did not complete the declared nonterminal native transition");
                else EndTurns++;
            }
            lastTerminal = command; terminalResult = result; active = null; activePayload = null;
        }
        finally { observer.Stop(); }
    }
    public void AfterTick()
    {
        if (Complete) return;
        observer.Start();
        try
        {
            if (!ReferenceEquals(processorField.GetValue(unity), decorated)) throw new InvalidOperationException("Native processors changed");
            if (unity.LastCommandId != lastId)
            {
                if (unity.LastCommandId != lastId + 1 || lastTerminal == null || unity.LastCommandId != lastTerminal.Id || active != null)
                    throw new InvalidOperationException("Unobserved or nonterminal command advance");
                lastId = unity.LastCommandId;
                StateRow("after-native-advance", lastId, snapshot());
            }
            if (EndTurns != 3) return;
            if (!(lastTerminal is EndTurnCommand) || terminalResult != ActionState.Succeeded ||
                Game.Current.GameState != GameState.StartingTurn || active != null)
                throw new InvalidOperationException("Fixed-work boundary is not the third completed native EndTurn");
            var queued = unity.GameManager.ControllerProvider.CommandController.GetCommandsAfterId(lastId).ToArray();
            var names = new[] { "StartTurnCommand", "RecruitHeroCommand", "HireHeroCommand", "ReviewProductionCommand", "RenewProductionCommand" };
            if (!queued.Select(c => c.GetType().Name).SequenceEqual(names) ||
                queued.Any(c => c.Result != ActionState.NotStarted || c.Player != Game.Current.GetCurrentPlayer()))
                throw new InvalidOperationException("Next real startup queue boundary differs");
            Emit(new JObject { ["Kind"] = "work-boundary", ["CompletedCommands"] = completed,
                ["CompletedEndTurns"] = EndTurns, ["CurrentPlayerIndex"] = CurrentIndex(),
                ["GameState"] = Game.Current.GameState.ToString(), ["PendingStartup"] = new JArray(queued.Select(Payload)),
                ["FullOrderedStateAndRngSha256"] = Hash(lastState.ToString(Formatting.None)) });
            Complete = true;
        }
        catch (Exception error) { Error = "BoundaryObserver:" + error.Message; }
        finally { observer.Stop(); }
    }
    private void StateRow(string kind, int id, JObject after)
    {
        if (JToken.DeepEquals(lastState, after)) return;
        Emit(DeltaRow(kind, id, after)); lastState = after;
    }
    private JObject DeltaRow(string kind, int id, JObject after)
    {
        var effects = new JArray(); Diff(lastState, after, "", effects);
        return new JObject { ["Kind"] = kind, ["CommandId"] = id,
            ["BeforeStateAndRngSha256"] = Hash(lastState.ToString(Formatting.None)),
            ["AfterStateAndRngSha256"] = Hash(after.ToString(Formatting.None)), ["Effects"] = effects };
    }
    private static void Diff(JToken before, JToken after, string path, JArray output)
    {
        if (JToken.DeepEquals(before, after)) return;
        if (before is JObject a && after is JObject b)
        {
            foreach (var property in a.Properties())
            {
                var child = path + "/" + property.Name.Replace("~", "~0").Replace("/", "~1");
                if (b.Property(property.Name) == null)
                    output.Add(new JObject { ["Op"] = "remove", ["Path"] = child, ["Before"] = property.Value.DeepClone() });
                else Diff(property.Value, b[property.Name], child, output);
            }
            foreach (var property in b.Properties().Where(p => a.Property(p.Name) == null))
                output.Add(new JObject { ["Op"] = "add", ["Path"] = path + "/" + property.Name.Replace("~", "~0").Replace("/", "~1"),
                    ["After"] = property.Value.DeepClone() });
        }
        else if (before is JArray aa && after is JArray bb)
        {
            if (aa.Count == bb.Count)
            {
                for (int i = 0; i < aa.Count; i++) Diff(aa[i], bb[i], path + "/" + i, output);
            }
            else
            {
                // Preserve exact order while avoiding a full resident/roster array for one birth/death.
                int prefix = 0, suffix = 0;
                while (prefix < Math.Min(aa.Count, bb.Count) && JToken.DeepEquals(aa[prefix], bb[prefix])) prefix++;
                while (suffix < Math.Min(aa.Count, bb.Count) - prefix &&
                    JToken.DeepEquals(aa[aa.Count - 1 - suffix], bb[bb.Count - 1 - suffix])) suffix++;
                output.Add(new JObject { ["Op"] = "splice", ["Path"] = path, ["Index"] = prefix,
                    ["Before"] = new JArray(aa.Skip(prefix).Take(aa.Count - prefix - suffix).Select(t => t.DeepClone())),
                    ["After"] = new JArray(bb.Skip(prefix).Take(bb.Count - prefix - suffix).Select(t => t.DeepClone())) });
            }
        }
        else output.Add(new JObject { ["Op"] = "replace", ["Path"] = path, ["Before"] = before?.DeepClone(), ["After"] = after?.DeepClone() });
    }
    // Capture all instance fields, including private command arguments. Domain references are
    // stable IDs; their complete mutable state is in the ordered snapshot/delta stream.
    private static JObject Payload(Command command)
    {
        var fields = new JObject();
        for (var type = command.GetType(); type != null && type != typeof(object); type = type.BaseType)
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).OrderBy(f => f.Name, StringComparer.Ordinal))
            fields[type.FullName + ":" + field.Name] = Value(field.GetValue(command), 0);
        return new JObject { ["Type"] = command.GetType().FullName, ["Id"] = command.Id, ["Fields"] = fields };
    }
    private static JToken Value(object value, int depth)
    {
        if (value == null) return JValue.CreateNull();
        if (depth > 16) throw new InvalidOperationException("Command payload nesting unsupported");
        if (value is Army army) return new JObject { ["ArmyId"] = army.Id };
        if (value is Player player) return new JObject { ["Clan"] = player.Clan.ShortName };
        if (value is Tile tile) return new JObject { ["X"] = tile.X, ["Y"] = tile.Y };
        if (value is City city) return new JObject { ["City"] = city.ShortName };
        if (value is Location location) return new JObject { ["Location"] = location.ShortName };
        if (value is Artifact artifact) return new JObject { ["Artifact"] = artifact.ShortName,
            ["DisplayName"] = artifact.DisplayName, ["Definition"] = JObject.FromObject(artifact.Info) };
        if (value is Command command) return new JObject { ["CommandId"] = command.Id, ["CommandType"] = command.GetType().FullName };
        var type = value.GetType();
        if (value is Game || value is World || (type.Namespace ?? "").StartsWith("Wism.Client.Controllers", StringComparison.Ordinal))
            return new JObject { ["ServiceReference"] = type.FullName };
        if (value is string || type.IsPrimitive || type.IsEnum || value is decimal) return JToken.FromObject(value);
        if (value is IDictionary dictionary)
        {
            var result = new JObject();
            foreach (var key in dictionary.Keys.Cast<object>().OrderBy(k => Convert.ToString(k), StringComparer.Ordinal)) result[Convert.ToString(key)] = Value(dictionary[key], depth + 1);
            return result;
        }
        if (value is IEnumerable sequence) return new JArray(sequence.Cast<object>().Select(v => Value(v, depth + 1)));
        // Definition/boon DTOs only; unknown operational objects fail rather than disappear.
        if ((type.Namespace ?? "").StartsWith("Wism.Client.Modules.Infos", StringComparison.Ordinal))
            return JObject.FromObject(value);
        if (value is Wism.Client.Core.Armies.ArmyInTraining ||
            (type.Namespace ?? "").StartsWith("Wism.Client.Core.Boons", StringComparison.Ordinal) ||
            (type.Namespace ?? "").StartsWith("Wism.Client.Core.Production", StringComparison.Ordinal))
        {
            var dto = new JObject { ["Type"] = type.FullName };
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0).OrderBy(p => p.Name, StringComparer.Ordinal))
                dto[property.Name] = Value(property.GetValue(value), depth + 1);
            return dto;
        }
        throw new InvalidOperationException("Unsupported payload field type: " + type.FullName);
    }
    private void Emit(JObject row)
    {
        string line = row.ToString(Formatting.None) + "\n";
        int bytes = Encoding.UTF8.GetByteCount(line);
        if (rawBytes + bytes > 4 * 1024 * 1024) { Error = "EvidenceQuotaCensored"; throw new IOException(Error); }
        rawBytes += bytes; raw.Append(line);
    }
    public void Write(JObject report)
    {
        report["FixedWorkEvidence"] = new JObject { ["Complete"] = Complete, ["CompletedCommands"] = completed,
            ["ProcessorAttempts"] = attempts, ["CompletedEndTurns"] = EndTurns, ["Error"] = Error,
            ["CensoredActiveCommandId"] = active == null ? (JToken)JValue.CreateNull() : new JValue(active.Id),
            ["Frames"] = frames, ["FramesOver250Ms"] = framesOver250,
            ["FramesOver250PerCompletedCommand"] = completed == 0 ? 0 : (double)framesOver250 / completed,
            ["ObserverWorkMsIncludedInFrames"] = observer.Elapsed.TotalMilliseconds,
            ["PlanningMetric"] = "ai-plan-total: whole ExecuteTurnAndReturnCommands including scope cleanup",
            ["DecisionCount"] = planTotals.Count, ["RawWholePlanDurationsMs"] = JArray.FromObject(planTotals),
            ["PlanningP95Ms"] = planTotals.Count == 0 ? 0 : planTotals.OrderBy(v => v).ElementAt((int)Math.Ceiling(planTotals.Count * .95) - 1),
            ["P95Estimator"] = "nearest rank; small sample near maximum, paired decisions retained; no extra work",
            ["TargetEvidenceBytesPerArm"] = 16 * 1024 * 1024, ["HardAdmissionBytesPerArm"] = 32 * 1024 * 1024,
            ["NoWarmupDiscarded"] = true };
        WriteSnapshot("fixed-work-initial.json.gz", initial);
        WriteSnapshot("fixed-work-final.json.gz", snapshot());
        WriteNew(Path.Combine(output, "fixed-work.jsonl"), Encoding.UTF8.GetBytes(raw.ToString()));
    }
    private void WriteSnapshot(string name, JObject state)
    {
        using (var buffer = new MemoryStream())
        {
            using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
            {
                var bytes = Encoding.UTF8.GetBytes(state.ToString(Formatting.None)); gzip.Write(bytes, 0, bytes.Length);
            }
            if (buffer.Length > 1024 * 1024) throw new IOException("Compressed boundary snapshot quota");
            WriteNew(Path.Combine(output, name), buffer.ToArray());
        }
    }
    private static int CurrentIndex() => Game.Current.Players.IndexOf(Game.Current.GetCurrentPlayer());
    private static void WriteNew(string path, byte[] bytes)
    {
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
    }
    private static string Hash(string text)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
    }
}
