using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

public sealed class IlluriaNamedSitePlacementTests
{
    [Serializable] private class Catalog { public Site[] Items; }
    [Serializable] private class Site { public string ShortName, Kind, VisualTerrain; public int X, Y; }
    private static readonly Site[] Expected = {
        new Site { ShortName="SeeroftheRiver", Kind="Sage", X=45, Y=30 },
        new Site { ShortName="TempleofEmrik", Kind="Temple", X=72, Y=57 },
        new Site { ShortName="GoldenLibrary", Kind="Library", X=102, Y=1 },
        new Site { ShortName="GreatLibrary", Kind="Library", X=11, Y=117 },
        new Site { ShortName="TempleofMiridine", Kind="Temple", X=38, Y=93 }
    };

    [Test]
    public void BothCatalogsContainFiveDistinctCorrectSitesWithoutDuplicates()
    {
        var root = Directory.GetParent(Application.dataPath).Parent.FullName;
        var paths = new[] { "WismClient/Wism.Client.Core/mod/Worlds/Illuria/Location.json",
            "WismUnity/Assets/Plugins/WismClient/Mods/Worlds/Illuria/Location.json" };
        Assert.That(File.ReadAllText(Path.Combine(root, paths[0])), Is.EqualTo(File.ReadAllText(Path.Combine(root, paths[1]))));
        foreach (var path in paths)
        {
            var sites = JsonUtility.FromJson<Catalog>("{\"Items\":" + File.ReadAllText(Path.Combine(root, path)) + "}").Items;
            Assert.That(sites.Length, Is.EqualTo(40));
            Assert.That(sites.Select(s => s.ShortName).Distinct().Count(), Is.EqualTo(40));
            Assert.That(sites.Select(s => new Vector2Int(s.X,s.Y)).Distinct().Count(), Is.EqualTo(40));
            foreach (var expected in Expected)
            {
                var site = sites.Single(s => s.ShortName == expected.ShortName);
                Assert.That(new Vector2Int(site.X,site.Y), Is.EqualTo(new Vector2Int(expected.X,expected.Y)), site.ShortName);
                Assert.That(site.Kind, Is.EqualTo(expected.Kind));
                Assert.That(site.VisualTerrain, Is.EqualTo(expected.Kind));
            }
            var iris = sites.Single(s => s.ShortName == "TempleofIris");
            Assert.That(new Vector2Int(iris.X,iris.Y), Is.EqualTo(new Vector2Int(22,66)), "Do not undo the earlier Iris correction");
        }
    }

    [Test]
    public void SceneMarkersTilesAndSpritesMatchFiveSitesAndVacatedCellIsGrass()
    {
        var scene = EditorSceneManager.OpenScene("Assets/Scenes/Illuria.unity", OpenSceneMode.Additive);
        try
        {
            var transforms = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true)).ToArray();
            var map = transforms.Where(t => t.name == "WorldTilemap").Select(t => t.GetComponent<Tilemap>()).Single(t => t != null);
            var markers = transforms.Select(t => t.GetComponent("LocationEntry")).Where(c => c != null).ToArray();
            Assert.That(markers.Length, Is.EqualTo(39), "Only the existing hidden Monolyth is omitted from the 40-record catalog");
            foreach (var expected in Expected)
            {
                var marker = markers.Single(m => new SerializedObject(m).FindProperty("locationShortName").stringValue == expected.ShortName);
                var cell = new Vector3Int(expected.X,155-expected.Y,0);
                Assert.That(map.WorldToCell(marker.transform.position), Is.EqualTo(cell));
                Assert.That(map.GetTile(cell)?.GetType().Name, Is.EqualTo(expected.Kind + "Tile"), expected.ShortName);
                Assert.That(map.GetSprite(cell), Is.Not.Null, expected.ShortName);
                Assert.That(markers.Count(m => map.WorldToCell(m.transform.position) == cell), Is.EqualTo(1));
            }
            var vacated = new Vector3Int(74,8,0);
            Assert.That(map.GetTile(vacated), Is.SameAs(AssetDatabase.LoadAssetAtPath<TileBase>("Assets/PalletTiles/grass.asset")));
            Assert.That(markers.Any(m => map.WorldToCell(m.transform.position) == vacated), Is.False);
            Assert.That(map.GetTile(new Vector3Int(22,89,0))?.GetType().Name, Is.EqualTo("TempleTile"));
        }
        finally { EditorSceneManager.CloseScene(scene, true); }
    }
}
