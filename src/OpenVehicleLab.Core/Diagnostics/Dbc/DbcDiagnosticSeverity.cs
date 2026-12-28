namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>Whether a parser message stopped the import or only explains something that was left out.</summary>
public enum DbcDiagnosticSeverity
{
    /// <summary>Something was left out on purpose, for example a multiplexed signal. The rest is usable.</summary>
    Warning = 1,

    /// <summary>The file was refused. No definitions are returned.</summary>
    Error = 2,
}
