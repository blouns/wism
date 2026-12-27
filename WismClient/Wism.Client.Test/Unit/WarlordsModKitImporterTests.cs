using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.ModKit.Warlords;

namespace Wism.Client.Test.Unit;

/// <summary>
///     Importer tests run on synthetic files only. No original game bytes are used or committed.
/// </summary>
[TestFixture]
public sealed class WarlordsModKitImporterTests
{
    private const int MapWidth = 6;
    private const int MapHeight = 4;
    private const int Neutral = 15;

    private string root;

    [SetUp]
    public void SetUp()
    {
        this.root = Path.Combine(Path.GetTempPath(), "wism-warlords-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.root);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(this.root))
        {
            Directory.Delete(this.root, true);
        }
    }

    [Test]
    public void Identify_RefusesUnknownExecutable_NamingFileAndHash()
    {
        var source = this.WriteSource(out var build);
        File.WriteAllBytes(Path.Combine(source, "WARLORDS.EXE"), new byte[] { 1, 2, 3 });

        var result = WarlordsBuildCatalog.Identify(source, new[] { build });

        Assert.That(result.IsSupported, Is.False);
        Assert.That(result.Errors.Single(), Does.Contain("WARLORDS.EXE").And.Contain(WarlordsBuildCatalog.Sha256(new byte[] { 1, 2, 3 })));
    }

    [Test]
    public void Import_OverwritePreservesUnrelatedFilesAndPreviousPack()
    {
        var source = this.WriteSource(out var build);
        var output = Path.Combine(this.root, "pack");
        var options = new WarlordsImportOptions
        {
            SourceFolder = source, OutputFolder = output, Overwrite = true,
            Builds = new[] { build }, Adapter = TestAdapter()
        };
        Directory.CreateDirectory(output + ".importing");
        var unrelated = Path.Combine(output + ".importing", "save");
        File.WriteAllText(unrelated, "keep");
        Assert.That(WarlordsModImporter.Import(options).Succeeded, Is.True);
        File.WriteAllText(Path.Combine(output, "save"), "original");
        Assert.That(WarlordsModImporter.Import(options).Succeeded, Is.True);
        var previous = Directory.GetDirectories(this.root, "pack.previous-*").Single();
        Assert.That(File.ReadAllText(Path.Combine(previous, "save")), Is.EqualTo("original"));
        Assert.That(File.ReadAllText(unrelated), Is.EqualTo("keep"));
        options.OutputFolder = output + ".importing";
        Assert.That(WarlordsModImporter.Import(options).Succeeded, Is.False);
        Assert.That(File.ReadAllText(unrelated), Is.EqualTo("keep"));
        options.OutputFolder = Path.Combine(source, "pack");
        Assert.That(WarlordsModImporter.Import(options).Succeeded, Is.False);
        Assert.That(Directory.Exists(options.OutputFolder), Is.False);
    }

    [Test]
    public void Import_UnknownBuild_WritesNothing()
    {
        var source = this.WriteSource(out _);
        var output = Path.Combine(this.root, "out");

        var result = WarlordsModImporter.Import(new WarlordsImportOptions { SourceFolder = source, OutputFolder = output });

        Assert.That(result.Succeeded, Is.False);
        Assert.That(Directory.Exists(output), Is.False);
    }

    [Test]
    public void Import_WritesCompleteModRoot_WithCountsFromData()
    {
        var source = this.WriteSource(out var build);
        var output = Path.Combine(this.root, "out");

        var result = Import(source, output, build);

        Assert.That(result.Errors, Is.Empty);
        Assert.That(result.Succeeded, Is.True);
        Assert.That(result.ClanCount, Is.EqualTo(3), "Three owner slots hold a starting city.");
        Assert.That(result.CityCount, Is.EqualTo(4));
        Assert.That(result.FilesWritten, Is.SupersetOf(new[]
        {
            "Army.json", "Artifact.json", "Clan.json", "ClanTerrainModifier.json", "Hero.json", "Terrain.json",
            "Worlds/Illuria/City.json", "Worlds/Illuria/Location.json", "Worlds/Illuria/Map.json",
            "Worlds/Illuria/SiteAnchor.json", "Profiles/warlords-classic/profile.json", "provenance.json", "modroot.json"
        }));
        Assert.That(Wism.Client.Modules.Profiles.ModRootManifest.ReadId(output), Is.EqualTo("warlords-classic"));

        var clans = JArray.Parse(File.ReadAllText(Path.Combine(output, "Clan.json")));
        Assert.That(clans.Select(c => (string)c["ShortName"]), Is.EqualTo(new[] { "Sirians", "StormGiants", "OrcsOfKor", "Neutral" }));
        Assert.That((string)clans[0]["DisplayName"], Is.EqualTo("Alpha Clan"));
        Assert.That((string)clans[2]["Capitol"], Is.EqualTo("Charlie"));

        var profile = JObject.Parse(File.ReadAllText(Path.Combine(output, "Profiles", "warlords-classic", "profile.json")));
        Assert.That((int)profile["launch"]["clans"], Is.EqualTo(3));

        var map = JObject.Parse(File.ReadAllText(Path.Combine(output, "Worlds", "Illuria", "Map.json")));
        Assert.That((int)map["MapXUpperBound"], Is.EqualTo(MapWidth));
        Assert.That((int)map["MapYUpperBound"], Is.EqualTo(MapHeight));
        Assert.That(((JArray)map["Tiles"]).Count, Is.EqualTo(MapWidth * MapHeight));
    }

    [Test]
    public void Import_StartingGoldComesFromTheTreasuryTable()
    {
        var source = this.WriteSource(out var build);
        var output = Path.Combine(this.root, "out");

        Import(source, output, build);

        var clans = JArray.Parse(File.ReadAllText(Path.Combine(output, "Clan.json")));
        Assert.That(clans.Select(c => (int)c["StartingGold"]).Take(3), Is.EqualTo(new[] { 400, 25, 100 }));
        var provenance = JObject.Parse(File.ReadAllText(Path.Combine(output, "provenance.json")));
        Assert.That((string)provenance["files"]["Clan.json"]["StartingGold"], Does.StartWith("read-from-install"));
    }

    [Test]
    public void Import_WithoutTreasuryTable_KeepsManualStartingGold()
    {
        var source = this.WriteSource(out var build);
        build.StartingTreasury = null;
        var output = Path.Combine(this.root, "out");

        Import(source, output, build);

        var provenance = JObject.Parse(File.ReadAllText(Path.Combine(output, "provenance.json")));
        Assert.That((string)provenance["files"]["Clan.json"]["StartingGold"], Is.EqualTo("derived-from-manual"));
    }

    [TestCase("../escape")]
    [TestCase("")]
    [TestCase("has space")]
    public void Import_RejectsUnsafeModId(string modId)
    {
        var source = this.WriteSource(out var build);
        var output = Path.Combine(this.root, "out");

        var result = WarlordsModImporter.Import(new WarlordsImportOptions
        {
            SourceFolder = source, OutputFolder = output, ModId = modId, Builds = new[] { build }, Adapter = TestAdapter()
        });

        Assert.That(result.Succeeded, Is.False);
        Assert.That(Directory.Exists(output), Is.False);
    }

    [Test]
    public void Import_ReadsCityRecordFields()
    {
        var source = this.WriteSource(out var build);
        var output = Path.Combine(this.root, "out");

        Import(source, output, build);

        var city = JArray.Parse(File.ReadAllText(Path.Combine(output, "Worlds", "Illuria", "City.json")))
            .Single(c => (string)c["ShortName"] == "BravoKeep");
        Assert.That((string)city["DisplayName"], Is.EqualTo("Bravo Keep"));
        Assert.That((int)city["X"], Is.EqualTo(2));
        Assert.That((int)city["Y"], Is.EqualTo(MapHeight - 1 - 1));
        Assert.That((int)city["Defense"], Is.EqualTo(5));
        Assert.That((int)city["Income"], Is.EqualTo(27));
        Assert.That((string)city["ClanName"], Is.EqualTo("StormGiants"));
        var production = (JArray)city["ProductionInfos"];
        Assert.That(production.Select(p => (string)p["ArmyInfoName"]), Is.EqualTo(new[] { "LightInfantry", "Navy" }));
        Assert.That((int)production[1]["TurnsToProduce"], Is.EqualTo(9));
        Assert.That((int)production[1]["Strength"], Is.EqualTo(4));
        Assert.That((int)production[1]["Moves"], Is.EqualTo(18));
        Assert.That((int)production[1]["Upkeep"], Is.EqualTo(20));
    }

    [Test]
    public void Import_SiteCoordinatesComeBeforeTheName()
    {
        var source = this.WriteSource(out var build);
        var output = Path.Combine(this.root, "out");

        Import(source, output, build);

        var locations = JArray.Parse(File.ReadAllText(Path.Combine(output, "Worlds", "Illuria", "Location.json")));
        var shrine = locations.Single(l => (string)l["DisplayName"] == "Quiet Shrine");
        Assert.That(((int)shrine["X"], (int)shrine["Y"]), Is.EqualTo((4, MapHeight - 1 - 3)));
        Assert.That((string)shrine["Kind"], Is.EqualTo("Temple"));
        var ruin = locations.Single(l => (string)l["DisplayName"] == "Old Ruin");
        Assert.That(((int)ruin["X"], (int)ruin["Y"]), Is.EqualTo((5, MapHeight - 1)));
        Assert.That((string)ruin["Kind"], Is.EqualTo("Ruins"));
    }

    [Test]
    public void Import_MapsItemsHeroesArmiesAndTerrain()
    {
        var source = this.WriteSource(out var build);
        var output = Path.Combine(this.root, "out");

        Import(source, output, build);

        var artifacts = JArray.Parse(File.ReadAllText(Path.Combine(output, "Artifact.json")));
        Assert.That((string)artifacts[0]["ShortName"], Is.EqualTo("BladeOfTests"));
        Assert.That((int)artifacts[0]["CombatBonus"], Is.EqualTo(2));
        Assert.That((int)artifacts[1]["CommandBonus"], Is.EqualTo(1));

        var heroes = JObject.Parse(File.ReadAllText(Path.Combine(output, "Hero.json")));
        Assert.That(heroes["HeroNames"].Select(n => (string)n), Is.EqualTo(new[] { "Hero One", "Hero Two" }));
        Assert.That(heroes["RecruitingStrategy"], Is.Not.Null);

        var armies = JArray.Parse(File.ReadAllText(Path.Combine(output, "Army.json")));
        Assert.That(armies.Count, Is.EqualTo(16));
        Assert.That((string)armies[8]["ShortName"], Is.EqualTo("Pegasus"));
        Assert.That((string)armies[8]["DisplayName"], Is.EqualTo("Army 8"));

        var tiles = (JArray)JObject.Parse(File.ReadAllText(Path.Combine(output, "Worlds", "Illuria", "Map.json")))["Tiles"];
        Assert.That((string)tiles[MapWidth * (MapHeight - 1)]["TerrainShortName"], Is.EqualTo("Water"));
        Assert.That((string)tiles[MapWidth * (MapHeight - 1) + 1]["TerrainShortName"], Is.EqualTo("Water"), "Site anchors take the neighbour majority.");
    }

    [Test]
    public void Import_IsDeterministic_AndWritesNoAbsolutePaths()
    {
        var source = this.WriteSource(out var build);
        var first = Path.Combine(this.root, "a", "out");
        var second = Path.Combine(this.root, "b", "elsewhere");

        Import(source, first, build);
        Import(source, second, build);

        var firstFiles = Directory.GetFiles(first, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(first, f)).OrderBy(f => f).ToArray();
        var secondFiles = Directory.GetFiles(second, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(second, f)).OrderBy(f => f).ToArray();
        Assert.That(secondFiles, Is.EqualTo(firstFiles));
        foreach (var file in firstFiles)
        {
            var text = File.ReadAllText(Path.Combine(first, file));
            Assert.That(File.ReadAllText(Path.Combine(second, file)), Is.EqualTo(text), file);
            Assert.That(text, Does.Not.Contain(this.root), file);
        }
    }

    [Test]
    public void Import_ProvenanceMarksManualAndInstallFields()
    {
        var source = this.WriteSource(out var build);
        var output = Path.Combine(this.root, "out");

        Import(source, output, build);

        var provenance = JObject.Parse(File.ReadAllText(Path.Combine(output, "provenance.json")));
        Assert.That((string)provenance["buildId"], Is.EqualTo(build.Id));
        Assert.That((string)provenance["files"]["City.json"]["Income"], Is.EqualTo(WarlordsModImporter.Install));
        Assert.That((string)provenance["files"]["Army.json"]["TerrainCombatModifiers"], Is.EqualTo(WarlordsModImporter.Manual));
        Assert.That(provenance["sourceFiles"]["WARLORDS.EXE"], Is.Not.Null);
    }

    [Test]
    public void Lzexe_Unpacks_LiteralOnlyStream()
    {
        var payload = Encoding.ASCII.GetBytes("Synthetic load module for the LZEXE reader. 0123456789");
        var packed = SyntheticLzexe.PackLiterals(payload);

        Assert.That(Lzexe.IsPacked(packed), Is.True);
        var unpacked = Lzexe.Unpack(packed);
        Assert.That(unpacked[0], Is.EqualTo((byte)'M'));
        Assert.That(unpacked.Skip(unpacked.Length - payload.Length), Is.EqualTo(payload));
        Assert.That(unpacked.Length % 16, Is.EqualTo((payload.Length) % 16), "Header is padded to a 512-byte boundary.");
    }

    [Test]
    public void Sheet_CombinesAllPlanesAndOverlappingRuns()
    {
        var bytes = new List<byte> { 1, 0, 24, 0, 1, 0 };
        foreach (var mask in new byte[] { 128, 64, 32, 16 })
            bytes.AddRange(new byte[] { 0, mask, 255, 255, 1 });
        var decoded = IndexedSheet.Decode(bytes.ToArray(), 24, 1);
        Assert.That(decoded, Is.EqualTo(Enumerable.Repeat(new byte[] { 1, 2, 4, 8, 0, 0, 0, 0 }, 3).SelectMany(x => x)));
        for (int i = 0; i < bytes.Count; i++)
            Assert.Throws<InvalidDataException>(() => IndexedSheet.Decode(bytes.Take(i).ToArray(), 24, 1));
        bytes[10] = 2;
        Assert.Throws<InvalidDataException>(() => IndexedSheet.Decode(bytes.ToArray(), 24, 1));
        bytes[10] = 1;
        bytes[9] = 254;
        Assert.Throws<InvalidDataException>(() => IndexedSheet.Decode(bytes.ToArray(), 24, 1));
    }

    [Test]
    public void Adapter_DefaultLoads()
    {
        var adapter = WarlordsClassicAdapter.LoadDefault();

        Assert.That(adapter.TerrainByMapWord.Count, Is.GreaterThan(100));
        Assert.That(adapter.ArmyIds.Count, Is.EqualTo(16));
        Assert.That(adapter.ClanIds.Count, Is.EqualTo(8));
        Assert.That(adapter.ManualTerrain.Count, Is.GreaterThan(0));
    }

    [Test]
    public void Import_ExplicitTowerTerrainSurvivesWaterNeighboursAndOriginConversion()
    {
        var source = this.WriteSource(out var build);
        var output = Path.Combine(this.root, "coast");
        var adapter = WarlordsClassicAdapter.LoadDefault().Root;
        adapter["terrainByMapWord"]["0x0007"] = "Grass";
        adapter["terrainByMapWord"]["0xA407"] = "Water";
        adapter["terrainByMapWord"]["0x0027"] = "Grass";
        Import(source, output, build, WarlordsClassicAdapter.Parse(adapter.ToString()));

        var world = Path.Combine(output, "Worlds", "Illuria");
        var tiles = (JArray)JObject.Parse(File.ReadAllText(Path.Combine(world, "Map.json")))["Tiles"];
        var tower = tiles[MapWidth * (MapHeight - 1) + 1];
        var anchor = JArray.Parse(File.ReadAllText(Path.Combine(world, "SiteAnchor.json"))).Single();
        Assert.That((string)tower["TerrainShortName"], Is.EqualTo("Tower"));
        Assert.That((int)tower["X"], Is.EqualTo(1));
        Assert.That((int)tower["Y"], Is.EqualTo(MapHeight - 1));
        Assert.That((string)anchor["Terrain"], Is.EqualTo("Tower"));
        Assert.That((int)anchor["Y"], Is.EqualTo(MapHeight - 1));
        Assert.That((string)tiles[MapWidth * (MapHeight - 1)]["TerrainShortName"], Is.EqualTo("Water"));
        Assert.That(tiles.Count(t => (string)t["TerrainShortName"] == "Tower"), Is.EqualTo(1));
        var sites = JArray.Parse(File.ReadAllText(Path.Combine(world, "Location.json")));
        Assert.That(sites.Any(s => (string)s["Terrain"] == "Tower"), Is.False);
    }

    private static WarlordsImportResult Import(string source, string output, WarlordsBuild build,
        WarlordsClassicAdapter adapter = null)
    {
        var result = WarlordsModImporter.Import(new WarlordsImportOptions
        {
            SourceFolder = source,
            OutputFolder = output,
            Builds = new[] { build },
            Adapter = adapter ?? TestAdapter()
        });
        Assert.That(result.Errors, Is.Empty, string.Join("; ", result.Errors));
        return result;
    }

    /// <summary>The shipped adapter with a tiny terrain table for the synthetic map words.</summary>
    private static WarlordsClassicAdapter TestAdapter()
    {
        var adapter = WarlordsClassicAdapter.LoadDefault().Root;
        adapter["terrainByMapWord"] = new JObject { ["0x0007"] = "Grass", ["0xA407"] = "Water", ["0x0027"] = "Grass" };
        adapter["siteAnchorTerrainOverrides"] = new JObject();
        return WarlordsClassicAdapter.Parse(adapter.ToString());
    }

    /// <summary>Writes a synthetic install (unpacked image + map) and returns a build describing it.</summary>
    private string WriteSource(out WarlordsBuild build)
    {
        var image = new byte[0x1000];
        var cities = 0x100;
        var sites = 0x400;
        var items = 0x500;
        var profiles = 0x600;
        var slotTypes = 0x780;
        var heroNames = 0x800;
        var armyNames = 0x880;
        var clanNames = 0x980;
        var treasury = 0xA00;
        foreach (var (slot, gold) in new[] { (0, 400), (1, 25), (2, 7), (3, 100) })
        {
            image[treasury + slot * 0x14] = (byte)(gold & 0xFF);
            image[treasury + slot * 0x14 + 1] = (byte)(gold >> 8);
        }

        WriteCity(image, cities + 0 * 0x64, 0, 0, "Alpha", 6, 0, new[] { 2 });
        WriteCity(image, cities + 1 * 0x64, 2, 1, "Bravo Keep", 5, 1, new[] { 2, 5 });
        WriteCity(image, cities + 2 * 0x64, 4, 0, "Charlie", 6, 3, new[] { 1 });
        WriteCity(image, cities + 3 * 0x64, 0, 2, "Delta", 3, Neutral, new[] { 2 });

        WriteSite(image, sites + 0 * 28, 4, 3, "Quiet Shrine", 3);
        WriteSite(image, sites + 1 * 28, 5, 0, "Old Ruin", 4);

        WriteItem(image, items + 0 * 0x1E, "Blade of Tests", 1, 2);
        WriteItem(image, items + 1 * 0x1E, "Crown of Checks", 2, 1);

        for (var i = 0; i < 10; i++)
        {
            image[slotTypes + i * 2] = (byte)new[] { 0, 0, 0, 1, 2, 3, 4, 2, 5, 5 }[i];
        }

        WriteStrings(image, heroNames, "Hero One", "Hero Two");
        WriteStrings(image, armyNames, Enumerable.Range(0, 16).Select(i => "Army " + i).ToArray());
        WriteStrings(image, clanNames, "Alpha Clan", "Bravo Clan", "Unused Clan", "Delta Clan");

        var map = new byte[MapWidth * MapHeight * 2];
        for (var cell = 0; cell < MapWidth * MapHeight; cell++)
        {
            var word = cell < MapWidth * 2 ? 0xA407 : 0x0007;
            if (cell == 1)
            {
                word = 0x8117;
            }

            map[cell * 2] = (byte)(word & 0xFF);
            map[cell * 2 + 1] = (byte)(word >> 8);
        }

        var folder = Path.Combine(this.root, "install");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "WARLORDS.EXE"), image);
        File.WriteAllBytes(Path.Combine(folder, "illuria.MAP"), map);

