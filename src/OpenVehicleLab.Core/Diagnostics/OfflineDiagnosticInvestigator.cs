using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.ObdOnUds;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Pure offline diagnostic investigator combining manual DTC input, raw OBD response fixtures or persisted SQLite
/// evidence, multi-ECU capability discovery, curated knowledge, and context-checked synthetic anomaly rules.
/// </summary>
public static class OfflineDiagnosticInvestigator
{
    /// <summary>
    /// Covers 30 minutes at about 13 replies a second. A larger or untrusted file is cut here, and the report says so.
    /// </summary>
    public const int MaxResponseEnvelopes = 25_000;

    public const int MaxManualDtcs = 64;

    public static DiagnosticInvestigationReport Investigate(
        VehicleApplicabilityProfile? vehicleProfile,
        IEnumerable<string>? manualDtcs,
        IEnumerable<DiagnosticResponseEnvelope>? responses,
        string? sessionId = null,
        string? evidenceDigest = null,
        ImmutableArray<ClockSegment> clockSegments = default,
        ImmutableArray<long> lossGapAppendIndices = default,
        ImmutableArray<ImportedMeasurementObservation> importedMeasurements = default,
        int totalPersistedSampleCount = 0,
        string? acquisitionSummary = null,
        VehicleDefinitionPack? vehicleDefinition = null,
        int analysisWindowStart = 0,
        int analysisWindowMaxSamples = DiagnosticSessionReplay.MaxImportedMeasurements,
        EvidenceOrigin sessionOrigin = EvidenceOrigin.Unknown,
        RuleThresholdPack? ruleThresholds = null,
        ImmutableArray<ObdMonitorTestResult> priorMonitorResults = default,
        ImmutableArray<WheelSpeedSample> wheelSpeeds = default,
        ImmutableArray<AdapterVoltageReading> adapterVoltages = default)
    {
        VehicleApplicabilityProfile effectiveProfile = vehicleProfile ?? VehicleApplicabilityProfile.Unknown;
        VehicleDefinitionValidationResult? definitionValidation = vehicleDefinition is null
            ? null
            : VehicleDefinitionEvaluator.Evaluate(vehicleDefinition, effectiveProfile);
        var observedResponses = ImmutableArray.CreateBuilder<DiagnosticResponseEnvelope>();
        var reportedDtcs = ImmutableArray.CreateBuilder<ParsedDiagnosticTroubleCode>();
        var knowledgeMatches = ImmutableArray.CreateBuilder<DiagnosticKnowledgeEntry>();
        var matchedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var decodedMeasurements = ImmutableArray.CreateBuilder<DecodedDiagnosticMeasurement>();
        var malformedResponses = ImmutableArray.CreateBuilder<string>();
        var missingInformation = new List<string>();
        var furtherInvestigation = new List<string>();
        var limitations = new List<string>();
        var monitorStatuses = ImmutableArray.CreateBuilder<ObdMonitorStatus>();
        var monitorTestResults = ImmutableArray.CreateBuilder<ObdMonitorTestResult>();
        var fuelSystemStatuses = ImmutableArray.CreateBuilder<ObdFuelSystemStatus>();
        var oxygenSensorReadings = ImmutableArray.CreateBuilder<ObdOxygenSensorReading>();
        var calibrationIds = ImmutableArray.CreateBuilder<ObdCalibrationId>();
        var dtcRecords = ImmutableArray.CreateBuilder<UdsDtcRecord>();
        var queryOutcomes = ImmutableArray.CreateBuilder<DiagnosticQueryOutcome>();
        var freezeFrameDtcs = new Dictionary<(string Ecu, byte Frame), (ParsedDiagnosticTroubleCode? Dtc, DiagnosticEvidenceReference? Ref)>();
        var capabilityTracker = new ObdCapabilityTracker();
        var mappedReferences = new HashSet<DiagnosticEvidenceReference>(ReferenceEqualityComparer.Instance);
        bool isPartialAnalysis = false;
        var partialReasons = new List<string>();

        if (manualDtcs is not null)
        {
            int count = 0;
            foreach (string rawManual in manualDtcs)
            {
                if (++count > MaxManualDtcs)
                {
                    isPartialAnalysis = true;
                    partialReasons.Add($"manual DTC input truncated at {MaxManualDtcs} entries");
                    malformedResponses.Add($"Manual DTC count exceeds bounded limit ({MaxManualDtcs}); remaining entries ignored.");
                    break;
                }

                if (ObdDtcParser.TryParseManual(rawManual, out ParsedDiagnosticTroubleCode? parsed, out string? error))
                {
                    reportedDtcs.Add(parsed!);
                }
                else
                {
                    malformedResponses.Add($"Manual DTC '{rawManual}' rejected: {error}");
                }
            }
        }

        var rawEnvelopeList = new List<(DiagnosticResponseEnvelope Envelope, byte[]? Bytes, DiagnosticEvidenceReference Ref)>();
        if (responses is not null)
        {
            int count = 0;
            foreach (DiagnosticResponseEnvelope envelope in responses)
            {
                if (++count > MaxResponseEnvelopes)
                {
                    isPartialAnalysis = true;
                    partialReasons.Add($"response envelopes truncated at {MaxResponseEnvelopes} entries");
                    malformedResponses.Add($"Diagnostic response count exceeds bounded limit ({MaxResponseEnvelopes}); remaining envelopes ignored.");
                    break;
                }

                if (AnswersAVehicleNumberRead(envelope))
                {
                    missingInformation.Add("A reply to a vehicle number read was refused and dropped; the number is never kept.");
                    continue;
                }

                observedResponses.Add(envelope);
                DiagnosticEvidenceReference evRef = envelope.EvidenceReference ?? new DiagnosticEvidenceReference(
                    SessionId: null,
                    AppendIndex: null,
                    ClockSegmentId: null,
                    TimestampTicks: null,
                    SourceSequence: null,
                    SourceEcu: envelope.SourceEcu,
                    RawHex: envelope.RawHex,
                    IsManualInput: false);

                if (envelope.PayloadKind != ObdRawPayloadKind.CompleteApplicationPayload)
                {
                    rawEnvelopeList.Add((envelope, null, evRef));
                    continue;
                }

                if (!TryDecodeHex(envelope.RawHex, out byte[] bytes, out string? hexError))
                {
                    malformedResponses.Add($"Response from '{envelope.SourceEcu ?? "unspecified"}' (service 0x{envelope.ServiceId:X2}) has invalid hex '{envelope.RawHex}': {hexError}");
                    queryOutcomes.Add(DiagnosticQueryOutcome.MalformedResponse);
                    continue;
                }

                DiagnosticResponseEnvelope decodable = envelope;
                if (envelope.ServiceId == 0x22 && ObdOnUdsDidMapper.TryMap(bytes, envelope.ExpectedIdentifier16, out byte[] serviceReply, out byte? askedPid))
                {
                    decodable = envelope with { ServiceId = 0x01, ExpectedParameterId = askedPid, ExpectedIdentifier16 = null };
                    bytes = serviceReply;
                    mappedReferences.Add(evRef);
                }

                rawEnvelopeList.Add((decodable, bytes, evRef));
                // Pass 1: record only correlated capability bitmaps regardless of arrival order.
                if (decodable.ServiceId is 0x01 or 0x02
                    && bytes.Length >= 2
                    && bytes[0] == (byte)(0x40 + decodable.ServiceId)
                    && ObdCapabilityTracker.IsBitmapParameter(bytes[1])
                    && (!decodable.ExpectedParameterId.HasValue || decodable.ExpectedParameterId.Value == bytes[1])
                    && (decodable.ServiceId != 0x02 || !decodable.ExpectedFrame.HasValue || (bytes.Length >= 3 && bytes[2] == decodable.ExpectedFrame.Value))
                    && ObdPidDecoder.TryParseSupportedPidBitmap(bytes, out byte bmpSid, out byte rangeBase, out uint mask, out _))
                {
                    capabilityTracker.RecordBitmap(envelope.SourceEcu, bmpSid, rangeBase, mask, Convert.ToHexString(bytes), evRef);
                }
            }
        }

        // Pass 2: decode responses with full discovery context and request-response correlation.
        foreach ((DiagnosticResponseEnvelope envelope, byte[]? bytes, DiagnosticEvidenceReference evRef) in rawEnvelopeList)
        {
            string ecuKey = string.IsNullOrWhiteSpace(envelope.SourceEcu) ? "<unspecified>" : envelope.SourceEcu.Trim();
            if (envelope.PayloadKind != ObdRawPayloadKind.CompleteApplicationPayload)
            {
                DiagnosticQueryOutcome absentOutcome = envelope.PayloadKind switch
                {
                    ObdRawPayloadKind.QueryNoResponse => DiagnosticQueryOutcome.NoResponse,
                    ObdRawPayloadKind.QueryTimeout => DiagnosticQueryOutcome.Timeout,
                    ObdRawPayloadKind.QueryNotAttempted => DiagnosticQueryOutcome.RequestNotAttempted,
                    _ => DiagnosticQueryOutcome.MalformedResponse,
                };
                queryOutcomes.Add(absentOutcome);
                string pidPart = envelope.ExpectedParameterId.HasValue
                    ? $" PID 0x{envelope.ExpectedParameterId.Value:X2}"
                    : string.Empty;
                string framePart = envelope.ExpectedFrame.HasValue
                    ? $" frame {envelope.ExpectedFrame.Value}"
                    : string.Empty;
                missingInformation.Add($"Query for service 0x{envelope.ServiceId:X2}{pidPart}{framePart} on ECU '{ecuKey}' ended with {absentOutcome} (not proof of no fault; no zero-value replacement).");
                continue;
            }

            byte[] rawBytes = bytes!;
            if (envelope.ServiceId is 0x03 or 0x07 or 0x0A)
            {
                ObdDtcParseResult dtcResult = ObdDtcParser.ParseObdResponse(rawBytes, envelope.SourceEcu, envelope.ServiceId, evRef);
                queryOutcomes.Add(dtcResult.QueryOutcome);
                if (dtcResult.IsMalformed)
                {
                    malformedResponses.Add($"Service 0x{envelope.ServiceId:X2} from '{ecuKey}': {dtcResult.ErrorDetail}");
                }
                else if (dtcResult.QueryOutcome == DiagnosticQueryOutcome.UnrelatedResponse)
                {
                    malformedResponses.Add($"Service 0x{envelope.ServiceId:X2} from '{ecuKey}' received unrelated response: {dtcResult.ErrorDetail}");
                }
                else if (dtcResult.IsNegativeResponse)
                {
                    missingInformation.Add($"Service 0x{envelope.ServiceId:X2} on ECU '{ecuKey}' ended with {dtcResult.QueryOutcome} (nrc=0x{dtcResult.NegativeResponseCode:X2}).");
                }
                else
                {
                    reportedDtcs.AddRange(dtcResult.Codes);
                }
            }
            else if (envelope.ServiceId is 0x01 or 0x02)
            {
                if (rawBytes.Length >= 2 && rawBytes[0] == (byte)(0x40 + envelope.ServiceId) && ObdCapabilityTracker.IsBitmapParameter(rawBytes[1]))
                {
                    if (envelope.ExpectedParameterId.HasValue && rawBytes[1] != envelope.ExpectedParameterId.Value)
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.UnrelatedResponse);
                        malformedResponses.Add($"Service 0x{envelope.ServiceId:X2} from '{ecuKey}' returned bitmap PID 0x{rawBytes[1]:X2}, unrelated to expected PID 0x{envelope.ExpectedParameterId.Value:X2}.");
                    }
                    else if (envelope.ServiceId == 0x02 && envelope.ExpectedFrame.HasValue && (rawBytes.Length < 3 || rawBytes[2] != envelope.ExpectedFrame.Value))
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.UnrelatedResponse);
                        string gotFrame = rawBytes.Length >= 3
                            ? rawBytes[2].ToString(System.Globalization.CultureInfo.InvariantCulture)
                            : "missing";
                        malformedResponses.Add($"Service 0x02 bitmap from '{ecuKey}' carried frame {gotFrame}, unrelated to expected frame {envelope.ExpectedFrame.Value}.");
                    }
                    else if (ObdPidDecoder.TryParseSupportedPidBitmap(rawBytes, out _, out _, out _, out string? maskError))
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.PositiveResponse);
                    }
                    else
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.MalformedResponse);
                        malformedResponses.Add($"Service 0x{envelope.ServiceId:X2} bitmap from '{ecuKey}': {maskError}");
                    }

                    continue;
                }

                if (envelope.ServiceId == 0x01 && rawBytes.Length >= 2 && rawBytes[0] == 0x41 && rawBytes[1] == 0x01)
                {
                    if (envelope.ExpectedParameterId.HasValue && envelope.ExpectedParameterId.Value != 0x01)
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.UnrelatedResponse);
                        malformedResponses.Add($"Service 0x01 PID 0x01 monitor response from '{ecuKey}' is unrelated to expected PID 0x{envelope.ExpectedParameterId.Value:X2}.");
                    }
                    else if (ObdMonitorStatus.TryParse(rawBytes, envelope.SourceEcu, out ObdMonitorStatus? monStatus, out string? monErr, evRef))
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.PositiveResponse);
                        monitorStatuses.Add(monStatus!);
                    }
                    else
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.MalformedResponse);
                        malformedResponses.Add($"Service 0x01 PID 0x01 from '{ecuKey}': {monErr}");
                    }

                    continue;
                }

                if (envelope.ServiceId == 0x02 && rawBytes.Length >= 2 && rawBytes[0] == 0x42 && rawBytes[1] == 0x02)
                {
                    if (envelope.ExpectedParameterId.HasValue && envelope.ExpectedParameterId.Value != 0x02)
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.UnrelatedResponse);
                        malformedResponses.Add($"Service 0x02 PID 0x02 freeze-frame DTC from '{ecuKey}' is unrelated to expected PID 0x{envelope.ExpectedParameterId.Value:X2}.");
                    }
                    else if (ObdPidDecoder.TryDecodeFreezeFrameDtc(rawBytes, envelope.SourceEcu, out byte frameNo, out ParsedDiagnosticTroubleCode? ffDtc, out string? ffErr, evRef))
                    {
                        if (envelope.ExpectedFrame.HasValue && frameNo != envelope.ExpectedFrame.Value)
                        {
                            queryOutcomes.Add(DiagnosticQueryOutcome.UnrelatedResponse);
                            malformedResponses.Add($"Service 0x02 PID 0x02 freeze-frame DTC from '{ecuKey}' carried frame {frameNo}, unrelated to expected frame {envelope.ExpectedFrame.Value}.");
                        }
                        else
                        {
                            queryOutcomes.Add(DiagnosticQueryOutcome.PositiveResponse);
                            if (string.IsNullOrWhiteSpace(envelope.SourceEcu))
                            {
                                missingInformation.Add($"Service 0x02 PID 0x02 freeze-frame DTC (frame {frameNo}) has unknown ECU identity and was not automatically associated with unnamed freeze-frame measurements.");
                            }
                            else
                            {
                                freezeFrameDtcs[(envelope.SourceEcu.Trim(), frameNo)] = (ffDtc, evRef);
                            }
                        }
                    }
                    else
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.MalformedResponse);
                        malformedResponses.Add($"Service 0x02 PID 0x02 from '{ecuKey}': {ffErr}");
                    }

                    continue;
                }

                if (rawBytes.Length >= 2 && rawBytes[0] == (byte)(0x40 + envelope.ServiceId) && rawBytes[1] == 0x03)
                {
                    if (ObdFuelSystemStatus.TryParse(
                        rawBytes,
                        envelope.SourceEcu,
                        out ObdFuelSystemStatus? fsStatus,
                        out string? fsError,
                        out DiagnosticQueryOutcome fsOutcome,
                        evRef,
                        envelope.ServiceId,
                        envelope.ExpectedParameterId,
                        envelope.ExpectedFrame))
                    {
                        queryOutcomes.Add(fsOutcome);
                        fuelSystemStatuses.Add(fsStatus!);
                        capabilityTracker.RecordPositiveObservation(envelope.SourceEcu, envelope.ServiceId, 0x03, evRef);
                    }
                    else
                    {
                        queryOutcomes.Add(fsOutcome);
                        malformedResponses.Add($"Service 0x{envelope.ServiceId:X2} PID 0x03 from '{ecuKey}': {fsError}");
                    }

                    continue;
                }

                if (rawBytes.Length >= 2 && rawBytes[0] == (byte)(0x40 + envelope.ServiceId) && ObdOxygenSensorReading.IsOxygenSensorPid(rawBytes[1]))
                {
                    byte o2Pid = rawBytes[1];
                    if (ObdOxygenSensorReading.TryParse(
                        rawBytes,
                        envelope.SourceEcu,
                        out ObdOxygenSensorReading? o2Reading,
                        out string? o2Error,
                        out DiagnosticQueryOutcome o2Outcome,
                        evRef,
                        envelope.ServiceId,
                        envelope.ExpectedParameterId,
                        envelope.ExpectedFrame))
                    {
                        if (!ObdOxygenSensorReading.IsNarrowbandPid(o2Pid))
                        {
                            queryOutcomes.Add(o2Outcome);
                        }

                        oxygenSensorReadings.Add(o2Reading!);
                        capabilityTracker.RecordPositiveObservation(envelope.SourceEcu, envelope.ServiceId, o2Pid, evRef);
                    }
                    else
                    {
                        queryOutcomes.Add(o2Outcome);
                        malformedResponses.Add($"Service 0x{envelope.ServiceId:X2} PID 0x{o2Pid:X2} from '{ecuKey}': {o2Error}");
                    }

                    // A narrow-range reply also stays in the measurement list below, as it always has; the sensor list
                    // shows the decoded reading instead of an undecoded row.
                    if (!ObdOxygenSensorReading.IsNarrowbandPid(o2Pid))
                    {
                        continue;
                    }
                }

                byte? actualPid = rawBytes.Length >= 2 && rawBytes[0] is 0x41 or 0x42 ? rawBytes[1] : envelope.ExpectedParameterId;
                CapabilityAvailability? declaredAvail = actualPid.HasValue
                    ? capabilityTracker.GetDeclaredAvailability(envelope.SourceEcu, envelope.ServiceId, actualPid.Value)
                    : null;

                DecodedDiagnosticMeasurement decoded = ObdPidDecoder.DecodeResponse(
                    rawBytes,
                    envelope.SourceEcu,
                    supportedPidMask: null,
                    expectedPid: envelope.ExpectedParameterId,
                    expectedService: envelope.ServiceId,
                    expectedFrame: envelope.ExpectedFrame,
                    declaredAvailability: declaredAvail,
                    evidenceReference: evRef);
                IReadOnlyList<DecodedDiagnosticMeasurement> others = ObdPidDecoder.AdditionalSensors(decoded);
                // A sensor the module says it does not have is left out, not listed as a value that failed. For an item
                // with one or two sensors, a reply with none keeps the line that says so.
                bool absent = decoded is { Availability: CapabilityAvailability.Supported, Validity: SampleValidity.Missing };
                if (!(absent && (decoded.ParameterId is 0x78 or 0x79 or 0x7C || (decoded.ParameterId is 0x66 or 0x67 && others.Count > 0))))
                {
                    decodedMeasurements.Add(decoded);
                }

                decodedMeasurements.AddRange(others);

                queryOutcomes.Add(decoded.QueryOutcome);

                if (rawBytes.Length >= 2 && rawBytes[0] == (byte)(0x40 + envelope.ServiceId))
                {
                    capabilityTracker.RecordPositiveObservation(envelope.SourceEcu, envelope.ServiceId, rawBytes[1], evRef);
                }

                if (decoded.QueryOutcome == DiagnosticQueryOutcome.UnrelatedResponse)
                {
                    malformedResponses.Add($"Service 0x{envelope.ServiceId:X2} from '{ecuKey}' received unrelated response: {decoded.FailureReason}");
                }
                else if (decoded.Validity == SampleValidity.Invalid)
                {
                    malformedResponses.Add($"Service 0x{envelope.ServiceId:X2} from '{ecuKey}': {decoded.FailureReason}");
                }
                else if (decoded.Availability == CapabilityAvailability.Unsupported)
                {
                    missingInformation.Add($"{decoded.SignalId} on ECU '{ecuKey}' is Unsupported ({decoded.FailureReason}).");
                }
                else if (decoded.Validity == SampleValidity.Missing && DiagnosticSensorCatalogBuilder.DescribeState(decoded) is null)
                {
                    missingInformation.Add($"{decoded.SignalId} on ECU '{ecuKey}' is Missing ({decoded.FailureReason}).");
                }
            }
            else if (envelope.ServiceId == 0x18)
            {
                ObdDtcParseResult kwp = KwpDtcDecoder.Parse(rawBytes, envelope.SourceEcu, evRef);
                queryOutcomes.Add(kwp.QueryOutcome);
                if (kwp.IsMalformed)
                {
                    malformedResponses.Add($"KWP Service 0x18 from '{ecuKey}': {kwp.ErrorDetail}");
                }
                else if (kwp.QueryOutcome != DiagnosticQueryOutcome.PositiveResponse)
                {
                    missingInformation.Add($"KWP Service 0x18 on ECU '{ecuKey}' ended with {kwp.QueryOutcome}: {kwp.ErrorDetail}");
                }
                else
                {
                    reportedDtcs.AddRange(kwp.Codes);
                }
            }
            else if (envelope.ServiceId == 0x19 && UdsDtcRecordDecoder.Handles(rawBytes, envelope.ExpectedSubFunction))
            {
                UdsDtcRecordResult saved = UdsDtcRecordDecoder.Parse(
                    rawBytes, envelope.SourceEcu, envelope.ExpectedSubFunction, definitionValidation, evRef);
                queryOutcomes.Add(saved.Outcome);
                if (saved.Outcome is DiagnosticQueryOutcome.MalformedResponse or DiagnosticQueryOutcome.UnrelatedResponse)
                {
                    malformedResponses.Add($"UDS Service 0x19 from '{ecuKey}': {saved.ErrorDetail}");
                }
                else if (saved.Outcome != DiagnosticQueryOutcome.PositiveResponse)
                {
                    missingInformation.Add($"UDS Service 0x19 on ECU '{ecuKey}' ended with {saved.Outcome}: {saved.ErrorDetail}");
                }

                dtcRecords.AddRange(saved.Records);
            }
            else if (envelope.ServiceId == 0x19)
            {
                ObdDtcParseResult udsDtcResult = WwhObdDtcDecoder.Handles(rawBytes)
                    ? WwhObdDtcDecoder.Parse(rawBytes, envelope.SourceEcu, envelope.ExpectedSubFunction, evRef)
                    : UdsEnhancedDecoder.ParseReadDtcInformation(rawBytes, envelope.SourceEcu, envelope.ExpectedSubFunction, evRef);
                queryOutcomes.Add(udsDtcResult.QueryOutcome);
                if (udsDtcResult.IsMalformed || udsDtcResult.QueryOutcome == DiagnosticQueryOutcome.UnrelatedResponse)
                {
                    malformedResponses.Add($"UDS Service 0x19 from '{ecuKey}': {udsDtcResult.ErrorDetail}");
                }
                else if (udsDtcResult.IsNegativeResponse || udsDtcResult.QueryOutcome == DiagnosticQueryOutcome.UnsupportedOperation)
                {
                    missingInformation.Add($"UDS Service 0x19 on ECU '{ecuKey}' ended with {udsDtcResult.QueryOutcome}: {udsDtcResult.ErrorDetail}");
                }
                else
                {
                    reportedDtcs.AddRange(udsDtcResult.Codes);
                    foreach (ParsedDiagnosticTroubleCode code in udsDtcResult.Codes)
                    {
                        if (!string.IsNullOrWhiteSpace(code.UnsupportedStatusBitsNote))
                        {
                            missingInformation.Add($"DTC {code.DisplayCode} from '{ecuKey}': {code.UnsupportedStatusBitsNote}");
                        }
                    }

                    if (!udsDtcResult.SupportedNotDetectedCodes.IsDefaultOrEmpty)
                    {
                        missingInformation.Add($"UDS 0x19 0x0A from '{ecuKey}' reported {udsDtcResult.SupportedNotDetectedCodes.Length} supported-only (inactive) DTC identifier(s), kept excluded from detected fault list.");
                    }
                }
            }
            else if (envelope.ServiceId is 0x21 or 0x22)
            {
                ImmutableArray<DecodedDiagnosticMeasurement> didResults = envelope.ServiceId == 0x21
                    ? UdsEnhancedDecoder.DecodeReadDataByLocalIdentifier(
                        rawBytes, envelope.SourceEcu, envelope.ExpectedIdentifier16, definitionValidation, evRef)
                    : UdsEnhancedDecoder.DecodeReadDataByIdentifier(
                        rawBytes, envelope.SourceEcu, envelope.ExpectedIdentifier16, definitionValidation, evRef);
                foreach (DecodedDiagnosticMeasurement didMeas in didResults)
                {
                    decodedMeasurements.Add(didMeas);
                    queryOutcomes.Add(didMeas.QueryOutcome);
                    if (didMeas.Validity == SampleValidity.Invalid)
                    {
                        malformedResponses.Add($"Service 0x{envelope.ServiceId:X2} from '{ecuKey}': {didMeas.FailureReason}");
                    }
                    else if (didMeas.Validity == SampleValidity.Missing && !string.IsNullOrWhiteSpace(didMeas.FailureReason))
                    {
                        missingInformation.Add(didMeas.FailureReason);
                    }
                }
            }
            else if (envelope.ServiceId == 0x06)
            {
                if (rawBytes.Length >= 1 && rawBytes[0] == 0x7F)
                {
                    ObdDtcParseResult nrcCheck = ObdDtcParser.ParseObdResponse(rawBytes, envelope.SourceEcu, 0x06, evRef);
                    queryOutcomes.Add(nrcCheck.QueryOutcome);
                    if (nrcCheck.QueryOutcome == DiagnosticQueryOutcome.UnrelatedResponse || nrcCheck.IsMalformed)
                    {
                        malformedResponses.Add($"Service 0x06 from '{ecuKey}': {nrcCheck.ErrorDetail}");
                    }
                    else
                    {
                        missingInformation.Add($"Service 0x06 on ECU '{ecuKey}' ended with {nrcCheck.QueryOutcome} (nrc=0x{nrcCheck.NegativeResponseCode:X2}).");
                    }
                }
                else if (rawBytes.Length >= 1 && rawBytes[0] is >= 0x41 and <= 0x4A && rawBytes[0] != 0x46)
                {
                    queryOutcomes.Add(DiagnosticQueryOutcome.UnrelatedResponse);
                    malformedResponses.Add($"Service 0x06 from '{ecuKey}' received positive response for unrelated service 0x{rawBytes[0] - 0x40:X2}.");
                }
                else if (rawBytes.Length == 6 && rawBytes[0] == 0x46 && rawBytes[1] % 0x20 == 0)
                {
                    queryOutcomes.Add(DiagnosticQueryOutcome.PositiveResponse); // Which monitors exist, not a result.
                }
                else if (ObdMonitorTestResult.TryParseResponse(rawBytes, envelope.SourceEcu, out ImmutableArray<ObdMonitorTestResult> s06Results, out string? s06Err, evRef))
                {
                    if (envelope.ExpectedParameterId.HasValue && s06Results.Any(r => r.MonitorId != envelope.ExpectedParameterId.Value))
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.UnrelatedResponse);
                        malformedResponses.Add($"Service 0x06 from '{ecuKey}' returned monitor ID(s) not matching expected MID 0x{envelope.ExpectedParameterId.Value:X2}.");
                    }
                    else
                    {
                        queryOutcomes.Add(DiagnosticQueryOutcome.PositiveResponse);
                        monitorTestResults.AddRange(s06Results);
                    }
                }
                else
                {
                    queryOutcomes.Add(DiagnosticQueryOutcome.MalformedResponse);
                    malformedResponses.Add($"Service 0x06 from '{ecuKey}': {s06Err}");
                }
            }
            else if (envelope.ServiceId == 0x09 && ObdCalibrationId.TryParseResponse(rawBytes, envelope.SourceEcu, out ImmutableArray<ObdCalibrationId> ids, evRef))
            {
                queryOutcomes.Add(DiagnosticQueryOutcome.PositiveResponse);
                calibrationIds.AddRange(ids);
            }
            else
            {
                queryOutcomes.Add(DiagnosticQueryOutcome.UnsupportedOperation);
                missingInformation.Add($"Service 0x{envelope.ServiceId:X2} on ECU '{ecuKey}' is not decoded by the current offline slice.");
            }
        }

        KeepRecordedBytes(mappedReferences, decodedMeasurements, monitorStatuses, fuelSystemStatuses, oxygenSensorReadings);

        // Build explicit freeze-frame associations keyed by named ECU + frame; never merge unknown ECUs together.
        var freezeAssociations = ImmutableArray.CreateBuilder<DiagnosticFreezeFrameAssociation>();
        DecodedDiagnosticMeasurement[] freezeMeasurements = decodedMeasurements
            .Where(m => m.ServiceId == 0x02 && m.FrameNumber.HasValue)
            .ToArray();
        var namedFfGroups = freezeMeasurements
            .Where(m => !string.IsNullOrWhiteSpace(m.SourceEcu))
            .GroupBy(m => (Ecu: m.SourceEcu!.Trim(), Frame: m.FrameNumber!.Value));
        foreach (var g in namedFfGroups)
        {
            freezeFrameDtcs.TryGetValue(g.Key, out (ParsedDiagnosticTroubleCode? Dtc, DiagnosticEvidenceReference? Ref) ffInfo);
            freezeAssociations.Add(new DiagnosticFreezeFrameAssociation(
                g.Key.Ecu,
                g.Key.Frame,
                ffInfo.Dtc,
                [.. g],
                ffInfo.Ref));
        }

        DecodedDiagnosticMeasurement[] unnamedFf = freezeMeasurements
            .Where(m => string.IsNullOrWhiteSpace(m.SourceEcu))
            .ToArray();
        foreach (DecodedDiagnosticMeasurement m in unnamedFf)
        {
            freezeAssociations.Add(new DiagnosticFreezeFrameAssociation(
                null,
                m.FrameNumber!.Value,
                null,
                [m],
                null));
        }

        // CAR-72: PIDs 4F and 50 let a car change the scale of some values. They are not applied, so say so.
        if (decodedMeasurements.Any(SetsOwnScale))
        {
            missingInformation.Add("This car reports its own largest values (PID 4F or 50). Pressure, air flow and oxygen " +
                "sensor numbers are shown with the usual scale and may be wrong.");
        }

        if (unnamedFf.Length > 0)
        {
            missingInformation.Add("One or more Service 0x02 freeze-frame measurements have unknown ECU identity and were kept separate without merging.");
        }

        foreach (ParsedDiagnosticTroubleCode dtc in reportedDtcs)
        {
            DiagnosticKnowledgeEntry? entry = CarKnowledge.For(effectiveProfile).Lookup(dtc.BaseCode, dtc.Namespace);
            if (entry is not null)
            {
                if (matchedCodes.Add(entry.Code))
                {
                    knowledgeMatches.Add(entry);
                    furtherInvestigation.AddRange(entry.RecommendedInvestigations);
                }
            }
            else
            {
                string kindLabel = dtc.Namespace switch
                {
                    DtcNamespace.ManufacturerSpecific => "manufacturer-specific code",
                    DtcNamespace.Reserved => "SAE-reserved code",
                    _ => "unmapped standardized code",
                };
                missingInformation.Add($"No verified diagnostic knowledge entry exists locally for {dtc.DisplayCode} ({kindLabel}); description remains unknown.");
                furtherInvestigation.Add($"Research {dtc.DisplayCode} using verified OEM repair documentation for the exact vehicle/ECU before acting.");
            }
        }

        // The demonstration limits are invented, so they may only judge invented data. Unknown counts as real.
        DiagnosticRuleEvaluationResult ruleResult = sessionOrigin == EvidenceOrigin.Synthetic
            ? SyntheticSensorAnomalyRules.EvaluateWithContext(decodedMeasurements, reportedDtcs)
            : new DiagnosticRuleEvaluationResult([], decodedMeasurements.Count == 0
                ? []
                : [$"Demonstration rules did not run: they are only for synthetic data, and the origin of this data is {sessionOrigin}."]);

        foreach (DiagnosticAnomalyFinding finding in ruleResult.Findings)
        {
            missingInformation.AddRange(finding.MissingEvidence);
        }

        var researchPlans = ImmutableArray.CreateBuilder<DiagnosticResearchPlan>();
        if (reportedDtcs.Count > 0)
        {
            foreach (string code in reportedDtcs.Select(static d => d.BaseCode).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                DiagnosticKnowledgeEntry? entry = knowledgeMatches.FirstOrDefault(k => string.Equals(k.Code, code, StringComparison.OrdinalIgnoreCase));
                IEnumerable<string> signals = entry?.RelatedSignals.AsEnumerable() ?? decodedMeasurements.Select(static m => m.SignalId);
                researchPlans.Add(DiagnosticResearchPlan.CreateOfflinePlan(effectiveProfile, code, signals));
            }
        }
        else if (ruleResult.Findings.Length > 0)
        {
            researchPlans.Add(DiagnosticResearchPlan.CreateOfflinePlan(
                effectiveProfile,
                targetDtc: null,
                decodedMeasurements.Select(static m => m.SignalId)));
        }

        if (definitionValidation is not null && !VehicleDefinitionEvaluator.AllowsDecoding(definitionValidation.ApplicabilityStatus))
        {
            missingInformation.Add($"Active vehicle definition pack cannot decode sensor values ({definitionValidation.ApplicabilityStatus}): {definitionValidation.ApplicabilitySummary}");
        }

        if (!effectiveProfile.IsVerified)
        {
            missingInformation.Add("Vehicle and ECU applicability profile is unverified or unknown; OEM-specific DIDs, circuits, and thresholds are not confirmed.");
        }

        if (!clockSegments.IsDefaultOrEmpty && clockSegments.Any(static s => string.Equals(s.ClockKind, "import-no-time", StringComparison.Ordinal)))
        {
            missingInformation.Add("Imported CSV recording lacks reliable timestamps (import-no-time); measurements stay inspectable without continuous time-series claims.");
        }

        if (reportedDtcs.Count == 0 && malformedResponses.Count == 0)
        {
            limitations.Add("Absence of reported DTCs does not prove a healthy or roadworthy vehicle.");
        }

        limitations.Add("Potential causes are hypotheses, not confirmed component failures; do not replace parts solely from a DTC.");
        limitations.Add("Numeric confidence scores are intentionally omitted; evidence quality and missing checks are reported explicitly.");
        limitations.Add("No physical hardware, serial port, or CAN bus was accessed during this offline investigation.");

        var report = new DiagnosticInvestigationReport(
            effectiveProfile,
            observedResponses.ToImmutable(),
            reportedDtcs.ToImmutable(),
            knowledgeMatches.ToImmutable(),
            decodedMeasurements.ToImmutable(),
            malformedResponses.ToImmutable(),
            ruleResult.Findings,
            [.. missingInformation.Distinct(StringComparer.Ordinal)],
            [.. furtherInvestigation.Distinct(StringComparer.Ordinal)],
            [.. limitations.Distinct(StringComparer.Ordinal)],
            sessionId,
            evidenceDigest,
            capabilityTracker.BuildSummaries(),
            [.. capabilityTracker.Conflicts],
            freezeAssociations.ToImmutable(),
            monitorStatuses.ToImmutable(),
            monitorTestResults.ToImmutable(),
            researchPlans.ToImmutable(),
            queryOutcomes.ToImmutable(),
            ruleResult.InconclusiveAssessments,
            isPartialAnalysis,
            isPartialAnalysis ? string.Join("; ", partialReasons) : null,
            fuelSystemStatuses.ToImmutable(),
            oxygenSensorReadings.ToImmutable(),
            clockSegments.IsDefault ? [] : clockSegments,
            lossGapAppendIndices.IsDefault ? [] : lossGapAppendIndices,
            importedMeasurements.IsDefault ? [] : importedMeasurements,
            totalPersistedSampleCount,
            acquisitionSummary,
            definitionValidation,
            analysisWindowStart,
            analysisWindowMaxSamples,
            calibrationIds.ToImmutable());
        report = report with { DtcRecords = dtcRecords.ToImmutable(), AdapterVoltages = adapterVoltages.IsDefault ? [] : adapterVoltages };
        report = report with { ExplicitLimitations = [.. report.ExplicitLimitations, .. VehicleFingerprinter.Build(report).Warnings] };
        report = report with { DerivedSignals = DerivedSignalEvaluator.Evaluate(report, report.AdapterVoltages) };
        return report with { ProductionRules = ProductionRuleEngine.Evaluate(report, ruleThresholds, priorMonitorResults, wheelSpeeds) };
    }

    /// <summary>The vehicle number by service 09 item 02, or by identifier F190 or F802.</summary>
    private static bool AnswersAVehicleNumberRead(DiagnosticResponseEnvelope envelope)
    {
        string hex = envelope.RawHex.Replace(" ", string.Empty, StringComparison.Ordinal);
        return (envelope.ServiceId == 0x22
                && ((envelope.ExpectedIdentifier16 is { } asked && EnhancedReadGuard.IsVehicleNumber(asked))
                    || hex.StartsWith("62F190", StringComparison.OrdinalIgnoreCase)
                    || hex.StartsWith("62F802", StringComparison.OrdinalIgnoreCase)))
            || (envelope.ServiceId == 0x09 && hex.StartsWith("4902", StringComparison.Ordinal));
    }

    // Decoded in the Service 01 shape; what is kept is what the module sent.
    private static void KeepRecordedBytes(
        HashSet<DiagnosticEvidenceReference> mapped,
        ImmutableArray<DecodedDiagnosticMeasurement>.Builder measurements,
        ImmutableArray<ObdMonitorStatus>.Builder monitors,
        ImmutableArray<ObdFuelSystemStatus>.Builder fuelSystems,
        ImmutableArray<ObdOxygenSensorReading>.Builder oxygenSensors)
    {
        if (mapped.Count == 0)
        {
            return;
        }

        bool WasMapped(DiagnosticEvidenceReference? reference) => reference is not null && mapped.Contains(reference);
        for (int i = 0; i < measurements.Count; i++)
        {
            if (WasMapped(measurements[i].EvidenceReference))
            {
                measurements[i] = measurements[i] with { RawResponseHex = ObdOnUdsDidMapper.ToRecordedHex(measurements[i].RawResponseHex) };
            }
        }

        for (int i = 0; i < monitors.Count; i++)
        {
            if (WasMapped(monitors[i].EvidenceReference))
            {
                monitors[i] = monitors[i] with { RawResponseHex = ObdOnUdsDidMapper.ToRecordedHex(monitors[i].RawResponseHex) };
            }
        }

        for (int i = 0; i < fuelSystems.Count; i++)
        {
            if (WasMapped(fuelSystems[i].EvidenceReference))
            {
                fuelSystems[i] = fuelSystems[i] with { RawResponseHex = ObdOnUdsDidMapper.ToRecordedHex(fuelSystems[i].RawResponseHex) };
            }
        }

        for (int i = 0; i < oxygenSensors.Count; i++)
        {
            if (WasMapped(oxygenSensors[i].EvidenceReference))
            {
                oxygenSensors[i] = oxygenSensors[i] with { RawResponseHex = ObdOnUdsDidMapper.ToRecordedHex(oxygenSensors[i].RawResponseHex) };
            }
        }
    }

    internal static bool SetsOwnScale(DecodedDiagnosticMeasurement m) => m.ServiceId == 0x01 && m.ServiceReplyHex.Length == 12
        && ((m.ParameterId == 0x4F && m.ServiceReplyHex[4..] != "00000000")
            || (m.ParameterId == 0x50 && m.ServiceReplyHex.Substring(4, 2) != "00"));

    internal static bool TryDecodeHex(string? hex, out byte[] bytes, out string? error)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(hex))
        {
            error = "Hex payload is empty.";
            return false;
        }

        string compact = string.Concat(hex.Where(static ch => !char.IsWhiteSpace(ch)));
        if ((compact.Length & 1) != 0)
        {
            error = $"Hex payload length {compact.Length} is odd.";
            return false;
        }

        try
        {
            bytes = Convert.FromHexString(compact);
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
