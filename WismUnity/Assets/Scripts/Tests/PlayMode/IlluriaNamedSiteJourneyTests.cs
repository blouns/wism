using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UnityGame.ModKit;
using Assets.Scripts.UnityGame.Persistance.Entities;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.Tilemaps;
using UnityEngine.UI;
using Wism.Client.Commands.Locations;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

public sealed partial class IlluriaNamedSiteJourneyTests
{
    private sealed class Site
    {
        public readonly string Name,Kind,Palette; public readonly int X,Y,OldX,OldY;
        public Site(string name,string kind,string palette,int x,int y,int ox,int oy)
        {Name=name;Kind=kind;Palette=palette;X=x;Y=y;OldX=ox;OldY=oy;}
    }
    private static readonly Site[] Sites = {
        new Site("TempleofIris","Temple","Temple",22,89,22,89),
        new Site("SeeroftheRiver","Sage","Sage",45,125,72,98),
        new Site("TempleofEmrik","Temple","Temple",72,98,102,154),
        new Site("GoldenLibrary","Library","Library",102,154,11,38),
        new Site("GreatLibrary","Library","Library",11,38,38,62),
        new Site("TempleofMiridine","Temple","Temple",38,62,74,8),
        new Site("TempleofLurinth","Temple","Temple",74,8,105,22),
        new Site("GrandOracle","Sage","Sage",105,22,21,131),
        new Site("GreyportRuins","Ruins","Ruins",21,131,7,121),
        new Site("EmperorsCrypt","Ruins","Tomb",7,121,18,102),
        new Site("HarvestStone","Ruins","Ruins",18,102,12,101),
        new Site("OldWoodsTower","Ruins","Ruins",12,101,29,131),
        new Site("DruidsTemple","Ruins","Temple",29,131,49,144),
        new Site("RuinsofKabor","Ruins","Ruins",49,144,44,98),
        new Site("NirnsCrypt","Ruins","Tomb",44,98,45,84),
        new Site("NirnsDeep","Ruins","Ruins",45,84,55,119),
        new Site("MirksDecay","Ruins","Ruins",55,119,69,137),
        new Site("WizardsHearth","Ruins","Ruins",69,137,68,89),
        new Site("DragonHalls","Ruins","Ruins",68,89,76,114),
        new Site("Bridgetower","Ruins","Ruins",76,114,92,149),
        new Site("CryptofMolok","Ruins","Tomb",92,149,100,93),
        new Site("HallsofChaos","Ruins","Ruins",100,93,86,105),
        new Site("DragontowerRuins","Ruins","Ruins",86,105,93,87),
        new Site("NevDolar","Ruins","Ruins",93,87,16,56),
        new Site("TheOldInn","Ruins","Ruins",16,56,24,33),
        new Site("ThroneofHoran","Ruins","Ruins",24,33,18,22),
        new Site("ThroneofBalnor","Ruins","Ruins",18,22,24,29),
        new Site("GiantsTomb","Ruins","Tomb",24,29,33,74),
        new Site("TowerofDeath","Ruins","Ruins",33,74,42,37),
        new Site("RuinsofHaviel","Ruins","Ruins",42,37,34,10),
        new Site("DuskStone","Ruins","Ruins",34,10,37,10),
        new Site("DawnStone","Ruins","Ruins",37,10,69,23),
        new Site("Gemhold","Ruins","Ruins",69,23,66,53),
        new Site("DarkBarrows","Ruins","Tomb",66,53,57,74),
        new Site("DwarfHalls","Ruins","Ruins",57,74,77,34),
        new Site("Guardian","Ruins","Ruins",77,34,100,46),
        new Site("TowerofNight","Ruins","Ruins",100,46,87,30),
        new Site("CryptofBaal","Ruins","Tomb",87,30,82,38),
        new Site("TombofNaar","Ruins","Tomb",82,38,94,33),
        new Site("Monolyth","Ruins","Ruins",94,33,9,155)
    };

    private UnityManager unity;
    private GameManager manager;
    private InputManager input;
    private string oldMod, oldWorld;
    private List<string> oldPacks;
    private float oldVolume;

