using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Assets.Scripts.Managers;
using Assets.Scripts.Tests.PlayMode.Common;
using Assets.Scripts.UI;
using Assets.Scripts.UnityGame.Persistance.Entities;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Games;
using Wism.Client.Comparers;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

// Reuses the native settings fixture's devices, bounded waits and scene cleanup.
public sealed partial class GameSetupPointerMatrixTests
{
    [UnityTest]
    public IEnumerator Navy_IlluriaNativeTransportProducesReloadablePracticeSave()
    {
        var root = Environment.GetEnvironmentVariable("WISM_NAVY_OUTPUT");
        Assert.That(!string.IsNullOrWhiteSpace(root) && Path.IsPathRooted(root), Is.True,
            "An external runner must provide an admitted absolute output directory.");
        root = Path.GetFullPath(root);
        Assert.That(Directory.Exists(root), Is.True);
        NavyPlainPath(root);
        var userRoot = Path.GetFullPath(Application.persistentDataPath).TrimEnd(Path.DirectorySeparatorChar);
        Assert.That(root.Equals(userRoot, StringComparison.OrdinalIgnoreCase) ||
            root.StartsWith(userRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), Is.False);
        var directory = Path.Combine(root, "navy-" + Guid.NewGuid().ToString("N"));
        Assert.That(Directory.Exists(directory) || File.Exists(directory), Is.False);
        Directory.CreateDirectory(directory);
        var previousDirectory = PersistanceManager.SaveDirectory;
        var previousSnapshot = PersistanceManager.GetLastSnapshot();
        var receipt = new JObject { ["Status"] = "Failed", ["Stage"] = "bootstrap",
            ["DerivedFixture"] = true, ["Installed"] = false, ["NativeUiVerified"] = false, ["Seed"] = 1990,
            ["Saves"] = new JArray(), ["Loads"] = new JArray(), ["Commands"] = new JArray() };
        UnityManager native = null;
        try
        {
            PersistanceManager.SaveDirectory = directory;
            // Same normal new-game route as the startup-load/settings journeys.
            var clans = new[] { "GreyDwarves", "Sirians", "StormGiants", "OrcsOfKor",
                "Elvallie", "Selentines", "HorseLords", "LordBane" };
            UnityManager.SetNewGameSettings(new UnityNewGameEntity {
                IsNewGame = true, InteractiveUI = true, RandomSeed = 1990, WorldName = "Illuria",
                Players = clans.Select(clan => new UnityPlayerEntity {
                    ClanName = clan, IsHuman = clan == "GreyDwarves", AiDifficulty = AiDifficultyTier.Lord
                }).ToArray()
            });
            SceneManager.LoadScene("Illuria");
            yield return WaitFor(() => SceneManager.GetActiveScene().name == "Illuria" && Game.IsInitialized(), "Illuria startup");
            native = UnityEngine.Object.FindAnyObjectByType<UnityManager>();
            native.SoundEnabled = false;
            yield return NavyAwaitGreyHandoff(native);
            yield return NavyDeselect(native);
            var player = Game.Current.GetCurrentPlayer();
            Assert.That(player.Clan.ShortName, Is.EqualTo("GreyDwarves"));
            Assert.That(player.IsHuman && player.GetHeros().Count > 0, Is.True);
            Assert.That(Game.Current.RandomSeed, Is.EqualTo(1990));
            Assert.That(Game.Current.Players.Select(p => p.Clan.ShortName), Is.EquivalentTo(clans));
            Assert.That(Game.Current.Players.Where(p => p != player).All(p => !p.IsHuman), Is.True);
            receipt["ActualStartupPlayers"] = JArray.FromObject(Game.Current.Players.Select(p => new {
                Clan = p.Clan.ShortName, p.Turn, p.IsHuman, p.IsDead, Cities = p.GetCities().Count,
                Armies = p.GetArmies().Count, Heroes = p.GetHeros().Count }).ToArray());
            Assert.That(World.Current.GetLocations().Count, Is.EqualTo(40));
            var initialized = NavyState();
            receipt["InitializedSites"] = initialized["World"]["Locations"].DeepClone();
            receipt["InitializedRandom"] = initialized["Random"].DeepClone();

            receipt["Stage"] = "explicit fixture setup";
            var port = World.Current.GetCities().Single(c => c.ShortName == "Waybourne");
            Assert.That(port.Clan.ShortName, Is.EqualTo("Neutral"));
            Assert.That(port.Barracks.ArmyInTraining, Is.Null);
            // Same explicit neutral-city setup as CampaignSave, not a battle/production claim.
            var defenders = port.GetTiles().SelectMany(t => t.GetAllArmies()).Distinct().ToArray();
            Assert.That(defenders.All(a => a.Player.Clan.ShortName == "Neutral"), Is.True);
            receipt["RemovedNeutralFixtureIds"] = JArray.FromObject(defenders.Select(a => a.Id).ToArray());
            foreach (var defender in defenders) defender.Kill();
            player.ClaimCity(port);
            Assert.That(port.Player, Is.SameAs(player));
            Assert.That(player.GetCities().Any(c => ReferenceEquals(c, port)), Is.True);
            var route = NavyRoute(port);
            var ship = player.ConscriptArmy(ModFactory.FindArmyInfo("Navy"), route[1]);
            var first = player.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), route[0]);
            var second = player.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), route[0]);
            foreach (var army in new[] { ship, first, second })
            {
                var production = port.Barracks.GetProductionKinds().Single(p => p.ArmyInfoName == army.ShortName);
                // Supplied fixture: definition movement, port strength/upkeep; not paid production.
                army.MovesRemaining = army.Moves;
                army.Strength = production.Strength;
                army.Upkeep = production.Upkeep;
            }
            receipt["SuppliedUnitStats"] = JArray.FromObject(new[] { ship, first, second }.Select(a => new {
                a.Id, a.ShortName, a.Moves, a.MovesRemaining, a.Strength, a.Upkeep,
                MovesOrigin = "Army definition via ConscriptArmy",
                MovesRemainingOrigin = "Ready fixture initialized from army.Moves",
                StrengthOrigin = "Port production definition", UpkeepOrigin = "Port production definition"
            }).ToArray());
            Assert.That(ship.Tile, Is.SameAs(route[1]));
            Assert.That(first.Tile, Is.SameAs(route[0]));
            Assert.That(second.Tile, Is.SameAs(route[0]));
            var passengers = new[] { first.Id, second.Id };
            var all = new[] { ship.Id, first.Id, second.Id };
            var coordinates = route.Select(t => new[] { t.X, t.Y }).ToArray();
            receipt["Recipe"] = JObject.FromObject(new { Port = port.ShortName, ShipId = ship.Id,
                PassengerIds = passengers, Shore = coordinates[0], Dock = coordinates[1],
                Sea = coordinates[2], Land = coordinates[3], SuppliedUnits = true, PaidProduction = false });
            NavyEqual(initialized["Random"], NavyState()["Random"], "Staging RNG");
            NavyEqual(initialized["World"]["Locations"], NavyState()["World"]["Locations"], "Staging boons/sites");
            // Staging was direct construction. Commit a native select/deselect of the staged ship so the
            // ready permit is attested after staging; each queue step revokes any earlier permit.
            var stagedCommandId = native.LastCommandId;
            var shipMoves = ship.MovesRemaining;
            native.GameManager.SelectArmies(new List<Army> { ship });
            yield return WaitFor(() => Game.Current.ArmiesSelected() && NavyDrained(native), "Native ready-boundary selection");
            Assert.That(Game.Current.GetSelectedArmies().Select(a => a.Id), Is.EqualTo(new[] { ship.Id }));
            yield return NavyDeselect(native);
            Assert.That(native.LastCommandId, Is.GreaterThan(stagedCommandId + 1), "Select and deselect both committed natively.");
            receipt["ReadyBoundary"] = JObject.FromObject(new { StagedCommandId = stagedCommandId,
                CommittedCommandId = native.LastCommandId, SelectedIds = new[] { ship.Id } });
            Assert.That(ship.Tile, Is.SameAs(route[1]));
            Assert.That(ship.MovesRemaining, Is.EqualTo(shipMoves));
            NavyEqual(initialized["Random"], NavyState()["Random"], "Ready boundary RNG");
            NavyEqual(initialized["World"]["Locations"], NavyState()["World"]["Locations"], "Ready boundary boons/sites");
            yield return SavePermitTestWait.Until(native, "Navy ready save", 60f);
            var ready = NavySave(directory, "ready", native, receipt);
            receipt["ReadyPath"] = ready;
            receipt["ReadySha256"] = NavyHash(ready);
            yield return NavyReload(native, ready, receipt);

            receipt["Stage"] = "negative controls";
            Assert.That(NavyUnits(passengers).All(a => a.CanWalk && !a.CanFloat && !a.CanFly), Is.True);
            Assert.That(NavyUnits(new[] { all[0] }).All(a => a.CanFloat && !a.CanWalk && !a.CanFly), Is.True);
            yield return NavyMove(native, passengers, coordinates[2], false, "InfantryCannotEnterEmptyWater", receipt);
            yield return NavyMove(native, new[] { all[0] }, coordinates[3], false, "NavyCannotEnterGrass", receipt);
            yield return NavyDeselect(native);
            // Selection legitimately reorders stack members; restart transport from the exact saved state.
            yield return NavyReload(native, ready, receipt);

            var stages = new[] { "embarked", "sailed", "landed" };
            for (int i = 0; i < stages.Length; i++)
            {
                receipt["Stage"] = stages[i];
                yield return NavyMove(native, i == 1 ? all : passengers, coordinates[i + 1], true, stages[i], receipt);
                yield return NavyDeselect(native);
                NavyEqual(initialized["Random"], NavyState()["Random"], stages[i] + " RNG");
                NavyEqual(initialized["World"]["Locations"], NavyState()["World"]["Locations"], stages[i] + " sites");
                // Moves and deselection are queue transitions; save only at the next committed idle.
                yield return SavePermitTestWait.Until(native, "Navy " + stages[i] + " save");
                var path = NavySave(directory, stages[i], native, receipt);
                yield return NavyReload(native, path, receipt);
            }
            Assert.That(NavyUnits(new[] { all[0] }).Single().Tile,
                Is.SameAs(World.Current.Map[coordinates[2][0], coordinates[2][1]]));
            Assert.That(NavyUnits(passengers).All(a => a.Tile == World.Current.Map[coordinates[3][0], coordinates[3][1]]), Is.True);
            yield return NavyReload(native, ready, receipt);
            Assert.That(NavyHash(ready), Is.EqualTo((string)receipt["ReadySha256"]));
            receipt["NativeUiVerified"] = true;
            receipt["Stage"] = "complete";
            receipt["Status"] = "Passed";
        }
        finally
        {
            if (native != null) native.enabled = false;
            PersistanceManager.SaveDirectory = previousDirectory;
            typeof(PersistanceManager).GetMethod("SetLastSnapshot", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { previousSnapshot });
            // Retain every attempted artifact. The external runner owns protection, admission and TTL.
            using (var stream = new FileStream(Path.Combine(directory, "result.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream)) writer.Write(receipt.ToString());
        }
    }

    private static void NavyPlainPath(string path)
    {
        for (var current = new DirectoryInfo(path); current != null; current = current.Parent)
            Assert.That((current.Attributes & FileAttributes.ReparsePoint) == 0, Is.True, "Output cannot traverse a link.");
    }

    private static Tile[] NavyRoute(City port)
    {
        bool Empty(Tile t, string terrain) => t != null && t.Terrain.ShortName == terrain &&
            !t.HasCity() && !t.HasLocation() && t.GetAllArmies().Count == 0;
        foreach (var shore in port.GetTiles().OrderBy(t => t.X).ThenBy(t => t.Y))
        {
            if (shore.Terrain.ShortName != "Castle" || shore.HasLocation() || shore.GetAllArmies().Count != 0) continue;
            var nearby = shore.GetNineGrid().Cast<Tile>().Where(t => Empty(t, "Water")).OrderBy(t => t.X).ThenBy(t => t.Y).ToArray();
            foreach (var dock in nearby)
            foreach (var sea in nearby.Where(t => dock.IsNeighbor(t)))
            foreach (var land in sea.GetNineGrid().Cast<Tile>().Where(t => Empty(t, "Grass") && dock.IsNeighbor(t)).OrderBy(t => t.X).ThenBy(t => t.Y))
                return new[] { shore, dock, sea, land };
        }
        Assert.Fail("No existing Castle/Water/Water/Grass practice geometry at Waybourne; do not edit terrain.");
        return null;
    }

    private static JObject NavyState() => JObject.Parse(JsonConvert.SerializeObject(Game.Current.Snapshot()));
    private static void NavyEqual(JToken expected, JToken actual, string label)
    {
        var a = expected.DeepClone(); var b = actual.DeepClone();
        if (a is JObject ao) ao.Remove("Timestamp");
        if (b is JObject bo) bo.Remove("Timestamp");
        Assert.That(JToken.DeepEquals(a, b), Is.True, label + ": Timestamp-only exclusion; no sorting/repair.");
    }
    private static List<Army> NavyUnits(int[] ids) => ids.Select(id => Game.Current.GetCurrentPlayer().GetArmies().Single(a => a.Id == id)).ToList();
    private static string NavyHash(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
    private static bool NavyDrained(UnityManager native) =>
        native.InputManager.InputMode == InputMode.Game && native.InputManager.CanAcceptGameplayInput &&
        native.ExecutionMode == ExecutionMode.Running && native.LastCommandId ==
        native.GameManager.ControllerProvider.CommandController.GetLastCommand().Id;
    private static IEnumerator NavyDrain(UnityManager native) => WaitFor(() => NavyDrained(native), "Native navy command queue drained");
    private static IEnumerator NavyAwaitGreyHandoff(UnityManager native)
    {
        var deadline = Time.realtimeSinceStartup + 180f;
        while (Time.realtimeSinceStartup < deadline)
        {
            Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver), "Startup ended before Grey handoff.");
            var current = Game.Current.GetCurrentPlayer();
            if (current.IsHuman && current.Clan.ShortName == "GreyDwarves")
            {
                WismTestAction.AcknowledgeTurnAnnouncementIfPending(native.InputManager);
                var naming = UnityEngine.Object.FindAnyObjectByType<SolicitInput>();
                if (naming != null && naming.IsInitialized())
                {
                    naming.SetInputText("Navy Practice Hero");
                    naming.Ok();
                }
                var production = GameObject.FindGameObjectWithTag("CityProductionPanel");
                if (production != null && production.activeInHierarchy)
                    production.GetComponent<CityProduction>().OnExitClick();
                if (current.GetHeros().Count > 0 && NavyDrained(native)) yield break;
            }
            // Let the real native startup/AI queue run; never reset turn counters or RNG.
            yield return null;
        }
        Assert.Fail("Grey native handoff did not complete within 180 seconds; retain actual startup, do not skip AI turns.");
    }
    private static void NavyNoPendingControls(UnityManager native, JObject saved = null)
    {
        Assert.That(native.GetPendingPlayerControls(), Is.Empty, "Live deferred player controls must be empty.");
        if (saved == null) return;
        Assert.That(saved["PendingPlayerControls"], Is.TypeOf<JArray>(), "Production save must contain the controls array.");
        Assert.That(((JArray)saved["PendingPlayerControls"]).Count, Is.Zero, "Saved deferred player controls must be empty.");
    }
    private static IEnumerator NavyDeselect(UnityManager native)
    {
        if (Game.Current.ArmiesSelected()) native.GameManager.DeselectArmies();
        yield return NavyDrain(native);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
    }
    private static string NavySave(string directory, string name, UnityManager native, JObject receipt)
    {
        var path = Path.Combine(directory, name + ".SAV");
        Assert.That(File.Exists(path), Is.False, "Never replace an existing output.");
        Assert.That(NavyDrained(native), Is.True, "Save requires the complete native queue to drain.");
        Assert.That(native.HasCurrentSavePermit(), Is.True, "Save requires the native committed-idle permit.");
        NavyNoPendingControls(native);
        PersistanceManager.Save(name + ".SAV", "Illuria Grey Dwarves navy practice - " + name, native);
        var saved = SaveFileFormat.Read(File.ReadAllText(path));
        NavyNoPendingControls(native, saved);
        Assert.That(saved["SaveFormat"].Type, Is.EqualTo(JTokenType.Object));
        NavyEqual(saved["WismGameEntity"], NavyState(), "Production save");
        ((JArray)receipt["Saves"]).Add(JObject.FromObject(new { Name = name, Path = path, Sha256 = NavyHash(path) }));
        return path;
    }
    private static IEnumerator NavyReload(UnityManager native, string path, JObject receipt)
    {
        var hash = NavyHash(path);
        var saved = SaveFileFormat.Read(File.ReadAllText(path));
        var expected = saved["WismGameEntity"];
        Assert.That(NavyDrained(native), Is.True);
        NavyNoPendingControls(native, saved);
        var previous = Game.Current;
        var commands = native.GameManager.ControllerProvider.CommandController;
        var lastId = commands.GetLastCommand().Id;
        // Existing CampaignSave/GameSetup path: native preparation plus queued LoadGameCommand.
        typeof(GameManager).GetMethod("LoadGame", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(native.GameManager, new object[] { path });
        var load = commands.GetCommands().OfType<LoadGameCommand>().Single(c => c.Id > lastId);
        yield return WaitFor(() => !ReferenceEquals(previous, Game.Current), "Native replacement game loaded");
        yield return NavyDrain(native);
        Assert.That(load.Result, Is.EqualTo(ActionState.Succeeded), "Actual queued LoadGameCommand must succeed.");
        NavyNoPendingControls(native, saved);
        Assert.That(PersistanceManager.GetLastSnapshot().PendingPlayerControls, Is.Empty);
        NavyEqual(expected, NavyState(), "Native exact reload");
        Assert.That(NavyHash(path), Is.EqualTo(hash));
        Assert.That(Game.Current.GetCurrentPlayer().IsHuman, Is.True);
        ((JArray)receipt["Loads"]).Add(JObject.FromObject(new { Path = path, Sha256 = hash,
            CommandId = load.Id, Result = load.Result.ToString(), EmptyPendingControls = true, ExactCore = true }));
    }

    private IEnumerator NavySelect(UnityManager native, int[] ids)
    {
        yield return NavyDeselect(native);
        var origin = NavyUnits(ids).First().Tile;
        Assert.That(NavyUnits(ids).All(a => a.Tile == origin), Is.True);
        var worldPoint = native.WorldTilemap.ConvertGameToUnityVector(origin.X, origin.Y);
        Camera.main.transform.position = new Vector3(worldPoint.x, worldPoint.y, Camera.main.transform.position.z);
        yield return null;
        yield return ClickPoint(NavyPoint(native, origin));
        yield return WaitFor(() => Game.Current.ArmiesSelected(), "Pointer selected origin");
        yield return NavyDrain(native);
        var selected = Game.Current.GetSelectedArmies().Select(a => a.Id).ToArray();
        var rows = origin.GetAllArmies().ToList(); rows.Sort(new ByArmyViewingOrder());
        yield return KeyPress(Key.M);
        yield return WaitFor(() => UnityEngine.Object.FindAnyObjectByType<ArmyPicker>() != null &&
            native.InputManager.InputMode == InputMode.UI, "Native stack picker");
        var picker = UnityEngine.Object.FindAnyObjectByType<ArmyPicker>();
        for (int i = 0; i < rows.Count; i++)
            if (selected.Contains(rows[i].Id) != ids.Contains(rows[i].Id))
                yield return Click(picker.ArmyRows[i].GetComponentsInChildren<Button>().Single(b => b.name == "SelectButton").GetComponent<RectTransform>());
        yield return Click(picker.GetComponentsInChildren<Button>().Single(b => b.name != "SelectButton").GetComponent<RectTransform>());
        yield return NavyDrain(native);
        Assert.That(Game.Current.GetSelectedArmies().Select(a => a.Id), Is.EquivalentTo(ids));
    }
    private static Vector2 NavyPoint(UnityManager native, Tile tile)
    {
        var point = (Vector2)Camera.main.WorldToScreenPoint(native.WorldTilemap.ConvertGameToUnityVector(tile.X, tile.Y));
        Assert.That(point.x, Is.InRange(0f, (float)Screen.width));
        Assert.That(point.y, Is.InRange(0f, (float)Screen.height));
        Assert.That(native.WorldTilemap.GetTileAtScreenPosition(Camera.main, point), Is.SameAs(tile));
        var hits = new List<UnityEngine.EventSystems.RaycastResult>();
        UnityEngine.EventSystems.EventSystem.current.RaycastAll(
            new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current) { position = point }, hits);
        Assert.That(hits, Is.Empty, "Map click must not be occluded by UI.");
        return point;
    }
    private IEnumerator NavyMove(UnityManager native, int[] ids, int[] xy, bool succeeds, string label, JObject receipt)
    {
        yield return NavySelect(native, ids);
        var units = NavyUnits(ids);
        var target = World.Current.Map[xy[0], xy[1]];
        Assert.That(units.All(a => a.Tile.IsNeighbor(target)), Is.True);
        var before = NavyState();
        var moves = units.Select(a => a.MovesRemaining).ToArray();
        var costs = units.Select(a => a.GetEffectiveMovementCost(target)).ToArray();
        Assert.That(units.Select((a, i) => a.MovesRemaining > costs[i]).All(value => value), Is.True, "No exhaustion false positive.");
        Assert.That(target.CanTraverseHere(units), Is.EqualTo(succeeds));
        if (!succeeds) Assert.That(target.GetAllArmies().Count == 0 && !target.HasCity() && !target.HasLocation(), Is.True);
        var commands = native.GameManager.ControllerProvider.CommandController;
        var lastId = commands.GetLastCommand().Id;
        yield return ClickPoint(NavyPoint(native, target));
        yield return WaitFor(() => commands.GetCommands().OfType<MoveOnceCommand>().Any(c => c.Id > lastId), label + " pointer emitted native move");
        yield return NavyDrain(native);
        var command = commands.GetCommands().OfType<MoveOnceCommand>().Single(c => c.Id > lastId);
        Assert.That(command.X, Is.EqualTo(xy[0]), label + " attempted target X");
        Assert.That(command.Y, Is.EqualTo(xy[1]), label + " attempted target Y");
        Assert.That(command.Armies.Select(a => a.Id), Is.EquivalentTo(ids));
        Assert.That(command.Result, Is.EqualTo(succeeds ? ActionState.Succeeded : ActionState.Failed), label);
        if (!succeeds) NavyEqual(before, NavyState(), label + " no state/RNG/move change");
        else for (int i = 0; i < units.Count; i++)
        {
            Assert.That(units[i].Tile, Is.SameAs(target));
            Assert.That(units[i].MovesRemaining, Is.EqualTo(moves[i] - costs[i]));
            Assert.That(World.Current.Map.Cast<Tile>().Count(t => t.GetAllArmies().Contains(units[i])), Is.EqualTo(1));
        }
        ((JArray)receipt["Commands"]).Add(JObject.FromObject(new { Stage = label, command.Id,
            Result = command.Result.ToString(), ActorIds = ids, Target = xy, BeforeMoves = moves,
            AfterMoves = units.Select(a => a.MovesRemaining).ToArray() }));
    }
}
