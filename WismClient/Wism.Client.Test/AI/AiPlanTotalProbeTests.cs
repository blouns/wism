using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.InfluenceMaps;
using Wism.Client.AI.Services;
using Wism.Client.AI.Strategic;
using Wism.Client.AI.Tactical;
using Wism.Client.Core;
using Wism.Client.Diagnostics;
using Wism.Client.MapObjects;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI
{
    [TestFixture, NonParallelizable]
    public class AiPlanTotalProbeTests
    {
        private string priorDirectory;
        private PerformanceProbe priorProbe;

        [SetUp]
        public void SetUp()
        {
            priorDirectory = Environment.CurrentDirectory;
            priorProbe = PerformanceProbe.Current;
            Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
            Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
            Game.Current.PathingStrategy = new DijkstraPathingStrategy();
        }

        [TearDown]
        public void TearDown()
        {
            PerformanceProbe.Current = priorProbe;
            Environment.CurrentDirectory = priorDirectory;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TotalScopeIncludesCleanupAndUnwindsAfterSuccessOrException(bool throwFirst)
        {
            var policy = new GarrisonPolicy();
            var controllers = TestUtilities.CreateControllerProvider();
            var capture = new CaptureModule(controllers.ArmyController, controllers.CityController, policy, null);
            var fault = new InvalidOperationException("injected-plan-fault");
            bool fail = throwFirst;
            var strategic = new CallbackStrategy(() => {
                Assert.That(Field(policy, "decisionThreats"), Is.Not.Null);
                Assert.That(Field(capture, "decisionPaths"), Is.Not.Null);
                if (fail) throw fault;
            });
            var controller = new AiController(strategic, new List<ITacticalModule> { capture },
                new List<ITurnModule>(), null, new NoOpSpatialAdvisor(), garrisonPolicy: policy);
            var samples = new List<PerformanceSample>();
            var markers = new Stack<string>();
            var events = new List<string>();
            var probe = new PerformanceProbe(sample => {
                samples.Add(sample);
                if (sample.Name != "ai-plan-total") return;
                // These reads occur inside the total's sink, not after Execute returns.
                Assert.That(Field(policy, "decisionThreats"), Is.Null);
                Assert.That(Field(policy, "decisionRoutineReserves"), Is.Null);
                Assert.That(Field(capture, "decisionPaths"), Is.Null);
                Assert.That(markers, Is.Empty);
            }, name => { markers.Push(name); events.Add("begin:" + name); },
                () => { Assert.That(markers, Is.Not.Empty); events.Add("end:" + markers.Pop()); });
            PerformanceProbe.Current = probe;

            if (throwFirst)
                Assert.That(Assert.Throws<InvalidOperationException>(() => controller.ExecuteTurnAndReturnCommands(World.Current)), Is.SameAs(fault));
            else
                Assert.That(controller.ExecuteTurnAndReturnCommands(World.Current), Is.Empty);
            Assert.That(samples.Count(s => s.Name == "ai-plan-total"), Is.EqualTo(1));
            Assert.That(events.First(), Is.EqualTo("begin:ai-plan-total"));
            Assert.That(events.Last(), Is.EqualTo("end:ai-plan-total"));
            var total = samples.Single(s => s.Name == "ai-plan-total");
            Assert.That(total.DurationMs.HasValue, Is.True);
            Assert.That(total.DurationMs.Value, Is.GreaterThanOrEqualTo(0));
            Assert.That(samples.Where(s => s.Name != "ai-plan-total").All(s =>
                s.Timestamp >= total.Timestamp && s.Timestamp + s.DurationMs.Value * System.Diagnostics.Stopwatch.Frequency / 1000d
                    <= total.Timestamp + total.DurationMs.Value * System.Diagnostics.Stopwatch.Frequency / 1000d + 1), Is.True);

            fail = false;
            Assert.That(controller.ExecuteTurnAndReturnCommands(World.Current), Is.Empty);
            Assert.That(samples.Count(s => s.Name == "ai-plan-total"), Is.EqualTo(2));
            Assert.That(markers, Is.Empty);
            Assert.That(PerformanceProbe.Current, Is.SameAs(probe));
        }

        [Test]
        public void NullProbeLeavesPlanningAndCleanupUsable()
        {
            PerformanceProbe.Current = null;
            var policy = new GarrisonPolicy();
            var controller = new AiController(new CallbackStrategy(() => { }), new List<ITacticalModule>(),
                new List<ITurnModule>(), null, new NoOpSpatialAdvisor(), garrisonPolicy: policy);
            Assert.That(controller.ExecuteTurnAndReturnCommands(World.Current), Is.Empty);
            Assert.That(controller.ExecuteTurnAndReturnCommands(World.Current), Is.Empty);
            Assert.That(Field(policy, "decisionThreats"), Is.Null);
            Assert.That(PerformanceProbe.Current, Is.Null);
        }

        private static object Field(object value, string name)
        {
            var field = value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "Scope lifecycle API changed: " + name);
            return field.GetValue(value);
        }
        private sealed class CallbackStrategy : IStrategicModule
        {
            private readonly Action update;
            public CallbackStrategy(Action update) { this.update = update; }
            public void UpdateGoals(World world) => update();
            public void AllocateAssets(IEnumerable<IBid> bids) { }
        }
    }
}
