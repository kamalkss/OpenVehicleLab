namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>One parser message.</summary>
/// <param name="LineNumber">First line the message is about, counted from 1, or 0 when it is about the whole file.</param>
public sealed record DbcDiagnostic(DbcDiagnosticSeverity Severity, int LineNumber, string Message);
