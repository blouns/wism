using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Wism.Agent.Playground;

namespace Wism.Client.Test.AgentPlayground;

[TestFixture, NonParallelizable]
public class WorkerIsolationTests
{
    private static EvalBatchOptions Batch() => new(1991, 1, 1,
        Path.Combine(TestContext.CurrentContext.WorkDirectory, "isolated", Guid.NewGuid().ToString("N")),
        new[] { "standard" }, new[] { 2 }, new[] { "medium" }, null, CheckpointMode: "summary");

    [TestCase(2, false)]
    [TestCase(0, true)]
    public void RejectsUnsafeSettingsBeforeWriting(int count, bool isolated)
    {
        var batch = Batch() with { Workers = count, ProcessIsolated = isolated };
        Assert.Throws<ArgumentException>(() => new EvalBatchRunner().Run(batch));
        Assert.That(Directory.Exists(batch.OutputRoot), Is.False);
    }

    [Test]
    public void ExplicitMissingContentCannotFallBackToAnotherWorld()
    {
        var batch = Batch();
        Assert.Throws<DirectoryNotFoundException>(() =>
            new EvalBatchRunner().Run(batch with { ModRoot = Path.Combine(batch.OutputRoot, "missing") }));
        Assert.That(Directory.Exists(batch.OutputRoot), Is.False);
    }

    [Test]
    public void RepeatedSeedsOwnSeparateRootsAndChildEnvironment()
    {
        var batch = Batch();
        var first = EvalBatchRunner.CreateRunDirectory(batch);
        var second = EvalBatchRunner.CreateRunDirectory(batch);
        Assert.That(Path.IsPathFullyQualified(first), Is.True);
        Assert.That(second, Is.Not.EqualTo(first));
        var child = new ProcessStartInfo { WorkingDirectory = Path.Combine(first, "workers", "case-0001") };
        EvalBatchRunner.ConfigureWorker(child);
        foreach (var key in new[] { "HOME", "USERPROFILE", "TEMP", "TMP", "TMPDIR", "APPDATA", "LOCALAPPDATA" })
            Assert.That(child.Environment[key], Is.EqualTo(child.WorkingDirectory));
    }

    [Test]
    public void DirectCasePreservesPriorEvidence()
    {
        var root = Batch().OutputRoot;
        var folder = Directory.CreateDirectory(Path.Combine(root, "campaigns", "case-0001"));
        var proof = Path.Combine(folder.FullName, "proof");
        File.WriteAllText(proof, "original");
        void Run(string id) => new EvalBatchRunner().RunSingleCase(id, 1, 1991, "standard", 2, 1, "medium",
            root, null, "summary", "tactical");
        Assert.Throws<IOException>(() => Run("case-0001"));
        Assert.Throws<ArgumentException>(() => Run("../case-0001"));
        Assert.That(File.ReadAllText(proof), Is.EqualTo("original"));
    }

    [Test]
    public void ChildRunsFromItsOwnDirectory()
    {
        var batch = Batch();
        var run = new EvalBatchRunner().Run(batch);
        var result = run.Cases.Single();
        Assert.That(result.ParseableArtifact, Is.True, result.FailureMessage);
        Assert.That(result.CampaignDirectory, Is.EqualTo(Path.Combine(run.OutputDirectory, "campaigns", result.CaseId)));
        Assert.That(Directory.Exists(Path.Combine(run.OutputDirectory, "workers", result.CaseId)), Is.True);
    }
}
