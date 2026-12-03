using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Assets.Scripts.Managers;
using Assets.Scripts.Telemetry;
using Assets.Scripts.Tiles;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.Tilemaps;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.Modules.Infos;
using Stopwatch = System.Diagnostics.Stopwatch;
using Object = UnityEngine.Object;

public sealed partial class GameSetupPointerMatrixTests
{
    [UnityTest, Category("RenderPerformanceWitness")]
    public IEnumerator RenderWitness_Illuria160_WarmedMethodsAndNativeFrames()
    {
        var args = Environment.GetCommandLineArgs();
        const string option = "-render-witness-output";
        Assert.That(args.Count(value => value == option), Is.EqualTo(1));
        int index = Array.IndexOf(args, option);
        Assert.That(index + 1, Is.LessThan(args.Length));
        string output = args[index + 1];
        Assert.That(Path.IsPathRooted(output), Is.True);
        output = Path.GetFullPath(output);
        Assert.That(Directory.Exists(output), Is.True, "Runner must supply an existing admitted output directory.");
        for (var directory = new DirectoryInfo(output); directory != null; directory = directory.Parent)
            Assert.That((directory.Attributes & FileAttributes.ReparsePoint) == 0, Is.True);
        string resultPath = Path.Combine(output, "render-witness.json");
        Assert.That(File.Exists(resultPath), Is.False, "Never overwrite an earlier sample.");
        Assert.That(args.Contains("-wism-profile") || args.Contains("-wism-autoplay"), Is.False);
        Assert.That(PlaytestPerformance.Instance, Is.Null, "No large diagnostic recorder in this witness.");
        Assert.That(SystemInfo.graphicsDeviceType, Is.Not.EqualTo(UnityEngine.Rendering.GraphicsDeviceType.Null));

        var report = new JObject { ["Status"] = "Incomplete", ["Schema"] = 1,
            ["Scope"] = "Quiescent native Illuria redraw; no AI, turn, animation or gameplay-input timing",
            ["UnityVersion"] = Application.unityVersion, ["GraphicsDevice"] = SystemInfo.graphicsDeviceName,
            ["GraphicsApi"] = SystemInfo.graphicsDeviceType.ToString(), ["StopwatchFrequency"] = Stopwatch.Frequency };
        var armyMs = new List<double>(120);
        var cityMs = new List<double>(120);
        var nativeFrames = new List<double>(120);
        var dispatchMs = new List<double>(8);
        var dispatchFrames = new List<int>(8);
        var wall = Stopwatch.StartNew();
        float oldScale = Time.timeScale, oldFixedDelta = Time.fixedDeltaTime;
        UnityManager unity = null;
        ArmyManager armies = null;
        CityManager cities = null;
        GameObject counterObject = null, overlay = null;
        CityTile[] originalTiles = null;
        RedrawCountingCityTile[] countingTiles = null;
        FieldInfo tilesField = null;
        try
        {
            yield return SetViewport(1280, 720);
            // Permit scene Start, but no automatic FixedUpdate/AI bootstrap before the fixture is frozen.
            Time.timeScale = 0;
            var settings = AutonomousPlaytest.Settings();
            settings.ObserveAiMovement = false;
            UnityManager.SetNewGameSettings(settings);
            SceneManager.LoadScene("Illuria");
            yield return WaitFor(() => SceneManager.GetActiveScene().name == "Illuria" &&
                Object.FindAnyObjectByType<UnityManager>() is UnityManager candidate &&
                candidate.ExecutionMode == ExecutionMode.Bootstrap, "Illuria Start completed before first fixed step");
            unity = Object.FindAnyObjectByType<UnityManager>();
            unity.enabled = false;
            armies = unity.GetComponent<ArmyManager>();
            cities = unity.GetComponent<CityManager>();
            armies.enabled = false;
            cities.enabled = false;
            unity.GetComponent<InputManager>().enabled = false;
            // One native bootstrap dispatch executes NewGame and configures cameras, but not Starting/StartTurn.
            unity.FixedUpdate();
            Assert.That(Game.IsInitialized(), Is.True);
            Assert.That(unity.ExecutionMode, Is.EqualTo(ExecutionMode.Starting));
            Assert.That(Game.Current.ArmiesSelected(), Is.False);
            Assert.That(Game.Current.GetAllArmies(), Is.Empty, "No startup recruitment/AI may race fixture construction.");
            Assert.That(World.Current.Map.GetLength(0), Is.EqualTo(109));
            Assert.That(World.Current.Map.GetLength(1), Is.EqualTo(156));
            Assert.That(World.Current.GetCities().Count, Is.EqualTo(80));
            var players = Game.Current.Players.ToArray();
            Assert.That(players.Length, Is.EqualTo(8));
            Assert.That(players.All(player => !player.IsHuman), Is.True);
            Assert.That(unity.ObserveAiMovement || unity.ShowAiCombat, Is.False);

            // Same nearest-capital ownership and two-unit recipe as Performance_IlluriaSeeded160Armies.
            foreach (var city in World.Current.GetCities())
            {
                var owner = players.Contains(city.Player) ? city.Player : players.OrderBy(player =>
                    Math.Abs(player.Capitol.X - city.X) + Math.Abs(player.Capitol.Y - city.Y))
                    .ThenBy(player => player.Clan.ShortName, StringComparer.Ordinal).First();
                foreach (var army in city.MusterArmies().ToArray()) army.Kill();
                if (city.Player != owner) owner.ClaimCity(city);
                owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), city.Tile);
                owner.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), city.Tile);
            }
            foreach (var player in players) player.Gold = 5000;
            Assert.That(Game.Current.GetAllArmies().Count, Is.EqualTo(160));
            Assert.That(players.Sum(player => player.GetCities().Count), Is.EqualTo(80));
            Assert.That(World.Current.GetCities().All(city => city.Player.GetCities().Contains(city) &&
                city.Tile.GetAllArmies().Count == 2), Is.True);
            armies.Initialize();
            cities.Initialize();
            armies.Reset();
            cities.Reset();
            Time.fixedDeltaTime = .02f;
            Time.timeScale = 1;
            yield return null;
            var before = WitnessCoreState();
            report["InitialStateSha256"] = WitnessHash(before.ToString(Formatting.None));
            report["Fixture"] = JObject.FromObject(new { Seed = 1990, Clans = 8, Cities = 80, Armies = 160,
                Width = 109, Height = 156, ViewportWidth = Screen.width, ViewportHeight = Screen.height,
                FixedDelta = Time.fixedDeltaTime, VSync = QualitySettings.vSyncCount, TargetFps = Application.targetFrameRate });
            report["ManagedIdentities"] = JArray.FromObject(new[] { typeof(UnityManager).Assembly,
                typeof(Game).Assembly, typeof(Wism.Client.Commands.Command).Assembly,
                typeof(Wism.Client.AI.CommandProviders.AdaptaCommandProvider).Assembly,
                typeof(Wism.Companion.Shared.Events.CommandExecutedEvent).Assembly, typeof(JObject).Assembly,
                typeof(GameSetupPointerMatrixTests).Assembly }.Distinct().Select(assembly => new {
                    assembly.FullName, Location = assembly.GetLoadedAssemblyPath(),
                    Sha256 = WitnessFileHash(assembly.GetLoadedAssemblyPath()) }));

            for (int i = 0; i < 12; i++)
            {
                armies.DrawArmyGameObjects();
                cities.DrawCities();
                yield return null;
            }
            var visuals = WitnessVisuals(unity, armies);
            Assert.That(armies.ArmyDictionary.Count, Is.EqualTo(160));
            Assert.That(armies.ArmyDictionary.Values.Count(value => value.GameObject.activeSelf), Is.EqualTo(80));
            int[] gcBefore = Enumerable.Range(0, GC.MaxGeneration + 1).Select(GC.CollectionCount).ToArray();
            for (int i = 0; i < 120; i++)
            {
                WitnessBudget(wall);
                long start = Stopwatch.GetTimestamp();
                armies.DrawArmyGameObjects();
                armyMs.Add(WitnessMs(start));
                start = Stopwatch.GetTimestamp();
                cities.DrawCities();
                cityMs.Add(WitnessMs(start));
                yield return null;
            }
            report["MethodGcCollections"] = JArray.FromObject(Enumerable.Range(0, gcBefore.Length)
                .Select(i => GC.CollectionCount(i) - gcBefore[i]));
            WitnessUnchanged(before, visuals, unity, armies);

            // Real engine callbacks, not repeated manual FixedUpdate invocations. Scheduler count is NOT a loop-visit count.
            counterObject = new GameObject("Render witness fixed scheduler");
            var ticks = counterObject.AddComponent<RenderWitnessFixedCounter>();
            armies.enabled = cities.enabled = true;
            for (int i = 0; i < 12; i++) yield return null;
            int firstTick = ticks.Steps;
            double previous = Time.realtimeSinceStartupAsDouble;
            for (int i = 0; i < 120; i++)
            {
                WitnessBudget(wall);
                yield return null;
                double now = Time.realtimeSinceStartupAsDouble;
                nativeFrames.Add((now - previous) * 1000);
                previous = now;
            }
            report["NativeFixedSchedulerSteps"] = ticks.Steps - firstTick;
            Assert.That(ticks.Steps - firstTick, Is.GreaterThan(0));
            WitnessUnchanged(before, visuals, unity, armies);

            // Real EventSystem dispatch on a test-only overlay; NOT army selection, hardware or display latency.
            overlay = new GameObject("Render witness input", typeof(Canvas), typeof(GraphicRaycaster));
            var canvas = overlay.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32760;
            var buttonObject = new GameObject("Latency target", typeof(RectTransform), typeof(Image), typeof(Button));
            buttonObject.transform.SetParent(overlay.transform, false);
            var rect = buttonObject.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(80, 80);
            int callbacks = 0, callbackFrame = 0;
            long callbackTime = 0;
            buttonObject.GetComponent<Button>().onClick.AddListener(() => {
                callbacks++; callbackFrame = Time.frameCount; callbackTime = Stopwatch.GetTimestamp(); });
            yield return null;
            Canvas.ForceUpdateCanvases();
            Assert.That(buttonObject.GetComponent<Image>().depth, Is.GreaterThanOrEqualTo(0));
            var point = Point(rect);
            var hits = new List<RaycastResult>();
            Assert.That(EventSystem.current, Is.Not.Null);
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
            Assert.That(hits.Count, Is.GreaterThan(0));
            Assert.That(hits[0].gameObject, Is.SameAs(buttonObject));
            for (int i = 0; i < 8; i++)
            {
                InputSystem.QueueStateEvent(mouse, new MouseState { position = point }.WithButton(MouseButton.Left));
                yield return null;
                int frame = Time.frameCount;
                long release = Stopwatch.GetTimestamp();
                InputSystem.QueueStateEvent(mouse, new MouseState { position = point });
                int waited = 0;
                while (callbacks == i && waited++ < 30) { WitnessBudget(wall); yield return null; }
                Assert.That(callbacks, Is.EqualTo(i + 1), "Exactly one native button callback per release.");
                dispatchMs.Add((callbackTime - release) * 1000d / Stopwatch.Frequency);
                dispatchFrames.Add(callbackFrame - frame);
                Assert.That(dispatchFrames.Last(), Is.InRange(0, 30));
            }
            Object.Destroy(overlay);
            overlay = null;
            armies.enabled = cities.enabled = false;
            yield return null;
            WitnessUnchanged(before, visuals, unity, armies);

            // Counter phase is outside all timed windows: replace artwork with identical test-only counting assets.
            tilesField = typeof(CityManager).GetField("cityTiles", BindingFlags.Instance | BindingFlags.NonPublic);
            var spritesField = typeof(CityTile).GetField("citySprites", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(tilesField, Is.Not.Null);
            Assert.That(spritesField, Is.Not.Null);
            originalTiles = (CityTile[])tilesField.GetValue(cities);
            countingTiles = originalTiles.Select(tile => {
                var counter = ScriptableObject.CreateInstance<RedrawCountingCityTile>();
                counter.name = tile.name;
                spritesField.SetValue(counter, spritesField.GetValue(tile));
                return counter;
            }).ToArray();
            tilesField.SetValue(cities, countingTiles.Cast<CityTile>().ToArray());
            cities.Reset();
            yield return null;
            Assert.That(countingTiles.Sum(tile => tile.DataCalls), Is.GreaterThan(0), "Counter positive control.");
            foreach (var tile in countingTiles) tile.DataCalls = 0;
            for (int i = 0; i < 4; i++) { cities.DrawCities(); yield return null; }
            report["CityDataCallbacksForFourUnchangedDraws"] = countingTiles.Sum(tile => tile.DataCalls);
            tilesField.SetValue(cities, originalTiles);
            cities.Reset();
            yield return null;
            WitnessUnchanged(before, visuals, unity, armies);
            report["FinalStateSha256"] = WitnessHash(WitnessCoreState().ToString(Formatting.None));
            report["VisualSha256"] = WitnessHash(visuals.ToString(Formatting.None));
            report["FullOrderedStateAndRngUnchanged"] = true;
            Assert.That(PlaytestPerformance.Instance, Is.Null);
            report["Status"] = "Passed";
        }
        finally
        {
            if (unity != null) unity.enabled = false;
            if (armies != null) armies.enabled = false;
            if (cities != null)
            {
                cities.enabled = false;
                if (originalTiles != null && tilesField != null) { tilesField.SetValue(cities, originalTiles); cities.Reset(); }
            }
            if (countingTiles != null) foreach (var tile in countingTiles) Object.Destroy(tile);
            if (overlay != null) Object.Destroy(overlay);
            if (counterObject != null) Object.Destroy(counterObject);
            Time.timeScale = oldScale;
            Time.fixedDeltaTime = oldFixedDelta;
            report["ElapsedSeconds"] = wall.Elapsed.TotalSeconds;
            report["ArmyDrawMs"] = WitnessSamples(armyMs);
            report["CityDrawMs"] = WitnessSamples(cityMs);
            report["NativeFrameIntervalsMs"] = WitnessSamples(nativeFrames);
            report["SyntheticUiReleaseToCallbackMs"] = WitnessSamples(dispatchMs);
            report["SyntheticUiReleaseToCallbackFrames"] = JArray.FromObject(dispatchFrames);
            byte[] bytes = Encoding.UTF8.GetBytes(report.ToString(Formatting.None));
            Assert.That(bytes.Length, Is.LessThanOrEqualTo(256 * 1024), "Compact receipt budget.");
            using (var file = new FileStream(resultPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(bytes, 0, bytes.Length);
            TestContext.Out.WriteLine("Render witness: " + report["Status"] + "; receipt bytes=" + bytes.Length);
        }
    }

    private static void WitnessBudget(Stopwatch wall) => Assert.That(wall.Elapsed.TotalSeconds, Is.LessThan(120));
    private static double WitnessMs(long start) => (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
    private static JObject WitnessCoreState()
    {
        var state = JObject.Parse(JsonConvert.SerializeObject(Game.Current.Snapshot()));
        state.Remove("Timestamp");
        return state;
    }
    private static void WitnessUnchanged(JObject before, JArray visuals, UnityManager unity, ArmyManager armies)
    {
        Assert.That(JToken.DeepEquals(before, WitnessCoreState()), Is.True, "Full state including RNG/order; Timestamp only excluded.");
        Assert.That(JToken.DeepEquals(visuals, WitnessVisuals(unity, armies)), Is.True, "Stable army visibility/positions and city quadrant art.");
    }
    private static JArray WitnessVisuals(UnityManager unity, ArmyManager armies)
    {
        var result = new JArray();
        foreach (var pair in armies.ArmyDictionary.OrderBy(pair => pair.Key))
        {
            var go = pair.Value.GameObject;
            result.Add(JObject.FromObject(new { Id = pair.Key, Active = go.activeSelf,
                X = go.transform.position.x, Y = go.transform.position.y, Z = go.transform.position.z }));
        }
        var map = unity.WorldTilemap.GetComponent<Tilemap>();
        foreach (var city in World.Current.GetCities())
            foreach (var offset in new[] { Vector2Int.zero, Vector2Int.right, Vector2Int.down, new Vector2Int(1, -1) })
            {
                var cell = map.WorldToCell(unity.WorldTilemap.ConvertGameToUnityVector(city.X + offset.x, city.Y + offset.y));
                Assert.That(map.GetTile(cell), Is.Not.Null);
                Assert.That(map.GetSprite(cell), Is.Not.Null);
                result.Add(JObject.FromObject(new { City = city.ShortName, X = cell.x, Y = cell.y,
                    Asset = map.GetTile(cell).name, Sprite = map.GetSprite(cell).name }));
            }
        return result;
    }
    private static JObject WitnessSamples(List<double> values)
    {
        var ordered = values.OrderBy(value => value).ToArray();
        return new JObject { ["Count"] = ordered.Length, ["Raw"] = JArray.FromObject(values),
            ["Median"] = ordered.Length == 0 ? 0 : (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) / 2,
            ["P95"] = ordered.Length == 0 ? 0 : ordered[(int)Math.Ceiling(ordered.Length * .95) - 1],
            ["Max"] = ordered.Length == 0 ? 0 : ordered[ordered.Length - 1] };
    }
    private static string WitnessFileHash(string path)
    {
        using (var hash = SHA256.Create())
        using (var stream = File.OpenRead(path))
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
    }
    private static string WitnessHash(string text)
    {
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
    }
}
