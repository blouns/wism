using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator HeroAllyNotice_StartupProductionDoesNotReplaceIt()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        unity.InteractiveUI = true;
        var provider = manager.ControllerProvider;
        var commands = provider.CommandController;
        var player = Game.Current.GetCurrentPlayer();
        Assert.That(player.IsHuman, Is.True);
        Assert.That(player.Turn, Is.EqualTo(1), "Fixture: first-turn production opening.");
        Assert.That(commands.CommandExists(unity.LastCommandId + 1), Is.False);
        Assert.That(GameObject.FindGameObjectWithTag("CityProductionPanel"), Is.Null);
        Assert.That(NotificationBox.DefaultInterval, Is.GreaterThan(2.5f));
        var info = ModFactory.FindArmyInfo("LightInfantry");

        // GameManager.StartTurn order; only offer generation is fixed.
        var start = new StartTurnCommand(provider.GameController, player);
        var recruit = new FixedHeroOffer(provider.PlayerController, player)
        {
            HeroTile = player.Capitol.Tile, HeroPrice = 0, HeroDisplayName = "Offered Hero",
            HeroAllies = new List<ArmyInfo> { info, info }
        };
        var hire = new HireHeroCommand(provider.PlayerController, recruit);
        var review = new ReviewProductionCommand(provider.CityController, player);
        var renew = new RenewProductionCommand(provider.CityController, player, review);
        commands.AddCommand(start);
        commands.AddCommand(recruit);
        commands.AddCommand(hire);
        commands.AddCommand(review);
        commands.AddCommand(renew);
        Assert.That(commands.GetCommandsAfterId(start.Id - 1).ToArray(),
            Is.EqualTo(new Wism.Client.Commands.Command[] { start, recruit, hire, review, renew }));

        yield return WaitFor(() => input.InputMode == InputMode.WaitForKey &&
            unity.LastCommandId == start.Id - 1);
        yield return null;
        input.KeyPressed?.Invoke();
        yield return WaitFor(() => unity.LastCommandId >= start.Id);

        var naming = UnityUtilities.GameObjectHardFind("SolicitInputPanel").GetComponent<SolicitInput>();
        yield return WaitFor(() => naming.IsInitialized());
        var before = player.GetArmies().ToArray();
        naming.GetComponentInChildren<InputField>(true).text = "Ada";
        yield return null;
        var sinceSubmit = System.Diagnostics.Stopwatch.StartNew();
        yield return PressJourneyButton(naming.GetComponentsInChildren<Button>(true)
            .Single(item => item.name == "EnterButton"));
        yield return WaitFor(() => hire.Result != ActionState.NotStarted);
        Assert.That(hire.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(sinceSubmit.Elapsed.TotalSeconds, Is.LessThan(2.5),
            "Fixture timing overrun: did not observe the hire within the notice window.");
        var notice = StartupNoticeText();
        Assert.That(notice, Does.Contain("Ada"));
        var conscript = commands.GetCommand(renew.Id + 1) as ConscriptArmiesCommand;
        Assert.That(conscript, Is.Not.Null, "Conscription stays immediately after the prequeued renewal.");
        Assert.That(conscript.Player, Is.SameAs(player));
        Assert.That(conscript.Tile, Is.SameAs(recruit.HeroTile));
        Assert.That(conscript.ArmyKinds, Is.EqualTo(new[] { info, info }));

        // Observe real elapsed time, not an assumed number of rendered/physics frames.
        // The submit-to-observation watchdog stays below the normal three-second notice.
        var observation = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            Assert.That(sinceSubmit.Elapsed.TotalSeconds, Is.LessThan(2.5),
                "Fixture timing overrun: observation crossed the pre-timeout budget.");
            Assert.That(GameObject.FindGameObjectWithTag("CityProductionPanel"), Is.Null,
                "Production must not replace the ally notice before acknowledgment.");
            Assert.That(unity.LastCommandId, Is.EqualTo(hire.Id - 1),
                "The completed hire's presentation must hold the native queue.");
            Assert.That(StartupNoticeText(), Is.EqualTo(notice));
            Assert.That(input.InputMode, Is.EqualTo(InputMode.WaitForKey));
            Assert.That(review.Result, Is.EqualTo(ActionState.NotStarted));
            Assert.That(renew.Result, Is.EqualTo(ActionState.NotStarted));
            Assert.That(conscript.Result, Is.EqualTo(ActionState.NotStarted));
            Assert.That(commands.GetCommandsAfterId(start.Id - 1).ToArray(),
                Is.EqualTo(new Wism.Client.Commands.Command[] { start, recruit, hire, review, renew, conscript }),
                "No duplicate hire/conscription or unrelated orders during the hold.");
            if (observation.Elapsed.TotalSeconds >= 0.5) break;
            yield return null;
        } while (true);
        Assert.That(observation.Elapsed.TotalSeconds, Is.GreaterThanOrEqualTo(0.5));

        // Replayed StartTurn selects an existing movable stack. Production opening normally
        // queues two deselections: OpenProductionPanel, then SetProductionMode, before either runs.
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.SelectedArmy));
        var selectedBeforeProduction = Game.Current.GetSelectedArmies().ToArray();
        Assert.That(selectedBeforeProduction, Is.Not.Empty);
        Assert.That(selectedBeforeProduction.All(army => before.Contains(army)), Is.True);
        input.KeyPressed?.Invoke(); // Synthetic WaitForKey dispatch, not a hardware-input claim.
        yield return WaitFor(() => GameObject.FindGameObjectWithTag("CityProductionPanel") != null);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        var expectedTypes = new[]
        {
            typeof(StartTurnCommand), typeof(FixedHeroOffer), typeof(HireHeroCommand),
            typeof(ReviewProductionCommand), typeof(RenewProductionCommand),
            typeof(ConscriptArmiesCommand), typeof(DeselectArmyCommand), typeof(DeselectArmyCommand)
        };
        var openedQueue = commands.GetCommandsAfterId(start.Id - 1).ToArray();
        Assert.That(openedQueue.Select(command => command.GetType()), Is.EqualTo(expectedTypes),
            "Only the two existing production-opening deselections may follow conscription.");
        Assert.That(openedQueue.Select(command => command.Id),
            Is.EqualTo(Enumerable.Range(start.Id, expectedTypes.Length)));
        Assert.That(openedQueue.OfType<ConscriptArmiesCommand>().Single(), Is.SameAs(conscript));
        var deselections = openedQueue.OfType<DeselectArmyCommand>().ToArray();
        foreach (var deselect in deselections)
        {
            Assert.That(deselect.Player, Is.SameAs(player));
            Assert.That(deselect.Armies, Is.EqualTo(selectedBeforeProduction),
                "Production deselects only the exact preexisting selected stack.");
        }
        var expectedLastId = conscript.Id + 2;
        yield return WaitFor(() => unity.LastCommandId >= expectedLastId);
        Assert.That(unity.LastCommandId, Is.EqualTo(expectedLastId));
        Assert.That(conscript.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(deselections.All(command => command.Result == ActionState.Succeeded), Is.True);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        var added = player.GetArmies().Except(before).ToArray();
        Assert.That(added.OfType<Hero>().Count(), Is.EqualTo(1));
        Assert.That(added.OfType<Hero>().Single().DisplayName, Is.EqualTo("Ada"));
        Assert.That(added.Length, Is.EqualTo(3), "One hero and exactly two allies.");
        Assert.That(conscript.ArmiesResult.Count, Is.EqualTo(2));
        Assert.That(conscript.ArmiesResult.Distinct().Count(), Is.EqualTo(2));
        Assert.That(conscript.ArmiesResult, Is.EquivalentTo(added.Where(army => !(army is Hero))));
        Assert.That(conscript.ArmiesResult.All(army => army.Player == player &&
            army.Tile.GetAllArmies().Contains(army)), Is.True);

        var openObservation = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            Assert.That(openObservation.Elapsed.TotalSeconds, Is.LessThan(2),
                "Fixture timing overrun after production opened.");
            Assert.That(picker.gameObject.activeSelf, Is.True,
                "The synthetic acknowledgment must not close the next panel.");
            Assert.That(commands.GetCommandsAfterId(start.Id - 1).ToArray(), Is.EqualTo(openedQueue),
                "No extra commands after the allowed deselection tail.");
            if (openObservation.Elapsed.TotalSeconds >= 0.25) break;
            yield return null;
        } while (true);
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
        Assert.That(commands.GetCommandsAfterId(start.Id - 1).ToArray(), Is.EqualTo(openedQueue));
    }

    private static string StartupNoticeText() =>
        UnityUtilities.GameObjectHardFind("NotificationBox").GetComponent<Text>().text;
}
