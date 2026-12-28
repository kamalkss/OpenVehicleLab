using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class ElmLinkMeterTests : IAsyncDisposable
{
    private ManualClock _clock = null!;
    private ElmLinkMeter _meter = null!;
    private FakeLink _link = null!;
    private IElmTextTransport _watched = null!;

    [SetUp]
    public void Start()
    {
        _clock = new ManualClock();
        _meter = new ElmLinkMeter(_clock);
        _link = new FakeLink();
        _watched = _meter.Watch(_link);
    }

    [TearDown]
    public async Task Stop() => await _watched.DisposeAsync();

    public ValueTask DisposeAsync() => _watched.DisposeAsync();

    [Test]
    public async Task NothingIsChangedOnTheWay()
    {
        await _watched.WriteCommandAsync("010C\r", CancellationToken.None);
        _link.Next = "7E8 04 41 0C";
        Assert.That(await _watched.ReadChunkAsync(CancellationToken.None), Is.EqualTo("7E8 04 41 0C"));
        _link.Next = " 0C 80\r\r>";
        Assert.That(await _watched.ReadChunkAsync(CancellationToken.None), Is.EqualTo(" 0C 80\r\r>"));
        Assert.That(_link.Written, Is.EqualTo("010C\r"));
        await _watched.DisposeAsync();
        Assert.That(_link.Disposed);
    }

    [Test]
    public async Task AdapterAndCarAnswersAreTimedApart()
    {
        await AskAsync("ATZ", "ELM327 v1.5", 800);
        await AskAsync("ATI", "ELM327 v1.5", 20);
        await AskAsync("010C", "7E8 04 41 0C 0C 80", 100);
        await AskAsync("010D", "7E8 03 41 0D 00", 300);
        await AskAsync("010C", "7E8 04 41 0C 0C 80", 100);

        ElmLinkStatistics all = _meter.Read();
        Assert.Multiple(() =>
        {
            Assert.That(all.Adapter.Asked, Is.EqualTo(2));
            Assert.That(all.Adapter.SlowestMs, Is.EqualTo(800).Within(0.1));
            Assert.That(all.AdapterCommands.Select(static c => (c.Command, Math.Round(c.Milliseconds))), Is.EqualTo(new[] { ("ATZ", 800d), ("ATI", 20d) }));
            Assert.That(all.Car.Asked, Is.EqualTo(3));
            Assert.That(all.Car.Count(ElmReplyKind.Answered), Is.EqualTo(3));
            Assert.That(all.Car.TypicalMs, Is.EqualTo(100).Within(0.1));
            Assert.That(all.Car.SlowestMs, Is.EqualTo(300).Within(0.1));
            Assert.That(all.CarAnswersPerSecond, Is.EqualTo(6).Within(0.01), "3 answers in half a second");
        });
    }

    [TestCase("NO DATA", ElmReplyKind.NoData)]
    [TestCase("7E8 03 7F 01 12", ElmReplyKind.Refused)]
    [TestCase("7E8 03 7F 01 12\r7E9 04 41 0C 0C 80", ElmReplyKind.Answered)]
    [TestCase("7E8 04 4x 0C", ElmReplyKind.Damaged)]
    [TestCase("CAN ERROR", ElmReplyKind.Problem)]
    [TestCase("ELM327 v1.5", ElmReplyKind.Problem)]
    [TestCase("?", ElmReplyKind.NotUnderstood)]
    [TestCase("7E8 03 7F 01 78", ElmReplyKind.NoReply)]
    public async Task EveryKindOfReplyIsCounted(string reply, ElmReplyKind expected)
    {
        await AskAsync("010C", reply, 50);
        Assert.That(_meter.Read().Car.Count(expected), Is.EqualTo(1), string.Join(',', _meter.Read().Car.Kinds));
    }

    [Test]
    public async Task SilenceIsNoReplyAndACutQuestionIsUnfinished()
    {
        await _watched.WriteCommandAsync("010C\r", CancellationToken.None);
        _clock.Advance(9_000);
        await AskAsync("010D", "7E8 03 41 0D 00", 50);
        Assert.That(_meter.Read().Car.Count(ElmReplyKind.NoReply), Is.EqualTo(1));
        await _watched.WriteCommandAsync("010C\r", CancellationToken.None);
        _clock.Advance(100);
        await _watched.DisposeAsync();

        ElmLinkStatistics all = _meter.Read();
        Assert.That(all.Car.Count(ElmReplyKind.NoReply), Is.EqualTo(1));
        Assert.That(all.Car.Count(ElmReplyKind.Unfinished), Is.EqualTo(1));
        Assert.That(all.Car.Asked, Is.EqualTo(3));
        Assert.That(all.Car.SlowestMs, Is.EqualTo(50).Within(0.1), "a question without a reply has no reply time");
        Assert.That(all.LinkLost, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ALostLinkIsSeen(bool throws)
    {
        await _watched.WriteCommandAsync("010C\r", CancellationToken.None);
        _link.Error = throws ? new IOException("gone") : null;
        _link.Next = null;
        if (throws)
        {
            Assert.That(async () => await _watched.ReadChunkAsync(CancellationToken.None), Throws.InstanceOf<IOException>());
        }
        else
        {
            Assert.That(await _watched.ReadChunkAsync(CancellationToken.None), Is.Null);
        }

        Assert.That(_meter.Read().LinkLost);
    }

    [Test]
    public async Task CancellingIsNotALostLinkAndANewLinkStartsAgain()
    {
        await _watched.WriteCommandAsync("010C\r", CancellationToken.None);
        _link.Error = new OperationCanceledException();
        Assert.That(async () => await _watched.ReadChunkAsync(CancellationToken.None), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(_meter.Read().LinkLost, Is.False);

        await using IElmTextTransport second = _meter.Watch(new FakeLink());
        Assert.That(_meter.Read().Car.Asked, Is.Zero);
        await _watched.DisposeAsync();
        Assert.That(_meter.Read().Car.Asked, Is.Zero, "the old link no longer counts");
    }

    private async Task AskAsync(string command, string reply, int milliseconds)
    {
        await _watched.WriteCommandAsync(command + "\r", CancellationToken.None);
        _clock.Advance(milliseconds);
        _link.Next = reply + "\r\r>";
        await _watched.ReadChunkAsync(CancellationToken.None);
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _now;
        public override long TimestampFrequency => 1_000;
        public override long GetTimestamp() => _now;
        public void Advance(long milliseconds) => _now += milliseconds;
    }

    private sealed class FakeLink : IElmTextTransport
    {
        public string Written { get; private set; } = string.Empty;
        public string? Next { get; set; } = string.Empty;
        public Exception? Error { get; set; }
        public bool Disposed { get; private set; }

        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
        {
            Written += commandWithTerminator;
            return ValueTask.CompletedTask;
        }

        public ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken) =>
            Error is { } error ? throw error : ValueTask.FromResult(Next);

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
