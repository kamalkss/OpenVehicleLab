using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Test clock whose time moves only when the test advances it.</summary>
internal sealed class ManualElmClock : IElmClock
{
    public TimeSpan Elapsed { get; private set; }

    public void Advance(TimeSpan delta) => Elapsed += delta;
}
