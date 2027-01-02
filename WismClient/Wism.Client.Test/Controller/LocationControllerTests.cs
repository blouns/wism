using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Wism.Client.Agent.CommandProcessors.SearchProcessors;
using Wism.Client.Api.Telemetry;
using Wism.Client.Commands.Locations;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Boons;
using Wism.Client.Data;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Test.Common;
using Wism.Companion.Shared.Events;

namespace Wism.Client.Test.Controller;

[TestFixture]
public class LocationControllerTests
{
    [TestCase(1, 1, true, "An ally has offered to join your party (Dragons)!")]
    [TestCase(0, 2, true, "2 allies have offered to join your party (Dragons)!")]
    [TestCase(1, 1, false, null)]
    [NonParallelizable]
    public void SearchRuinsProcessor_DisplaysTheRedeemedAlliesOnce(int seed, int count, bool human, string message)
    {
        using var ambient = new PreparedGameScope();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var boon = new AlliesBoon(ModFactory.FindArmyInfo("Dragons"));
        var processor = PrepareRuinsProcessor(boon, seed, human, out var command, out var messages, out var telemetry);
        var hero = command.Armies[0];
        var before = hero.Player.GetArmies().Count;
        var expected = new DeterministicRandom(seed);
        Assert.That(expected.Next(1, 3), Is.EqualTo(count));

        Assert.That(processor.Execute(command), Is.EqualTo(ActionState.Succeeded));
        Assert.That(command.BoonResult, Is.SameAs(boon.Result));
        Assert.That((Army[])boon.Result, Has.Length.EqualTo(count));
        Assert.That(hero.Player.GetArmies().Count, Is.EqualTo(before + count));
        Assert.That(command.Location.Searched, Is.True);
        Assert.That(messages, Is.EqualTo(human ? new[] { message } : System.Array.Empty<string>()));
        Assert.That(telemetry.Events.Count, Is.EqualTo(1));
        Assert.That(telemetry.Events[0].Parameters["BoonType"], Is.EqualTo(nameof(AlliesBoon)));
        Assert.That(telemetry.Events[0].Parameters["BoonResult"], Is.EqualTo(boon.Result.ToString()));
        Assert.That(telemetry.Events[0].Result, Is.EqualTo("Succeeded"));

        hero.Player.IsHuman = false; // Retry without triggering the unrelated console failure prompt.
        Assert.That(processor.Execute(command), Is.EqualTo(ActionState.Failed));
        Assert.That(hero.Player.GetArmies().Count, Is.EqualTo(before + count));
        Assert.That(messages.Count, Is.EqualTo(human ? 1 : 0));
        var actual = (DeterministicRandom)Game.Current.Random;
        Assert.That(actual.ExportSeedArray(), Is.EqualTo(expected.ExportSeedArray()));
        Assert.That(actual.Inext, Is.EqualTo(expected.Inext));
        Assert.That(actual.Inextp, Is.EqualTo(expected.Inextp));
    }

    [Test]
    [NonParallelizable]
    public void SearchRuinsProcessor_NonAllyAiGrantDoesNotUseAllyDisplay()
    {
        using var ambient = new PreparedGameScope();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var boon = new GoldBoon();
        var processor = PrepareRuinsProcessor(boon, 1, false, out var command, out var messages, out var telemetry);
        var player = command.Armies[0].Player;
        var before = player.Gold;
        Assert.That(processor.Execute(command), Is.EqualTo(ActionState.Succeeded));
        Assert.That(player.Gold, Is.EqualTo(before + (int)boon.Result));
        Assert.That(messages, Is.Empty);
        Assert.That(telemetry.Events[0].Parameters["BoonType"], Is.EqualTo(nameof(GoldBoon)));
    }

