using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine.TestTools;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator NextWholeStack_SkipsDefendingMember() => NextWholeStackJourney("Defend");

    [UnityTest]
    public IEnumerator NextWholeStack_SkipsExhaustedMember() => NextWholeStackJourney("Exhausted");

    [UnityTest]
    public IEnumerator NextWholeStack_SkipsQuitTile() => NextWholeStackJourney("Quit");

    private IEnumerator NextWholeStackJourney(string state)
    {
        var player = Game.Current.GetCurrentPlayer();
        foreach (var army in player.GetArmies()) army.MovesRemaining = 0;
        var blockedTile = World.Current.Map[2, 2];
        var readyTile = World.Current.Map[3, 2];
        Assert.That(blockedTile.GetAllArmies(), Is.Empty);
        Assert.That(readyTile.GetAllArmies(), Is.Empty);
        var blocked = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), blockedTile);
        var movable = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), blockedTile);
        var ready = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), readyTile);
        if (state == "Quit")
        {
            manager.SelectArmies(new List<Army> { blocked });
            yield return new WaitForLastCommand(manager.ControllerProvider);
            manager.QuitSelectedArmies();
            yield return new WaitForLastCommand(manager.ControllerProvider);
        }
        else if (state == "Defend") blocked.Defend();
        else blocked.MovesRemaining = 0;
        var before = new[] { blocked.MovesRemaining, movable.MovesRemaining, ready.MovesRemaining };

        manager.SelectNextArmy();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { ready }));
        Assert.That(blockedTile.GetAllArmies(), Is.EquivalentTo(new[] { blocked, movable }));
        Assert.That(new[] { blocked.MovesRemaining, movable.MovesRemaining, ready.MovesRemaining }, Is.EqualTo(before));

        manager.SelectArmies(new List<Army> { movable });
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(Game.Current.GetSelectedArmies().Single(), Is.SameAs(movable),
            "Manual split remains available through the native command pipeline.");
        Assert.That(blocked.Tile, Is.SameAs(movable.Tile));
    }
}
