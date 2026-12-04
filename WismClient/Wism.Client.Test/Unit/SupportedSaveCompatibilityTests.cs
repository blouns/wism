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
        Assert.That(report.Selection!.ContentFingerprint, Is.EqualTo(SupportedSaveCompatibility.CorrectedIlluriaFingerprint));
        Assert.That(SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(report, saved, OriginalWorld()), Is.True);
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
