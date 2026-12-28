using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Wism.Client.Modules.Infos;

namespace Wism.Client.Modules.Profiles
{
    /// <summary>
    /// Works out how many clans a game starts with from the mod's own data, so that no caller
    /// assumes a fixed number. The number of clans is a property of the mod root and world.
    /// </summary>
    public static class LaunchClanCount
    {
        public const string NeutralClanShortName = "Neutral";

        /// <summary>Playable, non-neutral clan short names from the root's Clan.json, in file order.</summary>
        public static IReadOnlyList<string> PlayableClanShortNames(string modRoot)
        {
            var path = Path.Combine(modRoot ?? string.Empty, ClanInfo.FileName);
            if (!File.Exists(path))
            {
                return Array.Empty<string>();
            }

            var clans = JsonConvert.DeserializeObject<List<ClanInfo>>(File.ReadAllText(path)) ?? new List<ClanInfo>();
            return clans
                .Where(clan => clan != null && clan.Playable && !string.IsNullOrWhiteSpace(clan.ShortName) &&
                               !string.Equals(clan.ShortName, NeutralClanShortName, StringComparison.OrdinalIgnoreCase))
                .Select(clan => clan.ShortName)
                .ToArray();
        }

        /// <summary>
        /// Resolves the requested clan count against the number of playable clans. No request means
        /// every playable clan. A request is clamped to between two (or fewer, if the mod has fewer)
        /// and the playable count.
        /// </summary>
        public static int Resolve(int? requested, int playableClanCount)
        {
            if (playableClanCount < 1)
            {
                throw new InvalidOperationException("The mod root has no playable clans.");
            }

            var minimum = Math.Min(2, playableClanCount);
            var value = requested ?? playableClanCount;
            return Math.Max(minimum, Math.Min(playableClanCount, value));
        }
    }
}
