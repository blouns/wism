using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Locations;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

public sealed partial class IlluriaNamedSiteJourneyTests
{
    private string illuriaSearchFault;

    [UnityTest]
    public IEnumerator SearchEligibility_IlluriaGreyportRuinsZeroMoveHeroQueueRejects()
    {
        yield return RejectExhaustedIlluriaSearch("GreyportRuins", 21, "Ruins", false);
    }

    [UnityTest]
    public IEnumerator SearchEligibility_IlluriaDruidsTempleZeroMoveHeroMixedQueueRejects()
    {
        yield return RejectExhaustedIlluriaSearch("DruidsTemple", 29, "Temple", true);
    }

    private IEnumerator RejectExhaustedIlluriaSearch(string name, int x, string palette, bool mixed)
    {
        // Fresh constructed native sites, not a replay of a retained human save.
        // DruidsTemple's artwork is Temple, but its logical search kind is Ruins.
        var site = CheckSite(name, "Ruins", x, 131, palette);
        Assert.That(site.Tile.GetAllArmies(), Is.Empty);
        Assert.That(site.Searched, Is.False);
        var boon = site.Boon;
        var monster = site.Monster;
        var initialRandom = JObject.FromObject(Game.Current.Snapshot().Random);
        var player = Game.Current.GetCurrentPlayer();
        var visitor = player.GetArmies().OfType<Hero>().First();
        var selected = new List<Army>();
        if (mixed)
        {
            // Fresh Illuria startup has no ordinary escort; stage one without replacing site rewards.
            var escort = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), site.Tile);
            Assert.That(escort is Hero, Is.False);
            Assert.That(escort.Player, Is.SameAs(player));
            Assert.That(escort.Tile, Is.SameAs(site.Tile));
            Assert.That(escort.IsDead, Is.False);
            Assert.That(escort.MovesRemaining, Is.GreaterThan(0));
            selected.Add(escort);
        }
        visitor.Tile.RemoveArmies(new List<Army> { visitor });
        site.Tile.AddArmy(visitor);
        visitor.MovesRemaining = 0;
        selected.Add(visitor);
        Assert.That(site.Tile.GetAllArmies(), Is.EquivalentTo(selected));
        Assert.That(selected.All(army => ReferenceEquals(army.Tile, site.Tile)), Is.True);
        Assert.That(site.Boon, Is.SameAs(boon));
        Assert.That(site.Monster, Is.SameAs(monster));
        Assert.That(JToken.DeepEquals(initialRandom, JObject.FromObject(Game.Current.Snapshot().Random)), Is.True,
            "Escort creation and relocation must not allocate a replacement reward or draw RNG");

        unity.InteractiveUI = true;
        manager.SelectArmies(selected);
        yield return Until(() => QueueEmpty() && Game.Current.ArmiesSelected());
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(selected));
        // Native selection sorts a stack. Canonicalize once before comparing deselected snapshots.
        manager.DeselectArmies();
        yield return Until(() => QueueEmpty() && !Game.Current.ArmiesSelected());
        var before = IlluriaSearchSnapshot();
        manager.SelectArmies(selected);
        yield return Until(() => QueueEmpty() && Game.Current.ArmiesSelected());
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(selected));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));

        var commands = manager.ControllerProvider.CommandController;
        var search = new SearchRuinsCommand(manager.ControllerProvider.LocationController,
            Game.Current.GetSelectedArmies(), site);
        Assert.That(search.Result, Is.EqualTo(ActionState.NotStarted));
        illuriaSearchFault = null;
        Application.logMessageReceived += StopIlluriaSearchOnException;
        try
        {
            // Bypass entry eligibility deliberately; the actual native processor must reject it.
            commands.AddCommand(search);
            var deadline = Time.realtimeSinceStartup + 8f;
            while (illuriaSearchFault == null && Time.realtimeSinceStartup < deadline &&
                (!QueueEmpty() || input.InputMode != InputMode.Game))
            {
                if (input.InputMode == InputMode.WaitForKey) input.KeyPressed?.Invoke();
                yield return null;
            }
            Assert.That(illuriaSearchFault, Is.Null, "Original exception log is retained; no suppression/retry");
            Assert.That(search.Result, Is.EqualTo(ActionState.Failed));
            Assert.That(unity.LastCommandId, Is.GreaterThanOrEqualTo(search.Id));
            Assert.That(QueueEmpty(), Is.True, "Invalid search must terminate");
            Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
            Assert.That(input.CanAcceptGameplayInput, Is.True);
            Assert.That(site.Searched, Is.False);
            Assert.That(site.Boon, Is.SameAs(boon));
            Assert.That(site.Monster, Is.SameAs(monster));
            Assert.That(visitor.IsDead, Is.False);
            Assert.That(visitor.MovesRemaining, Is.Zero);

            unity.GameMenu.Open();
            Assert.That(unity.GameMenu.IsOpen, Is.True);
            unity.GameMenu.Cancel();
            Assert.That(unity.GameMenu.IsOpen, Is.False);
            Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
            // The processor has deselected after rejection. Prove genuine select/deselect recovery.
            Assert.That(Game.Current.ArmiesSelected(), Is.False);
            manager.SelectArmies(selected);
            var reselect = commands.GetLastCommand();
            Assert.That(reselect, Is.TypeOf<SelectArmyCommand>());
            Assert.That(reselect.Id, Is.GreaterThan(search.Id));
            yield return Until(() => QueueEmpty() && Game.Current.ArmiesSelected());
            Assert.That(reselect.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(selected));
            Assert.That(unity.LastCommandId, Is.GreaterThanOrEqualTo(reselect.Id));
            manager.DeselectArmies();
            var deselect = commands.GetLastCommand();
            Assert.That(deselect, Is.TypeOf<DeselectArmyCommand>());
            Assert.That(deselect.Id, Is.GreaterThan(reselect.Id));
            yield return Until(() => QueueEmpty() && !Game.Current.ArmiesSelected());
            Assert.That(deselect.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(unity.LastCommandId, Is.GreaterThanOrEqualTo(deselect.Id));
            Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready));
            Assert.That(input.CanAcceptGameplayInput, Is.True);
            Assert.That(JToken.DeepEquals(before, IlluriaSearchSnapshot()), Is.True,
                "Full core state, natural site/reward and RNG must be unchanged; only Timestamp is excluded");
            TestContext.WriteLine("FRESH_ILLURIA_SEARCH_REJECTION site=" + name + " x=" + x +
                " gameY=131 mixed=" + mixed + " search=" + search.Id + " next=" + deselect.Id);
        }
        finally
        {
            Application.logMessageReceived -= StopIlluriaSearchOnException;
        }
    }

    private static JObject IlluriaSearchSnapshot()
    {
        var snapshot = JObject.FromObject(Game.Current.Snapshot());
        snapshot.Remove("Timestamp");
        return snapshot;
    }

    private void StopIlluriaSearchOnException(string message, string stack, LogType kind)
    {
        if (kind != LogType.Exception) return;
        illuriaSearchFault = message;
        unity.enabled = false;
    }
}

