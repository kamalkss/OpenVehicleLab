using NUnit.Framework;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Core.Tests.Export;

[TestFixture]
public sealed class SessionReportFolderTests
{
    /// <summary>A virus scanner can hold new files for a moment, and Windows then refuses to rename their folder.</summary>
    [Test]
    [Category("Slow")]
    public async Task AFolderThatIsBusyForAMomentIsTriedAgain()
    {
        int tries = 0;
        await SessionReportFolder.RetryAsync(() => _ = ++tries < 3 ? throw new IOException("busy") : 0, CancellationToken.None);
        Assert.That(tries, Is.EqualTo(3));

        Assert.That(async () => await SessionReportFolder.RetryAsync(static () => throw new UnauthorizedAccessException("refused"), CancellationToken.None),
            Throws.InstanceOf<UnauthorizedAccessException>());
    }
}
