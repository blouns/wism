using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Assets.Scripts.UI;
using Assets.Scripts.Managers;
using Assets.Tests.PlayMode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator HitArea_MissingVisualRectHasNoEffectiveTarget()
    {
        var host = new GameObject("MalformedUiControl");
        try
        {
            var hit = host.AddComponent<WismHitArea>();
            hit.RefreshGeometry();
            Assert.That(hit.GetVisualScreenBounds(), Is.EqualTo(default(Rect)));
            Assert.That(hit.GetEffectiveScreenBounds(WismUiInputModality.Mouse), Is.EqualTo(default(Rect)));
            Assert.That(hit.GetEffectiveScreenBounds(WismUiInputModality.SimulatedTouch), Is.EqualTo(default(Rect)));
            yield return null;
        }
        finally { UnityEngine.Object.Destroy(host); }
    }

    [UnityTest]
    public IEnumerator Viewport_MatrixExercisesScaledOverlayAndArmyTileBoundaries()
    {
        var originalWidth = Screen.width;
        var originalHeight = Screen.height;
        var camera = Camera.main;
        var follow = camera.GetComponent<CameraFollow>();
        var originalScale = follow.scale;
        var originalFollowEnabled = follow.enabled;
        var originalCameraPosition = camera.transform.position;
        var rows = new List<ViewportRow>();
        var overlay = new GameObject("ViewportBoundaryOverlay", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = overlay.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;
        var scaler = overlay.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        var target = new GameObject("BlockedMapAction", typeof(RectTransform), typeof(Image), typeof(Button), typeof(WismHitArea));
        target.transform.SetParent(overlay.transform, false);
        var rect = target.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.sizeDelta = new Vector2(24, 24);
        target.GetComponent<Button>().interactable = false;
        var hit = target.GetComponent<WismHitArea>();
        try
        {
            follow.scale = 1;
            foreach (var size in new[] { new Vector2Int(1024, 768), new Vector2Int(1280, 720), new Vector2Int(1920, 1080), new Vector2Int(3440, 1440) })
            foreach (var uiScale in new[] { 1f, 1.25f, 1.5f })
            {
                ApplyViewport(size.x, size.y);
                yield return WaitFor(() => Screen.width == size.x && Screen.height == size.y);
                AssertBatchWindowless();
                scaler.scaleFactor = uiScale;
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.That(canvas.scaleFactor, Is.EqualTo(uiScale).Within(0.001f));
                // Boundary probes span input frames; selection panning must not move their coordinates.
                follow.ConfigureBoundsFromCurrentWorld();
                follow.enabled = false;
                var heroWorld = unity.WorldTilemap.ConvertGameToUnityVector(hero.X, hero.Y);
                camera.transform.position = new Vector3(heroWorld.x, heroWorld.y, camera.transform.position.z);
                var fixedCameraPosition = camera.transform.position;
                var center = ScreenPoint(hero.Tile);
                rect.anchoredPosition = center / uiScale;
                hit.RefreshGeometry();
                Canvas.ForceUpdateCanvases();
                var visual = hit.GetVisualScreenBounds();
                var effective = hit.GetEffectiveScreenBounds(WismUiInputModality.SimulatedTouch);
                Assert.That(visual.width, Is.EqualTo(24 * uiScale).Within(0.1f));
                Assert.That(effective.width, Is.EqualTo(44 * uiScale).Within(0.1f), "Effective bounds must use logical, not physical, units.");
                var before = State();
                foreach (var offset in new[] { Vector2.zero, new Vector2(-21, 0), new Vector2(21, 0), new Vector2(0, -21), new Vector2(0, 21) })
                {
                    var point = center + offset * uiScale;
                    yield return Click(point);
                    Assert.That(input.LastPrimaryAction, Is.EqualTo("rejected"));
                    yield return Tap(point);
                    Assert.That(input.LastPrimaryAction, Is.EqualTo("rejected"));
                    Assert.That(State(), Is.EqualTo(before));
                }
                Assert.That(hit.GetVisualScreenBounds(), Is.EqualTo(visual), "Presses cannot move visual geometry.");
                target.SetActive(false);
                var originalTile = hero.Tile;
                int accepted = 0;
                foreach (var x in new[] { -0.49f, 0f, 0.49f })
                foreach (var y in new[] { -0.49f, 0f, 0.49f })
                {
                    input.SetInputMode(InputMode.UI);
                    input.SetInputMode(InputMode.Game);
                    var world = unity.WorldTilemap.ConvertGameToUnityVector(hero.X, hero.Y) + new Vector3(x, y, 0);
                    var point = (Vector2)camera.WorldToScreenPoint(world);
                    Assert.That(unity.WorldTilemap.GetTileAtScreenPosition(camera, point), Is.SameAs(originalTile));
                    var pointerHits = new List<UnityEngine.EventSystems.RaycastResult>();
                    UnityEngine.EventSystems.EventSystem.current.RaycastAll(
                        new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current)
                        { position = point }, pointerHits);
                    Assert.That(pointerHits.Any(item => item.module is GraphicRaycaster), Is.False,
                        $"Boundary fixture must be outside HUD: {string.Join(",", pointerHits.Select(item => item.gameObject.name))}");
                    if (accepted % 2 == 0) yield return Click(point); else yield return Tap(point);
                    Assert.That(camera.transform.position, Is.EqualTo(fixedCameraPosition));
                    yield return WaitFor(() => Game.Current.ArmiesSelected(),
                        () => $"viewport={size};scale={uiScale};offset={x},{y};point={point};touch={touch.primaryTouch.position.ReadValue()};action={input.LastPrimaryAction};hits={string.Join(",", pointerHits.Select(item => item.gameObject.name))}");
                    Assert.That(Game.Current.GetSelectedArmies().Single(), Is.SameAs(hero));
                    Assert.That(hero.Tile, Is.SameAs(originalTile));
                    accepted++;
                    manager.DeselectArmies();
                    yield return WaitFor(() => !Game.Current.ArmiesSelected());
                }
                foreach (var offset in new[] { Vector3.left, Vector3.right, Vector3.up, Vector3.down })
                {
                    var world = unity.WorldTilemap.ConvertGameToUnityVector(hero.X, hero.Y) + offset * 0.51f;
                    Assert.That(unity.WorldTilemap.GetTileAtScreenPosition(camera, camera.WorldToScreenPoint(world)), Is.Not.SameAs(originalTile), "A neighboring tile cannot be stolen by an expanded army target.");
                }
                rows.Add(new ViewportRow { width = Screen.width, height = Screen.height, uiScale = canvas.scaleFactor,
                    visualWidth = visual.width, effectiveWidth = effective.width, acceptedPresses = accepted,
                    rejectedOverlayPresses = 10, cameraBounds = camera.pixelRect,
                    capture = Path.GetFileName(Capture($"matrix-{uiScale:0.00}")) });
                target.SetActive(true);
                follow.enabled = originalFollowEnabled;
            }
            Assert.That(rows.Count, Is.EqualTo(12));
        }
        finally
        {
            follow.enabled = originalFollowEnabled;
            follow.scale = originalScale;
            camera.transform.position = originalCameraPosition;
            var root = Path.Combine(Application.dataPath, "../Library/WismUiCaptures");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "army-viewport-matrix.json"), JsonUtility.ToJson(new ViewportReport { rows = rows.ToArray() }, true));
            UnityEngine.Object.Destroy(overlay);
            ApplyViewport(originalWidth, originalHeight);
        }
    }

    [Serializable]
    private sealed class ViewportReport { public ViewportRow[] rows; }

    [Serializable]
    private sealed class ViewportRow
    {
        public int width, height, acceptedPresses, rejectedOverlayPresses;
        public float uiScale, visualWidth, effectiveWidth;
        public Rect cameraBounds;
        public string capture;
    }

    [UnityTest]
    public IEnumerator Viewport_UsesActualGameViewDimensions()
    {
        var originalWidth = Screen.width;
        var originalHeight = Screen.height;
        try
        {
            ApplyViewport(1024, 768);
            yield return WaitFor(() => Screen.width == 1024 && Screen.height == 768,
                () => $"Actual viewport is {Screen.width}x{Screen.height}");
            AssertBatchWindowless();
            Capture("viewport-smoke");
        }
        finally { ApplyViewport(originalWidth, originalHeight); }
    }

    [UnityTest]
    public IEnumerator Viewport_RejectsOutsideCameraAndNonfiniteCoordinates()
    {
        var camera = Camera.main;
        var originalRect = camera.rect;
        var originalSize = camera.orthographicSize;
        var follow = camera.GetComponent<CameraFollow>();
        var originalScale = follow.scale;
        var before = State();
        try
        {
            follow.scale = 0;
            camera.orthographicSize = 0.5f;
            camera.rect = new Rect(0.25f, 0.25f, 0.5f, 0.5f);
            camera.transform.position = new Vector3(5, 5, -10);
            var bounds = camera.pixelRect;
            var points = new[] {
                new Vector2(bounds.xMin - 1, bounds.center.y),
                new Vector2(bounds.xMax, bounds.center.y),
                new Vector2(bounds.center.x, bounds.yMin - 1),
                new Vector2(bounds.center.x, bounds.yMax),
                new Vector2(float.NaN, bounds.center.y),
                new Vector2(bounds.center.x, float.PositiveInfinity)
            };
            foreach (var point in points)
                Assert.That(unity.WorldTilemap.GetTileAtScreenPosition(camera, point), Is.Null, $"Outside viewport: {point}");
            foreach (var point in points.Take(4))
            {
                yield return Click(point);
                Assert.That(input.LastPrimaryAction, Is.EqualTo("rejected"));
                yield return Tap(point);
                Assert.That(input.LastPrimaryAction, Is.EqualTo("rejected"));
                Assert.That(State(), Is.EqualTo(before));
            }
        }
        finally
        {
            camera.rect = originalRect;
            camera.orthographicSize = originalSize;
            follow.scale = originalScale;
        }
    }

    [UnityTest]
    public IEnumerator Viewport_ZoomRefreshesBoundsAndNextArmyFramesOffscreenSelection()
    {
        var camera = Camera.main;
        var follow = camera.GetComponent<CameraFollow>();
        var originalScale = follow.scale;
        try
        {
            follow.scale = 4;
            follow.ConfigureBoundsFromCurrentWorld();
            var previous = camera.orthographicSize;
            follow.scale = 12;
            yield return null;
            yield return null;
            Assert.That(follow.yMinClamp, Is.EqualTo(unity.WorldTilemap.ConvertGameToUnityVector(0, 0).y));
            Assert.That(camera.orthographicSize, Is.LessThan(previous));
            follow.target = null;
            follow.SetCameraTarget(new Vector3(8, 8, 0));
            var worldPoint = unity.WorldTilemap.ConvertGameToUnityVector(hero.X, hero.Y);
            Assert.That(new Rect(0, 0, 1, 1).Contains(camera.WorldToViewportPoint(worldPoint)), Is.False);
            var tile = hero.Tile;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.N));
            yield return null;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return WaitFor(() => Game.Current.ArmiesSelected());
            Assert.That(Game.Current.GetSelectedArmies().Single(), Is.SameAs(hero));
            Assert.That(hero.Tile, Is.SameAs(tile));
            yield return WaitFor(() =>
                Vector2.Distance(camera.WorldToViewportPoint(worldPoint), new Vector2(0.5f, 0.5f)) < 0.01f);
            var framed = camera.WorldToViewportPoint(worldPoint);
            Assert.That(framed.x, Is.InRange(0.05f, 0.95f));
            Assert.That(framed.y, Is.InRange(0.05f, 0.95f));
            Trace("keyboard.offscreen-next-camera", ScreenPoint(tile));
            Capture("offscreen-next-framed");
        }
        finally { follow.scale = originalScale; }
    }

    [UnityTest]
    public IEnumerator Viewport_NextLeavesCityPickingAndAcceptsMovement()
    {
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.P));
        yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        yield return WaitFor(() => unity.ProductionMode == ProductionMode.SelectCity);
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.N));
        yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        yield return WaitFor(() => Game.Current.ArmiesSelected());
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.None),
            "Next selected an army but left map clicks owned by production city picking.");
        // Isolate pointer routing from the separate smooth-pan regression.
        var follow = Camera.main.GetComponent<CameraFollow>();
        follow.target = null;
        follow.SetCameraTarget(unity.WorldTilemap.ConvertGameToUnityVector(hero.X, hero.Y));
        var destination = World.Current.Map[hero.X + 1, hero.Y];
        yield return Click(ScreenPoint(destination));
        Assert.That(input.LastPrimaryAction, Is.EqualTo("army.move"));
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(hero.Tile, Is.SameAs(destination));
    }

    [UnityTest]
    public IEnumerator Viewport_RepeatedNextCentersBeforePointerMovement()
    {
        var camera = Camera.main;
        var follow = camera.GetComponent<CameraFollow>();
        var pan = typeof(CameraFollow).GetField("selectionFocus", BindingFlags.Instance | BindingFlags.NonPublic);
        for (var cycle = 0; cycle < 4; cycle++)
        {
            if (Game.Current.ArmiesSelected())
            {
                manager.DeselectArmies();
                yield return new WaitForLastCommand(manager.ControllerProvider);
            }
            hero.MovesRemaining = 20;
            follow.target = null;
            follow.SetCameraTarget(unity.WorldTilemap.ConvertGameToUnityVector(8, 8));
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.N));
            yield return null;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return WaitFor(() => Game.Current.ArmiesSelected());
            Assert.That(Game.Current.GetSelectedArmies().Single(), Is.SameAs(hero));
            yield return WaitFor(() => pan.GetValue(follow) == null,
                () => $"Selection pan stuck on cycle {cycle}; state={Game.Current.GameState}");
            var point = camera.WorldToViewportPoint(unity.WorldTilemap.ConvertGameToUnityVector(hero.X, hero.Y));
            Assert.That(Vector2.Distance(point, new Vector2(0.5f, 0.5f)), Is.LessThan(0.01f));

            var origin = hero.Tile;
            var destination = World.Current.Map[hero.X + (cycle % 2 == 0 ? 1 : -1), hero.Y];
            yield return Click(ScreenPoint(destination));
            Assert.That(input.LastPrimaryAction, Is.EqualTo("army.move"), $"Movement press rejected on cycle {cycle}");
            yield return new WaitForLastCommand(manager.ControllerProvider);
            Assert.That(hero.Tile, Is.SameAs(destination), $"Movement did not execute on cycle {cycle}; origin={origin}");
            Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        }
    }

    [UnityTest]
    public IEnumerator Viewport_EdgeTilesCenterAndVoidRejectsOrders()
    {
        var camera = Camera.main;
        var follow = camera.GetComponent<CameraFollow>();
        follow.target = null;
        var width = World.Current.Map.GetLength(0);
        var height = World.Current.Map.GetLength(1);
        var before = State();
        foreach (var cell in new[] { new Vector2Int(0, 0), new Vector2Int(width - 1, 0),
            new Vector2Int(0, height - 1), new Vector2Int(width - 1, height - 1) })
        {
            var destination = unity.WorldTilemap.ConvertGameToUnityVector(cell.x, cell.y);
            follow.SetCameraTarget(destination);
            var framed = camera.WorldToViewportPoint(destination);
            Assert.That(framed.x, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(framed.y, Is.EqualTo(0.5f).Within(0.001f));
        }
        follow.SetCameraTarget(unity.WorldTilemap.ConvertGameToUnityVector(0, 0));
        var voidPoint = (Vector2)camera.WorldToScreenPoint(new Vector3(-1f, -1f, 0f));
        Assert.That(unity.WorldTilemap.GetTileAtScreenPosition(camera, voidPoint), Is.Null);
        yield return Click(voidPoint);
        Assert.That(State(), Is.EqualTo(before));
        Assert.That(camera.clearFlags, Is.EqualTo(CameraClearFlags.SolidColor));
        Assert.That((Color32)camera.backgroundColor, Is.EqualTo(new Color32(28, 30, 32, 255)));
        Capture("edge-capital-quiet-void");
    }

    private static void ApplyViewport(int width, int height)
    {
        AssertBatchWindowless();
        var method = EditorType("WismUnity.Playground.UnityPlaygroundCli")
            .GetMethod("TryApplyEditorGameViewSize", BindingFlags.Static | BindingFlags.NonPublic);
        object[] arguments = { width, height, "Army viewport proof", null };
        Assert.That(method.Invoke(null, arguments), Is.True, arguments[3]?.ToString());
        AssertBatchWindowless();
    }

    private static void AssertBatchWindowless()
    {
#if UNITY_EDITOR_WIN
        if (!Application.isBatchMode) return;
        int visible = 0;
        uint owner = GetCurrentProcessId();
        bool enumerated = EnumWindows((window, _) => {
            GetWindowThreadProcessId(window, out var process);
            if (process == owner && IsWindowVisible(window)) visible++;
            return true;
        }, IntPtr.Zero);
        Assert.That(enumerated, Is.True, "Window enumeration must succeed before declaring a background run quiet.");
        Assert.That(visible, Is.Zero, "Batch viewport proof must not display desktop windows.");
#endif
    }

#if UNITY_EDITOR_WIN
    private delegate bool WindowVisitor(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visitor, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
#endif
}
