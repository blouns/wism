using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Assets.Scripts.CommandProcessors;
using Assets.Scripts.Managers;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.Commands.Games;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;

// Loading a save on the same map replaces the ground-item icons instead of leaving old ones behind.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator ItemReset_SameMapLoadRemovesIconsTheSaveDoesNotHave()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var saved = Game.Current.Snapshot();
        var item = DropResetItem();
        var icon = ResetIcons()[item];
        int x = item.X, y = item.Y;
        var unrelated = new GameObject(icon.name);
        unrelated.transform.SetParent(unity.WorldTilemap.transform, false);
        try
        {
            LoadOnTheSameMap(saved);
            yield return null;
            Assert.That(icon == null, Is.True, "The old icon is gone.");
            Assert.That(unrelated != null, Is.True, "Other children of the tilemap survive, even with the same name.");
            unity.GetComponent<ItemManager>().FixedUpdate();
            Assert.That(World.Current.Map[x, y].HasItems(), Is.False, "Fixture: the save has no item there.");
            Assert.That(ResetIcons().Keys.Any(tracked => tracked.X == x && tracked.Y == y), Is.False);
        }
        finally { UnityEngine.Object.DestroyImmediate(unrelated); }
    }

    [UnityTest]
    public IEnumerator ItemReset_RepeatedLoadsKeepOneIcon()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var item = DropResetItem();
        var icon = ResetIcons()[item];
        int count = ResetIconsOnMap(icon.name);
        var saved = Game.Current.Snapshot();
        for (int i = 0; i < 3; i++)
        {
            LoadOnTheSameMap(saved);
            unity.GetComponent<ItemManager>().FixedUpdate();
            yield return null;
            Assert.That(icon == null, Is.True);
            icon = ResetIcons()[item];
            Assert.That(icon != null, Is.True, "The saved item is drawn again.");
            Assert.That(ResetIconsOnMap(icon.name), Is.EqualTo(count), "Load " + (i + 1));
        }
    }

    [UnityTest]
    public IEnumerator ItemReset_AlreadyDestroyedIconIsHarmless()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var item = DropResetItem();
        UnityEngine.Object.DestroyImmediate(ResetIcons()[item]);
        var items = unity.GetComponent<ItemManager>();
        Assert.DoesNotThrow(() => items.Reset());
        Assert.DoesNotThrow(() => items.Reset(), "Nothing left to clear.");
        Assert.That(ResetIcons(), Is.Empty);
        items.FixedUpdate();
        Assert.That(ResetIcons()[item] != null, Is.True);
    }

    [UnityTest]
    public IEnumerator ItemReset_RejectedLoadKeepsTheIcons()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var item = DropResetItem();
        var icon = ResetIcons()[item];
        var game = Game.Current;
        var broken = Game.Current.Snapshot();
        broken.World = null;
        var load = new LoadGameCommand(manager.ControllerProvider.GameController, broken);
        bool ignored = LogAssert.ignoreFailingMessages;
        try
        {
            // The refusal itself is logged.
            LogAssert.ignoreFailingMessages = true;
            Assert.That(new LoadGameProcessor(manager.LoggerFactory, unity).Execute(load), Is.EqualTo(ActionState.Failed));
        }
        finally { LogAssert.ignoreFailingMessages = ignored; }
        yield return null;
        Assert.That(Game.Current, Is.SameAs(game));
        Assert.That(icon != null, Is.True);
        Assert.That(ResetIcons()[item], Is.SameAs(icon));
    }

    private Artifact DropResetItem()
    {
        var item = GroundItem("Firesword");
        unity.GetComponent<ItemManager>().FixedUpdate();
        Assert.That(ResetIcons().ContainsKey(item), Is.True);
        return item;
    }

    private void LoadOnTheSameMap(Wism.Client.Data.Entities.GameEntity saved)
    {
        Assert.That(new LoadGameCommand(manager.ControllerProvider.GameController, saved).Execute(),
            Is.EqualTo(ActionState.Succeeded));
        unity.Reset();
    }

    private Dictionary<Artifact, GameObject> ResetIcons() => (Dictionary<Artifact, GameObject>)typeof(ItemManager)
        .GetField("itemGameObjects", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(unity.GetComponent<ItemManager>());

    private int ResetIconsOnMap(string name) => unity.WorldTilemap.transform.Cast<Transform>()
        .Count(child => child.name == name);
}
