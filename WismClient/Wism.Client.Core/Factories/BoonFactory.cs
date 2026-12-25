using System;
using Wism.Client.Data;
using Wism.Client.Core;
using Wism.Client.Core.Boons;
using Wism.Client.Data.Entities;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

namespace Wism.Client.Factories
{
    public class BoonFactory
    {
        internal static void Validate(BoonEntity snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            var type = snapshot.BoonTypeName;
            bool allies = type == typeof(AlliesBoon).FullName;
            bool artifact = type == typeof(ArtifactBoon).FullName;
            if (snapshot.BoonAssemblyName != typeof(IBoon).Assembly.FullName ||
                (!allies && !artifact && type != typeof(GoldBoon).FullName && type != typeof(ThroneBoon).FullName) ||
                allies != !string.IsNullOrWhiteSpace(snapshot.AlliesShortName) ||
                artifact != !string.IsNullOrWhiteSpace(snapshot.ArtifactShortName))
                throw new SaveCompatibilityException("Unsupported site reward in this save. Restore a compatible save.");
        }

        public static IBoon Load(BoonEntity snapshot)
        {
            Validate(snapshot);
            if (snapshot.BoonTypeName == typeof(AlliesBoon).FullName)
                return new AlliesBoon(ModFactory.FindArmyInfo(snapshot.AlliesShortName));
            if (snapshot.BoonTypeName == typeof(ArtifactBoon).FullName)
                return new ArtifactBoon(Artifact.Create(ModFactory.FindArtifactInfo(snapshot.ArtifactShortName)));
            if (snapshot.BoonTypeName == typeof(ThroneBoon).FullName) return new ThroneBoon();
            return new GoldBoon();
        }
    }
}
