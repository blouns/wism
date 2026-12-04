using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

// Display-only controls for the army drawn on a stack that holds a navy. Each case uses the
// shared TestWorld fixture, real select/deselect commands and the real ArmyManager draw.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator NavyTopVisible_IdleStackDrawsNavy()
    {
        Tile sea = null; Army navy = null;
        yield return NavyStack((t, n) => { sea = t; navy = n; });
        // Real viewing order puts the hero above the ship.
        Assert.That(sea.Armies, Is.EqualTo(new List<Army> { hero, navy }));
        Assert.That(DisplayedArmy(sea), Is.SameAs(navy), "An idle stack at sea must read as a ship.");
        Assert.That(sea.Armies, Is.EqualTo(new List<Army> { hero, navy }), "Drawing must not reorder the stack.");
    }

    [UnityTest]
    public IEnumerator NavyTopVisible_NavyOnlySelectionDrawsNavy()
    {
        Tile sea = null; Army navy = null;
        yield return NavyStack((t, n) => { sea = t; navy = n; });
        yield return NavySelect(new List<Army> { navy });
        Assert.That(sea.VisitingArmies, Is.EqualTo(new List<Army> { navy }));
        Assert.That(sea.Armies, Is.EqualTo(new List<Army> { hero }));
        Assert.That(DisplayedArmy(sea), Is.SameAs(navy));
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new List<Army> { navy }));
    }

    [UnityTest]
    public IEnumerator NavyTopVisible_MixedSelectionKeepsNavyDisplayed()
    {
        Tile sea = null; Army navy = null;
        yield return NavyStack((t, n) => { sea = t; navy = n; });
        yield return NavySelect(new List<Army> { navy, hero });
        // Selection keeps its real viewing order; only the drawn member changes.
        Assert.That(sea.VisitingArmies, Is.EqualTo(new List<Army> { hero, navy }));
        Assert.That(sea.HasArmies(), Is.False);
        Assert.That(DisplayedArmy(sea), Is.SameAs(navy), "A selection that includes the navy keeps the ship drawn.");
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(new List<Army> { hero, navy }));
        Assert.That(sea.VisitingArmies, Is.EqualTo(new List<Army> { hero, navy }));
    }

    [UnityTest]
    public IEnumerator NavyTopVisible_PassengerOnlySelectionDrawsPassenger()
    {
        Tile sea = null; Army navy = null;
        yield return NavyStack((t, n) => { sea = t; navy = n; });
        yield return NavySelect(new List<Army> { hero });
        Assert.That(sea.VisitingArmies, Is.EqualTo(new List<Army> { hero }));
        Assert.That(sea.Armies, Is.EqualTo(new List<Army> { navy }));
        Assert.That(DisplayedArmy(sea), Is.SameAs(hero), "A selection that excludes the navy shows the selection.");
    }

    [UnityTest]
    public IEnumerator NavyTopVisible_DeselectRestoresNavy()
    {
        Tile sea = null; Army navy = null;
        yield return NavyStack((t, n) => { sea = t; navy = n; });
        yield return NavySelect(new List<Army> { hero });
        Assert.That(DisplayedArmy(sea), Is.SameAs(hero));
        yield return NavyDeselect();
        Assert.That(sea.HasVisitingArmies(), Is.False);
        Assert.That(sea.Armies, Is.EqualTo(new List<Army> { hero, navy }), "Deselect keeps the real stack order.");
        Assert.That(DisplayedArmy(sea), Is.SameAs(navy));

        yield return NavySelect(new List<Army> { hero, navy });
        Assert.That(DisplayedArmy(sea), Is.SameAs(navy));
        yield return NavyDeselect();
        Assert.That(sea.Armies, Is.EqualTo(new List<Army> { hero, navy }));
        Assert.That(DisplayedArmy(sea), Is.SameAs(navy));
        Assert.That(hero.Tile, Is.SameAs(sea));
        Assert.That(navy.Tile, Is.SameAs(sea));
    }

    [UnityTest]
    public IEnumerator NavyTopVisible_LandStackWithoutNavyKeepsFirstArmy()
    {
        yield return NavyDeselect();
        var player = Game.Current.GetCurrentPlayer();
        var land = NavyEmptyTile("Grass");
        var infantry = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), land);
        Assert.That(infantry.Tile, Is.SameAs(land));
        NavyTransfer(hero, land);
        yield return NavySelect(new List<Army> { hero, infantry });
        yield return NavyDeselect();
        Assert.That(land.Armies[0], Is.SameAs(hero));
        Assert.That(DisplayedArmy(land), Is.SameAs(hero), "Without a navy the first army is drawn, as before.");
    }

    // Stack: the fixture hero and a new navy on an open water tile, ordered by a real
    // select/deselect round trip so the stack holds its normal viewing order.
    private IEnumerator NavyStack(System.Action<Tile, Army> result)
    {
        yield return NavyDeselect();
        var player = Game.Current.GetCurrentPlayer();
        Assert.That(hero.Player, Is.SameAs(player));
        var sea = NavyEmptyTile("Water");
        var navy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), sea);
        Assert.That(navy.Tile, Is.SameAs(sea));
        Assert.That(navy.CanFloat && !hero.CanFloat, Is.True);
        // Synthetic boarding only: this does not exercise a legal embark move.
        NavyTransfer(hero, sea);
        yield return NavySelect(new List<Army> { navy, hero });
        yield return NavyDeselect();
        result(sea, navy);
    }

    private static Tile NavyEmptyTile(string terrain)
    {
        bool Open(Tile t) => !t.HasArmies() && !t.HasVisitingArmies() && t.City == null && t.Location == null &&
                             t.X > 1 && t.Y > 1 && t.X < World.Current.Map.GetLength(0) - 2 &&
                             t.Y < World.Current.Map.GetLength(1) - 2;
        var tiles = World.Current.Map.Cast<Tile>().ToList();
        var tile = tiles.FirstOrDefault(t => Open(t) && t.Terrain.ShortName == terrain);
        if (tile == null)
        {
            // In-memory only; the fixture reloads the scene after every case.
            tile = tiles.First(t => Open(t) && t.Terrain.ShortName == "Grass");
            tile.Terrain = MapBuilder.TerrainKinds[terrain];
        }

        return tile;
    }

    private static void NavyTransfer(Army army, Tile target)
    {
        army.Tile.RemoveArmies(new List<Army> { army });
        target.AddArmies(new List<Army> { army }, false);
        Assert.That(army.Tile, Is.SameAs(target));
    }

    private IEnumerator NavySelect(List<Army> armies)
    {
        manager.SelectArmies(armies);
        yield return NavyCommandsDone();
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(armies));
    }

    private IEnumerator NavyDeselect()
    {
        manager.DeselectArmies();
        yield return NavyCommandsDone();
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
    }

    private IEnumerator NavyCommandsDone()
    {
        var last = manager.ControllerProvider.CommandController.GetLastCommand();
        if (last == null) yield break;
        yield return WaitFor(() => unity.LastCommandId >= last.Id, State);
    }

    // The one active army GameObject on the tile after a real ArmyManager draw.
    private static Army DisplayedArmy(Tile tile)
    {
        var armies = Object.FindAnyObjectByType<ArmyManager>();
        Assert.That(armies, Is.Not.Null);
        armies.DrawArmyGameObjects();
        var shown = armies.ArmyDictionary.Values
            .Where(a => a.GameObject.activeSelf && a.Army.X == tile.X && a.Army.Y == tile.Y)
            .Select(a => a.Army).ToList();
        Assert.That(shown.Count, Is.EqualTo(1), "Exactly one army is drawn per stack.");
        return shown[0];
    }
}