    [UnitySetUp]
    public IEnumerator LoadFreshIlluria()
    {
        oldMod = ModFactory.ModPath; oldWorld = ModFactory.WorldPath;
        oldPacks = ModFactory.ActiveFeaturePackIds?.ToList();
        oldVolume = AudioListener.volume; AudioListener.volume = 0;
        Game.Unload();
        UnityModKitRuntimeSelection.Clear();
        ModFactory.ModPath = GameManager.DefaultModPath;
        ModFactory.WorldPath = "Illuria";
        ModFactory.ActiveFeaturePackIds = new List<string>();
        ModFactory.ResetCache();
        UnityManager.SetNewGameSettings(new UnityNewGameEntity {
            IsNewGame=true, InteractiveUI=false, SoundEnabled=false, WorldName="Illuria", RandomSeed=1990, RandomStartLocations=false,
            Players=new[] { new UnityPlayerEntity { ClanName="Sirians", IsHuman=true },
                new UnityPlayerEntity { ClanName="LordBane", IsHuman=true } }
        });
        SceneManager.LoadScene("Illuria", LoadSceneMode.Single);
        yield return Until(() => SceneManager.GetActiveScene().name == "Illuria" && Game.IsInitialized() && World.Current?.Name == "Illuria");
        unity = GameObject.FindGameObjectWithTag("UnityManager").GetComponent<UnityManager>();
        manager = unity.GetComponent<GameManager>(); input = unity.GetComponent<InputManager>();
        manager.StandardTime=0f; manager.WarTime=0f;
        // Noninteractive native startup still processes recruitment and the five-task queue.
        yield return Until(() => Game.Current.GetCurrentPlayer().GetArmies().OfType<Hero>().Any() &&
            input.InputMode == InputMode.Game && unity.ExecutionMode == ExecutionMode.Running && QueueEmpty());
        if (Game.Current.ArmiesSelected()) { manager.DeselectArmies(); yield return Until(() => !Game.Current.ArmiesSelected() && QueueEmpty()); }
    }

    [UnityTearDown]
    public IEnumerator UnloadFixture()
    {
        if (unity != null) unity.enabled=false;
        var scene = SceneManager.GetSceneByName("Illuria");
        var cleanup = SceneManager.CreateScene("NamedSiteCleanup"); SceneManager.SetActiveScene(cleanup);
        if (scene.IsValid() && scene.isLoaded) yield return SceneManager.UnloadSceneAsync(scene);
        UnityManager.SetNewGameSettings(null); Game.Unload(); UnityModKitRuntimeSelection.Clear();
        ModFactory.ModPath=oldMod; ModFactory.WorldPath=oldWorld;
        ModFactory.ActiveFeaturePackIds=oldPacks ?? new List<string>(); ModFactory.ResetCache();
        AudioListener.volume=oldVolume;
    }

    [UnityTest]
    public IEnumerator FreshIlluria_HasAllFortyOriginalTypesPositionsAndVisibleTiles()
    {
        Assert.That(World.Current.GetLocations().Count,Is.EqualTo(40));
        Assert.That(World.Current.GetLocations().Select(l=>l.ShortName).Distinct().Count(),Is.EqualTo(40));
        foreach (var s in Sites) CheckSite(s.Name,s.Kind,s.X,s.Y,s.Palette);
        yield return null;
    }

