using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Assets.Scripts.Managers;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using Wism.Client.Common;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class DebugManagerTrimTests
{
    private GameObject root;
    private GameObject label;
    private DebugManager manager;
    private Text text;
    private RecordingLogger logger;

    [SetUp]
    public void SetUp()
    {
        root = new GameObject("Debug trim regression");
        manager = root.AddComponent<DebugManager>();
        manager.enabled = false;
        label = new GameObject("Debug trim label", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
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

    [TestCase(49)]
    [TestCase(50)]
    [TestCase(51)]
    [TestCase(64)]
    [TestCase(101)]
    public void OverlayContainsExactlyTheNewestFiftyDistinctLines(int count)
    {
        Emit(count);
        manager.ToggleDebug();
        manager.LateUpdate();

        Assert.That(logger.Entries, Is.EqualTo(Enumerable.Range(0, count).Select(Line)),
            "Overlay eviction must not discard backend messages.");
        Assert.That(Lines(), Is.EqualTo(Latest(count)), "Newest first, with the oldest overflow evicted.");
    }

    [Test]
    public void ConsecutiveRepeatAtCapacityReachesBackendWithoutEviction()
    {
        Emit(50);
        manager.ToggleDebug();
        manager.LateUpdate();
        var before = text.text;

        manager.LogInformation("line-{0:D2}", 49);
        manager.LateUpdate();

        Assert.That(logger.Entries, Is.EqualTo(Enumerable.Range(0, 50).Select(Line).Concat(new[] { Line(49) })));
        Assert.That(text.text, Is.EqualTo(before));
        Assert.That(Lines(), Is.EqualTo(Latest(50)));
    }

    [Test]
    public void NonconsecutiveRepeatIsNewestAndEvictsTheOldestOccurrence()
    {
        Emit(50);
        manager.LogInformation("line-{0:D2}", 0);
        manager.ToggleDebug();
        manager.LateUpdate();

        Assert.That(logger.Entries, Is.EqualTo(Enumerable.Range(0, 50).Select(Line).Concat(new[] { Line(0) })));
        Assert.That(Lines(), Is.EqualTo(new[] { Line(0) }.Concat(Enumerable.Range(1, 49).Reverse().Select(Line))));
    }

    [Test]
    public void HiddenBurstAndReopenRetainNewestFiftyAndContinueEvicting()
    {
        manager.ToggleDebug();
        manager.LateUpdate();
        Assert.That(text.text, Is.Empty);
        manager.ToggleDebug();

        Emit(64);
        manager.LateUpdate();
        Assert.That(text.text, Is.Empty);
        Assert.That(logger.Entries, Is.EqualTo(Enumerable.Range(0, 64).Select(Line)));

        manager.ToggleDebug();
        manager.LateUpdate();
        Assert.That(Lines(), Is.EqualTo(Latest(64)));
        manager.ToggleDebug();
        Assert.That(text.text, Is.Empty);
        manager.ToggleDebug();
        manager.LateUpdate();
        Assert.That(Lines(), Is.EqualTo(Latest(64)));

        manager.LogInformation("line-{0:D2}", 64);
        manager.LateUpdate();
        Assert.That(Lines(), Is.EqualTo(Latest(65)));
        Assert.That(logger.Entries, Is.EqualTo(Enumerable.Range(0, 65).Select(Line)));
    }

    private void Emit(int count)
    {
        for (int i = 0; i < count; i++) manager.LogInformation("line-{0:D2}", i);
    }

    private static string Line(int value) => string.Format("line-{0:D2}", value);

    private static IEnumerable<string> Latest(int count) =>
        Enumerable.Range(Math.Max(0, count - 50), Math.Min(50, count)).Reverse().Select(Line);

    private string[] Lines() => text.text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

    private void SetField(string name, object value)
    {
        var field = typeof(DebugManager).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, name);
        field.SetValue(manager, value);
    }

    private sealed class RecordingLogger : IWismLogger
    {
        public readonly List<string> Entries = new List<string>();
        public void LogInformation(string message) => Entries.Add(message);
        public void LogWarning(string message) => Entries.Add(message);
        public void LogError(string message) => Entries.Add(message);
    }
}
