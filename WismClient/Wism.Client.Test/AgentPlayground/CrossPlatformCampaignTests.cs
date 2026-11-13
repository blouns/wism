using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Wism.Agent.Playground;
using Wism.Client.Core;

namespace Wism.Client.Test.AgentPlayground;

[TestFixture, NonParallelizable]
public class CrossPlatformCampaignTests
{
    [TestCase(20260616, "tactical")]
    [TestCase(20260617, "tactical")]
    [TestCase(20260616, "strategic")]
    public void FixedCampaignProducesRepeatableOutcomes(int seed, string profile)
    {
        string Run(int repetition)
        {
            var result = new PlaygroundScenarioRunner().Campaign(seed: seed, clans: 2,
                maxTurns: 12, outputRoot: Path.Combine(TestContext.CurrentContext.WorkDirectory, "platform-parity"),
                name: $"siege-{seed}-{profile}-{repetition}", size: "medium",
                scenarioFamily: "classic-ai-defended-siege", checkpointMode: "summary", aiProfile: profile);
            Assert.That(result.Status, Is.EqualTo("Passed"), result.Outcome);
            return JsonConvert.SerializeObject(new {
                seed, profile, result.Turns, result.Outcome,
                players = Game.Current.Players.OrderBy(p => p.Clan.ShortName, StringComparer.Ordinal).Select(p => new {
                    clan = p.Clan.ShortName, p.Gold,
                    cities = p.GetCities().Select(c => c.ShortName).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                    armies = p.GetArmies().Where(a => !a.IsDead).Select(a => new {
                        unit = a.Info.ShortName, a.X, a.Y, a.Strength, a.HitPoints, a.MovesRemaining
                    }).OrderBy(a => a.X).ThenBy(a => a.Y).ThenBy(a => a.unit, StringComparer.Ordinal)
                      .ThenBy(a => a.Strength).ThenBy(a => a.HitPoints).ThenBy(a => a.MovesRemaining).ToArray()
                }).ToArray()
            });
        }
        var first = Run(0);
        Assert.That(Run(1), Is.EqualTo(first), "Same seed must reproduce gameplay outcomes.");
        TestContext.Progress.WriteLine("PLATFORM_PARITY " + first);
    }
}
