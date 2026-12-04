using Assets.Scripts.Managers;
using Assets.Scripts.Tilemaps;
using Assets.Scripts.Tiles;
using Assets.Scripts.UnityGame.Persistance.Entities;
using Assets.Scripts.UnityGame.ModKit;
using NUnit.Framework;
using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.Tilemaps;
using Wism.Client.Core;
using Wism.Client.Modules;

[TestFixture]
public sealed class IlluriaCityOwnershipVisualTests
{
    [UnityTearDown]
    public IEnumerator TearDown()
    {
        if (SceneManager.GetActiveScene().name == "Illuria")
        {
            SceneManager.LoadScene("GameSetup", LoadSceneMode.Single);
            yield return null;
        }

        UnityManager.SetNewGameSettings(null);
        Game.Unload();
    }

    private IEnumerator LoadIlluria()
    {
        Game.Unload();
        UnityModKitRuntimeSelection.Clear();
        ModFactory.ModPath = GameManager.DefaultModPath;
        ModFactory.WorldPath = "Illuria";
        ModFactory.ActiveFeaturePackIds = new System.Collections.Generic.List<string>();
        ModFactory.ResetCache();
        UnityManager.SetNewGameSettings(new UnityNewGameEntity
        {
            InteractiveUI = false,
            IsNewGame = true,
            Players = new[]
            {
                new UnityPlayerEntity { ClanName = "Sirians", IsHuman = true },
                new UnityPlayerEntity { ClanName = "LordBane", IsHuman = false }
            },
            RandomSeed = 1990,
            RandomStartLocations = false,
            WorldName = "Illuria"
        });

        SceneManager.LoadScene("Illuria", LoadSceneMode.Single);

        yield return new WaitUntil(() =>
            SceneManager.GetActiveScene().name == "Illuria" &&
            Game.IsInitialized() &&
            World.Current != null &&
            World.Current.Name == "Illuria");
        yield return null;
    }

    [UnityTest]
    public IEnumerator NewIlluriaGame_WithOmittedClan_RepaintsOmittedCapitalNeutral()
    {
        yield return LoadIlluria();
        var omittedCapital = World.Current.GetCities()
            .Single(city => city.ShortName == "Khamar");
        Assert.That(omittedCapital.Clan.ShortName, Is.EqualTo("Neutral"));

        var cityManager = GameObject.FindGameObjectWithTag("UnityManager")
            .GetComponent<CityManager>();
        var neutralCityTile = GetNeutralCityTile(cityManager);
        var worldTilemap = GameObject.FindGameObjectWithTag("WorldTilemap")
            .GetComponent<WorldTilemap>();
        var tilemap = worldTilemap.GetComponent<Tilemap>();

        Assert.That(GetCityFootprintTiles(worldTilemap, tilemap, omittedCapital.Tile.X, omittedCapital.Tile.Y),
            Is.All.SameAs(neutralCityTile));
    }

    [UnityTest]
    public IEnumerator NewIlluriaGame_TempleOfIrisRendersBlessesAndSurvivesSnapshotReload()
    {
        yield return LoadIlluria();
        var unity = GameObject.FindGameObjectWithTag("UnityManager").GetComponent<UnityManager>();
        // The manager stays enabled: the blessing and reload below are native queue boundaries, and
        // the save is allowed only after a fresh fixed-tick attestation that follows them.
        yield return SavePermitTestWait.Until(unity, "Temple fixture committed idle");
        var commands = unity.GameManager.ControllerProvider.CommandController;
        var stagedCommandId = unity.LastCommandId;
        var tile = World.Current.Map[22, 89];
        var temple = tile.Location;
        Assert.That(temple, Is.Not.Null);
        Assert.That(temple.ShortName, Is.EqualTo("TempleofIris"));
        Assert.That(temple.DisplayName, Is.EqualTo("Temple of Iris"));
        Assert.That(temple.Kind, Is.EqualTo("Temple"));
        Assert.That(World.Current.Map[45, 125].Location?.ShortName, Is.EqualTo("SeeroftheRiver"), "The restored sage is not a second Iris temple.");
        var map = unity.WorldTilemap.GetComponent<Tilemap>();
        var cell = map.WorldToCell(unity.WorldTilemap.ConvertGameToUnityVector(tile.X, tile.Y));
        Assert.That(map.GetTile(cell), Is.TypeOf<TempleTile>());
        Assert.That(map.GetSprite(cell), Is.Not.Null);

        var camera = Camera.main;
        var position = camera.transform.position;
        var size = camera.orthographicSize;
        try
        {
            camera.transform.position = new Vector3(21, 87, position.z);
            camera.orthographicSize = 6;
            var root = System.IO.Path.Combine(Application.dataPath, "../Library/WismUiCaptures");
            System.IO.Directory.CreateDirectory(root);
            var bridge = System.AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("WismUnity.Playground.UnityPlaygroundCli")).First(type => type != null);
            var path = (string)bridge.GetMethod("CaptureScreenshot", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { root, "carmel-temple-of-iris" });
            Assert.That(new System.IO.FileInfo(path).Length, Is.GreaterThan(1000));
        }
        finally { camera.transform.position = position; camera.orthographicSize = size; }