    [UnityTest]
    public IEnumerator LegacySiteSnapshot_LoadPreservesOldLocationsRewardsUnitsAndRandomWithoutMigration()
    {
        // A derived legacy-format fixture, never a human save. No policy or migration is installed.
        var directory=Path.Combine(Path.GetTempPath(),"IlluriaMapCompatibility-"+Guid.NewGuid().ToString("N"));
        var previousDirectory=PersistanceManager.SaveDirectory;
        var previousSnapshot=PersistanceManager.GetLastSnapshot();
        var previousReport=UnityModKitRuntimeSelection.LastReport;
        try
        {
            PersistanceManager.SaveDirectory=directory;
            yield return SavePermitTestWait.Until(unity,"Fresh Illuria fixture save");
            PersistanceManager.Save("fresh.sav","Corrected fresh Illuria",unity);
            var wrapper=JObject.Parse(File.ReadAllText(Path.Combine(directory,"fresh.sav")));
            wrapper["ModKitSelection"]=null; wrapper["WismGameEntity"]["ModKitSelection"]=null;
            var core=(JObject)wrapper["WismGameEntity"];
            var locations=(JArray)core["World"]["Locations"];
            var tiles=(JArray)core["World"]["Tiles"];
            var terrain=Sites.ToDictionary(s=>s.Name,s=>tiles.Single(t=>t.Value<int>("X")==s.X && t.Value<int>("Y")==s.Y).Value<string>("TerrainShortName"));
            foreach (var t in tiles.Where(t=>!string.IsNullOrEmpty(t.Value<string>("LocationShortName"))))
            { t["LocationShortName"]=null; t["TerrainShortName"]="Grass"; }
            locations.Single(l=>l.Value<string>("LocationShortName")=="Monolyth").Remove();
            foreach (var s in Sites.Where(s=>s.Name!="Monolyth"))
            {
                var loc=locations.Single(l=>l.Value<string>("LocationShortName")==s.Name);
                loc["X"]=s.OldX; loc["Y"]=s.OldY;
                var tile=tiles.Single(t=>t.Value<int>("X")==s.OldX && t.Value<int>("Y")==s.OldY);
                tile["LocationShortName"]=s.Name; tile["TerrainShortName"]=terrain[s.Name];
            }
            // Explicit consumed-site control, with all other allocated rewards and the RNG retained.
            var consumed=locations.Single(l=>l.Value<string>("LocationShortName")=="DuskStone");
            consumed["Searched"]=true; consumed["Boon"]=null; consumed["Monster"]=null;
            var path=Path.Combine(directory,"retained-layout.sav");
            File.WriteAllText(path,wrapper.ToString());
            Wism.Client.Data.SaveFileFormat.Read(File.ReadAllText(path));
            var bytes=File.ReadAllBytes(path); var previousGame=Game.Current;
            typeof(GameManager).GetMethod("LoadGame",BindingFlags.Instance|BindingFlags.NonPublic)
                .Invoke(manager,new object[]{path});
            yield return Until(()=>!ReferenceEquals(previousGame,Game.Current) && QueueEmpty() && input.InputMode==InputMode.Game);
            // The load rebuilt the context; save only after the native checkpoint re-attests.
            yield return SavePermitTestWait.Until(unity,"Retained layout save after load");
            PersistanceManager.Save("after.sav","Loaded retained layout",unity);
            var after=(JObject)JObject.Parse(File.ReadAllText(Path.Combine(directory,"after.sav")))["WismGameEntity"];
            var expected=(JObject)core.DeepClone();
            expected.Remove("Timestamp"); after.Remove("Timestamp");
            Assert.That(JToken.DeepEquals(expected,after),Is.True,"All saved core state, including units/rewards/consumption/RNG, must remain exact");
            Assert.That(File.ReadAllBytes(path),Is.EqualTo(bytes),"Loading must not rewrite the retained input");
            Assert.That(World.Current.GetLocations().Count,Is.EqualTo(39),"No automatic Monolyth insertion into retained saves");
            foreach (var s in Sites.Where(s=>s.Name!="Monolyth"))
            {
                var loc=World.Current.GetLocations().Single(l=>l.ShortName==s.Name);
                Assert.That((loc.X,loc.Y),Is.EqualTo((s.OldX,s.OldY)),s.Name);
            }
        }
        finally
        {
            PersistanceManager.SaveDirectory=previousDirectory;
            typeof(PersistanceManager).GetMethod("SetLastSnapshot",BindingFlags.Static|BindingFlags.NonPublic)
                .Invoke(null,new object[]{previousSnapshot});
            UnityModKitRuntimeSelection.Set(previousReport);
            // Retain this uniquely named fixture under the admitted temporary output for diagnosis.
        }
    }

    [UnityTest] public IEnumerator Emrik_HeroBlessesOnceThroughNativeQueue() { yield return Bless("TempleofEmrik",72,98,"Hero"); }
    [UnityTest] public IEnumerator Emrik_InfantryBlessesOnceThroughNativeQueue() { yield return Bless("TempleofEmrik",72,98,"LightInfantry"); }
    [UnityTest] public IEnumerator Emrik_GriffinsBlessOnceThroughNativeQueue() { yield return Bless("TempleofEmrik",72,98,"Griffins"); }
    [UnityTest] public IEnumerator Miridine_HeroBlessesOnceThroughNativeQueue() { yield return Bless("TempleofMiridine",38,62,"Hero"); }
    [UnityTest] public IEnumerator Miridine_InfantryBlessesOnceThroughNativeQueue() { yield return Bless("TempleofMiridine",38,62,"LightInfantry"); }
    [UnityTest] public IEnumerator Miridine_GriffinsBlessOnceThroughNativeQueue() { yield return Bless("TempleofMiridine",38,62,"Griffins"); }

    private Location CheckSite(string name, string kind, int x, int y, string palette=null)
    {
        var site=World.Current.GetLocations().Single(l => l.ShortName == name);
        Assert.That(site, Is.SameAs(World.Current.Map[x,y].Location));
        Assert.That(site.Kind, Is.EqualTo(kind));
        Assert.That(new Vector2Int(site.X,site.Y), Is.EqualTo(new Vector2Int(x,y)));
        var map=unity.WorldTilemap.GetComponent<Tilemap>();
        var cell=map.WorldToCell(unity.WorldTilemap.ConvertGameToUnityVector(x,y));
        Assert.That(map.GetTile(cell)?.GetType().Name, Is.EqualTo((palette??kind)+"Tile"));
        Assert.That(map.GetSprite(cell), Is.Not.Null);
        return site;
    }

