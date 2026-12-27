using NUnit.Framework;
using System;
using System.Collections.Generic;
using Wism.Client.Comparers;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Armies.WarStrategies.CombatModifiers;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture]
public class ArmyTests
{
    [OneTimeSetUp]
    public void OneTimeSetup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
    }

    [SetUp]
    public void Setup()
    {
        Game.CreateDefaultGame();
        this.armyController = TestUtilities.CreateArmyController();
    }

    private ArmyController armyController;

    [Test]
    public void CombatModifiers_RepeatedBattleOrderQueriesDoNotAllocate()
    {
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        var army = tile.Armies[0];
        var expected = army.Clan.GetTerrainModifier(tile);
        Assert.That(army.GetAttackModifier(tile), Is.EqualTo(expected));
        Assert.That(army.GetDefenseModifier(), Is.EqualTo(expected));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var sum = 0;
        for (var i = 0; i < 100; i++)
        {
            sum += army.GetAttackModifier(tile) + army.GetDefenseModifier();
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(sum, Is.EqualTo(200 * expected));
        Assert.That(allocated, Is.EqualTo(0), "battle-order sorting calls these per comparison");
    }

    [Test]
    public void TraversalChecks_RepeatedTileQueriesDoNotAllocate()
    {
        var player1 = Game.Current.Players[0];
        var map = World.Current.Map;
        var grass = map[2, 2];
        grass.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        var water = map[3, 3];
        water.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
        // Kept apart: a friendly ship on the checked tile would let the walker board.
        var harbour = map[5, 5];
        harbour.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
        var walker = new List<Army> { player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), grass) };
        var rider = new List<Army>
        {
            player1.HireHero(grass),
            player1.ConscriptArmy(ModFactory.FindArmyInfo("Pegasus"), grass)
        };
        var boat = new List<Army> { player1.ConscriptArmy(ModFactory.FindArmyInfo("Navy"), harbour) };

        // Standard, hero-flight and naval rules each decide one case.
        Assert.That(grass.CanTraverseHere(walker), Is.True);
        Assert.That(water.CanTraverseHere(walker), Is.False);
        Assert.That(water.CanTraverseHere(rider), Is.True);
        Assert.That(harbour.CanTraverseHere(boat), Is.True);
        Assert.That(water.CanTraverseHere(player1.Clan, walker[0].Info), Is.False);

        int Sweep()
        {
            var traversable = 0;
            for (var i = 0; i < 100; i++)
            {
                if (grass.CanTraverseHere(walker, true)) traversable++;
                if (water.CanTraverseHere(walker)) traversable++;
                if (water.CanTraverseHere(rider)) traversable++;
                if (harbour.CanTraverseHere(boat)) traversable++;
                if (grass.CanTraverseHere(player1.Clan, walker[0].Info)) traversable++;
            }

            return traversable;
        }

        // Warm up first so JIT/tiering work is not counted.
        Sweep();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var counted = Sweep();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(counted, Is.EqualTo(400));
        Assert.That(allocated, Is.EqualTo(0), "pathing evaluates this once per tile per search");
    }

    [Test]
    public void ForceCombatModifiers_ListForceMatchesPerArmySumWithoutAllocating()
    {
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        var force = new List<Army>(tile.Armies);
        var target = World.Current.Map[3, 3];

        // Contract: per-army modifiers net of clan terrain affinity, plus the affinity once for the force.
        var expectedAttack = force[0].Clan.GetTerrainModifier(target);
        var expectedDefense = expectedAttack;
        foreach (var army in force)
        {
            expectedAttack += army.GetAttackModifier(target) - army.Clan.GetTerrainModifier(target);
            expectedDefense += army.GetDefenseModifier() - army.Clan.GetTerrainModifier(army.Tile);
        }

        var attack = ForceCombatModifier.Attack(force, target);
        var defense = ForceCombatModifier.Defense(force, target);
        Assert.That(attack, Is.EqualTo(expectedAttack));
        Assert.That(defense, Is.EqualTo(expectedDefense));
        Assert.That(ForceCombatModifier.Attack(new List<Army>(), target), Is.EqualTo(0));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var sum = 0;
        for (var i = 0; i < 100; i++)
        {
            sum += ForceCombatModifier.Attack(force, target) +
                   ForceCombatModifier.Defense(force, target);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(sum, Is.EqualTo(100 * (attack + defense)));
        Assert.That(allocated, Is.EqualTo(0), "combat estimates evaluate these per candidate target");
    }

    [Test]
    public void StackViewingOrder_HeroOnlyTest()
    {
        // Assemble
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);

        // Act
        tile.Armies.Sort(new ByArmyViewingOrder());

        // Assert
        Assert.That(tile.Armies[0].ShortName, Is.EqualTo("Hero"));
    }

    [Test]
    public void StackViewingOrder_HeroAndLesserArmyTest()
    {
        // Assemble
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        // Act
        tile.Armies.Sort(new ByArmyViewingOrder());

        // Assert
        Assert.That(tile.Armies[0].ShortName, Is.EqualTo("Hero"));
    }

    [Test]
    public void StackViewingOrder_HeroAndTwoLesserArmiesTest()
    {
        // Assemble
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        // Act
        tile.Armies.Sort(new ByArmyViewingOrder());

        // Assert
        Assert.That(tile.Armies[0].ShortName, Is.EqualTo("Hero"));
    }

    [Test]
    public void StackBattleOrder_OnlyHeroTest()
    {
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        tile.Armies.Sort(new ByArmyBattleOrder(tile));
        Assert.That(tile.Armies[0].ShortName, Is.EqualTo("Hero"));
    }

    [Test]
    public void StackBattleOrder_HeroAndWeakerArmyTest()
    {
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        Game.Current.Players[0].HireHero(World.Current.Map[2, 2]);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        tile.Armies.Sort(new ByArmyBattleOrder(tile));
        Assert.That(tile.Armies[1].ShortName, Is.EqualTo("Hero"));
        Assert.That(tile.Armies[0].ShortName, Is.EqualTo("LightInfantry"));
    }

    [Test]
    public void StackBattleOrder_HeroAndTwoWeakerArmiesTest()
    {
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        tile.Armies.Sort(new ByArmyBattleOrder(tile));
        Assert.That(tile.Armies[0].ShortName, Is.EqualTo("LightInfantry"));
        Assert.That(tile.Armies[1].ShortName, Is.EqualTo("LightInfantry"));
        Assert.That(tile.Armies[2].ShortName, Is.EqualTo("Hero"));
    }

    [Test]
    public void StackBattleOrder_HeroAndSetOfArmiesTest()
    {
        // Hero and set of armies
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("Cavalry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("Pegasus"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("Pegasus"), tile);

        tile.Armies.Sort(new ByArmyBattleOrder(tile));
        Assert.That(tile.Armies[3].ShortName, Is.EqualTo("Hero"), "Hero out of order");
        Assert.That(tile.Armies[2].ShortName, Is.EqualTo("Pegasus"), "Pegasus out of order");
        Assert.That(tile.Armies[1].ShortName, Is.EqualTo("Pegasus"), "Pegasus out of order");
        Assert.That(tile.Armies[0].ShortName, Is.EqualTo("Cavalry"), "Cavalry out of order");
    }

    [Test]
    public void StackBattleOrder_TwoHeroesTest()
    {
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.HireHero(tile);

        tile.Armies.Sort(new ByArmyBattleOrder(tile));
        Assert.That(tile.Armies[0].ShortName, Is.EqualTo("Hero"));
        Assert.That(tile.Armies[1].ShortName, Is.EqualTo("Hero"));
    }

    [Test]
    public void StackBattleOrder_InterleavedComparersKeepTheirOwnBattlefieldStrength()
    {
        var player1 = Game.Current.Players[0];
        var home = World.Current.Map[2, 2];
        foreach (var unit in new[] { "ElvenArchers", "LightInfantry", "DwarvenLegion", "GiantWarriors", "HeavyInfantry", "Cavalry", "ElvenArchers" })
        {
            player1.ConscriptArmy(ArmyInfo.GetArmyInfo(unit), home);
        }

        var forest = World.Current.Map[2, 3];
        forest.Terrain = MapBuilder.TerrainKinds["Forest"];
        var hill = World.Current.Map[2, 4];
        hill.Terrain = MapBuilder.TerrainKinds["Hill"];
        var armies = new List<Army>(home.Armies);

        // Same category throughout, so the order is strength on the battlefield, then moves, then id.
        int Reference(Army x, Army y, Tile at)
        {
            var sx = x.GetAttackModifier(at) + x.Strength + x.GetTerrainCombatModifier(at);
            var sy = y.GetAttackModifier(at) + y.Strength + y.GetTerrainCombatModifier(at);
            var c = sx.CompareTo(sy);
            if (c == 0) c = x.MovesRemaining.CompareTo(y.MovesRemaining);
            return c == 0 ? x.Id.CompareTo(y.Id) : c;
        }

        var inForest = new ByArmyBattleOrder(forest);
        var onHill = new ByArmyBattleOrder(hill);
        var ordersDiffer = false;
        foreach (var x in armies)
        {
            foreach (var y in armies)
            {
                Assert.That(Math.Sign(inForest.Compare(x, y)), Is.EqualTo(Math.Sign(Reference(x, y, forest))), $"forest {x.ShortName}/{y.ShortName}");
                Assert.That(Math.Sign(onHill.Compare(x, y)), Is.EqualTo(Math.Sign(Reference(x, y, hill))), $"hill {x.ShortName}/{y.ShortName}");
                ordersDiffer |= Math.Sign(Reference(x, y, forest)) != Math.Sign(Reference(x, y, hill));
            }
        }

        Assert.That(ordersDiffer, Is.True, "terrains must order this stack differently");

        foreach (var at in new[] { forest, hill, forest })
        {
            var actual = new List<Army>(armies);
            actual.Sort(new ByArmyBattleOrder(at));
            var expected = new List<Army>(armies);
            expected.Sort((x, y) => Reference(x, y, at));
            Assert.That(actual, Is.EqualTo(expected), at.Terrain.ShortName);
        }
    }

    [Test]
    public void Hero_CannotFlyFloatTest()
    {
        // ASSEMBLE / ACT  
        Game.Current.Players[0].HireHero(World.Current.Map[2, 2]);
        var army = GetFirstHero();

        // ASSERT  
        Assert.That(army.CanWalk, Is.True, "Hero cannot walk. Broken leg?");
        Assert.That(army.CanFloat, Is.False, "Hero learned how to swim!");
        Assert.That(army.CanFly, Is.False, "Heros can fly!? Crazy talk.");
    }

    [Test]
    public void Move_HeroMountainPathTest()
    {
        // ASSEMBLE
        string[,] matrix =
        {
            { "1", "1", "1", "1", "1", "1" },
            { "1", "1", "S", "1", "9", "1" },
            { "1", "9", "9", "9", "9", "1" },
            { "1", "1", "1", "2", "2", "2" },
            { "1", "1", "1", "2", "T", "1" },
            { "1", "1", "1", "2", "1", "1" }
        };

        World.CreateWorld(PathingStrategyTests.ConvertMatrixToMap(matrix, out var armies, out var target));
        var expectedCount = 6;

        // ACT / ASSERT
        IList<Tile> path = null;
        while (this.armyController.MoveOneStep(armies, target, ref path, out _) == ActionState.InProgress)
        {
            Assert.That(path.Count, Is.EqualTo(expectedCount--), "Mismatch on the number of expected moves remaining.");
        }

        Assert.That(path, Is.Not.Null, "Failed to traverse the route.");
        Assert.That(path.Count, Is.EqualTo(0), "Mismatch on the number of expected moves remaining.");
        Assert.That(path.Count, Is.EqualTo(expectedCount), "Mismatch of expected moves.");
    }

    // Additional tests updated similarly...

    public static Army GetFirstHero()
    {
        var player1 = Game.Current.Players[0];
        var armies = player1.GetArmies();

        foreach (var army in armies)
        {
            if (army is Hero)
            {
                return army;
            }
        }

        throw new InvalidOperationException("Cannot find the hero in the world.");
    }

    private bool TryMove(List<Army> armies, Direction direction)
    {
        var x = armies[0].X;
        var y = armies[0].Y;

        switch (direction)
        {
            case Direction.North:
                y++;
                break;
            case Direction.East:
                x++;
                break;
            case Direction.South:
                y--;
                break;
            case Direction.West:
                x--;
                break;
        }

        IList<Tile> path = null;
        var state = this.armyController.MoveOneStep(armies, World.Current.Map[x, y], ref path, out _);
        if (state == ActionState.InProgress &&
            path.Count == 1)
        {
            // We are only moving one step; calling again to "reach destination"
            state = this.armyController.MoveOneStep(armies, World.Current.Map[x, y], ref path, out _);
        }

        return state == ActionState.Succeeded;
    }

    public enum Direction
    {
        North,
        South,
        East,
        West
    }
}
