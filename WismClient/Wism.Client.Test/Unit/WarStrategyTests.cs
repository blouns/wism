using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.Core.Armies.WarStrategies;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

namespace Wism.Client.Test.Unit;

[TestFixture]
public class WarStrategyTests
{
    [OneTimeSetUp]
    public void OneTimeSetup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
    }

    [SetUp]
    public void SetupWorldWithTwoPlayers()
    {
        Game.CreateDefaultGame();
        var orcs = CreatePlayer("Orcs of Kor");
        var elves = CreatePlayer("Elvallie");

        Game.Current.Random = new Random(1990);
        Game.Current.Players.Clear();
        Game.Current.Players.Add(orcs);
        Game.Current.Players.Add(elves);

        orcs.HireHero(World.Current.Map[1, 1]);
        orcs.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[1, 2]);

        elves.HireHero(World.Current.Map[3, 1]);
        elves.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[3, 2]);
    }

    [Test]
    public void AttackTest()
    {
        var attackers = Game.Current.Players[0].GetArmies();
        var tile = World.Current.Map[3, 2];

        IWarStrategy war = new DefaultWarStrategy();
        Assert.That(war.Attack(attackers, tile), Is.True);
    }

    [Test]
    public void AttackOnceWinTest()
    {
        World.CreateDefaultWorld();
        Game.Current.Random = new Random(1990);
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);

        var player2 = Game.Current.Players[1];
        tile = World.Current.Map[3, 2];
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        var attackers = Game.Current.Players[0].GetArmies();
        IWarStrategy war = new DefaultWarStrategy();
        Assert.That(war.AttackOnce(attackers, tile), Is.True);
    }

    [Test]
    public void AttackOnceLoseTest()
    {
        World.CreateDefaultWorld();
        Game.Current.Random = new Random(1990);
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        var player2 = Game.Current.Players[1];
        tile = World.Current.Map[3, 2];
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);

        var attackers = Game.Current.Players[0].GetArmies();
        IWarStrategy war = new DefaultWarStrategy();
        Assert.That(war.AttackOnce(attackers, tile), Is.False);
    }

    [Test]
    public void AttackOnce_NoHitRandomTerminatesBattleRound()
    {
        World.CreateDefaultWorld();
        Game.Current.Random = new AlwaysLowRandom();
        var player1 = Game.Current.Players[0];
        var attackerTile = World.Current.Map[2, 2];
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), attackerTile);

        var player2 = Game.Current.Players[1];
        var defenderTile = World.Current.Map[3, 2];
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), defenderTile);

        var attackers = player1.GetArmies();
        IWarStrategy war = new DefaultWarStrategy();

        war.AttackOnce(attackers, defenderTile);

        Assert.That(attackers.Count == 0 || defenderTile.Armies == null || defenderTile.Armies.Count == 0, Is.True);
    }

    [Test]
    public void AttackOnce_NegativeHitPointArmyTerminatesBattleRound()
    {
        World.CreateDefaultWorld();
        Game.Current.Random = new AlwaysLowRandom();
        var player1 = Game.Current.Players[0];
        var attackerTile = World.Current.Map[2, 2];
        var attacker = player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), attackerTile);
        attacker.HitPoints = -1;

        var player2 = Game.Current.Players[1];
        var defenderTile = World.Current.Map[3, 2];
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), defenderTile);

        var attackers = new System.Collections.Generic.List<Wism.Client.MapObjects.Army> { attacker };
        IWarStrategy war = new DefaultWarStrategy();

        var won = war.AttackOnce(attackers, defenderTile);

        Assert.That(won, Is.False);
        Assert.That(attackers, Is.Empty);
        Assert.That(defenderTile.Armies, Has.Count.EqualTo(1));
    }

    [Test]
    public void MusterArmy_DeadStaleArmiesArePruned()
    {
        World.CreateDefaultWorld();
        var player2 = Game.Current.Players[1];
        var staleTile = World.Current.Map[1, 1];
        var defenderTile = World.Current.Map[3, 2];
        var stale = player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), defenderTile);
        var alive = player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), defenderTile);
        stale.IsDead = true;
        stale.Tile = staleTile;

        var defenders = defenderTile.MusterArmy();

        Assert.That(defenders, Does.Not.Contain(stale));
        Assert.That(defenders, Does.Contain(alive));
        Assert.That(defenderTile.Armies, Does.Not.Contain(stale));
    }

    [Test]
    public void MusterArmy_IgnoresUnselectedVisitingArmiesAcrossCityFootprint()
    {
        Game.CreateDefaultGame();
        var player = Game.Current.Players[0];
        var enemy = Game.Current.Players[1];
        var cityTile = World.Current.Map[2, 2];
        var otherCityTile = World.Current.Map[3, 2];

        MapBuilder.AddCity(World.Current, 2, 2, "Marthos", player.Clan.ShortName);
        var defender = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[4, 2]);
        defender.Tile.RemoveArmies(new System.Collections.Generic.List<Wism.Client.MapObjects.Army> { defender });
        otherCityTile.AddVisitingArmies(new System.Collections.Generic.List<Wism.Client.MapObjects.Army> { defender });

        var defenders = cityTile.MusterArmy();

        Assert.That(defenders, Does.Not.Contain(defender));
        Assert.That(defenders, Is.Empty);
    }

    [Test]
    public void EnemyOwnedCityWithOnlyFriendlyGarrison_IsNotAttackable()
    {
        Game.CreateDefaultGame();
        var attacker = Game.Current.Players[0];
        var enemy = Game.Current.Players[1];
        var attackerTile = World.Current.Map[1, 1];
        var cityTile = World.Current.Map[2, 2];
        var friendlyCityTile = World.Current.Map[3, 2];
        var attackers = new System.Collections.Generic.List<Wism.Client.MapObjects.Army>
        {
            attacker.HireHero(attackerTile)
        };

        MapBuilder.AddCity(World.Current, 2, 2, "BanesCitadel", enemy.Clan.ShortName);
        var friendly = attacker.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[1, 2]);
        friendly.Tile.RemoveArmies(new System.Collections.Generic.List<Wism.Client.MapObjects.Army> { friendly });
        friendlyCityTile.AddArmy(friendly);

        Assert.That(cityTile.City.Clan, Is.EqualTo(enemy.Clan));
        Assert.That(cityTile.MusterArmy(), Has.Count.EqualTo(1));
        Assert.That(cityTile.MusterArmy()[0].Clan, Is.EqualTo(attacker.Clan));
        Assert.That(cityTile.CanAttackHere(attackers), Is.False);
    }

    [Test]
    public void AttackCityWithMixedGarrison_OnlyEnemyArmiesDefend()
    {
        Game.CreateDefaultGame();
        Game.Current.Random = new Random(1990);
        var attacker = Game.Current.Players[0];
        var enemy = Game.Current.Players[1];
        var attackerTile = World.Current.Map[1, 1];
        var cityTile = World.Current.Map[2, 2];
        var friendlyCityTile = World.Current.Map[3, 2];
        var enemyCityTile = World.Current.Map[2, 1];
        var attackers = new System.Collections.Generic.List<Wism.Client.MapObjects.Army>
        {
            attacker.HireHero(attackerTile),
            attacker.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), attackerTile),
            attacker.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), attackerTile),
            attacker.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), attackerTile)
        };
        MapBuilder.AddCity(World.Current, 2, 2, "BanesCitadel", enemy.Clan.ShortName);
        cityTile.City.Defense = 0;
        var defender = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), enemyCityTile);
        defender.Strength = 1;
        var friendlyGarrison = attacker.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[1, 2]);
        friendlyGarrison.Tile.RemoveArmies(new System.Collections.Generic.List<Wism.Client.MapObjects.Army> { friendlyGarrison });
        friendlyCityTile.AddArmy(friendlyGarrison);

        IWarStrategy war = new DefaultWarStrategy();
        var won = war.Attack(attackers, cityTile);

        Assert.That(won, Is.True);
        Assert.That(friendlyGarrison.IsDead, Is.False);
        Assert.That(friendlyGarrison.Tile, Is.EqualTo(friendlyCityTile));
        Assert.That(enemy.GetArmies(), Is.Empty);
    }

    [TestCase(null, 5, 5, 5)]
    [TestCase("other", 5, 5, 5)]
    [TestCase("warlords-classic", 0, 0, 0)]
    [TestCase("warlords-classic", 1, 0, 0)]
    [TestCase("warlords-classic", 2, 1, 1)]
    [TestCase("warlords-classic", 3, 1, 2)]
    [TestCase("warlords-classic", 4, 1, 3)]
    [TestCase("warlords-classic", 5, 1, 4)]
    [TestCase("warlords-classic", 6, 1, 5)]
    [TestCase("warlords-classic", 7, 2, 6)]
    [TestCase("warlords-classic", 8, 2, 7)]
    [TestCase("warlords-classic", 9, 3, 8)]
    public void FortificationTier_DeterminesCombatBonusAndCaptureDamage(string root, int tier, int bonus, int remaining)
    {
        Game.CreateDefaultGame();
        Game.Current.ModKitSelection = new Wism.Client.Data.Entities.ModKitSelectionEntity { ModRootId = root };
        var owner = Game.Current.Players[1];
        MapBuilder.AddCity(World.Current, 2, 2, "BanesCitadel", owner.Clan.ShortName);
        var city = World.Current.Map[2, 2].City;
        city.Defense = tier;
        Assert.That(city.CombatDefenseBonus, Is.EqualTo(bonus));
        city.CaptureAfterBattle(Game.Current.Players[0]);
        Assert.That(city.Defense, Is.EqualTo(remaining));
        city.CaptureAfterBattle(Game.Current.Players[0]);
        Assert.That(city.Defense, Is.EqualTo(remaining));
    }

    [Test]
    public void ImportedTreasury_CapsGrossBeforeUpkeep()
    {
        Game.CreateDefaultGame();
        Game.Current.ModKitSelection = new Wism.Client.Data.Entities.ModKitSelectionEntity { ModRootId = "warlords-classic" };
        var player = Game.Current.GetCurrentPlayer();
        MapBuilder.AddCity(World.Current, 2, 2, "Marthos", player.Clan.ShortName);
        player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[1, 1]).Upkeep = 4;
        player.Gold = 30000;
        int upkeep = player.GetUpkeep();
        Assert.That(upkeep, Is.Positive);
        player.StartTurn();
        Assert.That(player.Gold, Is.EqualTo(30000 - upkeep));
    }

    [Test]
    public void NeutralCityGarrison_DoesNotReceiveCityDefenseBonusTwice()
    {
        Game.CreateDefaultGame();
        var attacker = Game.Current.Players[0];
        var attackerTile = World.Current.Map[1, 1];
        var cityTile = World.Current.Map[2, 2];
        MapBuilder.AddCity(World.Current, 2, 2, "Marthos");
        cityTile.City.Defense = 3;

        var neutralGarrison = cityTile.MusterArmy().Single();
        neutralGarrison.Strength = 3;
        neutralGarrison.Reset();

        var attackingArmy = attacker.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), attackerTile);
        Game.Current.Random = new RepeatingRandom(4, 2);

        IWarStrategy war = new DefaultWarStrategy();
        var won = war.AttackOnce(new List<Army> { attackingArmy }, cityTile);

        Assert.That(won, Is.True);
        Assert.That(neutralGarrison.IsDead, Is.True);
        Assert.That(cityTile.MusterArmy(), Is.Empty);
    }

    [Test]
    public void NeutralCity_TwoLightInfantryOftenCaptureDefenseThree()
    {
        const int trials = 100;
        var wins = 0;
        IWarStrategy war = new DefaultWarStrategy();

        for (var i = 0; i < trials; i++)
        {
            Game.CreateDefaultGame();
            Game.Current.Random = new Random(i * 37 + 11);

            var attacker = Game.Current.Players[0];
            var attackerTile = World.Current.Map[1, 1];
            var cityTile = World.Current.Map[2, 2];
            MapBuilder.AddCity(World.Current, 2, 2, "Marthos");
            cityTile.City.Defense = 3;

            var neutralGarrison = cityTile.MusterArmy().Single();
            neutralGarrison.Strength = 3;
            neutralGarrison.Reset();

            var attackers = new List<Army>
            {
                attacker.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), attackerTile),
                attacker.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), attackerTile)
            };

            if (war.Attack(attackers, cityTile))
            {
                wins++;
            }
        }

        Assert.That(wins, Is.GreaterThan(40),
            "Two basic armies should win enough neutral-city attacks for early conquest to be viable.");
        Assert.That(wins, Is.LessThan(trials),
            "Neutral cities should still create some combat risk.");
    }

    private sealed class AlwaysLowRandom : Random
    {
        public override int Next(int minValue, int maxValue)
        {
            return minValue;
        }
    }

    private sealed class RepeatingRandom : Random
    {
        private readonly int[] values;
        private int index;

        public RepeatingRandom(params int[] values)
        {
            this.values = values;
        }

        public override int Next(int minValue, int maxValue)
        {
            var value = this.values[this.index++ % this.values.Length];
            return value >= minValue && value < maxValue ? value : minValue;
        }
    }

    [Test]
    public void AttackUntilWinTest()
    {
        World.CreateDefaultWorld();
        Game.Current.Random = new Random(1990);
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);

        var player2 = Game.Current.Players[1];
        tile = World.Current.Map[3, 2];
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        var attackers = Game.Current.Players[0].GetArmies();
        IWarStrategy war = new DefaultWarStrategy();

        while (attackers.Count > 0 && tile.MusterArmy().Count > 0)
        {
            var won = war.AttackOnce(attackers, tile);
        }

        Assert.That(attackers.Count > 0, Is.True, "Defender was not supposed to win.");
    }

    [Test]
    public void AttackUntilLoseTest()
    {
        Game.CreateDefaultGame();
        Game.Current.Random = new Random(1990);
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        var player2 = Game.Current.Players[1];
        tile = World.Current.Map[3, 2];
        player2.HireHero(tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), tile);

        var attackers = player1.GetArmies();
        IWarStrategy war = new DefaultWarStrategy();

        while (attackers.Count > 0 && tile.MusterArmy().Count > 0)
        {
            var won = war.AttackOnce(attackers, tile);
        }

        Assert.That(attackers.Count == 0, Is.True, "Attacker was not supposed to win.");
    }

    private static Player CreatePlayer(string clanName)
    {
        var clanKinds = ModFactory.LoadClans(ModFactory.ModPath);
        foreach (var clan in clanKinds)
        {
            if (clan.DisplayName == clanName)
            {
                return Player.Create(clan);
            }
        }

        throw new ArgumentException("Clan name not found.");
    }
}
