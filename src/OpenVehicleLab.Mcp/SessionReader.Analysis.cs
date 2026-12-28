using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Nodes;
using OpenVehicleLab.Core.Diagnostics.HealthCheck;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Discovery;
using OpenVehicleLab.Core.Diagnostics.Topology;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Mcp;

/// <summary>Calculated values, a comparison with healthy recordings, CAN frame counts and bookmarks. All from the workspace.</summary>
public sealed partial class SessionReader
{
    private const int MinBaselineIds = 3;
    private const int MaxBaselineIds = 30;
    private const int MaxCanIds = 4096;

    public async Task<JsonObject> ReadDerivedSignalsAsync(string sessionId, int startAt, CancellationToken cancellationToken)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        Dictionary<int, long> rates = Items(report.ClockSegments).ToDictionary(static s => s.SegmentId, static s => s.TickFrequencyHz);
        Page(answer, "signals", [.. Items(report.DerivedSignals?.Samples ?? []).Select(s => (JsonNode)new JsonObject
        {
            ["signalId"] = s.SignalId,
            ["displayName"] = DiagnosticSensorCatalogBuilder.FormatSignalName(s.SignalId),
            ["subject"] = s.Subject,
            ["module"] = s.SourceEcu is null ? null : ShareSafeSummary.Module(s.SourceEcu),
            ["timeSeconds"] = s.ClockSegmentId is { } segment && s.TimestampTicks is { } ticks && rates.GetValueOrDefault(segment) > 0
                ? Math.Round(ticks / (double)rates[segment], 3)
                : null,
            ["status"] = s.IsAssessed ? "calculated" : "not assessed",
            ["value"] = s.Value?.ToString(CultureInfo.InvariantCulture),
            ["unit"] = s.Unit,
            ["inputSummary"] = string.Create(CultureInfo.InvariantCulture,
                $"{Items(s.InputEvidenceReferences).Length} readings of this recording, formula version {s.FormulaVersion}"),
            ["notAssessedReason"] = s.NotAssessedReason,
        })], startAt, MaxRows);
        answer["notes"] = new JsonArray([.. Items(report.DerivedSignals?.NotAssessedNotes ?? []).Take(MaxRows).Select(static n => (JsonNode)n)]);
        return answer;
    }

    private const int MaxSearchFrames = 500_000;

    private static readonly string[] AnchorSignals = ["obd.engine_speed", "obd.vehicle_speed", "obd.coolant_temp", "obd.throttle_position"];

    /// <summary>CAR-28: guesses from the recording's broadcasts. Only places and fitted numbers leave this method.</summary>
    public async Task<JsonObject> FindCanSignalsAsync(string sessionId, int startAt, CancellationToken cancellationToken)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        ImmutableArray<ReferenceSample> references = ReferenceSample.From(report, AnchorSignals);

        var frames = new List<CanSignalFrame>();
        bool cut = false;
        await using (ICommittedEvidenceReader reader = await _store
            .OpenTerminalSnapshotAsync(sessionId, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            await foreach (AssembledRecord record in reader.ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
            {
                if (record.RawPayload is not { FormatId: CanRawEnvelopeV1.FormatId } raw)
                {
                    continue;
                }

                CanRawEnvelopeV1 frame;
                try
                {
                    frame = CanRawEnvelopeV1.Decode(raw);
                }
                catch (InvalidDataException)
                {
                    continue;
                }

                if (frame.IsErrorFrame || frame.IsRemoteRequest)
                {
                    continue;
                }

                if (frames.Count == MaxSearchFrames)
                {
                    cut = true;
                    break;
                }

                frames.Add(new(frame.CanId, frame.IsExtended, record.Timestamp.SegmentId, record.Timestamp.Ticks, frame.Data));
            }
        }

        CanSignalSearchResult result = CanBroadcastSignalFinder.Find(frames, references,
            Items(report.ClockSegments).ToDictionary(static s => s.SegmentId, static s => s.TickFrequencyHz));
        answer["canIdsSearched"] = result.CanIdsSearched;
        answer["canIdsNotSearched"] = result.CanIdsSkipped;
        answer["framesCut"] = cut;
        answer["referenceReadings"] = references.Length;
        answer["warning"] = "Each row is a guess from how the bytes move, not a known signal. Verify it before trusting or using it.";
        Page(answer, "candidates", [.. result.Candidates.Select(static c => (JsonNode)new JsonObject
        {
            ["canId"] = string.Create(CultureInfo.InvariantCulture, $"0x{c.CanId.ToString(c.IsExtended ? "X8" : "X3", CultureInfo.InvariantCulture)}"),
            ["byteOffset"] = c.ByteOffset,
            ["bitLength"] = c.BitLength,
            ["endianness"] = c.IsLittleEndian ? "little" : "big",
            ["signed"] = c.IsSigned,
            ["referenceSignal"] = c.ReferenceSignal,
            ["rSquared"] = c.RSquared.ToString("0.######", CultureInfo.InvariantCulture),
            ["estimatedScale"] = c.Scale.ToString("0.#########", CultureInfo.InvariantCulture),
            ["estimatedOffset"] = c.Offset.ToString("0.######", CultureInfo.InvariantCulture),
            ["pairedSamples"] = c.PairedSamples,
            ["status"] = c.Status,
        })], startAt, MaxRows);
        return answer;
    }

    /// <param name="baselineIds">The recordings the caller says were made while the car was healthy.</param>
    public async Task<JsonObject> CompareToBaselineAsync(string sessionId, string[]? baselineIds, int startAt, CancellationToken cancellationToken)
    {
        // Every name is checked before any recording is opened.
        if (baselineIds is null or { Length: < MinBaselineIds or > MaxBaselineIds })
        {
            throw Refused($"Name {MinBaselineIds} to {MaxBaselineIds} baseline recordings.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sessionId };
        foreach (string id in baselineIds.Prepend(sessionId))
        {
            try
            {
                WorkspacePaths.ValidateSessionId(id);
            }
            catch (ArgumentException)
            {
                throw Refused("A recording name is not valid. Use the names that list_sessions gives.");
            }
        }

        if (!baselineIds.All(seen.Add))
        {
            throw Refused("Each baseline recording may be named once, and the recording being judged not at all.");
        }

        (BaselineSessionSnapshot target, JsonObject answer) = await SnapshotAsync(sessionId, isHealthy: false, cancellationToken).ConfigureAwait(false);
        var candidates = new List<BaselineSessionSnapshot>();
        foreach (string id in baselineIds)
        {
            candidates.Add((await SnapshotAsync(id, isHealthy: true, cancellationToken).ConfigureAwait(false)).Item1);
        }

        BaselineComparisonResult result = BaselineComparator.Compare(target, [.. candidates.OrderBy(static c => c.RecordedUtc)]);
        answer["status"] = result.Status.ToString();
        answer["statusReason"] = result.StatusReason;
        answer["disclosure"] = BaselineComparator.ChronicFaultDisclosure;
        answer["basis"] = "The named recordings are taken as healthy on your word. The car diary is not read, so repairs are not considered.";
        answer["excluded"] = new JsonArray([.. Items(result.ExcludedSessions).Select(static e => (JsonNode)new JsonObject
        {
            ["sessionId"] = e.SessionId,
            ["reason"] = e.Reason.ToString(),
            ["detail"] = e.Detail,
        })]);
        answer["limitations"] = new JsonArray([.. Items(result.Limitations).Select(static l => (JsonNode)l)]);
        Page(answer, "signals", [.. Items(result.Comparisons)
            .OrderBy(static c => c.Assessment switch { DriftAssessment.OutsideBaselineBand => 0, DriftAssessment.WithinBaseline => 1, _ => 2 })
            .Select(static c => (JsonNode)new JsonObject
            {
                ["signal"] = DiagnosticSensorCatalogBuilder.FormatSignalName(c.SignalId),
                ["subject"] = c.Subject,
                ["module"] = ShareSafeSummary.Module(c.SourceEcu),
                ["regime"] = c.OperatingRegime.ToString(),
                ["assessment"] = c.Assessment.ToString(),
                ["currentMedian"] = c.Target.Median,
                ["p5"] = c.Baseline?.P5,
                ["p95"] = c.Baseline?.P95,
                ["unit"] = c.Unit,
                ["reason"] = c.Reason,
            })], startAt, MaxRows);
        return answer;

        static ToolInputException Refused(string why) => new($"{why} Note: {BaselineComparator.ChronicFaultDisclosure}");
    }

    public async Task<JsonObject> ReadCanSummaryAsync(string sessionId, int startAt, CancellationToken cancellationToken)
    {
        await using ICommittedEvidenceReader reader = await _store
            .OpenTerminalSnapshotAsync(WorkspacePaths.ValidateSessionId(sessionId), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        Dictionary<int, long> rates = reader.Header.ClockSegments.ToDictionary(static s => s.Segment.SegmentId, static s => s.Segment.TickFrequencyHz);
        var ids = new Dictionary<(bool Extended, uint Id), CanIdCount>();
        var segments = new HashSet<int>();
        long frames = 0, losses = 0, damaged = 0, uncounted = 0;
        await foreach (AssembledRecord record in reader.ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (record.Kind == RecordKind.QualityEvent
                && record.Quality is { Kind: QualityKind.KnownGap or QualityKind.UnknownGap or QualityKind.QueueOverflow })
            {
                losses++;
                continue;
            }

            if (record.RawPayload is not { FormatId: CanRawEnvelopeV1.FormatId } raw)
            {
                continue;
            }

            CanRawEnvelopeV1 frame;
            try
            {
                frame = CanRawEnvelopeV1.Decode(raw);
            }
            catch (InvalidDataException)
            {
                damaged++;
                continue;
            }

            frames++;
            segments.Add(record.Timestamp.SegmentId);
            var key = (frame.IsExtended, frame.CanId);
            if (!ids.TryGetValue(key, out CanIdCount? count))
            {
                if (ids.Count >= MaxCanIds)
                {
                    uncounted++;
                    continue;
                }

                ids[key] = count = new CanIdCount();
            }

            count.Add(record.Timestamp.SegmentId, record.Timestamp.Ticks, frame.Dlc);
        }

        var answer = new JsonObject
        {
            ["sessionId"] = sessionId,
            ["source"] = ShareSafeSummary.DescribeSource(reader.Header.Provenance),
            ["completeness"] = reader.Header.Completeness.ToString(),
            ["totalFrames"] = frames,
            ["clockSegments"] = segments.Count,
            ["lossEvents"] = losses,
            ["damagedFrames"] = damaged,
            ["framesOfFurtherIds"] = uncounted,
            ["privacy"] = "The data bytes of the frames are withheld for privacy: they can hold a VIN or other identifiers.",
        };
        Page(answer, "canIds", [.. ids.OrderBy(static p => p.Key.Extended).ThenBy(static p => p.Key.Id).Select(p => (JsonNode)new JsonObject
        {
            ["canIdHex"] = "0x" + p.Key.Id.ToString(p.Key.Extended ? "X8" : "X3", CultureInfo.InvariantCulture),
            ["extended"] = p.Key.Extended,
            ["frameCount"] = p.Value.Frames,
            ["approxHz"] = p.Value.Hertz(rates),
            ["minDlc"] = p.Value.MinDlc,
            ["maxDlc"] = p.Value.MaxDlc,
        })], startAt, MaxRows);
        return answer;
    }

    public async Task<JsonObject> ReadBookmarksAsync(string sessionId, int startAt, CancellationToken cancellationToken)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        Page(answer, "bookmarks", [.. Items(report.Bookmarks).Select(mark => (JsonNode)new JsonObject
        {
            ["timeSeconds"] = mark.Seconds is { } s ? Math.Round(s, 3) : null,
            ["kind"] = mark.Kind.ToString(),
            ["tag"] = mark.Tag,
            ["note"] = mark.Note is null ? null : ShareSafeText.Scrub(mark.Note),
            ["readings"] = new JsonArray([.. BookmarkContext.Near(report, mark).Select(static r => (JsonNode)new JsonObject
            {
                ["signal"] = r.Name,
                ["module"] = r.SourceEcu.Length == 0 ? null : ShareSafeSummary.Module(r.SourceEcu),
                ["value"] = r.Value,
                ["unit"] = r.Unit,
                ["offsetSeconds"] = Math.Round(r.OffsetSeconds, 3),
            })]),
        })], startAt, MaxRows);
        return answer;
    }

    public async Task<JsonObject> ReadBusTopologyAsync(string sessionId, int startAt, CancellationToken cancellationToken)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        BusTopologyReport map = BusTopologyBuilder.Build(report);
        VehicleFingerprint car = VehicleFingerprinter.Build(report);
        static JsonArray Texts(IEnumerable<string> values) => new([.. values.Select(static v => (JsonNode)ShareSafeText.Scrub(v))]);

        var fingerprint = new JsonObject
        {
            ["canIdWidth"] = car.CanIdWidth,
            ["obdStandard"] = car.ObdStandard,
            ["supplierFamily"] = car.EcuSupplierFamily,
            ["warnings"] = Texts(car.Warnings),
        };
        if (_includeModuleIdentity)
        {
            fingerprint["calibrationIds"] = Texts(car.CalibrationIds);
            fingerprint["verificationNumbers"] = Texts(car.VerificationNumbers);
            fingerprint["moduleNames"] = Texts(car.EcuNames);
        }
        else
        {
            answer["leftOut"] = "Module identity (calibration identifier, check number, module name) is left out. " +
                "The owner can include it with --include-module-identity.";
        }

        SystemHealthMatrix health = SystemHealthMatrixBuilder.Build(report);
        answer["crossEcuHints"] = Texts(health.Links.Take(MaxRows).Select(static l => $"{ShareSafeSummary.Module(l.ModuleId)}: {l.Hint}"));
        answer["healthNote"] = health.Notice;
        answer["fingerprint"] = fingerprint;
        answer["unnamedNoAnswers"] = map.UnnamedNoAnswers;
        if (map.PassiveBus is { } bus)
        {
            answer["passiveCan"] = new JsonObject
            {
                ["distinctIds"] = bus.DistinctIds,
                ["frames"] = bus.Frames,
                ["lossEvents"] = bus.LossEvents,
            };
        }

        Page(answer, "modules", [.. map.Modules.Select(module => (JsonNode)new JsonObject
        {
            ["module"] = ShareSafeSummary.Module(module.ModuleId),
            ["usualRole"] = module.Role,
            ["askedWith"] = Texts(module.Protocols),
            ["positiveReplies"] = module.PositiveReplies,
            ["negativeReplies"] = module.NegativeReplies,
            ["noAnswer"] = module.TimeoutOrMissingCount,
            ["stoppedAnswering"] = module.IntermittentDropoutDetected,
            ["faultCodes"] = module.DtcCount,
            ["healthStatus"] = health.Rows.First(row => row.ModuleId == module.ModuleId).Status.ToString(),
        })], startAt, MaxRows);
        return answer;
    }

    private async Task<(BaselineSessionSnapshot, JsonObject)> SnapshotAsync(string sessionId, bool isHealthy, CancellationToken cancellationToken)
    {
        DateTimeOffset created = (await _store.InspectAsync(sessionId, cancellationToken).ConfigureAwait(false)).CreatedUtc;
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await using ICommittedEvidenceReader reader = await _store
            .OpenTerminalSnapshotAsync(sessionId, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        string car = report.VehicleProfile.ProfileId;
        var snapshot = new BaselineSessionSnapshot(sessionId, created, reader.Header.Provenance.Origin,
            car == VehicleApplicabilityProfile.Unknown.ProfileId ? string.Empty : car,
            isHealthy, reader.Header.Provenance.SourceId, report.CalibrationIds, report);
        return (snapshot, answer);
    }

    private static ImmutableArray<T> Items<T>(ImmutableArray<T> items) => items.IsDefault ? [] : items;

    /// <summary>Frames of one CAN id. The rate is taken per clock, because two clocks cannot be subtracted.</summary>
    private sealed class CanIdCount
    {
        private readonly Dictionary<int, (long First, long Last, long Frames)> _clocks = [];

        public long Frames { get; private set; }

        public int MinDlc { get; private set; } = CanRawEnvelopeV1.MaxClassicDataLength;

        public int MaxDlc { get; private set; }

        public void Add(int segment, long ticks, int dlc)
        {
            Frames++;
            MinDlc = Math.Min(MinDlc, dlc);
            MaxDlc = Math.Max(MaxDlc, dlc);
            _clocks[segment] = _clocks.TryGetValue(segment, out (long First, long Last, long Frames) seen)
                ? (Math.Min(seen.First, ticks), Math.Max(seen.Last, ticks), seen.Frames + 1)
                : (ticks, ticks, 1);
        }

        public double? Hertz(Dictionary<int, long> rates)
        {
            double seconds = 0;
            long gaps = 0;
            foreach ((int segment, (long first, long last, long frames)) in _clocks)
            {
                if (rates.GetValueOrDefault(segment) > 0 && last > first)
                {
                    seconds += (last - first) / (double)rates[segment];
                    gaps += frames - 1;
                }
            }

            return seconds > 0 ? Math.Round(gaps / seconds, 2) : null;
        }
    }
}
