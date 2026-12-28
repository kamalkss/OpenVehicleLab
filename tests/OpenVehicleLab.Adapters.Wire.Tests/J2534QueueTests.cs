using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire.Tests;

public sealed partial class J2534AdapterTests
{
    [Test]
    public async Task TheReplyQueueIsBoundedAndAFullOneIsAnError()
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        for (int i = 0; i < 16; i++)
        {
            await link.WriteCommandAsync("ATE0\r", CancellationToken.None);
        }

        try
        {
            await link.WriteCommandAsync("ATE0\r", CancellationToken.None);
            Assert.Fail("a seventeenth unread reply was accepted");
        }
        catch (InvalidOperationException)
        {
            // Nothing is dropped quietly.
        }
    }
}
