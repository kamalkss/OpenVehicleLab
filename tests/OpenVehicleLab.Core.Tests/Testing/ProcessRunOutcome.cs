using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace OpenVehicleLab.Core.Tests.Testing;

internal enum ProcessRunOutcome
{
    Exited,
    TimedOut,
    Cancelled,
    StartFailed,
}
