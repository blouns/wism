using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Assets.Scripts.Editors;
using Assets.Scripts.Managers;
using Assets.Scripts.Persistance.Entities;
using Assets.Scripts.UnityGame.Persistance.Entities;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Wism.Client.Core;
using Wism.Client.Data;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator SupportedSave_LoadResaveReloadThenNewGameKeepsSavedAndAuthoredCoordinatesSeparate()
    {
        var directory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WismPlayModeSaves", "SupportedLoad-" + Guid.NewGuid().ToString("N")));
        var previousDirectory = PersistanceManager.SaveDirectory;
        var previousSnapshot = PersistanceManager.GetLastSnapshot();
        try
        {
            PersistanceManager.SaveDirectory = directory;
            var container = GameObject.Find("Locations");
            var authored = container.GetComponentsInChildren<LocationEntry>(true)
                .GroupBy(entry => entry.locationShortName).ToDictionary(group => group.Key, group => group.First().GetGameCoordinates());
            yield return WaitForRealSavePermit();
            PersistanceManager.Save("WISM1.SAV", "Alignment fixture", unity);
            var snapshot = JsonConvert.DeserializeObject<UnityGameEntity>(
                File.ReadAllText(Path.Combine(directory, "WISM1.SAV")));
            var world = snapshot.WismGameEntity.World;
            var site = world.Locations.First();
            var destination = world.Tiles.First(tile => string.IsNullOrEmpty(tile.LocationShortName) &&
                string.IsNullOrEmpty(tile.CityShortName) &&
                !world.Cities.Any(city => tile.X >= city.X && tile.X < city.X + 2 && tile.Y >= city.Y && tile.Y < city.Y + 2));
            var source = world.Tiles[site.X + site.Y * world.MapXUpperBound];
            source.LocationShortName = null;
            destination.LocationShortName = site.LocationShortName;
            destination.TerrainShortName = source.TerrainShortName;
            source.TerrainShortName = "Grass";
            site.X = destination.X;
            site.Y = destination.Y;
            var siteState = JsonConvert.SerializeObject(world.Locations);
            var randomState = JsonConvert.SerializeObject(snapshot.WismGameEntity.Random);
            var serialized = JsonConvert.SerializeObject(snapshot);
            SupportedSaveCompatibility.ValidateSiteLinks(world);
            for (int pass = 0; pass < 2; pass++)
            {
                var previousGame = Game.Current;
                typeof(GameManager).GetMethod("LoadPreparedGame", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(manager, new object[] { snapshot });
                yield return WaitFor(() => !ReferenceEquals(Game.Current, previousGame) &&
                    !(bool)typeof(GameManager).GetProperty("HasPendingLoad", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(manager));
                Assert.That(JsonConvert.SerializeObject(snapshot), Is.EqualTo(serialized), "Loading must not rewrite provenance, rewards or saved coordinates.");
                var marker = container.GetComponentsInChildren<LocationEntry>(true)
                    .First(entry => entry.locationShortName == site.LocationShortName);
                Assert.That(marker.GetGameCoordinates(), Is.EqualTo(new Vector2Int(site.X, site.Y)));
                yield return WaitForRealSavePermit();
                PersistanceManager.Save("WISM1.SAV", "Alignment fixture", unity);
                snapshot = JsonConvert.DeserializeObject<UnityGameEntity>(
                    File.ReadAllText(Path.Combine(directory, "WISM1.SAV")));
                Assert.That(JsonConvert.SerializeObject(snapshot.WismGameEntity.World.Locations), Is.EqualTo(siteState));
                Assert.That(JsonConvert.SerializeObject(snapshot.WismGameEntity.Random), Is.EqualTo(randomState));
                serialized = JsonConvert.SerializeObject(snapshot);
            }

            var loadedGame = Game.Current;
            UnityManager.SetNewGameSettings(new UnityNewGameEntity
            {
                InteractiveUI = false, IsNewGame = true, RandomSeed = 1990, WorldName = "TestWorld",
                Players = new[]
                {
                    new UnityPlayerEntity { ClanName = "Sirians", IsHuman = true },
                    new UnityPlayerEntity { ClanName = "LordBane", IsHuman = true }
                }
            });
            yield return SceneManager.LoadSceneAsync("Scenes/Test/TestWorld");
            yield return WaitFor(() => Game.IsInitialized() && !ReferenceEquals(Game.Current, loadedGame));
            foreach (var fresh in GameObject.Find("Locations").GetComponentsInChildren<LocationEntry>(true))
            {
                Assert.That(fresh.GetGameCoordinates(), Is.EqualTo(authored[fresh.locationShortName]));
                Assert.That(fresh.GetComponentInParent<Assets.Scripts.UnityGame.Persistance.LoadedLocationMarkers>(), Is.Null,
                    "A new scene must not inherit a previous session's alignment cache.");
            }
        }
        finally
        {
            PersistanceManager.SaveDirectory = previousDirectory;
            typeof(PersistanceManager).GetMethod("SetLastSnapshot", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { previousSnapshot });
            // The temp save directory is retained as evidence.
        }
    }
}
