using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Common;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class DebugManagerPerformanceTests
{
    private GameObject root;
    private GameObject label;
    private Assets.Scripts.Managers.DebugManager manager;
    private DebugOverlayCountingText text;
    private RecordingLogger logger;

    [SetUp]
    public void SetUp()
    {
        root = new GameObject("Debug manager regression");
        manager = root.AddComponent<Assets.Scripts.Managers.DebugManager>();
        manager.enabled = false;
        label = new GameObject("Debug label", typeof(RectTransform), typeof(CanvasRenderer), typeof(DebugOverlayCountingText));
        text = label.GetComponent<DebugOverlayCountingText>();
        logger = new RecordingLogger();
        SetField("debugText", text);
        SetField("logger", logger);
    }

    [TearDown]
    public void TearDown()
    {
        if (root != null) Object.DestroyImmediate(root);
        if (label != null) Object.DestroyImmediate(label);
    }

    [Test]
    public void LiteralAndFormattedMessagesReachEveryLogLevel()
    {
        const string literal = "{\"status\":\"ready\"} {";
        const string warning = "warning with unmatched }";
        const string escaped = "{{already rendered}}";
        var exception = new InvalidOperationException("Bad payload {\"id\":1}").ToString();
        manager.LogInformation(literal);
        manager.LogWarning(warning);
        LogAssert.Expect(LogType.Error, exception);
        manager.LogError(exception);
        manager.LogInformation("formatted={0}", literal);
        manager.LogInformation(escaped);

        Assert.That(logger.Entries, Is.EqualTo(new[] {
            "Information:" + literal, "Warning:" + warning, "Error:" + exception,
            "Information:formatted=" + literal, "Information:" + escaped
        }));
    }

    [Test]
    public void InvalidFormatAndNullInputsStillThrowWithoutLogging()
    {
        var noMessage = Assert.Throws<ArgumentNullException>(() => manager.LogInformation(null));
        var noArguments = Assert.Throws<ArgumentNullException>(() => manager.LogInformation("message", (object[])null));
        Assert.That(noMessage.ParamName, Is.EqualTo("format"));
        Assert.That(noArguments.ParamName, Is.EqualTo("args"));
        Assert.Throws<FormatException>(() => manager.LogWarning("missing {1}", 7));
        Assert.That(logger.Entries, Is.Empty);
    }

    [Test]
    public void EmptyAndLargeBurstsPreserveBaselineOverlayAndReopenCorrectly()
    {
        manager.ToggleDebug();
        manager.LateUpdate();
        Assert.That(text.text, Is.Empty);

        for (int i = 0; i < 64; i++) manager.LogInformation("line-{0:D2}", i);
        manager.LateUpdate();
        var lines = text.text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        Assert.That(lines, Has.Length.EqualTo(50));
        var expected = Enumerable.Range(14, 50).Reverse().Select(i => $"line-{i:D2}");
        Assert.That(lines, Is.EqualTo(expected));
        Assert.That(logger.Entries, Has.Count.EqualTo(64), "Overlay trimming must never trim the backend.");

        manager.ToggleDebug();
        Assert.That(text.text, Is.Empty);
        manager.ToggleDebug();
        manager.LateUpdate();
        Assert.That(text.text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries),
            Is.EqualTo(lines));
        manager.LogInformation("after-reopen");
        manager.LateUpdate();
        Assert.That(text.text, Does.StartWith("after-reopen"));
        Assert.That(text.text, Does.Not.Contain("line-14"));
        Assert.That(text.text, Does.Contain("line-15"));
    }

    [Test]
    public void RepeatedMessageStillReachesBackendButAppearsOnceInOverlay()
    {
        manager.LogInformation("repeat");
        manager.LogInformation("repeat");
        manager.ToggleDebug();
        manager.LateUpdate();
        Assert.That(logger.Entries, Has.Count.EqualTo(2));
        Assert.That(text.text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries),
            Is.EqualTo(new[] { "repeat" }));
    }

    [Test, Category("PerformanceRegression")]
    public void UnchangedOverlayDoesNotReassignFullTextEveryFrame()
    {
        const int frames = 512;
        const int samples = 9;
        var suffix = new string('x', 80);
        for (int i = 0; i < 50; i++) manager.LogInformation("line-{0:D2}-{1}", i, suffix);
        manager.ToggleDebug();
        var initialAssignments = text.AssignmentCount;
        manager.LateUpdate();
        Assert.That(text.AssignmentCount - initialAssignments, Is.EqualTo(1),
            "Opening the populated overlay must assign its text.");
        var snapshot = text.text;
        Assert.That(snapshot, Is.Not.Empty);
        Action stable = manager.LateUpdate;
        // Equal-value assignments still enter the virtual setter even when UGUI skips dirty callbacks.
        Action assignment = () => text.text = snapshot;
        for (int i = 0; i < 64; i++) { stable(); assignment(); }

        var stableTicks = new long[samples];
        var stableAssignments = new int[samples];
        var controlTicks = new long[samples];
        var controlAssignments = new int[samples];
        for (int sample = 0; sample < samples; sample++)
        {
            if ((sample & 1) == 0)
            {
                Measure(stable, frames, text, out stableTicks[sample], out stableAssignments[sample]);
                Measure(assignment, frames, text, out controlTicks[sample], out controlAssignments[sample]);
            }
            else
            {
                Measure(assignment, frames, text, out controlTicks[sample], out controlAssignments[sample]);
                Measure(stable, frames, text, out stableTicks[sample], out stableAssignments[sample]);
            }
        }
        Assert.That(text.text, Is.EqualTo(snapshot));

        // Exercise real manager refresh paths before crediting suppression of unchanged work.
        var beforeChange = text.AssignmentCount;
        manager.LogInformation("changed-after-stable");
        manager.LateUpdate();
        Assert.That(text.AssignmentCount - beforeChange, Is.EqualTo(1));
        Assert.That(text.text, Does.StartWith("changed-after-stable"));
        var changedSnapshot = text.text;

        var beforeHide = text.AssignmentCount;
        manager.ToggleDebug();
        Assert.That(text.AssignmentCount - beforeHide, Is.EqualTo(1));
        Assert.That(text.text, Is.Empty);
        var whileHidden = text.AssignmentCount;
        manager.LateUpdate();
        Assert.That(text.AssignmentCount, Is.EqualTo(whileHidden));

        var beforeReopen = text.AssignmentCount;
        manager.ToggleDebug();
        manager.LateUpdate();
        Assert.That(text.AssignmentCount - beforeReopen, Is.EqualTo(1));
        Assert.That(text.text, Is.EqualTo(changedSnapshot));

        TestContext.Out.WriteLine("calls={0}; stopwatchFrequency={1}; stableTicks=[{2}]; stableAssignments=[{3}]; controlTicks=[{4}]; controlAssignments=[{5}]",
            frames, Stopwatch.Frequency, string.Join(",", stableTicks), string.Join(",", stableAssignments),
            string.Join(",", controlTicks), string.Join(",", controlAssignments));
        TestContext.Out.WriteLine("stable median/p95/max ms={0}; assignment control median/p95/max ms={1}; metric=virtual Text.text setter calls, not allocated bytes or mesh rebuilds",
            Summary(stableTicks.Select(t => t * 1000d / Stopwatch.Frequency).ToArray()),
            Summary(controlTicks.Select(t => t * 1000d / Stopwatch.Frequency).ToArray()));
        Assert.That(controlAssignments, Is.All.EqualTo(frames),
            "The observer must see every repeated equal-value assignment.");
        Assert.That(stableAssignments, Is.All.EqualTo(0),
            "An unchanged overlay must not rebuild and reassign its full text on every LateUpdate call.");
    }

    private static void Measure(Action operation, int iterations, DebugOverlayCountingText target,
        out long ticks, out int assignments)
    {
        var before = target.AssignmentCount;
        var started = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) operation();
        ticks = Stopwatch.GetTimestamp() - started;
        assignments = target.AssignmentCount - before;
    }

    private static string Summary(double[] values)
    {
        Array.Sort(values);
        return $"{values[values.Length / 2]:0.###}/{values[(int)Math.Ceiling(values.Length * .95) - 1]:0.###}/{values[values.Length - 1]:0.###}";
    }

    private void SetField(string name, object value)
    {
        var field = typeof(Assets.Scripts.Managers.DebugManager).GetField(name,
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, name);
        field.SetValue(manager, value);
    }

    private sealed class RecordingLogger : IWismLogger
    {
        public readonly List<string> Entries = new List<string>();
        public void LogInformation(string message) => Entries.Add("Information:" + message);
        public void LogWarning(string message) => Entries.Add("Warning:" + message);
        public void LogError(string message) => Entries.Add("Error:" + message);
    }
}
