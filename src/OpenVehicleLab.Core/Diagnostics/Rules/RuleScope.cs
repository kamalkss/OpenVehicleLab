using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Derived;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>Everything one named ECU said on one clock. A rule only ever sees one scope, so two ECUs or two clocks cannot meet.</summary>
internal sealed class RuleScope(DerivedSignalScope live)
{
    /// <summary>Live readings only. Freeze-frame readings are in <see cref="FreezeReadings"/>.</summary>
    public DerivedSignalScope Live { get; } = live;

    public string Ecu => Live.Ecu;

    public int SegmentId => Live.SegmentId;

    public List<DerivedSignalSample> Derived { get; } = [];

    public List<ObdMonitorTestResult> SelfTests { get; } = [];

    public List<ObdMonitorStatus> LampStatuses { get; } = [];

    /// <summary>Complete Service 03 answers, including those that list no code.</summary>
    public List<(ImmutableArray<string> Codes, DiagnosticEvidenceReference Reference)> StoredCodeLists { get; } = [];

    public List<(byte Frame, DecodedDiagnosticMeasurement Reading)> FreezeReadings { get; } = [];

    public List<ObdCapabilityConflict> SupportConflicts { get; } = [];

    /// <summary>Replies to PID 4F or 50, with whether the car sets its own scale.</summary>
    public List<(byte Pid, bool OwnScale, DiagnosticEvidenceReference Reference)> ScaleReplies { get; } = [];

    public bool HasSupportList { get; set; }

    public IReadOnlyList<DerivedInputReading> Get(string signalId) => Live.Get(signalId);
}
