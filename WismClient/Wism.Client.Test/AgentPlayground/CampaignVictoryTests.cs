using System;
using NUnit.Framework;
using Wism.Agent.Playground;
using Wism.Client.Core;

namespace Wism.Client.Test.AgentPlayground;

[TestFixture]
public class CampaignVictoryTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void ViabilityWinner_IsSurvivorEvenWhenArmylessOpponentOwnsMoreCities(bool swap)
    {
        var winnerName = swap ? "Sirians" : "LordBane";
        var winnerDisplay = swap ? "The Sirians" : "Lord Bane";
        var opponentName = swap ? "LordBane" : "Sirians";
        var standings = new[]
        {
            new VictoryClanStanding(opponentName, swap ? "Lord Bane" : "The Sirians", 3, 0, 80, false, false),
            new VictoryClanStanding(winnerName, winnerDisplay, 1, 2, 20, false, false)
        };
        var outcome = CampaignVictory.FromSoleViableClan(standings, 4, 15);
        Assert.Multiple(() =>
        {
            Assert.That(outcome.WinnerClanShortName, Is.EqualTo(winnerName));
            Assert.That(outcome.WinnerClanDisplayName, Is.EqualTo(winnerDisplay));
            Assert.That(outcome.RunnerUpClanShortName, Is.EqualTo(opponentName));
            Assert.That(outcome.LeaderCities, Is.EqualTo(1));
            Assert.That(outcome.RunnerUpCities, Is.EqualTo(3));
            Assert.That(outcome.LeaderCityShare, Is.EqualTo(0.25));
            Assert.That(outcome.LeadOverRunnerUpShare, Is.EqualTo(-0.5));
            Assert.That(outcome.LeaderArmyRatio, Is.EqualTo(2));
            Assert.That(outcome.LeaderIncomeRatio, Is.EqualTo(0.25));
            Assert.That(outcome.ActiveClanCount, Is.EqualTo(2), "Armyless cities are not silently eliminated.");
            Assert.That(outcome.DominanceEligible, Is.False);
            Assert.That(outcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.Conquest));
            Assert.That(outcome.IsInferred, Is.False);
            Assert.That(outcome.SurrenderEligible, Is.False);
            Assert.That(outcome.UnclaimedCityShare, Is.Zero);
            Assert.That(outcome.DominancePolicyId, Is.EqualTo(DominanceVictoryPolicy.Disabled.PolicyId));
        });
    }

    [Test]
    public void ViabilityWinner_PreservesUncontestedCityLeader()
    {
        var standings = new[]
        {
            new VictoryClanStanding("Sirians", "The Sirians", 4, 3, 100, false, false),
            new VictoryClanStanding("LordBane", "Lord Bane", 0, 2, 0, false, false)
        };
        var expected = VictoryEvaluator.EvaluateDominance(standings, 5, 22, DominanceVictoryPolicy.Disabled)
            .WithOutcome(VictoryOutcomeKind.Conquest, false);
        var outcome = CampaignVictory.FromSoleViableClan(standings, 5, 22);
        Assert.Multiple(() =>
        {
            Assert.That(outcome.OutcomeKind, Is.EqualTo(expected.OutcomeKind));
            Assert.That(outcome.WinnerClanShortName, Is.EqualTo(expected.WinnerClanShortName));
            Assert.That(outcome.WinnerClanDisplayName, Is.EqualTo(expected.WinnerClanDisplayName));
            Assert.That(outcome.RunnerUpClanShortName, Is.EqualTo(expected.RunnerUpClanShortName));
            Assert.That(outcome.RunnerUpClanDisplayName, Is.EqualTo(expected.RunnerUpClanDisplayName));
            Assert.That(outcome.TotalCities, Is.EqualTo(expected.TotalCities));
            Assert.That(outcome.LeaderCities, Is.EqualTo(expected.LeaderCities));
            Assert.That(outcome.LeaderCityShare, Is.EqualTo(expected.LeaderCityShare));
            Assert.That(outcome.RunnerUpCities, Is.EqualTo(expected.RunnerUpCities));
            Assert.That(outcome.RunnerUpCityShare, Is.EqualTo(expected.RunnerUpCityShare));
            Assert.That(outcome.LeadOverRunnerUpShare, Is.EqualTo(expected.LeadOverRunnerUpShare));
            Assert.That(outcome.UnclaimedCityShare, Is.EqualTo(expected.UnclaimedCityShare));
            Assert.That(outcome.UnclaimedCityShare, Is.EqualTo(0.2));
            Assert.That(outcome.ActiveClanCount, Is.EqualTo(expected.ActiveClanCount));
            Assert.That(outcome.Turns, Is.EqualTo(expected.Turns));
            Assert.That(outcome.IsInferred, Is.EqualTo(expected.IsInferred));
            Assert.That(outcome.LeaderArmyRatio, Is.EqualTo(expected.LeaderArmyRatio));
            Assert.That(outcome.LeaderIncomeRatio, Is.EqualTo(expected.LeaderIncomeRatio));
            Assert.That(outcome.DominanceEligible, Is.EqualTo(expected.DominanceEligible));
            Assert.That(outcome.DominancePolicyId, Is.EqualTo(expected.DominancePolicyId));
            Assert.That(outcome.SurrenderEligible, Is.EqualTo(expected.SurrenderEligible));
        });
    }

    [TestCase(0)]
    [TestCase(1)]
    public void ViabilityWinner_RejectsZeroOrMultipleViableClans(int armies)
    {
        Assert.Throws<InvalidOperationException>(() => CampaignVictory.FromSoleViableClan(new[]
        {
            new VictoryClanStanding("Sirians", "The Sirians", 1, armies, 20, false, false),
            new VictoryClanStanding("LordBane", "Lord Bane", 3, armies, 80, false, false)
        }, 4, 15));
    }
}
