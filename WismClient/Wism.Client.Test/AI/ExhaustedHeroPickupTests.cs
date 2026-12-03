using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.CommandProviders;
using Wism.Client.AI.Framework;
using Wism.Client.Commands.Heros;
using Wism.Client.Commands.Locations;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Boons;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture]
public sealed class ExhaustedHeroPickupTests
{
    private string oldDirectory;
    private ControllerProvider controllers;
    private Player player;
    private Hero hero;
    private Tile origin;

    [SetUp]
    public void SetUp()
    {
        oldDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        controllers = TestUtilities.CreateControllerProvider();
        TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld);
        TestUtilities.StartTurn(controllers);
        player = Game.Current.GetCurrentPlayer();
        player.IsHuman = false;
        // Same fixture tile as the existing full-provider loose-item regression.
        origin = World.Current.Map[19, 5];
        hero = player.HireHero(origin);
        Assert.That(hero.Tile, Is.SameAs(origin), "Hero deployment must not relocate the fixture.");
        Assert.That(origin.City, Is.Null, "This regression must not alter city reserve policy.");
        Assert.That(origin.HasItems(), Is.False);
    }

    [TearDown]
    public void TearDown() => Environment.CurrentDirectory = oldDirectory;

    [TestCase("tactical", 0)]
    [TestCase("strategic", 0)]
    [TestCase("strategic-baseline", 0)]
    [TestCase("tactical", 2)]
    [TestCase("strategic", 2)]
    [TestCase("strategic-baseline", 2)]
    public void ProviderPicksUpLocalArtifactWithoutSpendingMovement(string profile, int moves)
    {
        var artifact = new Artifact(ModFactory.FindArtifactInfo("Firesword"));
        origin.AddItem(artifact);
        hero.MovesRemaining = moves;
        var provider = CreateProvider(profile);
        AssertPickup(provider, artifact, moves);
        provider.GenerateCommands();
        Assert.That(provider.GetBufferedCommands().OfType<TakeItemsCommand>(), Is.Empty,
            "The same retained provider must not offer the consumed pickup again.");
    }

    [TestCase("tactical")]
    [TestCase("strategic")]
    [TestCase("strategic-baseline")]
    public void ExhaustedHeroWithoutItemsDoesNotReceiveSearchOrTravelBid(string profile)
    {
        hero.MovesRemaining = 0;
        var provider = CreateProvider(profile);
        provider.GenerateCommands();
        Assert.That(provider.GetBufferedCommands().OfType<TakeItemsCommand>(), Is.Empty);
        Assert.That(provider.LastDecisionTraces.Any(trace => trace.ModuleName == "SearchModule" &&
            trace.ArmyIds.Contains(hero.Id)), Is.False);
        Assert.That(hero.Tile, Is.SameAs(origin));
        Assert.That(hero.MovesRemaining, Is.Zero);
    }

    [TestCase("tactical")]
    [TestCase("strategic")]
    [TestCase("strategic-baseline")]
    public void RealRuinsSearchThenSameProviderPicksUpArtifactBeforeEndingTurn(string profile)
    {
        var ruins = MapBuilder.FindLocation("Stonehenge");
        Assert.That(origin.Location, Is.Null, "Do not replace an existing location in this fixture.");
        Assert.That(ruins, Is.Not.Null, "The fixture requires the existing Stonehenge definition.");
        World.Current.AddLocation(ruins, origin);
        var artifact = new Artifact(ModFactory.FindArtifactInfo("Firesword"));
        // Explicit deterministic regression fixture, not a naturally generated reward claim.
        ruins.Boon = new ArtifactBoon(artifact);
        ruins.Monster = null;
        ruins.Searched = false;
        hero.MovesRemaining = 2;
        var provider = CreateProvider(profile);
        provider.GenerateCommands();
        var search = provider.GetBufferedCommands().OfType<SearchRuinsCommand>()
            .Single(command => command.Armies.Contains(hero));
        Assert.That(search.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(ruins.Searched, Is.True);
        Assert.That(hero.MovesRemaining, Is.Zero, "Exhaustion must come from the real search command.");
        Assert.That(origin.ContainsItem(artifact), Is.True);
        AssertPickup(provider, artifact, 0);
    }

    private AdaptaCommandProvider CreateProvider(string profile) =>
        WarlordsClassicAiFactory.CreateCommandProvider(controllers,
            TestUtilities.CreateLogFactory().CreateLogger(), aiProfile: profile);

    private void AssertPickup(AdaptaCommandProvider provider, Artifact artifact, int moves)
    {
        var turn = player.Turn;
        provider.GenerateCommands();
        var commands = provider.GetBufferedCommands();
        var pickup = commands.OfType<TakeItemsCommand>().Single(command => command.Hero == hero);
        Assert.That(commands.OfType<EndTurnCommand>(), Is.Empty,
            "Provider fallback must not end the turn before legal pickup.");
        Assert.That(pickup.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(origin.ContainsItem(artifact), Is.False);
        Assert.That(hero.Items.Count(item => ReferenceEquals(item, artifact)), Is.EqualTo(1));
        Assert.That(hero.Tile, Is.SameAs(origin));
        Assert.That(hero.MovesRemaining, Is.EqualTo(moves));
        Assert.That(player.Turn, Is.EqualTo(turn));
    }
}