        var player = Game.Current.GetCurrentPlayer();
        // Explicit fixture construction: a hero standing on the temple. Everything after this is native.
        var hero = player.HireHero(tile);
        Assert.That(hero.Tile, Is.SameAs(tile));
        var priorSearches = commands.GetCommands().OfType<Wism.Client.Commands.Locations.SearchLocationCommand>().ToArray();
        unity.GameManager.SelectArmies(new System.Collections.Generic.List<Wism.Client.MapObjects.Army> { hero });
        yield return TempleWait(() => Drained(unity) && Game.Current.ArmiesSelected(), "Native hero selection");
        unity.GameManager.SearchLocation();
        yield return TempleWait(() => Drained(unity) && !Game.Current.ArmiesSelected(), "Native temple search and deselection");
        var searches = commands.GetCommands().OfType<Wism.Client.Commands.Locations.SearchLocationCommand>()
            .Where(command => !priorSearches.Contains(command)).ToArray();
        Assert.That(searches.Length, Is.EqualTo(1));
        var search = (Wism.Client.Commands.Locations.SearchTempleCommand)searches[0];
        Assert.That(search.Location, Is.SameAs(temple));
        Assert.That(search.Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
        Assert.That(search.BlessedArmyCount, Is.EqualTo(1));
        Assert.That(temple.Searched, Is.True);
        Assert.That(search.Id, Is.GreaterThan(stagedCommandId));
        // Each queue step revokes the permit before executing, so any permit observed now was attested
        // after the native search and its deselection, never the pre-staging one.
        Assert.That(unity.LastCommandId, Is.GreaterThan(search.Id), "The processor's deselection also committed.");
        yield return SavePermitTestWait.Until(unity, "Temple save after native search");

        var filename = "temple-regression-" + System.Guid.NewGuid().ToString("N") + ".json";
        var savePath = System.IO.Path.Combine(PersistanceManager.SaveDirectory, filename);
        PlayModeSaveIsolation.AssertOutsideUserData(PersistanceManager.SaveDirectory);
        var previousSnapshot = PersistanceManager.GetLastSnapshot();
        try
        {
            PersistanceManager.Save(filename, "Temple regression", unity);
            var previousGame = Game.Current;
            typeof(GameManager).GetMethod("LoadGame", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(unity.GameManager, new object[] { savePath });
            yield return TempleWait(() => !ReferenceEquals(previousGame, Game.Current) && Drained(unity), "Native reload");
            yield return SavePermitTestWait.Until(unity, "Temple reload committed idle");
        }
        finally
        {
            typeof(PersistanceManager).GetMethod("SetLastSnapshot", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { previousSnapshot });
            // Retained as isolated evidence; the parent runner owns cleanup of the test save directory.
            UnityEngine.Debug.Log("Temple regression save retained: " + savePath);
        }
        var restored = World.Current.Map[22, 89].Location;
        Assert.That(restored, Is.Not.SameAs(temple), "The native load rebuilt the world.");
        Assert.That(restored.ShortName, Is.EqualTo("TempleofIris"));
        Assert.That(restored.Kind, Is.EqualTo("Temple"));
        Assert.That(restored.Searched, Is.True);
        var restoredHero = World.Current.Map[22, 89].GetAllArmies().Single(army => army.Id == hero.Id);
        Assert.That(restoredHero.BlessedAt.Count(location => location.ShortName == "TempleofIris"), Is.EqualTo(1));
        map = unity.WorldTilemap.GetComponent<Tilemap>();
        Assert.That(map.GetTile(cell), Is.TypeOf<TempleTile>());
    }

    private static bool Drained(UnityManager unity)
    {
        var last = unity.GameManager.ControllerProvider.CommandController.GetLastCommand();
        return unity.ExecutionMode == ExecutionMode.Running && unity.InputManager.InputMode == InputMode.Game &&
            unity.LastCommandId == (last?.Id ?? 0);
    }

    private static IEnumerator TempleWait(System.Func<bool> condition, string label)
    {
        var deadline = Time.realtimeSinceStartup + 30f;
        while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.That(condition(), Is.True, label + " did not reach its bounded native boundary.");
    }

    private static CityTile GetNeutralCityTile(CityManager cityManager)
    {
        var field = typeof(CityManager).GetField("neutralCityTile", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        var tile = field.GetValue(cityManager) as CityTile;
        Assert.That(tile, Is.Not.Null);
        return tile;
    }

    private static TileBase[] GetCityFootprintTiles(WorldTilemap worldTilemap, Tilemap tilemap, int x, int y)
    {
        return new[]
        {
            GetTile(worldTilemap, tilemap, x, y),
            GetTile(worldTilemap, tilemap, x + 1, y),
            GetTile(worldTilemap, tilemap, x, y - 1),
            GetTile(worldTilemap, tilemap, x + 1, y - 1)
        };
    }

    private static TileBase GetTile(WorldTilemap worldTilemap, Tilemap tilemap, int x, int y)
    {
        var worldPosition = worldTilemap.ConvertGameToUnityVector(x, y);
        return tilemap.GetTile(tilemap.WorldToCell(worldPosition));
    }
}
