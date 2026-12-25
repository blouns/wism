using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class WorldMapJsonTests
{
    private string root = null!;

    [SetUp]
    public void SetUp()
    {
        this.root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "world-map-json-" + Guid.NewGuid().ToString("N"));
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
    public void Read_BuildsGridByCoordinate_NotByFileOrder()
    {
        this.WriteMap("{\"Name\":\"Tiny\",\"MapXUpperBound\":2,\"MapYUpperBound\":2,\"Tiles\":[" +
                      "{\"X\":1,\"Y\":1,\"TerrainShortName\":\"Hill\"}," +
                      "{\"X\":0,\"Y\":0,\"TerrainShortName\":\"Grass\"}," +
                      "{\"X\":1,\"Y\":0,\"TerrainShortName\":\"Water\"}]}");

        var entity = WorldMapJson.Read(this.root, "Tiny");
        var grid = WorldMapJson.BuildTerrainGrid(entity, Terrains("Grass", "Water", "Hill", "Void"));

        Assert.That(grid.GetLength(0), Is.EqualTo(2));
        Assert.That(grid.GetLength(1), Is.EqualTo(2));
        Assert.That(grid[0, 0].Terrain.ShortName, Is.EqualTo("Grass"));
        Assert.That(grid[1, 0].Terrain.ShortName, Is.EqualTo("Water"));
        Assert.That(grid[1, 1].Terrain.ShortName, Is.EqualTo("Hill"));
        Assert.That(grid[0, 1].Terrain.ShortName, Is.EqualTo("Void"), "A cell the file leaves out is Void.");
    }

    [TestCase("{\"MapXUpperBound\":0,\"MapYUpperBound\":2,\"Tiles\":[]}", "out of range")]
    [TestCase("{\"MapXUpperBound\":2,\"MapYUpperBound\":2}", "no Tiles")]
    [TestCase("{\"MapXUpperBound\":2,\"MapYUpperBound\":2,\"Tiles\":[{\"X\":2,\"Y\":0,\"TerrainShortName\":\"Grass\"}]}", "outside")]
    [TestCase("{\"MapXUpperBound\":2,\"MapYUpperBound\":2,\"Tiles\":[{\"X\":0,\"Y\":0,\"TerrainShortName\":\"Grass\"},{\"X\":0,\"Y\":0,\"TerrainShortName\":\"Grass\"}]}", "more than once")]
    [TestCase("{not json", "Map.json")]
    public void Read_RejectsBadMaps_NamingTheProblem(string json, string expected)
    {
        this.WriteMap(json);

        var ex = Assert.Throws<InvalidDataException>(() => WorldMapJson.Read(this.root, "Tiny"));

        Assert.That(ex!.Message, Does.Contain(expected));
    }

    [Test]
    public void BuildTerrainGrid_RejectsUnknownTerrain()
    {
        this.WriteMap("{\"MapXUpperBound\":1,\"MapYUpperBound\":1,\"Tiles\":[{\"X\":0,\"Y\":0,\"TerrainShortName\":\"Lava\"}]}");
        var entity = WorldMapJson.Read(this.root, "Tiny");

        var ex = Assert.Throws<InvalidDataException>(() => WorldMapJson.BuildTerrainGrid(entity, Terrains("Grass", "Void")));

        Assert.That(ex!.Message, Does.Contain("Lava"));
    }

    [Test]
    public void Read_MissingMapThrowsFileNotFound()
    {
        Assert.That(WorldMapJson.Exists(this.root, "Nowhere"), Is.False);
        Assert.Throws<FileNotFoundException>(() => WorldMapJson.Read(this.root, "Nowhere"));
    }

    private void WriteMap(string json)
    {
        var path = WorldMapJson.MapPath(this.root, "Tiny");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }

    private static Dictionary<string, Terrain> Terrains(params string[] names)
    {
        var map = new Dictionary<string, Terrain>();
        foreach (var name in names)
        {
            map[name] = Terrain.Create(new TerrainInfo { ShortName = name, DisplayName = name });
        }

        return map;
    }
}
