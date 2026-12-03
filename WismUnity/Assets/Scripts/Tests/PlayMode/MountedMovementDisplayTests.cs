using System.Collections.Generic;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

// Private draft. Intended for the existing Unity test assembly, not the core test project.
// Pure mapping test; it does not drive native input, a scene, or a rendered frame.
[TestFixture, NonParallelizable]
public class MountedMovementDisplayTests
{
    private string previousMod;
    private string previousWorld;
    private IList<string> previousPacks;

    [SetUp]
    public void Setup()
    {
        previousMod = ModFactory.ModPath;
        previousWorld = ModFactory.WorldPath;
        previousPacks = ModFactory.ActiveFeaturePackIds;
        ModFactory.ModPath = GameManager.DefaultModPath;
        ModFactory.WorldPath = "UnitTestWorld";
        ModFactory.ActiveFeaturePackIds = new List<string>();
        ModFactory.ResetCache();
        Game.CreateDefaultGame("UnitTestWorld");
    }

    [TearDown]
    public void Cleanup()
    {
        Game.Unload();
        ModFactory.ModPath = previousMod;
        ModFactory.WorldPath = previousWorld;
        ModFactory.ActiveFeaturePackIds = previousPacks;
        ModFactory.ResetCache();
    }

    [TestCase(0, 5, "5")]
    [TestCase(2, 5, "5")]
    [TestCase(15, 0, "0")]
    public void MoveField_ReportsCarrierBudgetForMountedHero(int heroMoves, int carrierMoves, string expected)
    {
        var player = Game.Current.GetCurrentPlayer();
        var hero = player.HireHero(World.Current.Map[2, 2]);
        var carrier = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), hero.Tile);
        hero.MovesRemaining = heroMoves;
        carrier.MovesRemaining = carrierMoves;
        Game.Current.SelectArmies(new List<Army> { hero, carrier });
        new ArmyInformationMapping().GetLabelValuePair(1, hero.Tile, out var label, out var value);
        Assert.That(label, Is.EqualTo("Move:"));
        Assert.That(value, Is.EqualTo(expected));
        Assert.That(hero.MovesRemaining, Is.EqualTo(heroMoves));
        Assert.That(carrier.MovesRemaining, Is.EqualTo(carrierMoves));
        Game.Current.DeselectArmies();
        Game.Current.SelectArmies(new List<Army> { hero });
        new ArmyInformationMapping().GetLabelValuePair(1, hero.Tile, out _, out var solo);
        Assert.That(solo, Is.EqualTo(heroMoves.ToString()));
    }

    [TestCase("Water", "7")]
    [TestCase("Bridge", "7")]
    [TestCase("Grass", "0")]
    [TestCase("Castle", "0")]
    public void MoveField_UsesCurrentTileNavalContext_NotDestinationAffordability(string terrain, string expected)
    {
        var player = Game.Current.GetCurrentPlayer();
        var tile = World.Current.Map[2, 2];
        var infantry = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), tile);
        var water = World.Current.Map[2, 3];
        water.Terrain = MapBuilder.TerrainKinds["Water"];
        var navy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), water);
        Assert.That(navy.Tile, Is.SameAs(water));
        water.RemoveArmies(new List<Army> { navy });
        tile.AddArmies(new List<Army> { navy }, false);
        tile.Terrain = MapBuilder.TerrainKinds[terrain];
        // Synthetic stationary contexts only: this is not a legal embark/disembark journey.
        infantry.MovesRemaining = 0;
        navy.MovesRemaining = 7;
        Game.Current.SelectArmies(new List<Army> { infantry, navy });
        new ArmyInformationMapping().GetLabelValuePair(1, tile, out _, out var value);
        Assert.That(value, Is.EqualTo(expected));
        Assert.That(infantry.MovesRemaining, Is.Zero);
        Assert.That(navy.MovesRemaining, Is.EqualTo(7));
    }

    [Test]
    public void MoveField_OrdinaryTroopDisablesHeroFlightAndKeepsAllMemberMinimum()
    {
        var player = Game.Current.GetCurrentPlayer();
        var tile = World.Current.Map[2, 2];
        var hero = player.HireHero(tile);
        var carrier = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), tile);
        var infantry = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), tile);
        hero.MovesRemaining = 0;
        carrier.MovesRemaining = 7;
        infantry.MovesRemaining = 3;
        Game.Current.SelectArmies(new List<Army> { hero, carrier, infantry });
        new ArmyInformationMapping().GetLabelValuePair(1, tile, out _, out var value);
        Assert.That(value, Is.EqualTo("0"));
    }
}
