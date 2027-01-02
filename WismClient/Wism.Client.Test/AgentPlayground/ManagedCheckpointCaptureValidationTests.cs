using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using NUnit.Framework;
using Wism.Agent.Playground;

namespace Wism.Client.Test.AgentPlayground;

public class ManagedCheckpointCaptureValidationTests
{
    [TestCase("{\"Kind\":\"scope\",\"Name\":\"pathfinding\",\"Decision\":1}", null)]
    [TestCase("{}", "invalid-sample-row")]
    [TestCase("{\"Kind\":\"scope\",\"Name\":\" \",\"Decision\":1}", "invalid-sample-row")]
    [TestCase("{\"Kind\":\"scope\",\"Name\":\"logging\",\"Decision\":\"1\"}", "invalid-sample-row")]
    [TestCase("{\"Kind\":\"frame\",\"Name\":null,\"Decision\":1}", "invalid-sample-row")]
    [TestCase("{\"Kind\":\"scope\",\"Name\":\"logging\",\"Decision\":2}", "unexpected-decision-id")]
    [TestCase("{\"Kind\":\"scope\",\"Name\":\"ai-plan-total\",\"Decision\":2}", "unexpected-decision-id")]
    public void CheckpointCapture_ValidatesEveryRowEvenWhenBothRequiredScopesArePresent(string extra, string failure)
    {
        var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "managed-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var payload = Encoding.UTF8.GetBytes(
                "{\"Kind\":\"scope\",\"Name\":\"ai-plan-total\",\"Decision\":1}\n" +
                extra + "\n" +
                "{\"Kind\":\"scope\",\"Name\":\"ai-decision\",\"Decision\":1}\n");
            File.WriteAllBytes(Path.Combine(directory, "samples.jsonl"), payload);
            File.WriteAllText(Path.Combine(directory, "receipt.json"),
                JsonConvert.SerializeObject(new { Status = "closed", Dropped = 0, Written = 3, Bytes = payload.Length }));

            var capture = PlaygroundScenarioRunner.ReadCheckpointCapture(directory);
            Assert.That(capture.Healthy, Is.EqualTo(failure is null));
            Assert.That(capture.Failure, Is.EqualTo(failure));
            if (failure is null)
            {
                Assert.That(capture.Rows, Is.EqualTo(3));
                Assert.That(capture.Bytes, Is.EqualTo(payload.Length));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
