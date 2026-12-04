using System.Collections.Generic;
using Wism.Client.MapObjects;

namespace Assets.Scripts.Managers
{
    public static class RuinsSearchEligibility
    {
        public static string UnavailableReason(List<Army> armies, Location location)
        {
            if (location == null) return "No location here";
            if (location.Kind != "Ruins" && location.Kind != "Tomb") return null;

            // Match the core search rule before creating human presentation stages.
            return armies.Find(army => army is Hero && army.Tile == location.Tile &&
                army.MovesRemaining > 0) == null
                ? "A hero with moves remaining must search here."
                : null;
        }
    }
}
