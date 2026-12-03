using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Assets.Scripts.Managers;
using Assets.Scripts.Tiles;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.Tilemaps;
using Wism.Client.Core;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator RenderRedraw_AllClansAndSelectedVisitorsKeepTopArmyAndFlag()
    {
        PauseRenderFixture();
        var owner = hero.Player;
        var resident = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), hero.Tile);
        var other = Game.Current.Players.Single(player => player != owner);
        other.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), other.Capitol.Tile);
        var armies = unity.GetComponent<ArmyManager>();

        armies.DrawArmyGameObjects();
        AssertRenderedArmies(armies);
        Game.Current.SelectArmies(new List<Army> { hero });
        Assert.That(hero.Tile.HasVisitingArmies(), Is.True);
        Assert.That(hero.Tile.HasArmies(), Is.True, "Keep a resident beneath the selected visitor.");
        var selected = RenderGameState();
        armies.DrawArmyGameObjects();
        AssertRenderedArmies(armies);
        Assert.That(armies.ArmyDictionary[resident.Id].GameObject.activeSelf, Is.False);
        Assert.That(JToken.DeepEquals(selected, RenderGameState()), Is.True);

        Game.Current.DeselectArmies();
        var deselected = RenderGameState();
        armies.DrawArmyGameObjects();
        armies.DrawArmyGameObjects();
        AssertRenderedArmies(armies);
        Assert.That(JToken.DeepEquals(deselected, RenderGameState()), Is.True);
        yield return null;
    }

    [UnityTest]
    public IEnumerator RenderRedraw_DeathAndNewArmyDoNotLeaveStaleObjects()
    {
        PauseRenderFixture();
        var armies = unity.GetComponent<ArmyManager>();
        var recruit = hero.Player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), hero.Tile);
        armies.DrawArmyGameObjects();
        var removedObject = armies.ArmyDictionary[recruit.Id].GameObject;
        recruit.Kill();
        armies.CleanupArmies();
        armies.DrawArmyGameObjects();
        Assert.That(armies.ArmyDictionary.ContainsKey(recruit.Id), Is.False);
        var replacement = hero.Player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), hero.Tile);
        armies.DrawArmyGameObjects();
        Assert.That(armies.ArmyDictionary[replacement.Id].Army, Is.SameAs(replacement));
        AssertRenderedArmies(armies);
        yield return null;
        Assert.That(removedObject == null, Is.True, "Allow Unity's deferred destruction to finish.");
    }

    [UnityTest]
    public IEnumerator RenderRedraw_UnchangedCitiesSkipDataWorkAndRepairClearedCell()
    {
        PauseRenderFixture();
        var cities = unity.GetComponent<CityManager>();
        var map = unity.WorldTilemap.GetComponent<Tilemap>();
        var city = hero.Player.Capitol;
        var cells = RenderCityCells(city);
        cities.Reset();
        var original = (CityTile)map.GetTile(cells[0]);
        var field = typeof(CityManager).GetField("cityTiles", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        var originalTiles = (CityTile[])field.GetValue(cities);
        Assert.That(originalTiles.Contains(original), Is.True, "Use a mapped owned-city asset.");
        var counter = ScriptableObject.CreateInstance<RedrawCountingCityTile>();
        counter.name = original.name;
        var sprites = typeof(CityTile).GetField("citySprites", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(sprites, Is.Not.Null);
        sprites.SetValue(counter, sprites.GetValue(original));
        try
        {
            field.SetValue(cities, originalTiles.Select(tile => tile == original ? counter : tile).ToArray());
            cities.Reset();
            yield return null;
            Assert.That(counter.DataCalls, Is.GreaterThan(0), "Positive control: fixture observes real tile evaluation.");
            var expectedSprites = cells.Select(map.GetSprite).ToArray();
            Assert.That(expectedSprites, Is.All.Not.Null);
            counter.DataCalls = 0;
            var before = RenderGameState();
            for (int i = 0; i < 4; i++) cities.DrawCities();
            yield return null;
            Assert.That(counter.DataCalls, Is.Zero, "Unchanged cells must not be explicitly refreshed.");
            Assert.That(cells.Select(map.GetSprite).ToArray(), Is.EqualTo(expectedSprites));
            Assert.That(JToken.DeepEquals(before, RenderGameState()), Is.True);

            map.SetTile(cells[0], null);
            yield return null;
            counter.DataCalls = 0;
            cities.DrawCities();
            yield return null;
            Assert.That(counter.DataCalls, Is.GreaterThan(0), "Changed-cell negative control must repaint.");
            Assert.That(cells.Select(cell => map.GetTile(cell)).ToArray(), Is.All.SameAs(counter));
            Assert.That(cells.Select(map.GetSprite).ToArray(), Is.EqualTo(expectedSprites),
                "Repair must restore adjacent quadrant sprites, not only asset identities.");
        }
        finally
        {
            field.SetValue(cities, originalTiles);
            cities.Reset();
            Object.Destroy(counter);
        }
    }

    [UnityTest]
    public IEnumerator RenderRedraw_CaptureResetAndRazeKeepFourQuadrants()
    {
        PauseRenderFixture();
        var cities = unity.GetComponent<CityManager>();
        var map = unity.WorldTilemap.GetComponent<Tilemap>();
        var previousOwner = Game.Current.Players.Single(player => player != hero.Player);
        var city = previousOwner.Capitol;
        Assert.That(city.MusterArmies(), Is.Empty, "Capture fixture requires an undefended city.");
        var cells = RenderCityCells(city);
        cities.Reset();
        var oldTile = map.GetTile(cells[0]);
        var ownerTile = map.GetTile(RenderCityCells(hero.Player.Capitol)[0]);
        Assert.That(ownerTile, Is.Not.SameAs(oldTile), "Fixture must distinguish the two clan artworks.");
        hero.Player.ClaimCity(city);
        cities.DrawCities();
        Assert.That(cells.Select(cell => map.GetTile(cell)).ToArray(), Is.All.SameAs(ownerTile));
        cities.Reset();
        Assert.That(cells.Select(cell => map.GetTile(cell)).ToArray(), Is.All.SameAs(ownerTile));
        previousOwner.ClaimCity(city);
        cities.DrawCities();
        Assert.That(cells.Select(cell => map.GetTile(cell)).ToArray(), Is.All.SameAs(oldTile));
        previousOwner.RazeCity(city);
        cities.Raze(city);
        cities.DrawCities();
        Assert.That(cells.Select(cell => map.GetTile(cell)).ToArray(), Is.All.InstanceOf<RuinsTile>());
        yield return null;
        Assert.That(cells.Select(map.GetSprite).ToArray(), Is.All.Not.Null);
    }

    [UnityTest]
    public IEnumerator RenderRedraw_NormalCoreReloadAndManagerResetRebindReusedIds()
    {
        PauseRenderFixture();
        var armies = unity.GetComponent<ArmyManager>();
        var cities = unity.GetComponent<CityManager>();
        armies.DrawArmyGameObjects();
        cities.Reset();
        var saved = Game.Current.Snapshot();
        var expected = RenderGameState();
        var tilemap = unity.WorldTilemap.GetComponent<Tilemap>();
        var savedCityArt = Game.Current.Players.SelectMany(player => player.GetCities())
            .ToDictionary(city => city.ShortName, city => tilemap.GetTile(RenderCityCells(city)[0]));
        var oldHero = hero;
        var oldObject = armies.ArmyDictionary[oldHero.Id].GameObject;
        var oldMap = World.Current.Map;
        GameFactory.Load(saved);
        Assert.That(World.Current.Map, Is.Not.SameAs(oldMap));
        // These are the two reset calls made by UnityManager.Reset after a normal load.
        // The separate native save/load journey is still required for processor/UI coverage.
        armies.Reset();
        cities.Reset();
        armies.DrawArmyGameObjects();
        cities.DrawCities();
        var loadedHero = Game.Current.Players.SelectMany(player => player.GetArmies())
            .Single(army => army.Id == oldHero.Id);
        Assert.That(loadedHero, Is.Not.SameAs(oldHero));
        Assert.That(armies.ArmyDictionary[oldHero.Id].Army, Is.SameAs(loadedHero));
        Assert.That(armies.ArmyDictionary[oldHero.Id].GameObject, Is.Not.SameAs(oldObject));
        AssertRenderedArmies(armies);
        Assert.That(JToken.DeepEquals(expected, RenderGameState()), Is.True);
        var map = unity.WorldTilemap.GetComponent<Tilemap>();
        foreach (var city in Game.Current.Players.SelectMany(player => player.GetCities()))
            Assert.That(RenderCityCells(city).Select(cell => map.GetTile(cell)).ToArray(),
                Is.All.SameAs(savedCityArt[city.ShortName]));
        yield return null;
        Assert.That(oldObject == null, Is.True);
    }

    private void PauseRenderFixture()
    {
        unity.enabled = false;
        unity.GetComponent<ArmyManager>().enabled = false;
        unity.GetComponent<CityManager>().enabled = false;
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready));
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
    }

    private static JObject RenderGameState()
    {
        var state = JObject.Parse(JsonConvert.SerializeObject(Game.Current.Snapshot()));
        state.Remove("Timestamp");
        return state;
    }

    private Vector3Int[] RenderCityCells(City city)
    {
        var map = unity.WorldTilemap.GetComponent<Tilemap>();
        return new[] { Vector2Int.zero, Vector2Int.right, Vector2Int.down, new Vector2Int(1, -1) }
            .Select(offset => map.WorldToCell(unity.WorldTilemap.ConvertGameToUnityVector(city.X + offset.x, city.Y + offset.y)))
            .ToArray();
    }

    private void AssertRenderedArmies(ArmyManager renderer)
    {
        var players = Game.Current.Players;
        var live = players.SelectMany(player => player.GetArmies()).ToArray();
        var liveIds = new HashSet<int>(live.Select(army => army.Id));
        var visible = new HashSet<int>();
        foreach (Wism.Client.Core.Tile tile in World.Current.Map)
        {
            var top = tile.HasVisitingArmies() ? tile.VisitingArmies[0] : tile.HasArmies() ? tile.Armies[0] : null;
            if (top == null) continue;
            if (!liveIds.Contains(top.Id))
            {
                Assert.That(top.Clan.ShortName, Is.EqualTo("Neutral"),
                    $"Non-roster top army {top.Id} must be an explicit neutral guard.");
                Assert.That(players.Contains(top.Player), Is.False,
                    "A turn-player army missing from its roster is not exempt.");
                Assert.That(renderer.ArmyDictionary.ContainsKey(top.Id), Is.False);
                continue;
            }
            visible.Add(top.Id);
            var view = renderer.ArmyDictionary[top.Id];
            Assert.That(view.Army, Is.SameAs(top));
            Assert.That(view.GameObject.transform.position,
                Is.EqualTo(unity.WorldTilemap.ConvertGameToUnityVector(top.X, top.Y)));
            var flag = view.GameObject.GetComponentInChildren<ArmyFlagSize>();
            Assert.That(flag, Is.Not.Null);
            var expected = unity.GetComponent<FlagManager>().FindGameObjectKind(top.Clan, tile.GetAllArmies().Count);
            Assert.That(flag.GetComponent<SpriteRenderer>().sprite, Is.SameAs(expected.GetComponent<SpriteRenderer>().sprite));
        }
        Assert.That(renderer.ArmyDictionary.Keys, Is.EquivalentTo(live.Select(army => army.Id)));
        foreach (var army in live)
            Assert.That(renderer.ArmyDictionary[army.Id].GameObject.activeSelf, Is.EqualTo(visible.Contains(army.Id)),
                "Visibility must reflect the current resident/visitor top, not prior selection.");
    }
}
