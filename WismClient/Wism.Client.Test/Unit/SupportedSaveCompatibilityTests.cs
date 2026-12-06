using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Wism.Client.Data;
using Wism.Client.Data.Entities;
using Wism.Client.Modules.Profiles;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class SupportedSaveCompatibilityTests
{
    [Test]
    public void KnownIlluriaTransitionAccepted_WithoutChangingSerializedState()
    {
        var world = OriginalWorld();
        world.Locations[0].Searched = true;
        world.Locations[1].Monster = "Dragon";
        var before = JsonConvert.SerializeObject(world);
        var saved = Selection(SupportedSaveCompatibility.OriginalIlluriaFingerprint);
        var selectionBefore = JsonConvert.SerializeObject(saved);
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(Installed(), saved, world), Is.True);
        Assert.That(JsonConvert.SerializeObject(world), Is.EqualTo(before));
        Assert.That(JsonConvert.SerializeObject(saved), Is.EqualTo(selectionBefore));
        Assert.That(world.Locations.Any(site => site.LocationShortName == "Monolyth"), Is.False);
    }

    [TestCase("saved-fingerprint")]
    [TestCase("installed-fingerprint")]
    [TestCase("profile")]
    [TestCase("version")]
    [TestCase("world")]
    [TestCase("pack")]
    [TestCase("pack-version")]
    [TestCase("other-error")]
    [TestCase("schema")]
    [TestCase("unknown-site")]
    [TestCase("site-terrain")]
    public void UnknownFingerprintOrContentChangeRejected(string change)
    {
        var world = OriginalWorld();
        var saved = Selection(SupportedSaveCompatibility.OriginalIlluriaFingerprint);
        var installed = Installed();
        switch (change)
        {
            case "saved-fingerprint": saved.ContentFingerprint = new string('0', 64); break;
            case "installed-fingerprint": installed.Selection.ContentFingerprint = new string('1', 64); break;
            case "profile": saved.ProfileId = "other"; break;
            case "version": installed.Selection.ProfileVersion = "1.0.1"; break;
            case "world": world.Name = "Mini-Illuria"; break;
            case "pack": saved.PackIds = new[] { "other" }; break;
            case "pack-version": saved.PackVersions = new[] { "1.0.0" }; break;
            case "other-error": installed.Add(ModKitValidationSeverity.Error, "invalid-content", "Invalid content.", null); break;
            case "schema": saved.SchemaVersion = 2; break;
            case "unknown-site":
                world.Tiles[world.Locations[0].X + world.Locations[0].Y * 109].LocationShortName = "OtherSite";
                world.Locations[0].LocationShortName = "OtherSite";
                break;
            case "site-terrain":
                world.Tiles[world.Locations[0].X + world.Locations[0].Y * 109].TerrainShortName = "Grass";
                break;
        }
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(installed, saved, world), Is.False);
    }

    [TestCase("coordinates")]
    [TestCase("duplicate-name")]
    [TestCase("duplicate-cell")]
    [TestCase("tile-link")]
    [TestCase("orphan-link")]
    [TestCase("flattened-coordinates")]
    [TestCase("city-overlap")]
    [TestCase("missing-tile")]
    [TestCase("dimensions")]
    [TestCase("empty-name")]
    [TestCase("null-site")]
    public void InvalidSiteCoordinatesDuplicateNamesOrTileLinksRejected(string change)
    {
        var world = OriginalWorld();
        var first = world.Locations[0];
        switch (change)
        {
            case "coordinates": first.X = -1; break;
            case "duplicate-name": world.Locations[1].LocationShortName = first.LocationShortName; break;
            case "duplicate-cell": world.Locations[1].X = first.X; world.Locations[1].Y = first.Y; break;
            case "tile-link": world.Tiles[first.X + first.Y * 109].LocationShortName = null; break;
            case "orphan-link": world.Tiles[0].LocationShortName = "Monolyth"; break;
            case "flattened-coordinates": world.Tiles[0].X = 1; break;
            case "city-overlap": world.Cities = new[] { new CityEntity { X = first.X - 1, Y = first.Y - 1 } }; break;
            case "missing-tile": world.Tiles[0] = null; break;
            case "dimensions": world.MapXUpperBound = int.MaxValue; break;
            case "empty-name": first.LocationShortName = ""; break;
            case "null-site": world.Locations[0] = null; break;
        }
        Assert.Throws<InvalidDataException>(() => SupportedSaveCompatibility.ValidateSiteLinks(world));
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(
            Installed(), Selection(SupportedSaveCompatibility.OriginalIlluriaFingerprint), world), Is.False);
    }

    [Test]
    public void StructurallyValidButUnrecordedSiteMoveRejected_ByKnownTransition()
    {
        var world = OriginalWorld();
        var first = world.Locations[0];
        world.Tiles[first.X + first.Y * 109].LocationShortName = null;
        first.X = 0;
        first.Y = 0;
        world.Tiles[0].LocationShortName = first.LocationShortName;
        Assert.DoesNotThrow(() => SupportedSaveCompatibility.ValidateSiteLinks(world),
            "Generic alignment preserves saved positions, not positions read from today's content.");
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(
            Installed(), Selection(SupportedSaveCompatibility.OriginalIlluriaFingerprint), world), Is.False);
    }

    [Test]
    public void ConflictingEnvelopeAndCoreSelectionRejected()
    {
        var first = Selection(SupportedSaveCompatibility.OriginalIlluriaFingerprint);
        var second = Selection(SupportedSaveCompatibility.CorrectedIlluriaFingerprint);
        Assert.That(SupportedSaveCompatibility.SelectionsAgree(first, second), Is.False);
        second.ContentFingerprint = first.ContentFingerprint;
        Assert.That(SupportedSaveCompatibility.SelectionsAgree(first, second), Is.True);
        second.PackIds = new[] { "other" };
        Assert.That(SupportedSaveCompatibility.SelectionsAgree(first, second), Is.False);
    }

    [Test]
    public void BundledContentPinMatchesOnlyReviewedDestination()
    {
        var root = Path.Combine(TestContext.CurrentContext.TestDirectory, "mod");
        var saved = Selection(SupportedSaveCompatibility.OriginalIlluriaFingerprint);
        var report = ModKitSelectionService.VerifySavedSelection(root, saved);
        Assert.That(report.Selection!.ContentFingerprint, Is.EqualTo(SupportedSaveCompatibility.TombArtIlluriaFingerprint));
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(report, saved, OriginalWorld()), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CorrectedSelectionToTombArt_PreservesFreshOrResavedHistoricalWorld(bool historical)
    {
        var world = historical ? OriginalWorld() : CorrectedWorld();
        world.Locations[0].Searched = true;
        world.Locations[1].Monster = "Dragon";
        var saved = Selection(SupportedSaveCompatibility.CorrectedIlluriaFingerprint);
        var before = JsonConvert.SerializeObject(new { world, saved });
        var report = ModKitSelectionService.VerifySavedSelection(
            Path.Combine(TestContext.CurrentContext.TestDirectory, "mod"), saved);
        Assert.That(report.Selection!.ContentFingerprint, Is.EqualTo(SupportedSaveCompatibility.TombArtIlluriaFingerprint));
        Assert.That(report.Status, Is.EqualTo(ModKitCompatibilityStatus.FingerprintMismatch));
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(report, saved, world), Is.True);
        Assert.That(JsonConvert.SerializeObject(new { world, saved }), Is.EqualTo(before));
    }

    [Test]
    public void OriginalSelectionToTombArt_PreservesHistoricalWorld()
    {
        var world = OriginalWorld();
        var saved = Selection(SupportedSaveCompatibility.OriginalIlluriaFingerprint);
        var before = JsonConvert.SerializeObject(new { world, saved });
        var report = Installed();
        report.Selection.ContentFingerprint = SupportedSaveCompatibility.TombArtIlluriaFingerprint;
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(report, saved, world), Is.True);
        Assert.That(JsonConvert.SerializeObject(new { world, saved }), Is.EqualTo(before));
    }

    [TestCase("saved-fingerprint")]
    [TestCase("installed-fingerprint")]
    [TestCase("profile")]
    [TestCase("version")]
    [TestCase("pack")]
    [TestCase("world")]
    [TestCase("other-error")]
    [TestCase("site-count")]
    [TestCase("tile-link")]
    [TestCase("terrain")]
    [TestCase("aligned-move")]
    [TestCase("original-with-corrected-layout")]
    public void TombArtTransition_RejectsUnknownOrAlteredContent(string change)
    {
        var world = CorrectedWorld();
        var saved = Selection(SupportedSaveCompatibility.CorrectedIlluriaFingerprint);
        var report = Installed();
        report.Selection.ContentFingerprint = SupportedSaveCompatibility.TombArtIlluriaFingerprint;
        var first = world.Locations[0];
        switch (change)
        {
            case "saved-fingerprint": saved.ContentFingerprint = new string('0', 64); break;
            case "installed-fingerprint": report.Selection.ContentFingerprint = new string('1', 64); break;
            case "profile": saved.ProfileId = "other"; break;
            case "version": report.Selection.ProfileVersion = "1.0.1"; break;
            case "pack": saved.PackIds = new[] { "other" }; break;
            case "world": world.Name = "Mini-Illuria"; break;
            case "other-error": report.Add(ModKitValidationSeverity.Error, "invalid-content", "Invalid.", null); break;
            case "site-count":
                world.Tiles[first.X + first.Y * 109].LocationShortName = null;
                world.Locations = world.Locations.Skip(1).ToArray();
                break;
            case "tile-link": world.Tiles[first.X + first.Y * 109].LocationShortName = null; break;
            case "terrain": world.Tiles[first.X + first.Y * 109].TerrainShortName = "Grass"; break;
            case "aligned-move":
                world.Tiles[first.X + first.Y * 109].LocationShortName = null;
                first.X = 0; first.Y = 0;
                world.Tiles[0].LocationShortName = first.LocationShortName;
                world.Tiles[0].TerrainShortName = "Temple";
                SupportedSaveCompatibility.ValidateSiteLinks(world);
                break;
            case "original-with-corrected-layout":
                saved.ContentFingerprint = SupportedSaveCompatibility.OriginalIlluriaFingerprint;
                break;
        }
        var before = JsonConvert.SerializeObject(new { world, saved });
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(report, saved, world), Is.False);
        Assert.That(JsonConvert.SerializeObject(new { world, saved }), Is.EqualTo(before));
    }

    private static WorldEntity CorrectedWorld()
    {
        // Independent frozen serialized layout, not loaded from today's mutable catalog.
        const string rows = @"TempleofIris,22,89,Temple
SeeroftheRiver,45,125,Temple
TempleofEmrik,72,98,Temple
GoldenLibrary,102,154,Temple
GreatLibrary,11,38,Temple
TempleofMiridine,38,62,Temple
TempleofLurinth,74,8,Temple
GrandOracle,105,22,Temple
GreyportRuins,21,131,Ruins
EmperorsCrypt,7,121,Ruins
HarvestStone,18,102,Ruins
OldWoodsTower,12,101,Ruins
DruidsTemple,29,131,Ruins
RuinsofKabor,49,144,Ruins
NirnsCrypt,44,98,Ruins
NirnsDeep,45,84,Ruins
MirksDecay,55,119,Ruins
WizardsHearth,69,137,Ruins
DragonHalls,68,89,Ruins
Bridgetower,76,114,Ruins
CryptofMolok,92,149,Ruins
HallsofChaos,100,93,Ruins
DragontowerRuins,86,105,Ruins
NevDolar,93,87,Ruins
TheOldInn,16,56,Ruins
ThroneofHoran,24,33,Ruins
ThroneofBalnor,18,22,Ruins
GiantsTomb,24,29,Ruins
TowerofDeath,33,74,Ruins
RuinsofHaviel,42,37,Ruins
DuskStone,34,10,Ruins
DawnStone,37,10,Ruins
Gemhold,69,23,Ruins
DarkBarrows,66,53,Ruins
DwarfHalls,57,74,Ruins
Guardian,77,34,Ruins
TowerofNight,100,46,Ruins
CryptofBaal,87,30,Ruins
TombofNaar,82,38,Ruins
Monolyth,94,33,Ruins";
        var world = OriginalWorld();
        foreach (var tile in world.Tiles)
        {
            tile.LocationShortName = null;
            tile.TerrainShortName = "Grass";
        }
        world.Locations = rows.Split('\n').Select(row =>
        {
            var fields = row.Trim().Split(',');
            var site = new LocationEntity
            {
                LocationShortName = fields[0], X = int.Parse(fields[1]), Y = int.Parse(fields[2])
            };
            var tile = world.Tiles[site.X + site.Y * 109];
            tile.LocationShortName = site.LocationShortName;
            tile.TerrainShortName = fields[3];
            return site;
        }).ToArray();
        return world;
    }

    [TestCase(SupportedSaveCompatibility.OriginalIlluriaFingerprint, true)]
    [TestCase(SupportedSaveCompatibility.CorrectedIlluriaFingerprint, true)]
    [TestCase(SupportedSaveCompatibility.CorrectedIlluriaFingerprint, false)]
    [TestCase(SupportedSaveCompatibility.TombArtIlluriaFingerprint, true)]
    [TestCase(SupportedSaveCompatibility.TombArtIlluriaFingerprint, false)]
    public void IlluriaOnlyDistribution_LoadsExactPriorUnmoddedLayoutsWithoutMutation(string fingerprint, bool historical)
    {
        var directory = CreateIlluriaDistribution();
        var world = historical ? OriginalWorld() : CorrectedWorld();
        world.Locations[0].Searched = true;
        world.Locations[1].Monster = "Dragon";
        var saved = Selection(fingerprint);
        var before = JsonConvert.SerializeObject(new { world, saved });
        var report = ModKitSelectionService.VerifySavedSelection(directory, saved);
        Assert.That(report.Selection!.ContentFingerprint, Is.EqualTo(SupportedSaveCompatibility.IlluriaOnlyFingerprint));
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(report, saved, world), Is.True);
        Assert.That(JsonConvert.SerializeObject(new { world, saved }), Is.EqualTo(before));
        var current = ModKitSelectionService.VerifySavedSelection(directory, report.Selection);
        Assert.That(current.IsLoadable, Is.True, "A save recorded under the new exact selection must reload normally.");
    }

    [Test]
    public void IlluriaOnlyDistribution_ContainsOnlyRequiredBaseAndIlluriaData()
    {
        var source = Path.Combine(TestContext.CurrentContext.TestDirectory, "mod");
        var directory = CreateIlluriaDistribution();
        var expected = new[]
        {
            "Army.json", "Artifact.json", "Clan.json", "ClanTerrainModifier.json", "Hero.json", "Terrain.json",
            "Profiles/classic-warlords/profile.json", "Worlds/Illuria/City.json",
            "Worlds/Illuria/Location.json", "Worlds/Illuria/Map.json", "Worlds/Illuria/SiteAnchor.json"
        };
        var actual = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/')).ToArray();
        Assert.That(actual, Is.EquivalentTo(expected));
        foreach (var name in expected.Where(name => !name.StartsWith("Profiles/", StringComparison.Ordinal)))
            Assert.That(File.ReadAllBytes(Path.Combine(directory, name)), Is.EqualTo(File.ReadAllBytes(Path.Combine(source, name))));
        Assert.That(ModKitValidator.ValidateModRoot(directory).IsValid, Is.True);
        var profile = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(directory, expected[6])));
        Assert.That(((Newtonsoft.Json.Linq.JArray)profile["enabledPacks"]!).Count, Is.Zero);
    }

    [TestCase("unknown-source")]
    [TestCase("unknown-destination")]
    [TestCase("pack")]
    [TestCase("site-move")]
    [TestCase("site-terrain")]
    [TestCase("other-error")]
    [TestCase("original-with-corrected-world")]
    public void IlluriaOnlyDistribution_RejectsUnreviewedTransitions(string change)
    {
        var world = CorrectedWorld();
        var saved = Selection(SupportedSaveCompatibility.TombArtIlluriaFingerprint);
        var report = Installed();
        report.Selection.ContentFingerprint = SupportedSaveCompatibility.IlluriaOnlyFingerprint;
        switch (change)
        {
            case "unknown-source": saved.ContentFingerprint = new string('0', 64); break;
            case "unknown-destination": report.Selection.ContentFingerprint = new string('1', 64); break;
            case "pack": saved.PackIds = new[] { "pack-dusklands-visual" }; break;
            case "site-move":
                var site = world.Locations[0];
                world.Tiles[site.X + site.Y * 109].LocationShortName = null;
                site.X = 0; site.Y = 0;
                world.Tiles[0].LocationShortName = site.LocationShortName;
                world.Tiles[0].TerrainShortName = "Temple";
                SupportedSaveCompatibility.ValidateSiteLinks(world);
                break;
            case "site-terrain": world.Tiles[world.Locations[0].X + world.Locations[0].Y * 109].TerrainShortName = "Grass"; break;
            case "other-error": report.Add(ModKitValidationSeverity.Error, "invalid-content", "Invalid.", null); break;
            case "original-with-corrected-world": saved.ContentFingerprint = SupportedSaveCompatibility.OriginalIlluriaFingerprint; break;
        }
        var before = JsonConvert.SerializeObject(new { world, saved });
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(report, saved, world), Is.False);
        Assert.That(JsonConvert.SerializeObject(new { world, saved }), Is.EqualTo(before));
    }

    private static string CreateIlluriaDistribution()
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "illuria-distribution-" + Guid.NewGuid().ToString("N"));
        IlluriaDistributionContent.CopyTo(Path.Combine(TestContext.CurrentContext.TestDirectory, "mod"), path);
        return path; // Retained fixture content; never touches player saves.
    }

    private static ModKitSelectionEntity Selection(string fingerprint) => new()
    {
        SchemaVersion = 1, ProfileId = "classic-warlords", ProfileVersion = "1.0.0",
        PackIds = Array.Empty<string>(), PackVersions = Array.Empty<string>(),
        World = "Illuria", ContentFingerprint = fingerprint
    };

    private static ModKitCompatibilityReport Installed()
    {
        var result = new ModKitCompatibilityReport
        {
            Status = ModKitCompatibilityStatus.FingerprintMismatch,
            Selection = Selection(SupportedSaveCompatibility.CorrectedIlluriaFingerprint)
        };
        result.Add(ModKitValidationSeverity.Error, "save-mod-fingerprint-mismatch", "Different fingerprint.", null);
        return result;
    }

    private static WorldEntity OriginalWorld()
    {
        // Historical serialized site fixture; rewards and campaign entities are deliberately synthetic.
        const string rows = @"TempleofIris,22,89,Temple
SeeroftheRiver,72,98,Temple
TempleofEmrik,102,154,Temple
GoldenLibrary,11,38,Temple
GreatLibrary,38,62,Temple
TempleofMiridine,74,8,Temple
TempleofLurinth,105,22,Temple
GrandOracle,21,131,Temple
GreyportRuins,7,121,Ruins
EmperorsCrypt,18,102,Ruins
HarvestStone,12,101,Ruins
OldWoodsTower,29,131,Tower
DruidsTemple,49,144,Ruins
RuinsofKabor,44,98,Ruins
NirnsCrypt,45,84,Ruins
NirnsDeep,55,119,Ruins
MirksDecay,69,137,Ruins
WizardsHearth,68,89,Ruins
DragonHalls,76,114,Ruins
Bridgetower,92,149,Tower
CryptofMolok,100,93,Ruins
HallsofChaos,86,105,Ruins
DragontowerRuins,93,87,Tower
NevDolar,16,56,Ruins
TheOldInn,24,33,Ruins
ThroneofHoran,18,22,Ruins
ThroneofBalnor,24,29,Ruins
GiantsTomb,33,74,Ruins
TowerofDeath,42,37,Tower
RuinsofHaviel,34,10,Ruins
DuskStone,37,10,Ruins
DawnStone,69,23,Ruins
Gemhold,66,53,Ruins
DarkBarrows,57,74,Ruins
DwarfHalls,77,34,Ruins
Guardian,100,46,Ruins
TowerofNight,87,30,Tower
CryptofBaal,82,38,Ruins
TombofNaar,94,33,Ruins";
        var tiles = Enumerable.Range(0, 109 * 156).Select(i => new TileEntity
        {
            X = i % 109, Y = i / 109, TerrainShortName = "Grass"
        }).ToArray();
        var locations = rows.Split('\n').Select((row, i) =>
        {
            var fields = row.Trim().Split(',');
            var site = new LocationEntity
            {
                Id = 0, LocationShortName = fields[0], X = int.Parse(fields[1]), Y = int.Parse(fields[2])
            };
            tiles[site.X + site.Y * 109].LocationShortName = site.LocationShortName;
            tiles[site.X + site.Y * 109].TerrainShortName = fields[3];
            return site;
        }).ToArray();
        return new WorldEntity { Name = "Illuria", MapXUpperBound = 109, MapYUpperBound = 156, Locations = locations, Tiles = tiles };
    }
}
