namespace OpenVehicleLab.TestSupport;

/// <summary>Bounded output captured from a child process executed by <see cref="BinaryProcessRunner"/>.</summary>
internal sealed record BinaryProcessResult(int ExitCode, byte[] StandardOutput, string StandardError);
