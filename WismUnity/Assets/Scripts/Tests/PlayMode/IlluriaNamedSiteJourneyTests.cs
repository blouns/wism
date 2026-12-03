using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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

public sealed class IlluriaNamedSiteJourneyTests
{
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
    public IEnumerator FreshIlluria_HasAllFiveCorrectTypesPositionsAndVisibleTiles()
    {
        CheckSite("SeeroftheRiver","Sage",45,125);
        CheckSite("TempleofEmrik","Temple",72,98);
        CheckSite("GoldenLibrary","Library",102,154);
        CheckSite("GreatLibrary","Library",11,38);
        CheckSite("TempleofMiridine","Temple",38,62);
        Assert.That(World.Current.Map[74,8].Location, Is.Null);
        Assert.That(World.Current.Map[22,89].Location.ShortName, Is.EqualTo("TempleofIris"));
        yield return null;
    }

    [UnityTest] public IEnumerator Emrik_HeroBlessesOnceThroughNativeQueue() { yield return Bless("TempleofEmrik",72,98,"Hero"); }
    [UnityTest] public IEnumerator Emrik_InfantryBlessesOnceThroughNativeQueue() { yield return Bless("TempleofEmrik",72,98,"LightInfantry"); }
    [UnityTest] public IEnumerator Emrik_GriffinsBlessOnceThroughNativeQueue() { yield return Bless("TempleofEmrik",72,98,"Griffins"); }
    [UnityTest] public IEnumerator Miridine_HeroBlessesOnceThroughNativeQueue() { yield return Bless("TempleofMiridine",38,62,"Hero"); }
    [UnityTest] public IEnumerator Miridine_InfantryBlessesOnceThroughNativeQueue() { yield return Bless("TempleofMiridine",38,62,"LightInfantry"); }
    [UnityTest] public IEnumerator Miridine_GriffinsBlessOnceThroughNativeQueue() { yield return Bless("TempleofMiridine",38,62,"Griffins"); }

    private Location CheckSite(string name, string kind, int x, int y)
    {
        var site=World.Current.GetLocations().Single(l => l.ShortName == name);
        Assert.That(site, Is.SameAs(World.Current.Map[x,y].Location));
        Assert.That(site.Kind, Is.EqualTo(kind));
        Assert.That(new Vector2Int(site.X,site.Y), Is.EqualTo(new Vector2Int(x,y)));
        var map=unity.WorldTilemap.GetComponent<Tilemap>();
        var cell=map.WorldToCell(unity.WorldTilemap.ConvertGameToUnityVector(x,y));
        Assert.That(map.GetTile(cell)?.GetType().Name, Is.EqualTo(kind+"Tile"));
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
        Assert.That(visitor.BlessedAt.Any(item => ReferenceEquals(item, site)), Is.False);
        visitor.MovesRemaining=8;
        var strength=visitor.Strength;
        Assert.That(strength, Is.LessThan(Army.MaxStrength), "Use an uncapped fixture to prove the strength effect");
        yield return Visit(visitor,site,false);
        Assert.That(visitor.Strength, Is.EqualTo(strength+1));
        Assert.That(visitor.BlessedAt.Count(l => l.ShortName == name), Is.EqualTo(1));
        Assert.That(site.Searched, Is.True);
        yield return Visit(visitor,site,true);
        Assert.That(visitor.Strength, Is.EqualTo(strength+1), "Repeat cannot grant a second strength point");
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
