using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Simulation;

namespace OpenVehicleLab.Core.Tests.Acquisition;

[TestFixture]
public sealed class ObservationSourceTests
{
    [Test]
    public async Task SingleUseSourceRejectsSecondAndConcurrentEnumeration()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42
        );
        IAsyncEnumerable<SourceEvent> stream = source.ReadAsync();
        int count = 0;
        await foreach (SourceEvent _ in stream)
        {
            count++;
        }

        Assert.That(count, Is.EqualTo(16)); // 1 clock announcement + 15 measurements
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (SourceEvent _ in stream) { }
        });
    }

    [Test]
    public async Task ConcurrentEnumerationAllowsExactlyOneConsumer()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42
        );
        IAsyncEnumerable<SourceEvent> stream = source.ReadAsync();
        var gate = new ManualResetEventSlim(false);
        int successes = 0;
        int rejections = 0;
        Task ConsumeAsync() =>
            Task.Run(async () =>
            {
                gate.Wait();
                try
                {
                    await foreach (SourceEvent _ in stream) { }

                    Interlocked.Increment(ref successes);
                }
                catch (InvalidOperationException)
                {
                    Interlocked.Increment(ref rejections);
                }
            });
        Task t1 = ConsumeAsync();
        Task t2 = ConsumeAsync();
        gate.Set();
        await Task.WhenAll(t1, t2);
        Assert.That(successes, Is.EqualTo(1));
        Assert.That(rejections, Is.EqualTo(1));
    }

    [Test]
    public async Task CancellationAndDisposalAreHonoredAndIdempotent()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42
        );
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            await foreach (SourceEvent _ in source.ReadAsync().WithCancellation(cts.Token)) { }
        });
        await source.DisposeAsync();
        await source.DisposeAsync(); // Idempotent
        Assert.Throws<ObjectDisposedException>(() => source.ReadAsync());
    }
}
