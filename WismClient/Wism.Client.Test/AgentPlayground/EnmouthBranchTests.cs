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

    [TestCase(false)]
    [TestCase(true)]
    public void UndrawnRecruitmentMatchesOnlyAnUnversionedOmission(bool explicitNullHeader)
    {
        var document = JObject.Parse(@"{'WismGameEntity':{'Timestamp':1,'Random':{'Inext':7},'Players':[]}}");
        if (explicitNullHeader) document["SaveFormat"] = JValue.CreateNull();
        var state = JObject.Parse(@"{'Timestamp':2,'Random':{'Inext':7},'HeroRecruitment':null,'Players':[]}");
        var original = document.ToString();
        var captured = state.ToString();

        Assert.That(PlaygroundScenarioRunner.OpeningDifference(document, state), Is.Null);
        Assert.That(document.ToString(), Is.EqualTo(original));
        Assert.That(state.ToString(), Is.EqualTo(captured));
        state["Random"]!["Inext"] = 8;
        Assert.That(PlaygroundScenarioRunner.OpeningDifference(document, state), Is.EqualTo("Random.Inext"));
        state["Random"]!["Inext"] = 7;
        state.Remove("Players");
        Assert.That(PlaygroundScenarioRunner.OpeningDifference(document, state), Is.EqualTo(".Players"));
        state["Players"] = new JArray();
        document["SaveFormat"] = new JObject { ["SchemaVersion"] = 3 };
        Assert.That(PlaygroundScenarioRunner.OpeningDifference(document, state), Is.EqualTo(".HeroRecruitment"));
    }

    [Test]
    public void DrawnRecruitmentMustMatchInBothDirections()
    {
        var state = JObject.Parse(@"{'Timestamp':2,'HeroRecruitment':{'Order':[1,0],'NextIndex':1}}");
        var document = JObject.Parse(@"{'WismGameEntity':{'Timestamp':1}}");
        Assert.That(PlaygroundScenarioRunner.OpeningDifference(document, state), Is.Not.Null);
        document["WismGameEntity"] = state.DeepClone();
        Assert.That(PlaygroundScenarioRunner.OpeningDifference(document, state), Is.Null);
        state["HeroRecruitment"]!["NextIndex"] = 0;
        Assert.That(PlaygroundScenarioRunner.OpeningDifference(document, state), Is.EqualTo("HeroRecruitment.NextIndex"));
        state["HeroRecruitment"] = JObject.Parse(@"{'Order':[0,1],'NextIndex':1}");
        Assert.That(PlaygroundScenarioRunner.OpeningDifference(document, state), Is.Not.Null);
        state["HeroRecruitment"] = JValue.CreateNull();
        Assert.That(PlaygroundScenarioRunner.OpeningDifference(document, state), Is.Not.Null);
    }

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
