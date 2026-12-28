using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using WismUnity.Playground;

public class WorldSceneLayoutTests
{
    private List<JObject> cells;
    private List<JObject> towns;
    private List<JObject> sites;

    [SetUp]
    public void SetUp()
    {
        cells = new List<JObject>();
        for (var y = 0; y < 3; y++)
            for (var x = 0; x < 4; x++)
                cells.Add(new JObject
                {
                    ["X"] = x, ["Y"] = y,
                    ["TerrainShortName"] = x < 2 && y > 0 ? "Castle" : "Grass"
                });
        towns = new List<JObject> { Marker("Keep", 0, 2) };
        sites = new List<JObject> { Marker("Well", 3, 0) };
    }

    static JObject Marker(string name, int x, int y) =>
        new JObject { ["ShortName"] = name, ["X"] = x, ["Y"] = y };

    void Validate() => WorldSceneLayout.Validate(cells, towns, sites, 4, 3);

    [Test]
    public void AcceptsUnorderedCoordinatesAndDescendingFootprint()
    {
        cells.Reverse();
        Validate();
    }

    [TestCase("duplicate")]
    [TestCase("negative")]
    [TestCase("outside")]
    [TestCase("hole")]
    [TestCase("flipped")]
    [TestCase("orphan")]
    [TestCase("overlap")]
    [TestCase("tower")]
    [TestCase("site-name")]
    [TestCase("no-id")]
    public void RejectsInvalidLayout(string problem)
    {
        switch (problem)
        {
            case "duplicate": cells[0]["X"] = 1; break;
            case "negative": cells[0]["X"] = -1; break;
            case "outside": cells[0]["Y"] = 3; break;
            case "hole": cells.RemoveAt(0); break;
            case "flipped": towns[0]["Y"] = 0; break;
            case "orphan": towns.Clear(); break;
            case "overlap": sites[0] = Marker("Well", 1, 1); break;
            case "tower": cells[3]["TerrainShortName"] = "Tower"; break;
            case "site-name": sites.Add(Marker("well", 2, 0)); break;
            case "no-id": sites[0].Remove("ShortName"); break;
        }
        Assert.Throws<InvalidDataException>(Validate);
    }
}
