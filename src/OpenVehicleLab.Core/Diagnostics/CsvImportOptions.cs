using System.Collections.Immutable;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>User-confirmed CSV import configuration passed to CsvImportObservationSource.</summary>
public sealed record CsvImportOptions(
    string FilePath,
    CsvFormatKind FormatKind,
    char Delimiter,
    char DecimalSeparator,
    int? TimestampColumnIndex,
    CsvTimestampKind TimestampKind,
    ImmutableArray<CsvColumnMapping> ColumnMappings,
    EvidenceOrigin DeclaredOrigin = EvidenceOrigin.Unknown,
    string SourceId = "ovl.import.csv");
