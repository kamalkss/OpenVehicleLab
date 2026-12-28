namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>User-editable CSV column-to-signal mapping preserving original header and unit.</summary>
public sealed record CsvColumnMapping(
    int ColumnIndex,
    string OriginalHeader,
    string DeduplicatedHeader,
    string RawUnit,
    string NormalizedUnit,
    string TargetSignalId,
    bool IncludeInImport,
    string MappingNote);
