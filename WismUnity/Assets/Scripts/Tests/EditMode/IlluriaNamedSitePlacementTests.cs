using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Tilemaps;

public sealed class IlluriaNamedSitePlacementTests
{
    private sealed class Site { public string ShortName, Kind, Palette, Word; public int X,Y; }
    private static readonly Site[] Expected = {
        new Site { ShortName="TempleofIris", Kind="Temple", Palette="Temple", Word="0x8B07", X=22, Y=66 },
        new Site { ShortName="SeeroftheRiver", Kind="Sage", Palette="Sage", Word="0x8B07", X=45, Y=30 },
        new Site { ShortName="TempleofEmrik", Kind="Temple", Palette="Temple", Word="0x8B07", X=72, Y=57 },
        new Site { ShortName="GoldenLibrary", Kind="Library", Palette="Library", Word="0x8B07", X=102, Y=1 },
        new Site { ShortName="GreatLibrary", Kind="Library", Palette="Library", Word="0x8B07", X=11, Y=117 },
        new Site { ShortName="TempleofMiridine", Kind="Temple", Palette="Temple", Word="0x8B07", X=38, Y=93 },
        new Site { ShortName="TempleofLurinth", Kind="Temple", Palette="Temple", Word="0x8B07", X=74, Y=147 },
        new Site { ShortName="GrandOracle", Kind="Sage", Palette="Sage", Word="0x8B07", X=105, Y=133 },
        new Site { ShortName="GreyportRuins", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=21, Y=24 },
        new Site { ShortName="EmperorsCrypt", Kind="Ruins", Palette="Tomb", Word="0x8A07", X=7, Y=34 },
        new Site { ShortName="HarvestStone", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=18, Y=53 },
        new Site { ShortName="OldWoodsTower", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=12, Y=54 },
        new Site { ShortName="DruidsTemple", Kind="Ruins", Palette="Tomb", Word="0x8A07", X=29, Y=24 },
        new Site { ShortName="RuinsofKabor", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=49, Y=11 },
        new Site { ShortName="NirnsCrypt", Kind="Ruins", Palette="Tomb", Word="0x8A07", X=44, Y=57 },
        new Site { ShortName="NirnsDeep", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=45, Y=71 },
        new Site { ShortName="MirksDecay", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=55, Y=36 },
        new Site { ShortName="WizardsHearth", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=69, Y=18 },
        new Site { ShortName="DragonHalls", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=68, Y=66 },
        new Site { ShortName="Bridgetower", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=76, Y=41 },
        new Site { ShortName="CryptofMolok", Kind="Ruins", Palette="Tomb", Word="0x8A07", X=92, Y=6 },
        new Site { ShortName="HallsofChaos", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=100, Y=62 },
        new Site { ShortName="DragontowerRuins", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=86, Y=50 },
        new Site { ShortName="NevDolar", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=93, Y=68 },
        new Site { ShortName="TheOldInn", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=16, Y=99 },
        new Site { ShortName="ThroneofHoran", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=24, Y=122 },
        new Site { ShortName="ThroneofBalnor", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=18, Y=133 },
        new Site { ShortName="GiantsTomb", Kind="Ruins", Palette="Tomb", Word="0x8C07", X=24, Y=126 },
        new Site { ShortName="TowerofDeath", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=33, Y=81 },
        new Site { ShortName="RuinsofHaviel", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=42, Y=118 },
        new Site { ShortName="DuskStone", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=34, Y=145 },
        new Site { ShortName="DawnStone", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=37, Y=145 },
        new Site { ShortName="Gemhold", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=69, Y=132 },
        new Site { ShortName="DarkBarrows", Kind="Ruins", Palette="Tomb", Word="0x8C07", X=66, Y=102 },
        new Site { ShortName="DwarfHalls", Kind="Ruins", Palette="Ruins", Word="0x8A07", X=57, Y=81 },
        new Site { ShortName="Guardian", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=77, Y=121 },
        new Site { ShortName="TowerofNight", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=100, Y=109 },
        new Site { ShortName="CryptofBaal", Kind="Ruins", Palette="Tomb", Word="0x8A07", X=87, Y=125 },
        new Site { ShortName="TombofNaar", Kind="Ruins", Palette="Tomb", Word="0x8A07", X=82, Y=117 },
        new Site { ShortName="Monolyth", Kind="Ruins", Palette="Ruins", Word="0x8C07", X=94, Y=122 }
    };
    [Test]
    public void BothCatalogsContainFortyOriginalSitesWithCorrectKindsCoordinatesAndVisibility()
    {
        var root=Directory.GetParent(Application.dataPath).Parent.FullName;
        var paths=new[] {"WismClient/Wism.Client.Core/mod/Worlds/Illuria/Location.json",
            "WismUnity/Assets/Plugins/WismClient/Mods/Worlds/Illuria/Location.json"};
        Assert.That(File.ReadAllText(Path.Combine(root,paths[0])),Is.EqualTo(File.ReadAllText(Path.Combine(root,paths[1]))));
        var tiles=(JArray)JObject.Parse(File.ReadAllText(Path.Combine(root,"WismClient/Wism.Client.Core/mod/Worlds/Illuria/Map.json")))["Tiles"];
        foreach (var path in paths)
        {
            var sites=JArray.Parse(File.ReadAllText(Path.Combine(root,path)));
            Assert.That(sites.Count,Is.EqualTo(40));
            Assert.That(sites.Select(s=>s.Value<string>("ShortName")).Distinct().Count(),Is.EqualTo(40));
            Assert.That(sites.Select(s=>(s.Value<int>("X"),s.Value<int>("Y"))).Distinct().Count(),Is.EqualTo(40));
            foreach (var e in Expected)
            {
                var s=sites.Single(x=>x.Value<string>("ShortName")==e.ShortName);
                Assert.That((s.Value<int>("X"),s.Value<int>("Y")),Is.EqualTo((e.X,e.Y)),e.ShortName);
                Assert.That(s.Value<string>("Kind"),Is.EqualTo(e.Kind),e.ShortName);
                Assert.That(s.Value<bool?>("RenderInUnity")!=false,Is.True,e.ShortName);
                var palette=s.Value<string>("VisualTerrain");
                if (palette=="Tower" && s.Value<string>("Kind")!="Tower") palette=s.Value<string>("Kind");
                Assert.That(palette,Is.EqualTo(e.Palette),e.ShortName);
                var t=tiles.Single(x=>x.Value<int>("X")==e.X && x.Value<int>("Y")==e.Y);
                Assert.That(t.Value<string>("TerrainShortName"),Is.EqualTo("Grass"),e.ShortName);
                Assert.That(t.Value<string>("SourceRawWord"),Is.EqualTo(e.Word),e.ShortName);
            }
        }
    }
    [Test]
    public void SavedSceneContainsAllFortyMarkersWithCorrectTilesIncludingLurinthAndMonolyth()
    {
        var scene=EditorSceneManager.OpenScene("Assets/Scenes/Illuria.unity",OpenSceneMode.Additive);
        try
        {
            var transforms=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).ToArray();
            var map=transforms.Where(t=>t.name=="WorldTilemap").Select(t=>t.GetComponent<Tilemap>()).Single(t=>t!=null);
            var markers=transforms.Select(t=>t.GetComponent("LocationEntry")).Where(c=>c!=null).ToArray();
            Assert.That(markers.Length,Is.EqualTo(40));
            var container=transforms.Select(t=>t.GetComponent("LocationContainer")).Single(c=>c!=null);
            Assert.That(new SerializedObject(container).FindProperty("TotalLocations").intValue,Is.EqualTo(40));
            foreach (var e in Expected)
            {
                var marker=markers.Single(m=>new SerializedObject(m).FindProperty("locationShortName").stringValue==e.ShortName);
                var cell=new Vector3Int(e.X,155-e.Y,0);
                Assert.That(map.WorldToCell(marker.transform.position),Is.EqualTo(cell),e.ShortName);
                Assert.That(map.GetTile(cell)?.GetType().Name,Is.EqualTo(e.Palette+"Tile"),e.ShortName);
                Assert.That(map.GetSprite(cell),Is.Not.Null,e.ShortName);
                Assert.That(markers.Count(m=>map.WorldToCell(m.transform.position)==cell),Is.EqualTo(1),e.ShortName);
                Assert.That(marker.CompareTag("Location"),Is.True,e.ShortName);
                Assert.That(marker.GetComponent<SpriteRenderer>(),Is.Not.Null,e.ShortName);
            }
        }
        finally {EditorSceneManager.CloseScene(scene,true);}
    }
    [Test]
    public void DruidsTempleUsesTombArtWithUnchangedRuinsSemantics()
    {
        var root=Directory.GetParent(Application.dataPath).Parent.FullName;
        foreach (var path in new[] {"WismClient/Wism.Client.Core/mod/Worlds/Illuria/Location.json",
            "WismUnity/Assets/Plugins/WismClient/Mods/Worlds/Illuria/Location.json"})
        {
            var site=JArray.Parse(File.ReadAllText(Path.Combine(root,path))).Single(x=>x.Value<string>("ShortName")=="DruidsTemple");
            Assert.That(site.Value<string>("Kind"),Is.EqualTo("Ruins"),path);
            Assert.That(site.Value<string>("Terrain"),Is.EqualTo("Ruins"),path);
            Assert.That(site.Value<string>("SearchOrStatusTreatment"),Is.EqualTo("Ruins"),path);
            Assert.That((site.Value<int>("X"),site.Value<int>("Y")),Is.EqualTo((29,24)),path);
            Assert.That(site.Value<string>("VisualTerrain"),Is.EqualTo("Tomb"),path);
            Assert.That(site.Value<string>("VisualClass"),Is.EqualTo("Tomb/Crypt"),path);
        }

        var temple=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefab/Editor/Temple.prefab");
        var tomb=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefab/Editor/Tomb.prefab");
        Assert.That(temple!=null && tomb!=null,Is.True);
        var scene=EditorSceneManager.OpenScene("Assets/Scenes/Illuria.unity",OpenSceneMode.Additive);
        try
        {
            var transforms=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).ToArray();
            var map=transforms.Where(t=>t.name=="WorldTilemap").Select(t=>t.GetComponent<Tilemap>()).Single(t=>t!=null);
            var markers=transforms.Select(t=>t.GetComponent("LocationEntry")).Where(c=>c!=null).ToArray();
            string Name(Component m)=>new SerializedObject(m).FindProperty("locationShortName").stringValue;
            GameObject Source(Component m)=>PrefabUtility.GetCorrespondingObjectFromSource(m.gameObject);
            var druids=markers.Single(m=>Name(m)=="DruidsTemple");
            Assert.That(Source(druids),Is.SameAs(tomb),"Marker art must match the tile art.");
            Assert.That(map.GetTile(new Vector3Int(29,155-24,0))?.GetType().Name,Is.EqualTo("TombTile"));
            // The four real temples keep temple art; tomb art now covers the seven crypt/tomb sites plus this one.
            Assert.That(markers.Where(m=>Source(m)==temple).Select(Name),
                Is.EquivalentTo(new[] {"TempleofIris","TempleofEmrik","TempleofMiridine","TempleofLurinth"}));
            Assert.That(markers.Where(m=>Source(m)==tomb).Select(Name),
                Is.EquivalentTo(Expected.Where(e=>e.Palette=="Tomb").Select(e=>e.ShortName)));
            Assert.That(Expected.Count(e=>e.Palette=="Tomb"),Is.EqualTo(8));
        }
        finally {EditorSceneManager.CloseScene(scene,true);}
    }
}
