using System;
using System.IO;

namespace Wism.Client.Data
{
    /// <summary>
    /// Decides which world a save belongs to. Pure: no game, world, mod or disk access.
    /// Names compare ordinally and untrimmed: every save writer copies one string into both the
    /// envelope and the core world, and saved mod-kit selections also compare world names ordinally.
    /// </summary>
    public static class SavedWorldIdentity
    {
        /// <summary>
        /// Load identity requires a core world name. An absent envelope name is the legacy fallback;
        /// a populated envelope must match. Do not reconstruct missing core data during preflight.
        /// </summary>
        public static string Resolve(string envelopeWorldName, string coreWorldName)
        {
            var envelope = Populated(envelopeWorldName);
            var core = Populated(coreWorldName) ??
                throw new InvalidDataException("The saved game does not name its core world and cannot be loaded safely. The save has not been changed.");
            if (envelope != null && !string.Equals(envelope, core, StringComparison.Ordinal))
                throw new SaveCompatibilityException(
                    "This save names two different worlds and cannot be loaded safely. The save has not been changed.");
            return core;
        }

        /// <summary>
        /// Save identity. The live core world, restored from a validated save or built for a new game,
        /// wins; the Unity presentation name is used only when the core name is absent (legacy load).
        /// </summary>
        public static string ForResave(string liveCoreWorldName, string presentationWorldName)
        {
            return Populated(liveCoreWorldName) ?? Populated(presentationWorldName) ??
                throw new InvalidOperationException("The current game has no world name to save.");
        }

        private static string Populated(string name)
        {
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
    }
}
