using System.Collections;
using System.Collections.Generic;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.MapObjects;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator DockNotification_ClearRemainsClearedOnFollowingFrames()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        manager.SelectArmies(new List<Army> { hero });
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var notification = GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<NotificationBox>();
        var dock = UnityUtilities.GameObjectHardFind("InformationPanel").GetComponent<CanvasGroup>();
        notification.Notify("Search complete", 30);
        yield return null;
        Assert.That(dock.alpha, Is.Zero);
        notification.ClearNotification();
        for (int frame = 0; frame < 5; frame++)
        {
            yield return null;
            Assert.That(dock.alpha, Is.EqualTo(1f), "Cleared notification must not hide the selected army again");
        }
        notification.Notify("");
        yield return null;
        Assert.That(dock.alpha, Is.EqualTo(1f), "An empty notification cannot cover army information");
        Assert.That(Game.Current.GetSelectedArmies(), Does.Contain(hero));
    }

    [UnityTest]
    public IEnumerator ObserveNavigation_OffSelectionRedrawCannotRestoreAiCameraFollow()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        manager.SelectArmies(new List<Army> { hero });
        yield return new WaitForLastCommand(manager.ControllerProvider);
        unity.enabled = false;
        var player = Game.Current.GetCurrentPlayer();
        var priorHuman = player.IsHuman;
        try
        {
            player.IsHuman = false;
            unity.InteractiveUI = true;
            unity.ObserveAiMovement = false;
            var box = Object.FindFirstObjectByType<SelectedArmyBox>(FindObjectsInactive.Include);
            var camera = Camera.main.GetComponent<CameraFollow>();
            Assert.That(box, Is.Not.Null);
            box.ShowSelectedBox(unity.WorldTilemap.ConvertGameToUnityVector(hero.X, hero.Y));
            Assert.That(camera.target, Is.Null);
            yield return null;
            Assert.That(camera.target, Is.Null);
            unity.ObserveAiMovement = true;
            box.ShowSelectedBox(box.transform.position);
            Assert.That(camera.target, Is.SameAs(box.transform));
        }
        finally { player.IsHuman = priorHuman; }
    }

    [UnityTest] public IEnumerator ProductionDock_CenteredButtonsStandard() => CheckProductionDock(1280, 720);
    [UnityTest] public IEnumerator ProductionDock_CenteredButtonsUltrawide() => CheckProductionDock(3840, 1600);
    [UnityTest] public IEnumerator DeliveryDock_CenteredButtonsStandard() => CheckProductionDock(1280, 720, "ReviewDeliveriesPanel");
    [UnityTest] public IEnumerator DeliveryDock_CenteredButtonsUltrawide() => CheckProductionDock(3840, 1600, "ReviewDeliveriesPanel");

    private IEnumerator CheckProductionDock(int width, int height, string panelName = "RenewProductionPanel")
    {
        var originalWidth = Screen.width;
        var originalHeight = Screen.height;
        try
        {
        ApplyViewport(width, height);
        yield return WaitFor(() => Screen.width == width && Screen.height == height);
        unity.enabled = false;
        unity.InteractiveUI = true;
        var panel = UnityUtilities.GameObjectHardFind(panelName).GetComponent<YesNoBox>();
        panel.AskFullWidth(panelName == "ReviewDeliveriesPanel"
            ? "Loremark 21st Elven Archers reaches Galin"
            : "Gimlad 1st Light Infantry - Produced!");
        yield return null;
        Canvas.ForceUpdateCanvases();
        var root = (RectTransform)panel.transform;
        var first = (RectTransform)(root.Find("YesButton") ?? root.Find("OkButton"));
        var last = (RectTransform)(root.Find("CancelButton") ?? root.Find("AcceptAllButton"));
        Assert.That(first, Is.Not.Null);
        Assert.That(last, Is.Not.Null);
        Assert.That(first.rect.width, Is.EqualTo(last.rect.width).Within(0.1f));
        Assert.That(first.offsetMin.x + last.offsetMax.x, Is.EqualTo(0f).Within(0.1f));
        var canvas = panel.GetComponentInParent<Canvas>();
        Assert.That(first.rect.width * canvas.scaleFactor, Is.LessThanOrEqualTo(241f));
        Assert.That(first.anchorMin.y * root.rect.height * canvas.scaleFactor, Is.GreaterThanOrEqualTo(9f));
        Assert.That(first.rect.height * canvas.scaleFactor, Is.GreaterThanOrEqualTo(35f));
        var body = root.Find("Message").GetComponent<Text>();
        Assert.That(body.fontSize, Is.EqualTo(last.GetComponentInChildren<Text>().fontSize));
        Assert.That(body.rectTransform.anchorMin.y, Is.GreaterThan(last.anchorMax.y));
        Assert.That(body.preferredHeight, Is.LessThanOrEqualTo(body.rectTransform.rect.height + 1f));
        var originalMode = canvas.renderMode;
        var originalCamera = canvas.worldCamera;
        var originalPlane = canvas.planeDistance;
        try { CaptureUiCanvas(canvas, panelName + "-dock-centered", width, height); }
        finally
        {
            canvas.renderMode = originalMode;
            canvas.worldCamera = originalCamera;
            canvas.planeDistance = originalPlane;
        }
        panel.Cancel();
        panel.Clear();
        Assert.That(panel.IsActive(), Is.False, "Consuming the answer before Update must still dismiss the overlay");
        yield return null;
        Assert.That(panel.IsActive(), Is.False);
        }
        finally { ApplyViewport(originalWidth, originalHeight); }
    }
}
