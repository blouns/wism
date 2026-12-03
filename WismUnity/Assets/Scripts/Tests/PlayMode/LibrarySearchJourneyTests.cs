using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Locations;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator LibrarySearch_GriffinReturnsControlWithoutKnowledge()
    {
        yield return RunLibrarySearchJourney(false, 7);
    }

    [UnityTest]
    public IEnumerator LibrarySearch_InfantryReturnsControlWithoutKnowledge()
    {
        yield return RunLibrarySearchJourney(false, 7, "LightInfantry");
    }

    [UnityTest]
    public IEnumerator LibrarySearch_ExhaustedHeroReturnsControlWithoutKnowledge()
    {
        yield return RunLibrarySearchJourney(true, 1);
    }

    [UnityTest]
    public IEnumerator LibrarySearch_HeroShowsKnowledgeAndReturnsControl()
    {
        yield return RunLibrarySearchJourney(true, 8);
    }

    private IEnumerator RunLibrarySearchJourney(bool useHero, int moves, string armyKind = "Griffins")
    {
        var commands = manager.ControllerProvider.CommandController;
        yield return WaitFor(() => !commands.CommandExists(unity.LastCommandId + 1));
        // The native scene does not place every location in its mod catalog.
        var site = World.Current.Map.Cast<Tile>().First(t => t.X > 0 && t.Y > 0 &&
            t.City == null && t.Location == null && !t.HasArmies() && t.Terrain.ShortName == "Grass");
        var library = Location.Create(new Wism.Client.Modules.Infos.LocationInfo
        {
            ShortName = "Suzzallo", DisplayName = "Suzzallo", Kind = "Library", Terrain = "Temple"
        });
        World.Current.AddLocation(library, site);
        Assert.That(library.Tile.GetAllArmies(), Is.Empty);
        Army visitor;
        if (useHero)
        {
            hero.Tile.RemoveArmies(new List<Army> { hero });
            library.Tile.AddArmy(hero);
            visitor = hero;
        }
        else
        {
            visitor = hero.Player.ConscriptArmy(ArmyInfo.GetArmyInfo(armyKind), library.Tile);
        }
        visitor.MovesRemaining = moves;
        manager.SelectArmies(new List<Army> { visitor });
        yield return WaitFor(() => !commands.CommandExists(unity.LastCommandId + 1));
        unity.InteractiveUI = true;
        manager.SearchLocation();
        var message = GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>();
        var sawResult = false;
        var deadline = Time.realtimeSinceStartup + 12f;
        var nextKey = Time.realtimeSinceStartup + 0.3f;
        while (Time.realtimeSinceStartup < deadline)
        {
            var command = commands.GetCommands().OfType<SearchLibraryCommand>().LastOrDefault();
            var expected = useHero && moves >= 4 ? command?.Knowledge : "You find nothing!";
            if (!string.IsNullOrEmpty(expected) && message.text == expected && message.isActiveAndEnabled)
                sawResult = true;
            if (sawResult && input.InputMode == InputMode.Game &&
                !commands.CommandExists(unity.LastCommandId + 1)) break;
            if (Time.realtimeSinceStartup >= nextKey)
            {
                input.KeyPressed?.Invoke();
                nextKey = Time.realtimeSinceStartup + 0.3f;
            }
            yield return null;
        }
        Assert.That(sawResult, Is.True, "Expected search result must be visibly presented");
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        Assert.That(commands.CommandExists(unity.LastCommandId + 1), Is.False, "Search queue must drain");
        Assert.That(message.text, Is.Empty);
        Assert.That(visitor.MovesRemaining, Is.EqualTo(useHero && moves >= 4 ? moves - 4 : moves));
        Assert.That(visitor.IsDead, Is.False);
        Assert.That(visitor.Tile, Is.SameAs(library.Tile));
        // Unity's test runner rejects unexpected errors/exceptions; normal command logs are allowed.
    }
}