    [TestCase(true, ConsoleKey.Y, true)]
    [TestCase(true, ConsoleKey.N, false)]
    [TestCase(false, ConsoleKey.N, true)]
    [NonParallelizable]
    public void SearchRuinsProcessor_ThroneChoiceGatesRedemption(bool human, ConsoleKey key, bool accepts)
    {
        using var ambient = new PreparedGameScope();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        const int seed = 0;
        var boon = new ThroneBoon();
        var prompts = new List<string>();
        var results = new List<string>();
        var reads = 0;
        var processor = PrepareRuinsProcessor(boon, seed, human, out var command, out var allyMessages,
            out var telemetry, prompts.Add, () =>
            {
                Assert.That(prompts.Count, Is.EqualTo(1));
                Assert.That(++reads, Is.EqualTo(1));
                return key;
            }, results.Add);
        var hero = command.Armies[0];
        var player = hero.Player;
        hero.Strength = 5;
        hero.MovesRemaining = 4;
        var expected = new DeterministicRandom(seed);
        if (accepts)
        {
            Assert.That(expected.Next(1, 11), Is.GreaterThanOrEqualTo(5));
        }

        var outcome = accepts ? ActionState.Succeeded : ActionState.Failed;
        Assert.That(processor.Execute(command), Is.EqualTo(outcome));
        Assert.That(prompts, Is.EqualTo(human
            ? new[] { "You have found a throne! Press Y to sit on it, or any other key to decline." }
            : Array.Empty<string>()));
        Assert.That(reads, Is.EqualTo(human ? 1 : 0));
        Assert.That(results, Is.EqualTo(human && accepts
            ? new[] { "Your strength has increased by 1!" }
            : Array.Empty<string>()));
        Assert.That(allyMessages, Is.Empty);
        Assert.That(hero.Player, Is.SameAs(player));
        Assert.That(hero.Strength, Is.EqualTo(accepts ? 6 : 5));
        Assert.That(hero.MovesRemaining, Is.EqualTo(accepts ? 0 : 4));
        Assert.That(command.Location.Searched, Is.EqualTo(accepts));
        if (accepts)
        {
            Assert.That(command.Location.Boon, Is.Null);
            Assert.That(command.Boon, Is.SameAs(boon));
            Assert.That(command.BoonResult, Is.EqualTo(1));
        }
        else
        {
            Assert.That(command.Location.Boon, Is.SameAs(boon));
            Assert.That(boon.Result, Is.Null);
            Assert.That(command.Boon, Is.Null);
        }

        Assert.That(telemetry.Events.Count, Is.EqualTo(1));
        Assert.That(telemetry.Events[0].Result, Is.EqualTo(outcome.ToString()));
        Assert.That(telemetry.Events[0].Parameters["BoonType"], Is.EqualTo(accepts ? nameof(ThroneBoon) : "None"));
        Assert.That(telemetry.Events[0].Parameters["BoonResult"], Is.EqualTo(accepts ? "1" : "None"));
        var actual = (DeterministicRandom)Game.Current.Random;
        Assert.That(actual.ExportSeedArray(), Is.EqualTo(expected.ExportSeedArray()));
        Assert.That(actual.Inext, Is.EqualTo(expected.Inext));
        Assert.That(actual.Inextp, Is.EqualTo(expected.Inextp));
    }

    [Test]
    [NonParallelizable]
    public void SearchRuinsProcessor_ThroneInputFailureAndDeclineAllowNextValidCommand()
    {
        using var ambient = new PreparedGameScope();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var input = Console.In;
        var boon = new ThroneBoon();
        var failure = new InvalidOperationException("Scripted input failure.");
        var reads = 0;
        var prompts = new List<string>();
        var results = new List<string>();
        var processor = PrepareRuinsProcessor(boon, 0, true, out var command, out _, out var telemetry,
            prompts.Add, () => (++reads) switch
            {
                1 => throw failure,
                2 => ConsoleKey.N,
                3 => ConsoleKey.Y,
                _ => throw new InvalidOperationException("Unexpected extra input.")
            }, results.Add);
        var hero = command.Armies[0];
        hero.Strength = 5;
        hero.MovesRemaining = 4;

        void AssertUnchanged()
        {
            Assert.That(Console.In, Is.SameAs(input));
            Assert.That(command.Location.Boon, Is.SameAs(boon));
            Assert.That(command.Location.Searched, Is.False);
            Assert.That(hero.Strength, Is.EqualTo(5));
            Assert.That(hero.MovesRemaining, Is.EqualTo(4));
            Assert.That(results, Is.Empty);
        }

        Assert.That(Assert.Throws<InvalidOperationException>(() => processor.Execute(command)), Is.SameAs(failure));
        AssertUnchanged();
        Assert.That(telemetry.Events, Is.Empty);
        Assert.That(processor.Execute(command), Is.EqualTo(ActionState.Failed));
        AssertUnchanged();

        var retry = new SearchRuinsCommand(TestUtilities.CreateLocationController(), command.Armies.ToList(), command.Location);
        Assert.That(processor.Execute(retry), Is.EqualTo(ActionState.Succeeded));
        Assert.That(Console.In, Is.SameAs(input));
        Assert.That(prompts, Has.Count.EqualTo(3));
        Assert.That(reads, Is.EqualTo(3));
        Assert.That(results, Is.EqualTo(new[] { "Your strength has increased by 1!" }));
        Assert.That(hero.Strength, Is.EqualTo(6));
        Assert.That(command.Location.Searched, Is.True);
        Assert.That(telemetry.Events.Select(e => e.Result), Is.EqualTo(new[] { "Failed", "Succeeded" }));
    }

