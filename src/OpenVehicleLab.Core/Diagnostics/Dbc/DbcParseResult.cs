using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>Result of reading a <c>.dbc</c> file: either every usable definition, or none and the reason.</summary>
/// <param name="Database">The definitions, or null when the file was refused.</param>
public sealed record DbcParseResult(DbcDatabase? Database, ImmutableArray<DbcDiagnostic> Diagnostics)
{
    public bool IsSuccess => Database is not null;
}
