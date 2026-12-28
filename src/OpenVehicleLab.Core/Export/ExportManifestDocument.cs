using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Export;

internal sealed record ExportManifestDocument(
    string ExportFormatVersion,
    string SessionId,
    string Origin,
    string AcquisitionMethod,
    string EvidenceSchemaVersion,
    string CanonicalVersion,
    string EvidenceDigest,
    string? InterpretationVersion,
    string? InterpretationDigest,
    string? DecoderId,
    string? DecoderVersion,
    string? DefinitionId,
    string? DefinitionVersion,
    long CommitCursor,
    string RuntimeState,
    string OperationalOutcome,
    string Completeness,
    string[] CompletenessReasons,
    long KnownLostCount,
    bool HasUnknownLoss,
    bool HasUnknownTail,
    long ExportedRowCount,
    string RowCoveragePolicy,
    string CsvFileName,
    string CsvArtifactSha256,
    string CsvLineEnding,
    string CsvEncoding,
    ManifestClockSegment[] ClockSegments,
    string[] Limitations
);
