using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// T03 / N1: a persistent frame reader must not discard bytes after the first prompt.
/// Chunk sequences mirror fixtures/synthetic/an1-reference/framing_expected.json (framing cases).
/// </summary>
[TestFixture]
public sealed class ElmFrameReaderTests
{
    [Test]
    public async Task TwoRepliesInOneChunkAreBothDelivered()
    {
        await using var transport = new ChunkListTransport("41 0C 1A F8\r\r>41 0D 3C\r\r>");
        var reader = new ElmFrameReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        ElmFrameReadResult first = await reader.ReadFrameAsync(transport, cts.Token);
        ElmFrameReadResult second = await reader.ReadFrameAsync(transport, cts.Token);

        Assert.That(first.PromptReceived, Is.True);
        Assert.That(first.Text, Is.EqualTo("41 0C 1A F8\r\r"));
        Assert.That(second.PromptReceived, Is.True);
        Assert.That(second.Text, Is.EqualTo("41 0D 3C\r\r"));
    }

    [Test]
    public async Task TrailingPartialReplyIsCompletedByNextChunk()
    {
        await using var transport = new ChunkListTransport("41 0C 1A F8\r\r>41 0D", " 3C\r\r>");
        var reader = new ElmFrameReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        ElmFrameReadResult first = await reader.ReadFrameAsync(transport, cts.Token);
        ElmFrameReadResult second = await reader.ReadFrameAsync(transport, cts.Token);

        Assert.That(first.Text, Is.EqualTo("41 0C 1A F8\r\r"));
        Assert.That(second.Text, Is.EqualTo("41 0D 3C\r\r"));
    }

    [Test]
    public async Task SplitPromptAcrossChunksIsDetected()
    {
        await using var transport = new ChunkListTransport("7E8 04 41 0C 1A F8\r\r", ">");
        var reader = new ElmFrameReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        ElmFrameReadResult result = await reader.ReadFrameAsync(transport, cts.Token);

        Assert.That(result.PromptReceived, Is.True);
        Assert.That(result.Text, Is.EqualTo("7E8 04 41 0C 1A F8\r\r"));
    }

    [Test]
    public async Task PromptOnlyYieldsEmptyBody()
    {
        await using var transport = new ChunkListTransport(">");
        var reader = new ElmFrameReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        ElmFrameReadResult result = await reader.ReadFrameAsync(transport, cts.Token);

        Assert.That(result.PromptReceived, Is.True);
        Assert.That(result.Text, Is.Empty);
    }

    [Test]
    public async Task EofBeforePromptReportsFailureAndKeepsPartialText()
    {
        await using var transport = new ChunkListTransport("41 0C 1A");
        var reader = new ElmFrameReader();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        ElmFrameReadResult result = await reader.ReadFrameAsync(transport, cts.Token);

        Assert.That(result.PromptReceived, Is.False);
        Assert.That(result.Text, Is.EqualTo("41 0C 1A"));
        Assert.That(result.Error, Is.Not.Null);
    }

    /// <summary>Delivers each constructor argument as exactly one chunk, then EOF (null).</summary>
    private sealed class ChunkListTransport : IElmTextTransport
    {
        private readonly Queue<string> _chunks;

        public ChunkListTransport(params string[] chunks)
        {
            _chunks = new Queue<string>(chunks);
        }

        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(_chunks.Count > 0 ? _chunks.Dequeue() : null);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
