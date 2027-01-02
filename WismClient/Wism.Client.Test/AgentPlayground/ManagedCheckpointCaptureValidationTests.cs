using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using NUnit.Framework;
using Wism.Agent.Playground;
using Wism.Client.Diagnostics;

namespace Wism.Client.Test.AgentPlayground;

public class ManagedCheckpointCaptureValidationTests
{
    [TestCase("Status", true)]
    [TestCase("Status", false)]
    [TestCase("Dropped", true)]
    [TestCase("Dropped", false)]
    [TestCase("Kind", true)]
    [TestCase("Kind", false)]
    [TestCase("Name", true)]
    [TestCase("Name", false)]
    [TestCase("Decision", true)]
    [TestCase("Decision", false)]
    public void CheckpointCapture_RejectsDuplicatePropertiesRegardlessOfOrder(string key, bool invalidFirst)
    {
        var directory = NewCaptureDirectory();
        Directory.CreateDirectory(directory);
        try
        {
            const string plan = "{\"Kind\":\"scope\",\"Name\":\"ai-plan-total\",\"Decision\":1}";
            const string decision = "{\"Kind\":\"scope\",\"Name\":\"ai-decision\",\"Decision\":1}";
            var (valid, invalid) = key switch
            {
                "Status" => ("\"Status\":\"closed\"", "\"Status\":\"disk-floor\""),
                "Dropped" => ("\"Dropped\":0", "\"Dropped\":1"),
                "Kind" => ("\"Kind\":\"scope\"", "\"Kind\":\"frame\""),
                "Name" => ("\"Name\":\"ai-decision\"", "\"Name\":\" \""),
                "Decision" => ("\"Decision\":1", "\"Decision\":2"),
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
            var duplicate = invalidFirst ? $"{invalid},{valid}" : $"{valid},{invalid}";
            var receiptHasDuplicate = key == "Status" || key == "Dropped";
            var row = receiptHasDuplicate ? decision : decision.Replace(valid, duplicate);
            var payload = Encoding.UTF8.GetBytes(plan + "\n" + row + "\n");
            var receipt = JsonConvert.SerializeObject(new { Status = "closed", Dropped = 0, Written = 2, Bytes = payload.Length });
            if (receiptHasDuplicate)
                receipt = receipt.Replace(valid, duplicate);

            File.WriteAllBytes(Path.Combine(directory, "samples.jsonl"), payload);
            File.WriteAllText(Path.Combine(directory, "receipt.json"), receipt);
            var capture = PlaygroundScenarioRunner.ReadCheckpointCapture(directory);
            Assert.That(capture.Healthy, Is.False);
            Assert.That(capture.Failure, Is.EqualTo("invalid-capture-json"));
        }
        finally
        {
            CleanCapture(directory);
        }
    }

    [Test]
    public void CheckpointCapture_AcceptsActualRecorderOutput()
    {
        var directory = NewCaptureDirectory();
        try
        {
            using (var recorder = new LocalPerformanceRecorder(directory, capacity: 4, diskFloor: 0))
            {
                recorder.Record(new PerformanceSample { Kind = "scope", Name = "ai-plan-total", Decision = 1 });
                recorder.Record(new PerformanceSample { Kind = "scope", Name = "ai-decision", Decision = 1 });
            }

            var capture = PlaygroundScenarioRunner.ReadCheckpointCapture(directory);
            Assert.That(capture.Healthy, Is.True, capture.Failure);
            Assert.That(capture.Failure, Is.Null);
            Assert.That(capture.Rows, Is.EqualTo(2));
            Assert.That(capture.Bytes, Is.EqualTo(new FileInfo(Path.Combine(directory, "samples.jsonl")).Length));
        }
        finally
        {
            CleanCapture(directory);
        }
    }

    private static string NewCaptureDirectory() =>
        Path.Combine(TestContext.CurrentContext.WorkDirectory, "managed-capture-" + Guid.NewGuid().ToString("N"));

    private static void CleanCapture(string directory)
    {
        if (!Directory.Exists(directory)) return;
        File.Delete(Path.Combine(directory, "receipt.json"));
        File.Delete(Path.Combine(directory, "samples.jsonl"));
        Directory.Delete(directory);
    }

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
