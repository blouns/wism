using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.MapObjects;

// Hero report context: the selected hero's minimap location, its Near place and its
// companions, without changing stats, items, navigation, focus or game state. Elements are
// found by name so this file compiles before the change.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator HeroReportContext_InventoryShowsPlaceCompanionsAndSingleMarker()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var companion = hero.Player.ConscriptArmy(Wism.Client.Modules.Infos.ArmyInfo.GetArmyInfo("LightInfantry"), hero.Tile);
        var second = hero.Player.ConscriptArmy(Wism.Client.Modules.Infos.ArmyInfo.GetArmyInfo("LightInfantry"), hero.Tile);
        // Select the hero and both recruits together so they form one stack.
        manager.SelectArmies(new List<Army> { hero, companion, second });
        yield return WaitFor(() => Game.Current.ArmiesSelected());
        unity.InteractiveUI = true;
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var stack = HeroStack(hero);
        Assert.That(stack.Where(army => army != hero), Is.EquivalentTo(new[] { companion, second }),
            "Fixture: exactly the two recruits share the hero's stack.");
        var mainOverlay = MainMinimapOverlay();
        var color = mainOverlay.ColorOverride;
        var include = mainOverlay.IncludeCity;
        var routes = mainOverlay.RouteDirections;
        var before = TerminalState();
        int last = unity.LastCommandId;
        var focus = EventSystem.current.currentSelectedGameObject;

        yield return ItemKey(Key.I);
        var panel = unity.GameMenu.HeroControls;
        Assert.That(panel.SelectedHero, Is.SameAs(hero));
        Assert.That(HeroText("HeroDetails").text, Is.EqualTo($"{hero.DisplayName}  ({hero.Tile.X}, {hero.Tile.Y})"),
            "The existing name and coordinates line is unchanged.");
        Assert.That(HeroText("HeroNear").text, Is.EqualTo(ExpectedNear(hero)));
        Assert.That(HeroText("HeroCompanions").text, Is.EqualTo(ExpectedCompanions(hero)));
        Assert.That(HeroText("HeroCompanions").text, Is.EqualTo("Companions: " + companion.DisplayName + " x2"),
            "Exactly the two selected recruits are the hero's companions.");
        Assert.That(HeroText("HeroCompanions").text, Does.Not.Contain(hero.DisplayName));
        Assert.That(HeroMarker().MarkerCount, Is.EqualTo(1), "Only the selected hero is marked.");
        Assert.That(HeroMapImage().texture, Is.SameAs(MainMinimapImage().texture), "The report reuses the HUD minimap texture.");
        Assert.That(HeroText("InventoryItem0").text, Is.Not.Empty, "Items still render.");
        AssertContextLayout(panel);
        string path = null;
        yield return CaptureClassicPanel(panel, value => path = value, "hero-report-context");
        AssertProductionTextRendered(HeroText("HeroNear"), path);

        Assert.That(mainOverlay.ColorOverride, Is.SameAs(color), "The HUD minimap is never recoloured.");
        Assert.That(mainOverlay.IncludeCity, Is.SameAs(include));
        Assert.That(mainOverlay.RouteDirections, Is.SameAs(routes));
        yield return ItemKey(Key.Escape);
        Assert.That(unity.GameMenu.IsOpen, Is.False);
        Assert.That(EventSystem.current.currentSelectedGameObject, Is.EqualTo(focus));
        Assert.That(TerminalState(), Is.EqualTo(before), "Viewing the report does not change game state.");
        Assert.That(unity.LastCommandId, Is.EqualTo(last));
    }

    [UnityTest]
    public IEnumerator HeroReportContext_FindFollowsSelectionAndKeepsGoTo()
    {
        yield return SelectItemHero();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var remote = hero.Player.HireHero(World.Current.Map[6, 3]);
        var before = TerminalState();
        int last = unity.LastCommandId;

        yield return ItemKey(Key.K);
        var panel = unity.GameMenu.HeroControls;
        int index = panel.Heroes.ToList().IndexOf(remote);
        Assert.That(index, Is.GreaterThanOrEqualTo(0));
        yield return Click(MenuPoint("HeroRow" + index));
        Assert.That(panel.SelectedHero, Is.SameAs(remote));
        Assert.That(HeroText("HeroDetails").text, Is.EqualTo($"{remote.DisplayName}  ({remote.Tile.X}, {remote.Tile.Y})"));
        Assert.That(HeroText("HeroNear").text, Is.EqualTo(ExpectedNear(remote)));
        Assert.That(HeroText("HeroCompanions").text, Is.EqualTo(ExpectedCompanions(remote)));
        Assert.That(HeroMarker().MarkerCount, Is.EqualTo(1));

        int first = panel.Heroes.ToList().IndexOf(hero);
        yield return Click(MenuPoint("HeroRow" + first));
        Assert.That(panel.SelectedHero, Is.SameAs(hero));
        Assert.That(HeroText("HeroNear").text, Is.EqualTo(ExpectedNear(hero)));
        Assert.That(HeroText("HeroCompanions").text, Is.EqualTo(ExpectedCompanions(hero)));
        Assert.That(HeroMarker().MarkerCount, Is.EqualTo(1));
        Assert.That(TerminalState(), Is.EqualTo(before), "Browsing heroes does not change game state.");
        Assert.That(unity.LastCommandId, Is.EqualTo(last));

        yield return Click(MenuPoint("HeroRow" + index));
        yield return Click(MenuPoint("GoToHero"));
        Assert.That(unity.GameMenu.IsOpen, Is.False);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(new[] { hero }), "Go to Hero keeps the selection.");
        Assert.That(TerminalState(), Is.EqualTo(before));
    }

    [UnityTest]
    public IEnumerator HeroReportContext_EmptyRosterClearsContextAndMarker()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        unity.InteractiveUI = true;
        yield return ItemKey(Key.I);
        Assert.That(unity.GameMenu.HeroControls.Heroes, Is.Empty);
        Assert.That(HeroText("HeroNear").text, Is.Empty);
        Assert.That(HeroText("HeroCompanions").text, Is.Empty);
        Assert.That(HeroMarker().MarkerCount, Is.Zero);
        yield return ItemKey(Key.Escape);
        Assert.That(unity.GameMenu.IsOpen, Is.False);
    }

    // Independent statement of the rule: In the city / At the location under the hero,
    // otherwise Near the closest city tile or location by squared distance, ties by name.
    private static string ExpectedNear(Hero target)
    {
        var tile = target.Tile;
        if (tile.City != null) return "In " + tile.City.DisplayName;
        if (tile.Location != null) return "At " + tile.Location.DisplayName;
        var places = new List<(string Name, Tile Tile)>();
        foreach (var city in World.Current.GetCities())
            foreach (var cityTile in city.GetTiles()) places.Add((city.DisplayName, cityTile));
        foreach (var location in World.Current.GetLocations()) places.Add((location.DisplayName, location.Tile));
        var best = places.Where(place => place.Tile != null)
            .OrderBy(place => (long)(place.Tile.X - tile.X) * (place.Tile.X - tile.X) + (long)(place.Tile.Y - tile.Y) * (place.Tile.Y - tile.Y))
            .ThenBy(place => place.Name, System.StringComparer.Ordinal)
            .First();
        return "Near " + best.Name;
    }

    private static string ExpectedCompanions(Hero target)
    {
        var others = HeroStack(target)
            .Where(army => army != target && !army.IsDead && army.Player == target.Player)
            .GroupBy(army => army.DisplayName)
            .OrderBy(group => group.Key, System.StringComparer.Ordinal)
            .Select(group => group.Count() == 1 ? group.Key : group.Key + " x" + group.Count())
            .ToList();
        return others.Count == 0 ? "Companions: none" : "Companions: " + string.Join(", ", others);
    }

    // The hero's actual stack: the visiting (selected/moving) stack when the hero is in it,
    // otherwise the tile's resident armies.
    private static List<Army> HeroStack(Hero target)
    {
        var tile = target.Tile;
        if (tile.VisitingArmies != null && tile.VisitingArmies.Contains(target)) return tile.VisitingArmies;
        if (tile.Armies != null && tile.Armies.Contains(target)) return tile.Armies;
        return new List<Army>();
    }

    private MinimapArmyOverlay HeroMarker() => unity.GameMenu.HeroControls
        .GetComponentsInChildren<MinimapArmyOverlay>(true).Single(overlay => overlay.name == "HeroLocationMarker");

    private RawImage HeroMapImage() => unity.GameMenu.HeroControls
        .GetComponentsInChildren<RawImage>(true).Single(image => image.name == "HeroMap");

    private static RawImage MainMinimapImage() => UnityUtilities.GameObjectHardFind("Minimap").GetComponent<RawImage>();

    private void AssertContextLayout(HeroControlsView panel)
    {
        Canvas.ForceUpdateCanvases();
        var panelRect = ScreenRect((RectTransform)panel.transform);
        var roster = ScreenRect((RectTransform)panel.GetComponentsInChildren<ScrollRect>(true).Single(s => s.name == "HeroRoster").transform);
        var inventory = ScreenRect((RectTransform)panel.GetComponentsInChildren<ScrollRect>(true).Single(s => s.name == "HeroInventory").transform);
        var map = ScreenRect((RectTransform)HeroMapImage().transform.parent);
        foreach (var name in new[] { "HeroDetails", "HeroNear", "HeroCompanions" })
        {
            var text = ScreenRect(HeroText(name).rectTransform);
            Assert.That(panelRect.Contains(text.min) && panelRect.Contains(text.max), Is.True, name + " inside the panel.");
            Assert.That(text.yMin, Is.GreaterThanOrEqualTo(roster.yMax - 0.5f), name + " above the lists.");
        }
        Assert.That(map.xMin, Is.GreaterThanOrEqualTo(inventory.xMax - 0.5f), "Map sits beside the inventory.");
        Assert.That(panelRect.Contains(map.min) && panelRect.Contains(map.max), Is.True, "Map inside the panel.");
    }

    private static Rect ScreenRect(RectTransform rect)
    {
        var corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        return Rect.MinMaxRect(corners[0].x, corners[0].y, corners[2].x, corners[2].y);
    }
}
