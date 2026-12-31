using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using Wism.Client.Core.Armies;
using NUnit.Framework;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands.Armies;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI
{
    [TestFixture]
    public class FortifiedSiegeTests
    {
        [TestCase(2, false, true, true)]
        [TestCase(3, false, true, false)]
        [TestCase(1, false, false, false)]
        [TestCase(2, true, true, true)]
        [TestCase(3, true, true, false)]
        [TestCase(0, false, true, false)]
        public void SoloSortieWaitsOnlyForImminentPaidSupport(int turns, bool inbound, bool guarded, bool wait)
        {
            var provider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(provider, TestUtilities.DefaultTestWorld);
            var us = Game.Current.Players[0];
            var them = Game.Current.Players[1];
            var origin = us.Capitol;
            var target = them.Capitol;
            target.Defense = 5;
            if (guarded)
                them.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), target.Tile).Strength = 5;
            var cavalry = ArmyInfo.GetArmyInfo("Cavalry");
            var attacker = us.ConscriptArmy(cavalry, origin.Tile);
            attacker.Strength = 6;
            TestUtilities.StartTurn(provider);
            var recruit = new ArmyInTraining { ArmyInfo = cavalry, TurnsToProduce = turns };
            if (inbound)
            {
                var source = World.Current.Map[5, 7].City;
                foreach (var guard in source.MusterArmies()) guard.Kill();
                us.ClaimCity(source);
                recruit.DestinationCity = origin;
                recruit.TurnsToDeliver = turns;
                source.Barracks.ArmiesToDeliver = new Queue<ArmyInTraining>(new[] { recruit });
            }
            else origin.Barracks.ArmyInTraining = turns == 0 ? null : recruit;
            var decision = typeof(CaptureModule).GetMethod("ShouldAssemble", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(decision.Invoke(null, new object[] { new List<Army> { attacker }, target }), Is.EqualTo(wait));
        }

        [TestCase(5, 4, 3, 1, true)]
        [TestCase(0, 4, 3, 1, false)]
        [TestCase(5, 5, 5, 1, false)]
        [TestCase(5, 4, 6, 1, true)]
        [TestCase(5, 4, 3, 2, false)]
        public void SoloSiegeWeighsCityProtectionWithoutDivertingFormations(
            int nearDefense, int farDefense, int farGuard, int count, bool divert)
        {
            var provider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(provider, TestUtilities.DefaultTestWorld);
            var us = Game.Current.Players[0];
            var them = Game.Current.Players[1];
            var map = World.Current.Map;
            var near = map[7, 4].City;
            var far = map[5, 7].City;
            foreach (var guard in far.MusterArmies()) guard.Kill();
            them.ClaimCity(far);
            near.Defense = nearDefense;
            far.Defense = farDefense;
            them.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), near.Tile).Strength = 5;
            them.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), far.Tile).Strength = farGuard;
            for (var i = 0; i < count; i++)
                us.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), map[6, 4]).Strength = 6;

            TestUtilities.StartTurn(provider);
            var module = new CaptureModule(provider.ArmyController, provider.CityController,
                TestUtilities.CreateLogFactory().CreateLogger());
            var bid = module.GenerateBids(World.Current).OfType<StrategicBid>()
                .Single(b => b.Armies.Any(a => a.Tile == map[6, 4]));
            Assert.That(bid.TargetCityShortName, Is.EqualTo((divert ? far : near).ShortName));
            var orders = module.GenerateCommands(bid.Armies, World.Current).ToList();
            Assert.That(orders, Is.Not.Empty);
            Assert.That(orders.OfType<AttackOnceCommand>().Any(), Is.EqualTo(!divert));
        }
    }
}
