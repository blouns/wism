using System;
using Assets.Scripts.Managers;
using NUnit.Framework;

public sealed class SafeSaveAuthorizationTests
{
    [Test]
    public void StandardSave_UnprovenContextRefusesBeforeUnityOrStorageAccess()
    {
        var policy = PersistanceManager.SaveAuthorization;
        policy.BeginContextRebuild();
        try
        {
            Assert.Throws<InvalidOperationException>(() => PersistanceManager.Save("WISM1.SAV", "Unproven", null));
        }
        finally { policy.Fault(); }
    }

    [Test]
    public void StandardSave_FaultedContextRefusesEvenAfterPreviousIdleAttestation()
    {
        var policy = PersistanceManager.SaveAuthorization;
        var epoch = policy.BeginContextRebuild();
        policy.CompleteContextRebuild(epoch);
        policy.AttestCommittedHumanIdle(epoch, "Sirians");
        policy.Fault();
        Assert.Throws<InvalidOperationException>(() => PersistanceManager.Save("WISM1.SAV", "Faulted", null));
    }

    [TestCase("WISM-Autosave.json")]
    [TestCase("WISM-Autosave.json.")]
    [TestCase("..\\WISM1.SAV")]
    [TestCase("C:\\WISM1.SAV")]
    public void StandardSave_ReservedOrExternalFilenameRefusesBeforeUnityOrStorageAccess(string filename)
    {
        var policy = PersistanceManager.SaveAuthorization;
        var epoch = policy.BeginContextRebuild();
        policy.CompleteContextRebuild(epoch);
        policy.AttestCommittedHumanIdle(epoch, "Sirians");
        try
        {
            Assert.Throws<ArgumentException>(() => PersistanceManager.Save(filename, "Invalid destination", null));
        }
        finally { policy.Fault(); }
    }
}