        build = new WarlordsBuild
        {
            Id = "synthetic-test",
            ExecutableFile = "Warlords.exe",
            ExecutableSha256 = WarlordsBuildCatalog.Sha256(image),
            WorldId = "Illuria",
            MapFile = "Illuria.map",
            MapSha256 = WarlordsBuildCatalog.Sha256(map),
            MapWidth = MapWidth,
            NeutralOwnerSlot = Neutral,
            Cities = new TableLayout(cities, 4, 0x64),
            Sites = new TableLayout(sites, 2, 28),
            Items = new TableLayout(items, 2, 0x1E),
            MovementProfiles = new TableLayout(profiles, 16, 0x18),
            ProductionSlotTypes = new TableLayout(slotTypes, 10, 2),
            StartingTreasury = new TableLayout(treasury, 4, 0x14),
            HeroNames = new StringListLayout(heroNames, 2),
            ArmyNames = new StringListLayout(armyNames, 16),
            ClanNames = new StringListLayout(clanNames, 4)
        };
        return folder;
    }

    private static void WriteCity(byte[] image, int o, int x, int y, string name, int tier, int owner, int[] slots)
    {
        Word(image, o, x);
        Word(image, o + 2, y);
        Encoding.ASCII.GetBytes(name).CopyTo(image, o + 4);
        image[o + 0x18] = (byte)tier;
        image[o + 0x19] = (byte)owner;
        foreach (var slot in slots)
        {
            image[o + 0x1A + slot] = 1;
            image[o + 0x24 + slot] = (byte)(slot == 5 ? 9 : 1);
            image[o + 0x2E + slot] = (byte)(slot == 5 ? 4 : 3);
            image[o + 0x38 + slot] = (byte)(slot == 5 ? 18 : 10);
            image[o + 0x42 + slot] = (byte)(slot == 5 ? 20 : 4);
        }

        Word(image, o + 0x50, 27);
    }

    private static void WriteSite(byte[] image, int o, int x, int y, string name, int kind)
    {
        Word(image, o, x);
        Word(image, o + 2, y);
        Encoding.ASCII.GetBytes(name).CopyTo(image, o + 4);
        Word(image, o + 24, kind);
    }

    private static void WriteItem(byte[] image, int o, string name, int type, int amount)
    {
        Encoding.ASCII.GetBytes(name).CopyTo(image, o);
        image[o + 20] = (byte)type;
        image[o + 21] = (byte)amount;
    }

    private static void WriteStrings(byte[] image, int o, params string[] values)
    {
        foreach (var value in values)
        {
            Encoding.ASCII.GetBytes(value).CopyTo(image, o);
            o += value.Length + 1;
        }
    }

    private static void Word(byte[] image, int o, int value)
    {
        image[o] = (byte)(value & 0xFF);
        image[o + 1] = (byte)(value >> 8);
    }

    /// <summary>Builds a minimal LZ91 file whose compressed stream is all literals.</summary>
    private static class SyntheticLzexe
    {
        public static byte[] PackLiterals(byte[] payload)
        {
            var stream = new List<byte>();
            var slot = -1;
            var bitCount = 16;

            void Reserve()
            {
                slot = stream.Count;
                stream.Add(0);
                stream.Add(0);
                bitCount = 0;
            }

            void Bit(int bit)
            {
                if (bitCount == 16)
                {
                    Reserve();
                }

                if (bit != 0)
                {
                    var word = stream[slot] | (stream[slot + 1] << 8);
                    word |= 1 << bitCount;
                    stream[slot] = (byte)(word & 0xFF);
                    stream[slot + 1] = (byte)(word >> 8);
                }

                bitCount++;
                if (bitCount == 16)
                {
                    Reserve();
                }
            }

            Reserve();
            foreach (var b in payload)
            {
                Bit(1);
                stream.Add(b);
            }

            // End marker: long form with length byte 0.
            Bit(0);
            Bit(1);
            stream.Add(0);
            stream.Add(0);
            stream.Add(0);

            const int headerParagraphs = 2;
            var dataParagraphs = (stream.Count + 15) / 16;
            var stubParagraph = dataParagraphs;
            var file = new byte[(headerParagraphs + stubParagraph) * 16 + 0x160];
            Word(file, 0, 0x5A4D);
            Word(file, 4 * 2, headerParagraphs);
            Word(file, 0x0B * 2, stubParagraph);
            Word(file, 0x0C * 2, 0x1C);
            Encoding.ASCII.GetBytes("LZ91").CopyTo(file, 0x1C);
            stream.CopyTo(file, headerParagraphs * 16);

            var stub = (headerParagraphs + stubParagraph) * 16;
            Word(file, stub + 4 * 2, stubParagraph); // inf[4]: compressed data starts right after the header
            file[stub + 0x158] = 0; // relocation list: escape, then 0x0001 ends it
            Word(file, stub + 0x159, 1);
            return file;
        }
    }
}
