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
    private Text text;
    private RecordingLogger logger;

    [SetUp]
    public void SetUp()
    {
        root = new GameObject("Debug manager regression");
        manager = root.AddComponent<Assets.Scripts.Managers.DebugManager>();
        manager.enabled = false;
        label = new GameObject("Debug label", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        text = label.GetComponent<Text>();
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
        var expected = Enumerable.Range(15, 49).Reverse().Concat(new[] { 0 }).Select(i => $"line-{i:D2}");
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
        Assert.That(text.text, Does.Not.Contain("line-15"));
        Assert.That(text.text, Does.Contain("line-00"));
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
    public void UnchangedOverlayDoesNotAllocateOneFullTextPerFrame()
    {
        const int frames = 512;
        const int samples = 9;
        var suffix = new string('x', 80);
        for (int i = 0; i < 50; i++) manager.LogInformation("line-{0:D2}-{1}", i, suffix);
        manager.ToggleDebug();
        manager.LateUpdate();
        var snapshot = text.text;
        Action stable = manager.LateUpdate;
        Action copy = () => GC.KeepAlive(new string(snapshot.ToCharArray()));
        for (int i = 0; i < 64; i++) { stable(); copy(); }

        var stableTicks = new long[samples];
        var stableBytes = new long[samples];
        var controlTicks = new long[samples];
        var controlBytes = new long[samples];
        for (int sample = 0; sample < samples; sample++)
        {
            if ((sample & 1) == 0)
            {
                Measure(stable, frames, out stableTicks[sample], out stableBytes[sample]);
                Measure(copy, frames, out controlTicks[sample], out controlBytes[sample]);
            }
            else
            {
                Measure(copy, frames, out controlTicks[sample], out controlBytes[sample]);
                Measure(stable, frames, out stableTicks[sample], out stableBytes[sample]);
            }
        }

        TestContext.Out.WriteLine("frames={0}; stopwatchFrequency={1}; stableTicks=[{2}]; stableBytes=[{3}]; copyingTicks=[{4}]; copyingBytes=[{5}]",
            frames, Stopwatch.Frequency, string.Join(",", stableTicks), string.Join(",", stableBytes),
            string.Join(",", controlTicks), string.Join(",", controlBytes));
        TestContext.Out.WriteLine("stable median/p95/max ms={0}; bytes={1}; copying median/p95/max ms={2}; bytes={3}",
            Summary(stableTicks.Select(t => t * 1000d / Stopwatch.Frequency).ToArray()),
            Summary(stableBytes.Select(b => (double)b).ToArray()),
            Summary(controlTicks.Select(t => t * 1000d / Stopwatch.Frequency).ToArray()),
            Summary(controlBytes.Select(b => (double)b).ToArray()));
        Assert.That(controlBytes.Min(), Is.GreaterThan(1000000), "The allocating positive control must be observable.");
        Assert.That(stableBytes.Max(), Is.LessThan(controlBytes.Min() / 4),
            "A clean overlay must not rebuild its unchanged complete text every frame.");
        Assert.That(text.text, Is.EqualTo(snapshot));
    }

    private static void Measure(Action operation, int iterations, out long ticks, out long bytes)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) operation();
        ticks = Stopwatch.GetTimestamp() - started;
        bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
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
