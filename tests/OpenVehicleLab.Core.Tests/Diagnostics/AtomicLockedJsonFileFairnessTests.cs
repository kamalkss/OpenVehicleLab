using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Review finding R-003: a busy caller must not starve other callers in the same process.</summary>
[TestFixture]
public sealed class AtomicLockedJsonFileFairnessTests
{
    private static readonly string[] ExpectedOrder = ["first", "waiting", "again"];

    private string _dir = null!;
    private string _path = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ovl-r003-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "t.json");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, recursive: true);

    [Test]
    [Category("Slow")]
    public void WaitingCallerGoesBeforeTheReleasingCallerComesBack()
    {
        // With the unfair lock the releasing caller won about nine rounds in ten, so ten rounds expose it reliably.
        const int rounds = 10;
        var options = new LocalJsonStoreOptions(lockTimeout: TimeSpan.FromSeconds(60));
        var releasing = new AtomicLockedJsonFile(_path, options);
        var waiting = new AtomicLockedJsonFile(_path, options);

        for (int round = 0; round < rounds; round++)
        {
            Exception? waiterError = null;
            var waiter = new Thread(() =>
            {
                try
                {
                    Append(waiting, "waiting");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    waiterError = ex;
                }
            });

            // The hook runs while the first update holds the lock: go on only once the other caller is blocked on it.
            bool waiterBlocked = false;
            releasing.WriteStageHook = (stage, _) =>
            {
                if (stage == AtomicLockedJsonFile.StageBeforeTempCreate)
                {
                    waiter.Start();
                    waiterBlocked = SpinWait.SpinUntil(
                        () => waiter.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
                        TimeSpan.FromSeconds(30));
                }
            };
            Append(releasing, "first");
            releasing.WriteStageHook = null;
            Append(releasing, "again");
            waiter.Join();

            Assert.That(waiterError, Is.Null);
            Assert.That(waiterBlocked, Is.True, "The other caller never started to wait.");
            Assert.That(
                releasing.Read(static () => new List<string>()).TakeLast(3),
                Is.EqualTo(ExpectedOrder),
                $"Round {round}: the caller that was already waiting must go first.");
        }
    }

    [Test]
    public void CallersThatGiveUpWaitingLeaveTheFileUsable()
    {
        var holder = new AtomicLockedJsonFile(_path);
        var impatient = new AtomicLockedJsonFile(_path, new LocalJsonStoreOptions(lockTimeout: TimeSpan.Zero));
        var patient = new AtomicLockedJsonFile(_path, new LocalJsonStoreOptions(lockTimeout: TimeSpan.MaxValue));
        LocalContextStorageException? timedOut = null;
        LocalContextStorageException? cancelled = null;

        // The hook runs while the holder owns the lock, so both callers below really have to wait.
        holder.WriteStageHook = (stage, _) =>
        {
            if (stage != AtomicLockedJsonFile.StageBeforeTempCreate)
            {
                return;
            }

            timedOut = Assert.Throws<LocalContextStorageException>(() => Increment(impatient));
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
            cancelled = Assert.Throws<LocalContextStorageException>(() => Increment(patient, cancellation.Token));
        };
        Increment(holder);

        Assert.That(timedOut!.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.LockTimeout));
        Assert.That(timedOut.Message, Does.Contain("Timed out after 0 ms"));
        Assert.That(cancelled!.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.Cancelled));

        // Neither abandoned wait may keep a place in the queue: a caller that cannot wait succeeds at once.
        Increment(impatient);
        Assert.That(impatient.Read(static () => 0), Is.EqualTo(2));
        Assert.That(Directory.GetFiles(_dir, "*.tmp"), Is.Empty);
    }

    private static void Append(AtomicLockedJsonFile file, string name) =>
        file.Update(static () => new List<string>(), names => ([.. names, name], true));

    private static void Increment(AtomicLockedJsonFile file, CancellationToken cancellationToken = default) =>
        file.Update(static () => 0, static value => (value + 1, true), cancellationToken: cancellationToken);
}
