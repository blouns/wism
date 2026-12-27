using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Agent.Playground;

namespace Wism.Client.Test.AgentPlayground;

[TestFixture, NonParallelizable]
public class EnmouthBranchTests
{
    private static string Output() =>
        Path.Combine(TestContext.CurrentContext.WorkDirectory, "opening", Guid.NewGuid().ToString("N"));

    [TestCase(-1)]
    [TestCase(int.MaxValue)]
    public void RejectsInvalidCursorAndUnpinnedInputBeforeWriting(int cursor)
    {
        var input = Output();
        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
        File.WriteAllText(input, new JObject { ["LastCommandId"] = cursor, ["WismGameEntity"] = new JObject() }.ToString());
        var runner = new PlaygroundScenarioRunner(true);
        var output = Output();
        var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(input)));
        Assert.Throws<ArgumentOutOfRangeException>(() => runner.ProductionBranches(input, digest, output, 21));
        Assert.Throws<InvalidDataException>(() => runner.ProductionBranches(input, "wrong", output, 1));
        Assert.Throws<InvalidDataException>(() => runner.ProductionBranches(input, digest, output, 1));
        Assert.That(Directory.Exists(output), Is.False);
    }

    [Test, Explicit("Requires an eight-clan Illuria opening and its expected digest")]
    public void ReplayAndMatchingOrderAreIdentical()
    {
        var input = Environment.GetEnvironmentVariable("WISM_OPENING_SAVE")!;
        var hash = Environment.GetEnvironmentVariable("WISM_OPENING_SHA256")!;
        var output = Output();
        new PlaygroundScenarioRunner(true).ProductionBranches(input, hash, output, 2);
        string Read(string arm) => File.ReadAllText(Path.Combine(output, arm + ".json"));
        var natural = Read("natural");
        Assert.That(Read("reload"), Is.EqualTo(natural));
        var trace = JArray.Parse(natural);
        var proposed = (string)trace.Single(step => step["proposed"] != null)["proposed"];
        Assert.That(Read(proposed), Is.EqualTo(natural));
        foreach (var arm in new[] { "LightInfantry", "Cavalry" })
        {
            var steps = JArray.Parse(Read(arm));
            var decision = steps.IndexOf(steps.Single(step => (string)step["phase"] == "decision"));
            Assert.That(decision, Is.Positive);
            Assert.That(JToken.DeepEquals(new JArray(steps.Take(decision + 1)), new JArray(trace.Take(decision + 1))), Is.True);
            var order = steps[decision + 1];
            Assert.That((string)order["executed"]["TargetId"], Is.EqualTo(arm));
            Assert.That((int)order["gold"] - (int)order["after"], Is.EqualTo(arm == "Cavalry" ? 8 : 4));
            var reviews = steps.Where(step => (bool?)step["acknowledged"] == true).ToList();
            Assert.That(reviews, Is.Not.Empty);
            Assert.That(reviews.All(step => (int)step["gold"] == (int)step["after"]), Is.True);
        }
    }
}
