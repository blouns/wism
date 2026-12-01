using Wism.Client.Core;

namespace Wism.Agent.Playground;

internal static class CampaignVictory
{
    // This records the existing campaign viability stop. It does not change
    // game elimination rules or establish that an armyless city cannot recover.
    internal static VictoryOutcomeSnapshot FromSoleViableClan(
        IReadOnlyList<VictoryClanStanding> standings, int totalCities, int turn)
    {
        var viable = standings.Where(s => !s.IsDead && s.CityCount > 0 && s.ArmyCount > 0).ToArray();
        if (viable.Length != 1)
            throw new InvalidOperationException("A viability victory requires exactly one viable clan.");

        var winner = viable[0];
        var opponent = standings.Where(s => !s.IsDead && s.ClanShortName != winner.ClanShortName)
            .OrderByDescending(s => s.CityCount)
            .ThenByDescending(s => s.ArmyCount)
            .ThenBy(s => s.ClanShortName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        var winnerShare = Ratio(winner.CityCount, totalCities);
        var opponentShare = Ratio(opponent?.CityCount ?? 0, totalCities);
        return new VictoryOutcomeSnapshot(
            VictoryOutcomeKind.Conquest,
            winner.ClanShortName, winner.ClanDisplayName,
            opponent?.ClanShortName, opponent?.ClanDisplayName,
            totalCities, winner.CityCount, winnerShare,
            opponent?.CityCount ?? 0, opponentShare, winnerShare - opponentShare,
            Ratio(Math.Max(0, totalCities - standings.Sum(s => s.CityCount)), totalCities),
            standings.Count(s => !s.IsDead && (s.CityCount > 0 || s.ArmyCount > 0)),
            turn, false,
            Ratio(winner.ArmyCount, Math.Max(1, opponent?.ArmyCount ?? 0)),
            Ratio(winner.Income, Math.Max(1, opponent?.Income ?? 0)),
            false, DominanceVictoryPolicy.Disabled.PolicyId, false);
    }

    private static double Ratio(int numerator, int denominator) =>
        denominator <= 0 ? 0 : Math.Round(numerator / (double)denominator, 4);
}
