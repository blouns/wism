using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

public sealed class NativeWindowCaptureTests
{
    [TestCase("healthy", null)]
    [TestCase("healthy-stepped", null)]
    [TestCase("cutoff", null)]
    [TestCase("cancelled-at-cutoff", null)]
    [TestCase("dropped", "dropped-samples")]
    [TestCase("stopped", "recorder-stop:disk-floor")]
    [TestCase("missing", "missing-capture-file:receipt.json")]
    [TestCase("truncated", "byte-count-mismatch")]
    [TestCase("wrong-rows", "row-count-mismatch")]
    [TestCase("duplicate", "orphan-or-duplicate-decision-end")]
    [TestCase("orphan", "orphan-or-duplicate-decision-end")]
    [TestCase("missing-before-next", "missing-completion-before-next-start")]
    [TestCase("missing-after-publish", "missing-completion-after-publish")]
    [TestCase("missing-after-synchronous-scope", "missing-completion-after-publish")]
    [TestCase("wrong-queued-count", "queued-count-mismatch")]
    [TestCase("zero-command-work", "no-completed-command-work-in-window")]
    [TestCase("startup-only", "no-completed-command-work-in-window")]
    public void QualifiesOnlyCompleteNativeDecisionEvidence(string fixture, string failure)
    {
        var output = Path.Combine(TestContext.CurrentContext.WorkDirectory, "native-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        try
        {
            var rows = new List<JObject> {
                Row("decision-start", 1), Row("queued", 1),
                Row("decision-end", 1, timestamp: 150, count: 1), Row("paths", 1)
            };
            switch (fixture)
            {
                case "healthy-stepped":
                    rows.Insert(1, Row("decision-active", 1));
                    break;
                case "cutoff":
                case "cancelled-at-cutoff":
                    rows.Add(Row("decision-start", 2));
                    rows.Add(Row("scope", 2));
                    if (fixture == "cancelled-at-cutoff") rows.Add(Row("decision-cancelled", 2));
                    break;
                case "duplicate":
                    rows.Add(Row("decision-end", 1, timestamp: 160, count: 0));
                    break;
                case "orphan":
                    rows.Add(Row("decision-end", 2, timestamp: 160, count: 0));
                    break;
                case "missing-before-next":
                    rows.Add(Row("decision-start", 2));
                    rows.Add(Row("decision-start", 3));
                    break;
                case "missing-after-publish":
                    rows.Add(Row("decision-start", 2));
                    rows.Add(Row("decision-active", 2));
                    break;
                case "missing-after-synchronous-scope":
                    rows.Add(Row("decision-start", 2));
                    var scope = Row("scope", 2);
                    scope["Name"] = "ai-decision";
                    rows.Add(scope);
                    break;
                case "wrong-queued-count":
                    rows[2]["Count"] = 2;
                    break;
                case "zero-command-work":
                    rows[2]["Count"] = 0;
                    rows.RemoveAt(1);
                    break;
                case "startup-only":
                    rows[2]["Timestamp"] = 99;
                    break;
            }

            var samples = Path.Combine(output, "samples.jsonl");
            File.WriteAllText(samples, string.Concat(rows.Select(row => row.ToString(Formatting.None) + "\n")));
            if (fixture != "missing")
            {
                var receipt = new JObject {
                    ["Status"] = fixture == "stopped" ? "disk-floor" : "closed",
                    ["Dropped"] = fixture == "dropped" ? 1 : 0,
                    ["Written"] = rows.Count + (fixture == "wrong-rows" ? 1 : 0),
                    ["Bytes"] = new FileInfo(samples).Length
                };
                File.WriteAllText(Path.Combine(output, "receipt.json"), receipt.ToString());
            }
            if (fixture == "truncated")
            {
                using var stream = File.OpenWrite(samples);
                stream.SetLength(stream.Length - 1);
            }

            var result = GameSetupPointerMatrixTests.ReadNativeWindowCapture(output, started: 100, cutoff: 200);
            Assert.That((string)result["Failure"], Is.EqualTo(failure), result.ToString());
            if (failure == null)
            {
                Assert.That((long)result["CompletedDecisions"], Is.EqualTo(1));
                Assert.That((long)result["CompletedWithCommands"], Is.EqualTo(1));
                Assert.That((long?)result["PartialFinalDecision"], Is.EqualTo(fixture == "cutoff" ? (long?)2 : null));
            }
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    private static JObject Row(string kind, long id, long timestamp = 0, long count = 0) =>
        new JObject { ["Kind"] = kind, ["Decision"] = id, ["Timestamp"] = timestamp, ["Count"] = count };
}
