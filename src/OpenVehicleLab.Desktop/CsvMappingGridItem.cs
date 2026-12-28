using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop;

/// <summary>Editable mapping row bound in ImportCsvWindow.</summary>
public sealed class CsvMappingGridItem
{
    public int ColumnIndex { get; init; }
    public string OriginalHeader { get; init; } = string.Empty;
    public string DeduplicatedHeader { get; init; } = string.Empty;
    public string RawUnit { get; init; } = string.Empty;
    public string NormalizedUnit { get; set; } = string.Empty;
    public string TargetSignalId { get; set; } = string.Empty;
    public bool IncludeInImport { get; set; }
    public string MappingNote { get; init; } = string.Empty;

    public static CsvMappingGridItem FromCore(CsvColumnMapping m) => new()
    {
        ColumnIndex = m.ColumnIndex,
        OriginalHeader = m.OriginalHeader,
        DeduplicatedHeader = m.DeduplicatedHeader,
        RawUnit = m.RawUnit,
        NormalizedUnit = m.NormalizedUnit,
        TargetSignalId = m.TargetSignalId,
        IncludeInImport = m.IncludeInImport,
        MappingNote = m.MappingNote,
    };

    public CsvColumnMapping ToCore() => new(
        ColumnIndex,
        OriginalHeader,
        DeduplicatedHeader,
        RawUnit,
        NormalizedUnit.Trim(),
        TargetSignalId.Trim(),
        IncludeInImport,
        MappingNote);
}
