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

public sealed record CsvExportResult(
    string OutputDirectory,
    string CsvFilePath,
    string ManifestFilePath,
    string ExportFormatVersion,
    long ExportedRowCount,
    string EvidenceDigest,
    string? InterpretationDigest,
    string CsvArtifactSha256,
    CompletenessStatus Completeness,
    string? DecoderId,
    string? DecoderVersion
);
