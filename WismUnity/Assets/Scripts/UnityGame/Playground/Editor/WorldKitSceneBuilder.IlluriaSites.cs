using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Assets.Scripts.Editors;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace WismUnity.Playground
{
    public static partial class WorldKitSceneBuilder
    {
        private sealed class SiteMove
        {
            public readonly string Name, Kind, Palette, PreviousPalette, Word;
            public readonly Vector2Int From, To;
            public SiteMove(string name, string kind, string palette, string previousPalette, string word, int ox, int oy, int x, int y)
            { Name=name; Kind=kind; Palette=palette; PreviousPalette=previousPalette; Word=word; From=new Vector2Int(ox,oy); To=new Vector2Int(x,y); }
        }

        // Original named-site coordinates; From is the unrepaired saved scene, not the partially corrected catalog.
        private static readonly SiteMove[] IlluriaSiteMoves = {
            new SiteMove("TempleofIris", "Temple", "Temple", "Temple", "0x8B07", 22, 66, 22, 66),
            new SiteMove("SeeroftheRiver", "Sage", "Sage", "Grass", "0x8B07", 72, 57, 45, 30),
            new SiteMove("TempleofEmrik", "Temple", "Temple", "Sage", "0x8B07", 102, 1, 72, 57),
            new SiteMove("GoldenLibrary", "Library", "Library", "Temple", "0x8B07", 11, 117, 102, 1),
            new SiteMove("GreatLibrary", "Library", "Library", "Library", "0x8B07", 38, 93, 11, 117),
            new SiteMove("TempleofMiridine", "Temple", "Temple", "Library", "0x8B07", 74, 147, 38, 93),
            new SiteMove("TempleofLurinth", "Temple", "Temple", "Temple", "0x8B07", 105, 133, 74, 147),
            new SiteMove("GrandOracle", "Sage", "Sage", "Temple", "0x8B07", 21, 24, 105, 133),
            new SiteMove("GreyportRuins", "Ruins", "Ruins", "Sage", "0x8C07", 7, 34, 21, 24),
            new SiteMove("EmperorsCrypt", "Ruins", "Tomb", "Ruins", "0x8A07", 18, 53, 7, 34),
            new SiteMove("HarvestStone", "Ruins", "Ruins", "Tomb", "0x8A07", 12, 54, 18, 53),
            new SiteMove("OldWoodsTower", "Ruins", "Ruins", "Ruins", "0x8C07", 29, 24, 12, 54),
            new SiteMove("DruidsTemple", "Ruins", "Tomb", "Ruins", "0x8A07", 49, 11, 29, 24),
            new SiteMove("RuinsofKabor", "Ruins", "Ruins", "Temple", "0x8C07", 44, 57, 49, 11),
            new SiteMove("NirnsCrypt", "Ruins", "Tomb", "Ruins", "0x8A07", 45, 71, 44, 57),
            new SiteMove("NirnsDeep", "Ruins", "Ruins", "Tomb", "0x8C07", 55, 36, 45, 71),
            new SiteMove("MirksDecay", "Ruins", "Ruins", "Ruins", "0x8C07", 69, 18, 55, 36),
            new SiteMove("WizardsHearth", "Ruins", "Ruins", "Ruins", "0x8A07", 68, 66, 69, 18),
            new SiteMove("DragonHalls", "Ruins", "Ruins", "Ruins", "0x8A07", 76, 41, 68, 66),
            new SiteMove("Bridgetower", "Ruins", "Ruins", "Ruins", "0x8C07", 92, 6, 76, 41),
            new SiteMove("CryptofMolok", "Ruins", "Tomb", "Ruins", "0x8A07", 100, 62, 92, 6),
            new SiteMove("HallsofChaos", "Ruins", "Ruins", "Tomb", "0x8A07", 86, 50, 100, 62),
            new SiteMove("DragontowerRuins", "Ruins", "Ruins", "Ruins", "0x8C07", 93, 68, 86, 50),
            new SiteMove("NevDolar", "Ruins", "Ruins", "Ruins", "0x8C07", 16, 99, 93, 68),
            new SiteMove("TheOldInn", "Ruins", "Ruins", "Ruins", "0x8C07", 24, 122, 16, 99),
            new SiteMove("ThroneofHoran", "Ruins", "Ruins", "Ruins", "0x8A07", 18, 133, 24, 122),
            new SiteMove("ThroneofBalnor", "Ruins", "Ruins", "Ruins", "0x8A07", 24, 126, 18, 133),
            new SiteMove("GiantsTomb", "Ruins", "Tomb", "Ruins", "0x8C07", 33, 81, 24, 126),
            new SiteMove("TowerofDeath", "Ruins", "Ruins", "Tomb", "0x8C07", 42, 118, 33, 81),
            new SiteMove("RuinsofHaviel", "Ruins", "Ruins", "Ruins", "0x8C07", 34, 145, 42, 118),
            new SiteMove("DuskStone", "Ruins", "Ruins", "Ruins", "0x8A07", 37, 145, 34, 145),
            new SiteMove("DawnStone", "Ruins", "Ruins", "Ruins", "0x8A07", 69, 132, 37, 145),
            new SiteMove("Gemhold", "Ruins", "Ruins", "Ruins", "0x8A07", 66, 102, 69, 132),
            new SiteMove("DarkBarrows", "Ruins", "Tomb", "Ruins", "0x8C07", 57, 81, 66, 102),
            new SiteMove("DwarfHalls", "Ruins", "Ruins", "Tomb", "0x8A07", 77, 121, 57, 81),
            new SiteMove("Guardian", "Ruins", "Ruins", "Ruins", "0x8C07", 100, 109, 77, 121),
            new SiteMove("TowerofNight", "Ruins", "Ruins", "Ruins", "0x8C07", 87, 125, 100, 109),
            new SiteMove("CryptofBaal", "Ruins", "Tomb", "Ruins", "0x8A07", 82, 117, 87, 125),
            new SiteMove("TombofNaar", "Ruins", "Tomb", "Tomb", "0x8A07", 94, 122, 82, 117),
            new SiteMove("Monolyth", "Ruins", "Ruins", "Tomb", "0x8C07", 9, 0, 94, 122)
        };

        // Requested art-only corrections on the already repaired scene. Kind, coordinates and search are unchanged.
        private static readonly (string Name, string From, string To)[] IlluriaVisualCorrections = {
            ("DruidsTemple", "Temple", "Tomb")
        };

        public static void CorrectIlluriaSiteVisualsFromCommandLine()
        {
            var args=Environment.GetCommandLineArgs();
            var output=ReadArg(args,"out",string.Empty);
            try
            {
                if (!Application.isBatchMode || string.IsNullOrEmpty(output) || !Path.IsPathRooted(output) ||
                    !Directory.Exists(Path.GetDirectoryName(output)) || File.Exists(output))
                    throw new InvalidOperationException("Use batch mode and a fresh absolute output in an existing directory.");
                var mode=ReadArg(args,"mode","verify");
                if (mode!="repair" && mode!="verify") throw new ArgumentException("mode must be repair or verify");
                File.WriteAllText(output,CorrectIlluriaSiteVisuals(mode=="repair").ToString());
                EditorApplication.Exit(0);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                if (Path.IsPathRooted(output) && Directory.Exists(Path.GetDirectoryName(output)) && !File.Exists(output))
                    File.WriteAllText(output,new JObject {["Status"]="Failed",["Error"]=ex.ToString()}.ToString());
                EditorApplication.Exit(1);
            }
        }

        private static JObject CorrectIlluriaSiteVisuals(bool apply)
        {
            const string scenePath="Assets/Scenes/Illuria.unity";
            var root=Path.Combine(PluginWorldsRoot,"Illuria");
            var records=LoadRecords(Path.Combine(root,"Location.json"));
            if (!JToken.DeepEquals(JToken.Parse(File.ReadAllText(Path.Combine(root,"Location.json"))),
                JToken.Parse(File.ReadAllText("../WismClient/Wism.Client.Core/mod/Worlds/Illuria/Location.json"))))
                throw new InvalidDataException("Core/plugin catalogs differ");
            var assets=LoadTileAssets();
            var scene=EditorSceneManager.OpenScene(scenePath,OpenSceneMode.Single);
            try
            {
                var map=FindWorldTilemap(scene);
                var container=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<LocationContainer>(true)).Single();
                var entries=container.GetComponentsInChildren<LocationEntry>(true);
                if (entries.Length!=40 || container.TotalLocations!=40)
                    throw new InvalidDataException("Run the all-site repair before visual corrections");
                var bounds=map.cellBounds;
                var beforeTiles=map.GetTilesBlock(bounds);
                var cellList=new List<Vector3Int>();
                foreach (var cell in bounds.allPositionsWithin) cellList.Add(cell);
                var cells=cellList.ToArray();
                var correctionCells=new HashSet<Vector3Int>();
                var others=entries.Where(e=>IlluriaVisualCorrections.All(c=>c.Name!=e.locationShortName))
                    .ToDictionary(e=>e,e=>(e.transform.position,e.transform.GetSiblingIndex()));
                int painted=0, replaced=0, pending=0;
                foreach (var c in IlluriaVisualCorrections)
                {
                    var site=IlluriaSiteMoves.Single(s=>s.Name==c.Name);
                    var record=records.Single(r=>r.Value<string>("ShortName")==c.Name);
                    if (site.Palette!=c.To || ResolveLocationVisualTerrain(record)!=c.To || record.Value<string>("Kind")!=site.Kind ||
                        record.Value<int>("X")!=site.To.x || record.Value<int>("Y")!=site.To.y)
                        throw new InvalidDataException("Catalog/table not corrected: "+c.Name);
                    var cell=SiteCell(site.To);
                    correctionCells.Add(cell);
                    var tile=map.GetTile(cell);
                    if (tile!=assets[c.From] && tile!=assets[c.To]) throw new InvalidDataException("Unexpected saved tile at "+cell);
                    var entry=entries.Single(e=>e.locationShortName==c.Name);
                    if (!PositionMatches(entry.transform.position,GetCellCenter(map,cell)))
                        throw new InvalidDataException("Unexpected saved marker: "+c.Name);
                    var fromPrefab=GetLocationMarkerPrefab(c.From);
                    var toPrefab=GetLocationMarkerPrefab(c.To);
                    var source=PrefabUtility.GetCorrespondingObjectFromSource(entry.gameObject);
                    if (fromPrefab==null || toPrefab==null || (source!=fromPrefab && source!=toPrefab))
                        throw new InvalidDataException("Unexpected marker prefab: "+c.Name);
                    if (tile!=assets[c.To]) pending++;
                    if (source!=toPrefab) pending++;
                    if (!apply) continue;
                    if (tile!=assets[c.To])
                    {
                        ClearEditorTileCaches();
                        map.SetTile(cell,assets[c.To]);
                        painted++;
                    }
                    if (source!=toPrefab)
                    {
                        var index=entry.transform.GetSiblingIndex();
                        var position=entry.transform.position;
                        var scale=entry.transform.localScale;
                        var marker=InstantiateMarker(toPrefab,scene,container.transform,c.Name);
                        marker.transform.position=position;
                        marker.transform.localScale=scale;
                        marker.GetComponent<LocationEntry>().locationShortName=c.Name;
                        UnityEngine.Object.DestroyImmediate(entry.gameObject);
                        marker.transform.SetSiblingIndex(index);
                        PrefabUtility.RecordPrefabInstancePropertyModifications(marker.transform);
                        PrefabUtility.RecordPrefabInstancePropertyModifications(marker.GetComponent<LocationEntry>());
                        replaced++;
                    }
                }

                if (map.cellBounds!=bounds) throw new InvalidOperationException("Tile bounds changed");
                var afterTiles=map.GetTilesBlock(bounds);
                for (var i=0;i<cells.Length;i++)
                    if (!correctionCells.Contains(cells[i]) && beforeTiles[i]!=afterTiles[i])
                        throw new InvalidOperationException("Unrelated tile changed: "+cells[i]);
                entries=container.GetComponentsInChildren<LocationEntry>(true);
                if (entries.Length!=40 || container.TotalLocations!=40 || !LocationMarkersAreRuntimeReady(entries))
                    throw new InvalidOperationException("Final marker inventory invalid");
                foreach (var pair in others)
                    if (pair.Key==null || pair.Key.transform.position!=pair.Value.Item1 || pair.Key.transform.GetSiblingIndex()!=pair.Value.Item2)
                        throw new InvalidOperationException("Unrelated marker changed");
                if (apply)
                {
                    foreach (var c in IlluriaVisualCorrections)
                    {
                        var cell=SiteCell(IlluriaSiteMoves.Single(s=>s.Name==c.Name).To);
                        var entry=entries.Single(e=>e.locationShortName==c.Name);
                        if (map.GetTile(cell)!=assets[c.To] || map.GetSprite(cell)==null ||
                            PrefabUtility.GetCorrespondingObjectFromSource(entry.gameObject)!=GetLocationMarkerPrefab(c.To) ||
                            !PositionMatches(entry.transform.position,GetCellCenter(map,cell)))
                            throw new InvalidOperationException("Final visual mismatch: "+c.Name);
                    }
                    if (painted+replaced>0)
                    {
                        EditorSceneManager.MarkSceneDirty(scene);
                        if (!EditorSceneManager.SaveScene(scene,scenePath)) throw new IOException("Scene save failed");
                    }
                }
                return new JObject {
                    ["Status"]=apply || pending==0 ? "Passed" : "Pending",["Mode"]=apply?"repair":"verify",
                    ["Corrections"]=IlluriaVisualCorrections.Length,["Pending"]=apply?0:pending,
                    ["PaintedTiles"]=painted,["ReplacedMarkers"]=replaced,["MarkerInventory"]=40,
                    ["UnrelatedTilesAndMarkersUnchanged"]=true,["Saved"]=apply && painted+replaced>0
                };
            }
            finally {EditorSceneManager.CloseScene(scene,true);}
        }

        public static void RepairIlluriaNamedSitesFromCommandLine()
        {
            var args=Environment.GetCommandLineArgs();
            var output=ReadArg(args,"out",string.Empty);
            try
            {
                if (!Application.isBatchMode || string.IsNullOrEmpty(output) || !Path.IsPathRooted(output) ||
                    !Directory.Exists(Path.GetDirectoryName(output)) || File.Exists(output))
                    throw new InvalidOperationException("Use batch mode and a fresh absolute output in an existing directory.");
                var mode=ReadArg(args,"mode","verify");
                if (mode!="repair" && mode!="verify") throw new ArgumentException("mode must be repair or verify");
                File.WriteAllText(output,RepairIlluriaSites(mode=="repair").ToString());
                EditorApplication.Exit(0);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                if (Path.IsPathRooted(output) && Directory.Exists(Path.GetDirectoryName(output)) && !File.Exists(output))
                    File.WriteAllText(output,new JObject {["Status"]="Failed",["Error"]=ex.ToString()}.ToString());
                EditorApplication.Exit(1);
            }
        }

        private static JObject RepairIlluriaSites(bool apply)
        {
            const string scenePath="Assets/Scenes/Illuria.unity";
            var root=Path.Combine(PluginWorldsRoot,"Illuria");
            var records=LoadRecords(Path.Combine(root,"Location.json"));
            if (!JToken.DeepEquals(JToken.Parse(File.ReadAllText(Path.Combine(root,"Location.json"))),
                JToken.Parse(File.ReadAllText("../WismClient/Wism.Client.Core/mod/Worlds/Illuria/Location.json"))))
                throw new InvalidDataException("Core/plugin catalogs differ");
            if (records.Count!=40 || GetUnityVisibleLocations(records).Count!=40 ||
                records.GroupBy(r=>r.Value<string>("ShortName")).Any(g=>g.Count()!=1) ||
                records.GroupBy(r=>(r.Value<int>("X"),r.Value<int>("Y"))).Any(g=>g.Count()!=1))
                throw new InvalidDataException("Expected 40 unique visible sites");
            var baseTiles=LoadMapTiles(Path.Combine(root,"Map.json"));
            var cities=LoadRecords(Path.Combine(root,"City.json"));
            if (ComputeMapWidth(baseTiles)!=109 || ComputeMapHeight(baseTiles)!=156)
                throw new InvalidDataException("Unexpected map dimensions");
            foreach (var site in IlluriaSiteMoves)
            {
                var record=records.Single(r=>r.Value<string>("ShortName")==site.Name);
                var tile=baseTiles.Single(t=>t.Value<int>("X")==site.To.x && t.Value<int>("Y")==site.To.y);
                if (record.Value<int>("X")!=site.To.x || record.Value<int>("Y")!=site.To.y ||
                    record.Value<string>("Kind")!=site.Kind || ResolveLocationVisualTerrain(record)!=site.Palette ||
                    tile.Value<string>("TerrainShortName")!="Grass" || tile.Value<string>("SourceRawWord")!=site.Word)
                    throw new InvalidDataException("Catalog/terrain mismatch: "+site.Name);
                if (cities.Any(c=>site.To.x>=c.Value<int>("X") && site.To.x<=c.Value<int>("X")+1 &&
                    site.To.y>=c.Value<int>("Y") && site.To.y<=c.Value<int>("Y")+1))
                    throw new InvalidDataException("Site overlaps city: "+site.Name);
            }

            var scene=EditorSceneManager.OpenScene(scenePath,OpenSceneMode.Single);
            try
            {
                var map=FindWorldTilemap(scene);
                var container=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<LocationContainer>(true)).Single();
                if (container.ImportLocationsFromTilemap || container.Reset) throw new InvalidDataException("Automatic marker generation enabled");
                var entries=container.GetComponentsInChildren<LocationEntry>(true);
                if (entries.GroupBy(e=>e.locationShortName).Any(g=>g.Count()!=1) ||
                    entries.Any(e=>!IlluriaSiteMoves.Any(s=>s.Name==e.locationShortName)))
                    throw new InvalidDataException("Unexpected marker identity");
                var initial=entries.Length==39 && entries.All(e=>e.locationShortName!="Monolyth");
                if (!initial && (entries.Length!=40 || !entries.Any(e=>e.locationShortName=="Monolyth")))
                    throw new InvalidDataException("Expected original 39 or repaired 40 markers");
                if (container.TotalLocations!=(initial?0:40)) throw new InvalidDataException("Location count metadata mismatch");
                var assets=LoadTileAssets();
                var allowed=IlluriaSiteMoves.ToDictionary(s=>SiteCell(s.To),s=>assets[s.Palette]);
                if (allowed.Count!=40 || IlluriaSiteMoves.Where(s=>s.Name!="Monolyth").Any(s=>!allowed.ContainsKey(SiteCell(s.From))))
                    throw new InvalidDataException("Unexpected allowed-cell union; no clearing is permitted");
                foreach (var site in IlluriaSiteMoves)
                {
                    var cell=SiteCell(site.To);
                    if (map.GetTile(cell)!=assets[initial?site.PreviousPalette:site.Palette])
                        throw new InvalidDataException("Unexpected saved tile at "+cell);
                    if (initial && site.Name=="Monolyth") continue;
                    var entry=entries.Single(e=>e.locationShortName==site.Name);
                    if (!PositionMatches(entry.transform.position,GetCellCenter(map,SiteCell(initial?site.From:site.To))))
                        throw new InvalidDataException("Unexpected saved marker: "+site.Name);
                }
                if (!apply && initial) throw new InvalidDataException("All-site repair not installed");
                var moved=initial?38:0; var created=initial?1:0;
                var painted=allowed.Count(p=>map.GetTile(p.Key)!=p.Value);
                if (painted!=(initial?20:0)) throw new InvalidDataException("Unexpected paint count");

                var transforms=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).ToArray();
                var states=transforms.ToDictionary(t=>t,t=>new TransformState(t));
                var movable=new HashSet<Transform>(entries.Select(e=>e.transform));
                var components=transforms.SelectMany(t=>t.GetComponents<Component>()).ToArray();
                if (components.Any(c=>c==null)) throw new InvalidDataException("Missing scene script");
                var serialized=components.Where(c=>!(c is Transform) && c!=map && c!=container)
                    .ToDictionary(c=>c,c=>EditorJsonUtility.ToJson(c));
                var objects=transforms.ToDictionary(t=>t.gameObject,t=>EditorJsonUtility.ToJson(t.gameObject));
                var containerBefore=JObject.Parse(EditorJsonUtility.ToJson(container));
                var bounds=map.cellBounds;
                var tileAnchor=map.tileAnchor; var orientation=map.orientation;
                var orientationMatrix=map.orientationMatrix; var tint=map.color; var animationRate=map.animationFrameRate;
                var beforeTiles=map.GetTilesBlock(bounds);
                var cellList=new List<Vector3Int>();
                foreach (var cell in bounds.allPositionsWithin) cellList.Add(cell);
                var cells=cellList.ToArray();
                var colors=cells.Select(map.GetColor).ToArray();
                var matrices=cells.Select(map.GetTransformMatrix).ToArray();
                var flags=cells.Select(map.GetTileFlags).ToArray();
                GameObject added=null;
                if (apply && initial)
                {
                    foreach (var site in IlluriaSiteMoves.Where(s=>s.Name!="Monolyth"))
                    {
                        var entry=entries.Single(e=>e.locationShortName==site.Name);
                        var target=GetCellCenter(map,SiteCell(site.To));
                        if (!PositionMatches(entry.transform.position,target))
                        {
                            entry.transform.position=target;
                            PrefabUtility.RecordPrefabInstancePropertyModifications(entry.transform);
                        }
                    }
                    var spec=IlluriaSiteMoves.Single(s=>s.Name=="Monolyth");
                    var prefab=GetLocationMarkerPrefab(spec.Palette);
                    if (prefab==null || prefab.GetComponentsInChildren<Transform>(true).Length!=1 ||
                        prefab.GetComponent<LocationEntry>()==null || prefab.GetComponent<SpriteRenderer>()==null || !prefab.CompareTag("Location"))
                        throw new InvalidDataException("Expected existing one-object Ruins marker prefab");
                    added=InstantiateMarker(prefab,scene,container.transform,spec.Name);
                    added.transform.position=GetCellCenter(map,SiteCell(spec.To));
                    added.transform.localScale=Vector3.one;
                    added.GetComponent<LocationEntry>().locationShortName=spec.Name;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(added.transform);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(added.GetComponent<LocationEntry>());
                    container.TotalLocations=40; EditorUtility.SetDirty(container);
                    ClearEditorTileCaches();
                    foreach (var pair in allowed)
                        if (map.GetTile(pair.Key)!=pair.Value) map.SetTile(pair.Key,pair.Value);
                }
                if (map.cellBounds!=bounds) throw new InvalidOperationException("Tile bounds changed");
                if (map.tileAnchor!=tileAnchor || map.orientation!=orientation || map.orientationMatrix!=orientationMatrix ||
                    map.color!=tint || map.animationFrameRate!=animationRate) throw new InvalidOperationException("Tilemap settings changed");
                var afterTiles=map.GetTilesBlock(bounds);
                for (var i=0;i<cells.Length;i++)
                    if (!allowed.ContainsKey(cells[i]) && (beforeTiles[i]!=afterTiles[i] || map.GetColor(cells[i])!=colors[i] ||
                        map.GetTransformMatrix(cells[i])!=matrices[i] || map.GetTileFlags(cells[i])!=flags[i]))
                        throw new InvalidOperationException("Unrelated tile data changed: "+cells[i]);
                var afterTransforms=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).ToArray();
                var expectedTransforms=new HashSet<Transform>(transforms);
                if (added!=null) expectedTransforms.Add(added.transform);
                if (!expectedTransforms.SetEquals(afterTransforms)) throw new InvalidOperationException("Unexpected object creation/removal");
                foreach (var pair in states)
                    pair.Value.AssertUnchanged(pair.Key,movable.Contains(pair.Key),pair.Key==container.transform,added?.transform);
                foreach (var pair in serialized)
                    if (pair.Key==null || EditorJsonUtility.ToJson(pair.Key)!=pair.Value) throw new InvalidOperationException("Unrelated component changed");
                foreach (var pair in objects)
                    if (pair.Key==null || EditorJsonUtility.ToJson(pair.Key)!=pair.Value) throw new InvalidOperationException("Existing GameObject changed");
                var afterContainer=JObject.Parse(EditorJsonUtility.ToJson(container));
                var rawAfterContainer=afterContainer.ToString();
                var beforeCounts=containerBefore.Descendants().OfType<JProperty>()
                    .Where(p=>p.Name==nameof(LocationContainer.TotalLocations)).ToArray();
                var afterCounts=afterContainer.Descendants().OfType<JProperty>()
                    .Where(p=>p.Name==nameof(LocationContainer.TotalLocations)).ToArray();
                var containerDiagnostic=" Before="+containerBefore+" After="+rawAfterContainer+
                    " BeforePaths="+string.Join(",",beforeCounts.Select(p=>p.Path))+
                    " AfterPaths="+string.Join(",",afterCounts.Select(p=>p.Path));
                if (beforeCounts.Length!=1 || afterCounts.Length!=1 ||
                    beforeCounts[0].Path!=afterCounts[0].Path ||
                    beforeCounts[0].Value.Type!=JTokenType.Integer || afterCounts[0].Value.Type!=JTokenType.Integer ||
                    beforeCounts[0].Value.Value<int>()!=(initial?0:40) || afterCounts[0].Value.Value<int>()!=40)
                    throw new InvalidOperationException("Unexpected serialized location count"+containerDiagnostic);
                // Editor serialization may wrap component fields; normalize only this declared change.
                afterCounts[0].Value=beforeCounts[0].Value.DeepClone();
                if (!JToken.DeepEquals(containerBefore,afterContainer))
                    throw new InvalidOperationException("Unrelated container setting changed"+containerDiagnostic);
                entries=container.GetComponentsInChildren<LocationEntry>(true);
                if (entries.Length!=40 || container.TotalLocations!=40 || !LocationMarkersAreRuntimeReady(entries))
                    throw new InvalidOperationException("Final marker inventory invalid");
                foreach (var site in IlluriaSiteMoves)
                {
                    var entry=entries.Single(e=>e.locationShortName==site.Name); var cell=SiteCell(site.To);
                    if (!PositionMatches(entry.transform.position,GetCellCenter(map,cell)) || map.GetTile(cell)!=assets[site.Palette] || map.GetSprite(cell)==null)
                        throw new InvalidOperationException("Final site mismatch: "+site.Name);
                }
                if (apply && initial)
                {
                    EditorSceneManager.MarkSceneDirty(scene);
                    if (!EditorSceneManager.SaveScene(scene,scenePath)) throw new IOException("Scene save failed");
                }
                return new JObject {
                    ["Status"]="Passed",["Mode"]=apply?"repair":"verify",["MovedMarkers"]=moved,["CreatedMarkers"]=created,
                    ["PreservedMarkers"]=initial?39:40,["PaintedTiles"]=painted,["AllowedCells"]=40,["MarkerInventory"]=40,
                    ["UnrelatedTilesAndTransformsUnchanged"]=true,["UnrelatedComponentsAndCitiesUnchanged"]=true,
                    ["Saved"]=apply && initial
                };
            }
            finally {EditorSceneManager.CloseScene(scene,true);}
        }

        private sealed class TransformState
        {
            private readonly Vector3 position,scale;
            private readonly Quaternion rotation;
            private readonly Transform parent;
            private readonly Transform[] children;
            public TransformState(Transform t)
            { position=t.position; scale=t.localScale; rotation=t.localRotation; parent=t.parent;
              children=Enumerable.Range(0,t.childCount).Select(t.GetChild).ToArray(); }
            public void AssertUnchanged(Transform t,bool mayMove,bool isContainer,Transform added)
            {
                var expected=children.ToList(); if (isContainer && added!=null) expected.Add(added);
                if ((!mayMove && t.position!=position) || t.localScale!=scale || t.localRotation!=rotation || t.parent!=parent ||
                    !expected.SequenceEqual(Enumerable.Range(0,t.childCount).Select(t.GetChild)))
                    throw new InvalidOperationException("Unrelated transform/hierarchy changed");
            }
        }
        private static Vector3Int SiteCell(Vector2Int p)=>new Vector3Int(p.x,155-p.y,0);
    }
}
