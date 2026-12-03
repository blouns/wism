using System;
using System.Collections.Generic;

namespace Assets.Scripts.UI
{
    /// <summary>
    /// Presentation-only count phrases for ally offers. The vocabulary is keyed by the army
    /// ShortName AND its stock DisplayName, so a renamed or custom mod army falls back to a
    /// neutral "1 ally (Name)" / "3 allies (Name)" form instead of guessing an article or suffix.
    /// Never changes ArmyInfo or army display names.
    /// </summary>
    public static class AllyOfferText
    {
        // ShortName -> stock display name, singular noun phrase (with article), plural noun.
        private static readonly Dictionary<string, (string Stock, string One, string Many)> Vocabulary =
            new Dictionary<string, (string, string, string)>(StringComparer.Ordinal)
            {
                { "Cavalry", ("Cavalry", "A Cavalry unit", "Cavalry units") },
                { "Demons", ("Demons", "A Demon", "Demons") },
                { "Devils", ("Devils", "A Devil", "Devils") },
                { "Dragons", ("Dragons", "A Dragon", "Dragons") },
                { "DwarvenLegion", ("Dwarven Legion", "A Dwarven Legion", "Dwarven Legions") },
                { "ElvenArchers", ("Elven Archers", "An Elven Archer", "Elven Archers") },
                { "GiantWarriors", ("Giant Warriors", "A Giant Warrior", "Giant Warriors") },
                { "Griffins", ("Griffins", "A Griffin", "Griffins") },
                { "HeavyInfantry", ("Heavy Infantry", "A Heavy Infantry unit", "Heavy Infantry units") },
                { "Hero", ("Hero", "A Hero", "Heroes") },
                { "LightInfantry", ("Light Infantry", "A Light Infantry unit", "Light Infantry units") },
                { "Navy", ("Navy", "A Navy unit", "Navy units") },
                { "Pegasus", ("Pegasus", "A Pegasus", "Pegasi") },
                { "Undead", ("Undead", "An Undead unit", "Undead units") },
                { "Wizards", ("Wizards", "A Wizard", "Wizards") },
                { "WolfRiders", ("Wolf Riders", "A Wolf Rider", "Wolf Riders") },
            };

        /// <summary>"A Demon" / "2 Demons" / "1 ally (Imps)" / "2 allies (Imps)".</summary>
        public static string Subject(int count, string shortName, string displayName, out bool plural)
        {
            if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("Missing army name.", nameof(displayName));
            plural = count != 1;
            if (shortName != null && Vocabulary.TryGetValue(shortName, out var words) &&
                string.Equals(words.Stock, displayName, StringComparison.Ordinal))
            {
                return count == 1 ? words.One : count + " " + words.Many;
            }

            return count == 1 ? "1 ally (" + displayName + ")" : count + " allies (" + displayName + ")";
        }

        /// <summary>Hero recruitment: "A Demon offers to join Ada" / "2 Demons offer to join Ada".</summary>
        public static string JoinHero(int count, string shortName, string displayName, string heroName)
        {
            if (string.IsNullOrWhiteSpace(heroName)) throw new ArgumentException("Missing hero name.", nameof(heroName));
            var subject = Subject(count, shortName, displayName, out var plural);
            return subject + (plural ? " offer to join " : " offers to join ") + heroName;
        }

        /// <summary>Search reward: "A Demon has offered to join your party!".</summary>
        public static string JoinParty(int count, string shortName, string displayName)
        {
            var subject = Subject(count, shortName, displayName, out var plural);
            return subject + (plural ? " have offered to join your party!" : " has offered to join your party!");
        }
    }
}