    private IEnumerator Bless(string name, int x, int y, string kind)
    {
        var site=CheckSite(name,"Temple",x,y);
        Assert.That(site.Tile.GetAllArmies(), Is.Empty);
        var player=Game.Current.GetCurrentPlayer();
        Army visitor;
        // Fixture staging only: keep the fresh game's real site and search strategy intact.
        if (kind == "Hero") {
            visitor=player.GetArmies().OfType<Hero>().First();
            visitor.Tile.RemoveArmies(new List<Army>{visitor}); site.Tile.AddArmy(visitor);
        } else visitor=player.ConscriptArmy(ArmyInfo.GetArmyInfo(kind),site.Tile);
        Assert.That(visitor.Tile, Is.SameAs(site.Tile));
        Assert.That(visitor.BlessedAt == null || !visitor.BlessedAt.Any(l => ReferenceEquals(l, site)), Is.True);
        visitor.MovesRemaining=8;
        var strength=visitor.Strength;
        Assert.That(strength, Is.LessThan(Army.MaxStrength), "Use an uncapped fixture to prove the strength effect");
        yield return Visit(visitor,site,false);
        Assert.That(visitor.Strength, Is.EqualTo(strength+1));
        Assert.That(visitor.BlessedAt, Is.Not.Null);
        Assert.That(visitor.BlessedAt.Count(l => l.ShortName == name), Is.EqualTo(1));
        Assert.That(site.Searched, Is.True);
        yield return Visit(visitor,site,true);
        Assert.That(visitor.Strength, Is.EqualTo(strength+1), "Repeat cannot grant a second strength point");
        Assert.That(visitor.BlessedAt, Is.Not.Null);
        Assert.That(visitor.BlessedAt.Count(l => l.ShortName == name), Is.EqualTo(1));
    }

    private IEnumerator Visit(Army visitor, Location site, bool repeat)
    {
        var commands=manager.ControllerProvider.CommandController;
        var prior=commands.GetCommands().OfType<SearchLocationCommand>().ToArray();
        manager.SelectArmies(new List<Army>{visitor}); yield return Until(QueueEmpty);
        unity.InteractiveUI=true;
        manager.SearchLocation();
        var text=GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>();
        var expected=repeat ? "You have already received our blessing! Try another temple!" :
            "You have been blessed! Seek more blessings in far temples!";
        var visible=false; var deadline=Time.realtimeSinceStartup+15f; var nextKey=Time.realtimeSinceStartup+0.25f;
        while (Time.realtimeSinceStartup < deadline)
        {
            if (text.isActiveAndEnabled && text.text == expected) visible=true;
            if (visible && QueueEmpty() && input.InputMode == InputMode.Game) break;
            if (Time.realtimeSinceStartup >= nextKey) { input.KeyPressed?.Invoke(); nextKey=Time.realtimeSinceStartup+0.25f; }
            yield return null;
        }
        var added=commands.GetCommands().OfType<SearchLocationCommand>().Where(c => !prior.Contains(c)).ToArray();
        Assert.That(added.Length, Is.EqualTo(1), "No retry loop or alternate sage/library search");
        Assert.That(added[0], Is.TypeOf<SearchTempleCommand>());
        var command=(SearchTempleCommand)added[0];
        Assert.That(command.Location, Is.SameAs(site));
        Assert.That(command.BlessedArmyCount, Is.EqualTo(repeat ? 0 : 1));
        Assert.That(command.Result, Is.EqualTo(repeat ? ActionState.Failed : ActionState.Succeeded));
        Assert.That(visible, Is.True, "Actual temple result must have appeared");
        Assert.That(QueueEmpty(), Is.True); Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        Assert.That(visitor.IsDead, Is.False);
        Assert.That(visitor.Tile, Is.SameAs(site.Tile)); Assert.That(visitor.MovesRemaining, Is.EqualTo(8));
    }

    private bool QueueEmpty() => !manager.ControllerProvider.CommandController.CommandExists(unity.LastCommandId+1);
    private static IEnumerator Until(Func<bool> condition)
    {
        var deadline=Time.realtimeSinceStartup+30f;
        while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.That(condition(), Is.True, "Native fixture/queue did not reach its bounded boundary");
    }
}
