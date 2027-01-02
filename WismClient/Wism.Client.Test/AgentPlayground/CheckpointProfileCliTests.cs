using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Wism.Agent.Playground;
using Wism.Client.AI.Framework;
using Wism.Client.AI.InfluenceMaps;
using Wism.Client.AI.Strategic;
using Wism.Client.AI.Tactical;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AgentPlayground;

[TestFixture, NonParallelizable]
public sealed class CheckpointProfileCliTests
{
    [TestCase(null, true)]
    [TestCase("aiProfile=", false)]
    [TestCase("AiPrOfIlE=  ", false)]
    [TestCase("aiProfile=tacticall", false)]
    [TestCase("aiProfile=strategic-knight", false)]
    [TestCase("AIPROFILE=StRaTeGiC-No-iM", true)]
    public void ProfileCheckpointEntryPointResolvesTheRawRequestBeforeOutput(string profileArg, bool accepted)
    {
        AssertProfileCheckpointEntryPoint(profileArg == null ? Array.Empty<string>() : new[] { profileArg },
            (error, checkpoint, output) =>
            {
                if (accepted)
                {
                    Assert.That(error, Does.Contain(nameof(FileNotFoundException)).And.Contain(checkpoint));
                    Assert.That(error, Does.Not.Contain("Unknown AI profile"));
                    Assert.That(Directory.GetFileSystemEntries(output), Is.Empty,
                        "Only the new directory should exist before the checkpoint sentinel stops the run.");
                }
                else
                {
                    Assert.That(error, Does.Contain("Unknown AI profile").And.Contain("aiProfile"));
                    Assert.That(Directory.Exists(output), Is.False);
                }
            });
    }

    [TestCase("aiProfile=strategic")]
    [TestCase("aiProfile=tacticall")]
    [TestCase("AiPrOfIlE=strategic-no-im")]
    [TestCase("aiProfile=tactical")]
    public void ProfileCheckpointEntryPointRejectsRepeatedProfileBeforeOutput(string secondProfile)
    {
        AssertProfileCheckpointEntryPoint(new[] { "aiProfile=tactical", secondProfile }, (error, _, output) =>
        {
            Assert.That(error, Does.Contain("aiProfile may be specified only once"));
            Assert.That(error, Does.Not.Contain(nameof(FileNotFoundException)));
            Assert.That(Directory.Exists(output), Is.False);
        });
    }

    private static void AssertProfileCheckpointEntryPoint(string[] profileArgs, Action<string, string, string> verify)
    {
        var root = Path.Combine(Path.GetTempPath(), "wism-cli-profile-" + Guid.NewGuid().ToString("N"));
        var mod = Path.Combine(root, "mod");
        var manifestDir = Path.Combine(mod, "Profiles", "classic-warlords");
        var output = Path.Combine(root, "comparison");
        var checkpoint = Path.Combine(root, "intentionally-absent-checkpoint.json");
        var originalDirectory = Environment.CurrentDirectory;
        var originalError = Console.Error;
        using var stderr = new StringWriter();
        try
        {
            Directory.CreateDirectory(manifestDir);
            File.WriteAllText(Path.Combine(mod, "Clan.json"), "[]");
            File.WriteAllText(Path.Combine(manifestDir, "profile.json"), "{}");
            var args = new List<string> { "profile-checkpoint", "--quiet", "checkpoint=" + checkpoint,
                "out=" + output, "repetitions=2" };
            args.AddRange(profileArgs);

            Environment.CurrentDirectory = root;
            Console.SetError(stderr);
            var entryPoint = typeof(PlaygroundScenarioRunner).Assembly.EntryPoint;
            Assert.That(entryPoint, Is.Not.Null);
            var status = entryPoint.Invoke(null, new object[] { args.ToArray() });
            Assert.That(status, Is.EqualTo(1));

            verify(stderr.ToString(), checkpoint, output);
        }
        finally
        {
            Console.SetError(originalError);
            Environment.CurrentDirectory = originalDirectory;
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [TestCase(null, true, true, false, 8.0)]
    [TestCase("", true, true, false, 8.0)]
    [TestCase("tacticall", true, true, false, 8.0)]
    [TestCase("TaCtiCaL-knight", false, true, false, 8.0)]
    [TestCase("strategic-knight", true, false, true, 8.0)]
    [TestCase("Strategic-Baseline", true, false, false, 8.0)]
    [TestCase("STRATEGIC-NO-IM", true, false, false, 8.0)]
    [TestCase("Strategic-Candidate-Production", true, false, true, 8.0)]
    [TestCase("Strategic-Production-Risk-Control", true, false, true, 0.0)]
    public void LegacyProviderStillConstructsTheHistoricalStrategyAndModules(string requested,
        bool classic, bool influence, bool expandedProduction, double riskWeight)
    {
        var provider = WarlordsClassicAiFactory.CreateCommandProvider(TestUtilities.CreateControllerProvider(),
            TestUtilities.CreateLogFactory().CreateLogger(), aiProfile: requested);
        var controller = Field<AiController>(provider, "aiController");
        var strategy = Field<IStrategicModule>(controller, "strategicModule");
        var search = Field<List<ITacticalModule>>(controller, "tacticalModules").OfType<SearchModule>().Single();
        var production = Field<List<ITurnModule>>(controller, "turnModules").OfType<ProductionModule>().Single();

        Assert.That(strategy.GetType(), Is.EqualTo(classic ? typeof(ClassicStrategicModule) : typeof(SimpleStrategicModule)));
        Assert.That(controller.SpatialAdvisor.GetType(), Is.EqualTo(influence
            ? typeof(ForwardFeedInfluenceMap) : typeof(NoOpSpatialAdvisor)));
        Assert.That(Field<bool>(search, "allowTempleSearch"), Is.EqualTo(!classic));
        Assert.That(Field<bool>(production, "useExpandedProductionRouting"), Is.EqualTo(expandedProduction));
        Assert.That(production.UnsupportedBuildRiskWeight, Is.EqualTo(riskWeight));
    }

    private static T Field<T>(object instance, string name)
        => (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(instance);
}
