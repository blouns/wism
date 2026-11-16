using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.CommandProviders;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Cities;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class SearchCaptureBacktrackingTests
{
    private Hero hero;
    private Player player;
    private City opportunity;
    private Location ruins;
    private Tile[,] map;
    private AdaptaCommandProvider provider;
    private readonly List<(int Id, int Turn, int X, int Y)> steps = new();

    [Test]
    public void SearchProgressMustNotBeReversedByDistantCaptureFallback()
    {
        SetUpJourney(immediateCapture: false);
        var unchanged = Stimuli();
        var initialTurn = player.Turn;
        var initialId = hero.Id;
        provider.GenerateCommands();
        var first = HeroTraces();
        Assert.That(first.Any(trace => trace.ModuleName == nameof(SearchModule) &&
            trace.Outcome == "executed" && trace.Target == "location:" + ruins.ShortName), Is.True,
            "Missing coverage: the real provider must first allocate this hero to Search.");
        Execute(provider.GetBufferedCommands().ToList(), allowSearchRouteExhaustion: true);
        Assert.That(hero.Tile, Is.SameAs(map[6, 3]));
        Assert.That(hero.MovesRemaining, Is.EqualTo(1));
        Assert.That(Stimuli(), Is.EqualTo(unchanged));

        for (var decision = 0; decision < 2; decision++)
        {
            provider.GenerateCommands();
            var traces = HeroTraces();
            var search = traces.SingleOrDefault(trace => trace.ModuleName == nameof(SearchModule));
            Assert.That(search, Is.Not.Null, "Missing coverage: no continuing Search decision.");
            Assert.That(search.Target, Is.EqualTo("location:" + ruins.ShortName));
            Assert.That(search.BlockingReason, Is.EqualTo(BlockedReasonCategories.InsufficientMoves));
            Assert.That(traces.Any(trace => trace.ModuleName == nameof(CaptureModule) &&
                trace.Outcome == "executed"), Is.False);
            var commands = provider.GetBufferedCommands();
            Assert.That(commands, Has.Count.EqualTo(1));
            Assert.That(commands.Single(), Is.InstanceOf<EndTurnCommand>(),
                "Waiting must end the turn, not queue lower-priority capture travel.");
            // Inspect but do not execute EndTurn: both decisions observe the same turn.
            Assert.That(hero.Tile, Is.SameAs(map[6, 3]));
            Assert.That(hero.MovesRemaining, Is.EqualTo(1));
            Assert.That(Stimuli(), Is.EqualTo(unchanged));
        }
        Assert.That(steps, Is.EqualTo(new[]
        {
            (initialId, initialTurn, 5, 3),
            (initialId, initialTurn, 6, 3)
        }), "The executed search progress must be retained.");
    }

    [Test]
    public void InvalidatedSearchReleasesHeroForCaptureTravel()
    {
        SetUpJourney(immediateCapture: false);
        provider.GenerateCommands();
        Assert.That(HeroTraces().Any(trace => trace.ModuleName == nameof(SearchModule) &&
            trace.Outcome == "executed"), Is.True);
        Execute(provider.GetBufferedCommands().ToList(), allowSearchRouteExhaustion: true);
        provider.GenerateCommands();
        Assert.That(provider.GetBufferedCommands().Single(), Is.InstanceOf<EndTurnCommand>());

        ruins.Searched = true;
        provider.GenerateCommands();
        var capture = HeroTraces().SingleOrDefault(trace => trace.ModuleName == nameof(CaptureModule) &&
            trace.Outcome == "executed");
        Assert.That(capture, Is.Not.Null, "Search invalidation must release the capture alternative.");
        Assert.That(capture.Target, Is.EqualTo("city:" + opportunity.ShortName));
        var move = provider.GetBufferedCommands().OfType<MoveOnceCommand>().Single();
        Assert.That(move.Armies, Is.EqualTo(new[] { hero }));
        Assert.That(move.Path, Does.Contain(map[5, 3]));
        Assert.That(hero.Tile, Is.SameAs(map[6, 3]), "This control checks regenerated intent, not a completed journey.");
    }

    [Test]
    public void ImmediatelyCapturableCityRemainsALegitimateAlternative()
    {
        SetUpJourney(immediateCapture: true);
        var turn = player.Turn;
        Assert.That(hero.MovesRemaining, Is.LessThan(hero.GetEffectiveMovementCost(map[7, 3])));
        Assert.That(opportunity.GetTiles().Any(tile => hero.Tile.IsNeighbor(tile) &&
            tile.HasRoom(1) && hero.MovesRemaining >= tile.Terrain.MovementCost), Is.True);
        provider.GenerateCommands();
        var capture = HeroTraces().SingleOrDefault(trace => trace.ModuleName == nameof(CaptureModule) &&
            trace.Outcome == "executed");
        Assert.That(capture, Is.Not.Null, "Missing coverage: the provider must choose the immediate capture naturally.");
        Assert.That(capture.Target, Is.EqualTo("city:" + opportunity.ShortName));
        var commands = provider.GetBufferedCommands().ToList();
        Assert.That(commands.OfType<CaptureCityCommand>().Count(), Is.EqualTo(1));
        Execute(commands);
        Assert.That(opportunity.Clan, Is.SameAs(player.Clan));
        Assert.That(player.GetCities(), Does.Contain(opportunity));
        Assert.That(hero.Tile.City, Is.SameAs(opportunity));
        Assert.That(ruins.Searched, Is.False);
        Assert.That(player.Turn, Is.EqualTo(turn));
    }

    private void SetUpJourney(bool immediateCapture)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        map = new Tile[13, 7];
        for (var x = 0; x < 13; x++)
            for (var y = 0; y < 7; y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds[y == 3 ? "Road" : "Water"] };
        map[6, 3].Terrain = MapBuilder.TerrainKinds["Forest"];
        map[7, 3].Terrain = MapBuilder.TerrainKinds["Forest"];
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        player = Player.Create(Clan.Create(ModFactory.FindClanInfo("Sirians")));
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(enemy);
        player.IsHuman = false;
        player.AiDifficulty = AiDifficultyTier.Lord;
        player.ClaimCity(AddCity("Home", 10, 6));
        enemy.ClaimCity(AddCity("EnemyHome", 10, 1));
        opportunity = AddCity("WesternOpportunity", immediateCapture ? 4 : 1, 3);
        ruins = MapBuilder.FindLocation("Stonehenge");
        World.Current.AddLocation(ruins, map[8, 3]);
        hero = player.HireHero(map[immediateCapture ? 6 : 5, 3]);
        hero.MovesRemaining = immediateCapture ? 1 : hero.GetEffectiveMovementCost(map[6, 3]) + 1;
        Game.Current.RandomSeed = 1990;
        Game.Current.Random = new Random(1990);
        Game.Current.PathingStrategy = new AStarPathingStrategy();
        var controllers = TestUtilities.CreateControllerProvider();
        provider = WarlordsClassicAiFactory.CreateCommandProvider(controllers,
            TestUtilities.CreateLogFactory().CreateLogger(), Game.Current.PathingStrategy, aiProfile: "tactical");
        steps.Clear();
        steps.Add((hero.Id, player.Turn, hero.X, hero.Y));
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(player));
        Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver));
        Assert.That(ruins.Searched, Is.False);
        Assert.That(opportunity.Clan, Is.Null, "Do not add an elimination bonus through a synthetic neutral owner.");
    }

    private City AddCity(string name, int x, int y)
    {
        var city = City.Create(new CityInfo
        {
            ShortName = name, DisplayName = name, Income = 0, Defense = 0,
            ProductionInfos = Array.Empty<ProductionInfo>()
        });
        World.Current.AddCity(city, map[x, y]);
        return city;
    }

    private List<AiDecisionTrace> HeroTraces()
    {
        var traces = provider.LastDecisionTraces.Where(trace => trace.ArmyIds.Contains(hero.Id)).ToList();
        foreach (var trace in traces)
            TestContext.WriteLine($"{trace.ModuleName}; {trace.Target}; score={trace.Score}; " +
                $"{trace.Outcome}; {trace.BlockingReason}; {string.Join(",", trace.CommandNames)}");
        return traces;
    }

    private string Stimuli() => string.Join("|", World.Current.GetCities().OrderBy(city => city.ShortName)
        .Select(city => $"{city.ShortName}:{city.Clan?.ShortName}:{city.Defense}")) +
        $";ruin={ruins.ShortName}:{ruins.Searched};turn={player.Turn};" +
        string.Join("|", Game.Current.Players.Where(owner => owner != player)
            .SelectMany(owner => owner.GetArmies()).OrderBy(army => army.Id)
            .Select(army => $"{army.Id}:{army.X},{army.Y}:{army.MovesRemaining}:{army.Strength}")) +
        ";terrain=" + string.Join(",", map.Cast<Tile>().Select(tile => tile.Terrain.ShortName));

    private void Execute(IEnumerable<ICommandAction> commands, bool allowSearchRouteExhaustion = false)
    {
        var exhaustedSearchRoutes = 0;
        foreach (var command in commands)
        {
            Assert.That(command, Is.Not.InstanceOf<EndTurnCommand>(), "The witness must stay in the same turn.");
            ActionState result;
            var calls = 0;
            do
            {
                Assert.That(++calls, Is.LessThanOrEqualTo(64), "Command did not terminate.");
                var before = (hero.Id, player.Turn, hero.X, hero.Y);
                var movesBefore = hero.MovesRemaining;
                result = command.Execute();
                var after = (hero.Id, player.Turn, hero.X, hero.Y);
                TestContext.WriteLine($"{command.GetType().Name}: {result}; {before}->{after}; moves={hero.MovesRemaining}");
                if (before != after) steps.Add(after);
                if (allowSearchRouteExhaustion && command is MoveOnceCommand move && result == ActionState.Failed)
                {
                    Assert.That(++exhaustedSearchRoutes, Is.EqualTo(1));
                    Assert.That(move.Armies, Is.EqualTo(new[] { hero }));
                    Assert.That((move.X, move.Y), Is.EqualTo((8, 3)));
                    Assert.That(hero.Tile, Is.SameAs(map[6, 3]));
                    Assert.That(after, Is.EqualTo(before), "Failed forest step must not move the hero.");
                    Assert.That(movesBefore, Is.EqualTo(1));
                    Assert.That(hero.MovesRemaining, Is.EqualTo(1));
                    Assert.That(hero.GetEffectiveMovementCost(map[7, 3]), Is.GreaterThan(1));
                    Assert.That(steps, Is.EqualTo(new[]
                    {
                        (hero.Id, player.Turn, 5, 3), (hero.Id, player.Turn, 6, 3)
                    }));
                }
            } while (result == ActionState.InProgress);
            var noProduction = command is ReviewProductionCommand ||
                (command is RenewProductionCommand renew && renew.ReviewProductionCommand.Result == ActionState.Failed);
            var expectedSearchExhaustion = allowSearchRouteExhaustion && command is MoveOnceCommand &&
                exhaustedSearchRoutes == 1;
            Assert.That(result == ActionState.Succeeded ||
                (result == ActionState.Failed && (noProduction || expectedSearchExhaustion)), Is.True,
                $"Unexpected result for {command.GetType().Name}: {result}");
        }
        if (allowSearchRouteExhaustion)
            Assert.That(exhaustedSearchRoutes, Is.EqualTo(1), "Require the observed partial-route exhaustion.");
    }
}
