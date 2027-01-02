using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using NUnit.Framework;
using Wism.Agent.Playground;
using Wism.Client.Commands.Games;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Telemetry;
using Wism.Client.Data.Entities;
using Wism.Client.Factories;
using Wism.Client.Modules;

namespace Wism.Client.Test.AgentPlayground;

[TestFixture, NonParallelizable]
public class PlaygroundJumpLoadTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void Jump_RejectsIncompatibleRosterAndAllowsValidRetry(bool withResidentGame)
    {
        var output = Path.Combine(TestContext.CurrentContext.WorkDirectory, "jump-load-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        try
        {
            var setup = new PlaygroundScenarioRunner(suppressConsoleLogs: true);
            Assert.That(setup.WorldSample("TestWorld").Status, Is.EqualTo("Passed"));
            var first = Game.Current.Snapshot();
            var alternate = Game.Current.Snapshot();
            alternate.Players[alternate.CurrentPlayerIndex].Gold += 17;
            var refused = Game.Current.Snapshot();
            refused.Players = Array.Empty<PlayerEntity>();
            string WriteCheckpoint(string name, GameEntity snapshot)
            {
                var path = Path.Combine(output, name);
                File.WriteAllText(path, JsonConvert.SerializeObject(snapshot));
                return path;
            }
            var firstPath = WriteCheckpoint("first.json", first);
            var alternatePath = WriteCheckpoint("alternate.json", alternate);
            var refusedPath = WriteCheckpoint("refused.json", refused);

            var runner = new PlaygroundScenarioRunner(suppressConsoleLogs: true);
            if (withResidentGame)
                Assert.That(runner.Jump(firstPath).Status, Is.EqualTo("Passed"));
            else
            {
                Assert.That(setup.Jump(firstPath).Status, Is.EqualTo("Passed"));
                Game.Unload();
            }

            var resident = withResidentGame ? Game.Current : null;
            var hash = resident == null ? null : GameStateFingerprint.Capture(resident).Hash;
            var world = World.Current;
            var allocator = ArmyFactory.LastId;
            var previousKinds = MapBuilder.ArmyKinds.ToArray();
            var previousPacks = ModFactory.ActiveFeaturePackIds;
            var modRoot = ModFactory.ModPath;
            var catalog = ModFactory.WorldPath;
            var controllers = (ControllerProvider)typeof(PlaygroundScenarioRunner)
                .GetField("controllers", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(runner)!;
            var commandId = withResidentGame ? controllers.CommandController.GetLastCommand().Id : 0;

            var error = Assert.Throws<InvalidDataException>(() => runner.Jump(refusedPath))!;
            Assert.That(error.Message, Does.Contain("Checkpoint load was rejected (Failed)").And.Not.Contain(refusedPath));
            var rejected = (LoadGameCommand)controllers.CommandController.GetLastCommand();
            Assert.That(rejected.Result, Is.EqualTo(ActionState.Failed));
            Assert.That(rejected.Id, Is.EqualTo(commandId + 1), "A refused load still consumes its usual command ID.");
            Assert.That(Game.IsInitialized(), Is.EqualTo(withResidentGame));
            Assert.That(World.Current, Is.SameAs(world));
            Assert.That(ArmyFactory.LastId, Is.EqualTo(allocator));
            Assert.That(ModFactory.ActiveFeaturePackIds, Is.SameAs(previousPacks));
            foreach (var kind in previousKinds)
                Assert.That(MapBuilder.ArmyKinds[kind.Key], Is.SameAs(kind.Value));
            Assert.That(ModFactory.ModPath, Is.EqualTo(modRoot));
            Assert.That(ModFactory.WorldPath, Is.EqualTo(catalog));
            if (withResidentGame)
            {
                Assert.That(Game.Current, Is.SameAs(resident));
                Assert.That(GameStateFingerprint.Capture(Game.Current).Hash, Is.EqualTo(hash));
            }

            var retry = runner.Jump(firstPath);
            Assert.That(retry.Status, Is.EqualTo("Passed"));
            Assert.That(retry.Events.Single(), Does.StartWith("Jump loaded first.json").And.Contain("command index unavailable"));
            Assert.That(controllers.CommandController.GetLastCommand().Id, Is.EqualTo(commandId + 2));
            Assert.That(ArmyFactory.LastId, Is.EqualTo(first.LastArmyId));
            if (withResidentGame)
                Assert.That(GameStateFingerprint.Capture(Game.Current).Hash, Is.EqualTo(hash));

            var next = runner.Jump(alternatePath);
            Assert.That(next.Status, Is.EqualTo("Passed"));
            Assert.That(next.Events.Single(), Does.StartWith("Jump loaded alternate.json"));
            Assert.That(Game.Current.GetCurrentPlayer().Gold, Is.EqualTo(alternate.Players[alternate.CurrentPlayerIndex].Gold));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }
}