    private sealed class PreparedGameScope : IDisposable
    {
        private const BindingFlags BuilderFlags = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly FieldInfo CityBuilder = typeof(MapBuilder).GetField("cityBuilder", BuilderFlags);
        private static readonly FieldInfo LocationBuilder = typeof(MapBuilder).GetField("locationBuilder", BuilderFlags);
        private readonly Game game = Game.CurrentOrNull;
        private readonly World world = World.CurrentOrNull;
        private readonly int armyId = ArmyFactory.LastId;
        private readonly KeyValuePair<string, Terrain>[] terrains = MapBuilder.TerrainKinds.ToArray();
        private readonly KeyValuePair<string, Army>[] armies = MapBuilder.ArmyKinds.ToArray();
        private readonly KeyValuePair<string, Clan>[] clans = MapBuilder.ClanKinds.ToArray();
        private readonly object cityBuilder = CityBuilder.GetValue(null);
        private readonly object locationBuilder = LocationBuilder.GetValue(null);

        public void Dispose()
        {
            Game.RestoreCurrent(game);
            World.RestoreCurrent(world);
            ArmyFactory.LastId = armyId;
            RestoreKinds(MapBuilder.TerrainKinds, terrains);
            RestoreKinds(MapBuilder.ArmyKinds, armies);
            RestoreKinds(MapBuilder.ClanKinds, clans);
            CityBuilder.SetValue(null, cityBuilder);
            LocationBuilder.SetValue(null, locationBuilder);
        }

        private static void RestoreKinds<T>(Dictionary<string, T> kinds, KeyValuePair<string, T>[] prior)
        {
            kinds.Clear();
            foreach (var pair in prior)
                kinds.Add(pair.Key, pair.Value);
        }
    }

    private static SearchRuinsProcessor PrepareRuinsProcessor(IBoon boon, int seed, bool human,
        out SearchRuinsCommand command, out List<string> messages, out CapturedSearchEvents telemetry,
        Action<string> displayThronePrompt = null, Func<ConsoleKey> readThroneKey = null,
        Action<string> displayThroneResult = null)
    {
        var player = Game.Current.Players[0];
        player.IsHuman = human;
        var tile = World.Current.Map[1, 1];
        var location = MapBuilder.FindLocation("Stonehenge");
        World.Current.AddLocation(location, tile);
        location.Boon = boon;
        location.Monster = null;
        var hero = player.HireHero(tile);
        TestUtilities.StartScenarioRandom(seed);
        command = new SearchRuinsCommand(TestUtilities.CreateLocationController(), new List<Army> { hero }, location);
        var loggerFactory = TestUtilities.CreateLogFactory();
        telemetry = new CapturedSearchEvents();
        messages = new List<string>();
        return new SearchRuinsProcessor(loggerFactory,
            new CommandIpcPublisher(loggerFactory, publisher: telemetry), messages.Add,
            displayThronePrompt, readThroneKey, displayThroneResult);
    }

    private sealed class CapturedSearchEvents : ITelemetryPublisher
    {
        public List<CommandExecutedEvent> Events { get; } = new();

        public void Publish(object payload) => Events.Add((CommandExecutedEvent)payload);
    }

    [Test]
    public void SearchTemple_HeroUnexplored()
    {
        // Assemble
        var locationController = TestUtilities.CreateLocationController();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var player1 = Game.Current.Players[0];
        var location = MapBuilder.FindLocation("TempleDog");
        var tile = World.Current.Map[1, 1];
        World.Current.AddLocation(location, tile);
        Army army = player1.HireHero(tile);
        var armies = new List<Army> { army };

        // Act
        var result = locationController.SearchTemple(armies, location, out var armiesBlessed);

        // Assert
        Assert.That(result, Is.True);
        Assert.That(location.Searched, Is.True);
        Assert.That(armiesBlessed, Is.EqualTo(1));
    }

