using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.Tests.PlayMode.Common;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.Core.Boons;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

public class AlliesSearchJourneyTests : ArmyActionTests
{
    [UnityTest]
    public IEnumerator HumanSearch_SpawnsAlliesAndDisplaysJoinMessage()
    {
        var player = Game.Current.Players[0];
        yield return WismTestAction.WaitForNewHeroOffer();
        yield return WismTestAction.AcceptNewHeroOffer("Lowenbrau");
        yield return WismTestAction.DismissProductionPanel();
        var hero = player.GetArmies().OfType<Hero>().First();
        var ruins = World.Current.GetLocations().Single(l => l.ShortName == "CryptKeeper");
        ruins.Boon = new AlliesBoon(ModFactory.FindArmyInfo("Dragons"));
        ruins.Monster = null;
        Assert.That(ruins.Searched, Is.False);

        var managerObject = GameObject.FindGameObjectWithTag("UnityManager");
        var gameManager = managerObject.GetComponent<GameManager>();
        var unityManager = managerObject.GetComponent<UnityManager>();
        var input = managerObject.GetComponent<InputManager>();
        gameManager.StandardTime = 0.25f;
        gameManager.SelectArmies(new List<Army> { hero });
        yield return new WaitForLastCommand(gameManager.ControllerProvider);
        gameManager.MoveSelectedArmies(ruins.X, ruins.Y);
        yield return new WaitForLastCommand(gameManager.ControllerProvider);
        Assert.That(hero.Tile, Is.SameAs(ruins.Tile));
        Assert.That(hero.MovesRemaining, Is.GreaterThan(0));

        var before = new HashSet<Army>(player.GetArmies());
        var boon = (AlliesBoon)ruins.Boon;
        unityManager.InteractiveUI = true;
        gameManager.SearchLocation();
        Text message = null;
        var deadline = Time.realtimeSinceStartup + 15f;
        var nextAcknowledge = Time.realtimeSinceStartup + 0.5f;
        while (Time.realtimeSinceStartup < deadline)
        {
            message = GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>();
            if (message.text.Contains("offered to join your party!")) break;
            if (Time.realtimeSinceStartup >= nextAcknowledge)
            {
                input.KeyPressed?.Invoke();
                nextAcknowledge = Time.realtimeSinceStartup + 0.5f;
            }
            yield return null;
        }

        Assert.That(message, Is.Not.Null);
        Assert.That(message.text, Does.Contain("offered to join your party!"));
        Assert.That(message.isActiveAndEnabled, Is.True);
        Assert.That(message.color.a, Is.GreaterThan(0));
        foreach (var group in message.GetComponentsInParent<CanvasGroup>())
            Assert.That(group.alpha, Is.GreaterThan(0), "Message hidden by ancestor CanvasGroup");
        var spawned = player.GetArmies().Where(a => !before.Contains(a)).ToArray();
        Assert.That(spawned.Length, Is.InRange(1, 2));
        CollectionAssert.AreEquivalent((Army[])boon.Result, spawned);
        foreach (var army in spawned)
        {
            Assert.That(army.Player, Is.SameAs(player));
            Assert.That(army.Tile, Is.SameAs(ruins.Tile));
            Assert.That(army.IsDead, Is.False);
        }
        Assert.That(ruins.Searched, Is.True);
        Assert.That(hero.IsDead, Is.False);
        Assert.That(hero.MovesRemaining, Is.EqualTo(0));
        // Independent literal oracle for stock army names (never "A Demons").
        var phrases = new Dictionary<string, string[]>
        {
            { "Cavalry", new[] { "A Cavalry unit", "Cavalry units" } }, { "Demons", new[] { "A Demon", "Demons" } },
            { "Devils", new[] { "A Devil", "Devils" } }, { "Dragons", new[] { "A Dragon", "Dragons" } },
            { "DwarvenLegion", new[] { "A Dwarven Legion", "Dwarven Legions" } },
            { "ElvenArchers", new[] { "An Elven Archer", "Elven Archers" } },
            { "GiantWarriors", new[] { "A Giant Warrior", "Giant Warriors" } }, { "Griffins", new[] { "A Griffin", "Griffins" } },
            { "HeavyInfantry", new[] { "A Heavy Infantry unit", "Heavy Infantry units" } }, { "Hero", new[] { "A Hero", "Heroes" } },
            { "LightInfantry", new[] { "A Light Infantry unit", "Light Infantry units" } }, { "Navy", new[] { "A Navy unit", "Navy units" } },
            { "Pegasus", new[] { "A Pegasus", "Pegasi" } }, { "Undead", new[] { "An Undead unit", "Undead units" } },
            { "Wizards", new[] { "A Wizard", "Wizards" } }, { "WolfRiders", new[] { "A Wolf Rider", "Wolf Riders" } }
        };
        Assert.That(phrases.ContainsKey(spawned[0].ShortName), Is.True, "Fixture: stock ally kind " + spawned[0].ShortName);
        var words = phrases[spawned[0].ShortName];
        var expected = spawned.Length == 1
            ? words[0] + " has offered to join your party!"
            : spawned.Length + " " + words[1] + " have offered to join your party!";
        Assert.That(message.text, Is.EqualTo(expected));

        yield return new WaitForSeconds(0.5f);
        Assert.That(message.text, Is.EqualTo(expected), "Join message cleared before acknowledgment");
        input.KeyPressed?.Invoke();
        // Core redemption completes before the human cutscene returns control.
        deadline = Time.realtimeSinceStartup + 2f;
        while (input.InputMode != InputMode.Game && Time.realtimeSinceStartup < deadline)
            yield return null;
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        Assert.That(player.GetArmies().Count(a => !before.Contains(a)), Is.EqualTo(spawned.Length));
        Assert.That(message.text, Is.Empty);
    }
}
