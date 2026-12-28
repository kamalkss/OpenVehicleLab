using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace OpenVehicleLab.Core.Tests.Testing;

internal sealed record ProcessRunResult(
    ProcessRunOutcome Outcome,
    int? ExitCode,
    string StdOut,
    string StdErr,
    bool StdOutTruncated,
    bool StdErrTruncated,
    string? ErrorMessage,
    bool CleanupFailed
);
