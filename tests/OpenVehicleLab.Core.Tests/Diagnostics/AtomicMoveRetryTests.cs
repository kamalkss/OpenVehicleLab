using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Review finding R-002: a transient external handle on the target must not fail an atomic update.</summary>
[TestFixture]
[Platform("Win")]
public sealed class AtomicMoveRetryTests
{
    private static readonly int[] OneTwo = [1, 2];
    private static readonly int[] JustOne = [1];

    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ovl-r002-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, recursive: true);

    [Test]
    public void UpdateSucceedsAfterExternalHandleIsReleased()
    {
        var file = new AtomicLockedJsonFile(Path.Combine(_dir, "t.json"));
        file.Update<int[]>(() => [1], static v => (v, true));

        // An external actor (e.g. a scanner) holds the target open without delete-sharing for ~150 ms.
        FileStream? held = null;
        file.WriteStageHook = (stage, _) =>
        {
            if (stage == AtomicLockedJsonFile.StageBeforeMove && held is null)
            {
                held = new FileStream(file.TargetPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                Task.Delay(150).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
            }
        };

        file.Update<int[]>(() => [1], static v => ([.. v, 2], true));
        file.WriteStageHook = null;

        Assert.That(file.Read<int[]>(() => []), Is.EqualTo(OneTwo));
        Assert.That(Directory.GetFiles(_dir, "*.tmp*"), Is.Empty);
    }

    [Test]
    public void PermanentlyHeldTargetFailsTypedAndLeavesNoTempAndKeepsOldContent()
    {
        var file = new AtomicLockedJsonFile(Path.Combine(_dir, "t.json"));
        file.Update<int[]>(() => [1], static v => (v, true));

        using var held = new FileStream(file.TargetPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Throws<LocalContextStorageException>(() => file.Update<int[]>(() => [1], static v => ([.. v, 2], true)));
        held.Dispose();

        Assert.That(file.Read<int[]>(() => []), Is.EqualTo(JustOne));
        Assert.That(Directory.GetFiles(_dir, "*.tmp*"), Is.Empty);
    }
}
