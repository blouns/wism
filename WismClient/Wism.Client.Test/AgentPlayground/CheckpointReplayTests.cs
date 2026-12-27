using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Agent.Playground;
using Wism.Client.Data;

namespace Wism.Client.Test.AgentPlayground;

[TestFixture, NonParallelizable]
public class CheckpointReplayTests
{
    private static string Output() =>
        Path.Combine(TestContext.CurrentContext.WorkDirectory, "replay", Guid.NewGuid().ToString("N"));

    private static PlaygroundScenarioRunner Runner() => new(suppressConsoleLogs: true);

    [TestCase("classic-ai-defended-siege", 1991, 2, 4)]
    [TestCase("classic-ai-production-vectoring", 1993, 3, 6)]
    public void ReloadMatchesUninterruptedSuffix(string family, int seed, int turn, int horizon)
    {
        var root = Output();
        var hash = Runner().RecordReplay(root, seed, 2, horizon, turn, family, "strategic");
        var reference = Path.Combine(root, "reference.json");
        var control = JObject.Parse(File.ReadAllText(reference));
        Assert.That((int)control["LastCommandId"], Is.Positive);
        Assert.That(control["Steps"][0]["state"]["Random"]["SeedArray"].Any(), Is.True);
        var output = Output();
        var passed = Runner().VerifyReplay(output, reference, hash);
        Assert.That(passed, Is.True, File.ReadAllText(Path.Combine(output, "parity.json")));
        Assert.Throws<IOException>(() => Runner().VerifyReplay(output, reference, hash));
        Assert.Throws<InvalidDataException>(() => Runner().VerifyReplay(Output(), reference, "wrong"));

        // A valid envelope with a different command stream must fail even when the final board agrees.
        control["Steps"][1]["value"]["Id"] = -1;
        var changed = Path.Combine(root, "negative.json");
        File.WriteAllText(changed, control.ToString());
        var negative = Output();
        Assert.That(Runner().VerifyReplay(negative, changed, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(changed)))), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(negative, "parity.json")), Does.Contain("[1].value.Id"));

        control["Identity"] = "changed";
        File.WriteAllText(changed, control.ToString());
        Assert.Throws<InvalidDataException>(() => Runner().VerifyReplay(Output(), changed,
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(changed)))));
    }

    [Test]
    public void RestoresPriorCaptureForMissionAndCensorsUnreachedBoundary()
    {
        var root = Output();
        const string family = "classic-ai-neutral-expansion";
        var hash = Runner().RecordReplay(root, 1991, 2, 10, 4, family, "strategic");
        var reference = Path.Combine(root, "reference.json");
        var control = JObject.Parse(File.ReadAllText(reference));
        Assert.That(control["Prefix"].Count(moment => (string)moment["Kind"] == "city-capture"), Is.EqualTo(1));
        Assert.That(Runner().VerifyReplay(Output(), reference, hash), Is.True);

        var censored = Output();
        Assert.Throws<InvalidDataException>(() => Runner().RecordReplay(censored, 1991, 2, 10, 10, family, "strategic"));
        Assert.That(File.Exists(Path.Combine(censored, "reference.json")), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(censored, "control-error.json")), Does.Contain("before boundary 10"));
    }

    [Test]
    public void RejectsOutOfRangeTurnAndCursor()
    {
        Assert.Throws<ArgumentException>(() => Runner().RecordReplay(Output(), 1991, 2, 2, 3,
            "classic-ai-defended-siege", "strategic"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WismClientInMemoryRepository(-1));
    }

    [Test]
    public void LocatesRandomCursorAndMissingCommand()
    {
        var expected = JObject.Parse("{ 'Random': { 'Inext': 12 }, 'commands': [1,2] }");
        var actual = (JObject)expected.DeepClone();
        actual["Random"]["Inext"] = 13;
        Assert.That(PlaygroundScenarioRunner.FirstDifference(expected, actual), Is.EqualTo("Random.Inext"));
        actual["Random"]["Inext"] = 12;
        actual["commands"][1].Remove();
        Assert.That(PlaygroundScenarioRunner.FirstDifference(expected, actual), Is.EqualTo("commands[1]"));
    }
}