    [Test]
    public void SearchSage_HeroUnexplored()
    {
        // Assemble
        var locationController = TestUtilities.CreateLocationController();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var player1 = Game.Current.Players[0];
        var location = MapBuilder.FindLocation("SagesHut");
        var tile = World.Current.Map[1, 1];
        World.Current.AddLocation(location, tile);
        Army army = player1.HireHero(tile);
        var armies = new List<Army> { army };
        var initialGold = player1.Gold;

        // Act
        var success = locationController.SearchSage(armies, location, out var gold);

        // Assert
            Assert.That(success, Is.True);
        Assert.That(gold + initialGold, Is.EqualTo(player1.Gold));
        Assert.That(player1.Gold > initialGold, Is.True    );
        Assert.That(location.Searched, Is.True);
    }

    [Test]
    public void SearchLibrary_Unexplored()
    {
        // Assemble
        var locationController = TestUtilities.CreateLocationController();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var player1 = Game.Current.Players[0];
        var location = MapBuilder.FindLocation("Suzzallo");
        var tile = World.Current.Map[1, 1];
        World.Current.AddLocation(location, tile);
        Army army = player1.HireHero(tile);
        var armies = new List<Army> { army };

        // Act
        var success = locationController.SearchLibrary(armies, location, out var knowledge);

        // Assert
        Assert.That(success, Is.True);
        Assert.That(knowledge, Is.Not.Null);
        Assert.That(location.Searched, Is.True);
    }

    [Test]
    public void SearchTomb_Unexplored()
    {
        // Assemble
        var locationController = TestUtilities.CreateLocationController();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var player1 = Game.Current.Players[0];
        var location = MapBuilder.FindLocation("CryptKeeper");
        var tile = World.Current.Map[1, 1];
        World.Current.AddLocation(location, tile);
        TestUtilities.AllocateBoons();
        Army army = player1.HireHero(tile);
        var armies = new List<Army> { army };
        Game.Current.SelectArmies(armies);

        // Act
        var success = locationController.SearchTomb(armies, location, out var boon);

        // Assert
        Assert.That(success, Is.True);
        Assert.That(boon, Is.Not.Null);
        Assert.That(location.Searched, Is.True);
        Assert.That(location.HasMonster(), Is.False);
        Assert.That(location.HasBoon(), Is.False);
    }

    [Test]
    public void SearchRuinsCommand_NoBoonDoesNotThrow()
    {
        var locationController = TestUtilities.CreateLocationController();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var player1 = Game.Current.Players[0];
        var location = MapBuilder.FindLocation("Stonehenge");
        var tile = World.Current.Map[1, 1];
        World.Current.AddLocation(location, tile);
        location.Boon = null;
        location.Monster = null;
        var hero = player1.HireHero(tile);
        var armies = new List<Army> { hero };

        var command = new SearchRuinsCommand(locationController, armies, location);
        var result = command.Execute();

        Assert.That(result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(command.Boon, Is.Null);
        Assert.That(command.BoonResult, Is.Null);
        Assert.That(location.Searched, Is.True);
    }

    [Test]
    public void SearchRuinsCommand_StationedHeroRedeemsGoldBoon()
    {
        var locationController = TestUtilities.CreateLocationController();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var player1 = Game.Current.Players[0];
        var location = MapBuilder.FindLocation("Stonehenge");
        var tile = World.Current.Map[1, 1];
        World.Current.AddLocation(location, tile);
        location.Boon = new GoldBoon();
        location.Monster = null;
        var hero = player1.HireHero(tile);
        var armies = new List<Army> { hero };
        var initialGold = player1.Gold;

        var command = new SearchRuinsCommand(locationController, armies, location);
        var result = command.Execute();

        Assert.That(result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(command.Boon, Is.Not.Null);
        Assert.That(command.BoonResult, Is.Not.Null);
        Assert.That(player1.Gold, Is.GreaterThan(initialGold));
        Assert.That(location.Searched, Is.True);
    }

    [Test]
    public void SearchSage_HeroExplored()
    {
        // Assemble
        var locationController = TestUtilities.CreateLocationController();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var player1 = Game.Current.Players[0];
        var location = MapBuilder.FindLocation("SagesHut");
        var tile = World.Current.Map[1, 1];
        World.Current.AddLocation(location, tile);
        Army army = player1.HireHero(tile);
        var armies = new List<Army> { army };
        var success = locationController.SearchSage(armies, location, out var gold);
        Assert.That(success, Is.True);
        var expectedGold = player1.Gold;

        // Act
        success = locationController.SearchSage(armies, location, out gold);

        // Assert
        // Sage can always be searched
        Assert.That(success, Is.True   );
        Assert.That(gold, Is.EqualTo(0));
        Assert.That(player1.Gold, Is.EqualTo(expectedGold));
        Assert.That(location.Searched, Is.True);
    }
}
