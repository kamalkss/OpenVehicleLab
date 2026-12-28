using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using OpenVehicleLab.Core.Diagnostics.FreezeFrames;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Export;

/// <summary>
/// One recording as a single web page: no scripts, and nothing loaded from anywhere. It follows the rule of
/// <see cref="ShareSafeSummary"/>: no raw replies, addresses, paths, session ID or calibration ID. Every text from the
/// recording is encoded.
/// </summary>
public static class HtmlReportWriter
{
    internal const int MaxRows = 300;

    private const string Style = """
        :root{color-scheme:light}
        body{margin:0 auto;max-width:1080px;padding:28px 24px;background:#fff;color:#1c2b2f;font:15px/1.5 "Segoe UI",system-ui,sans-serif}
        h1{margin:0 0 4px;font-size:28px;color:#0b6e62}
        h2{margin:32px 0 8px;font-size:20px;color:#0b6e62;break-after:avoid}
        h3{margin:0 0 4px;font-size:16px}
        p{margin:6px 0}
        .muted{color:#52646a}
        .note{margin:12px 0;padding:10px 14px;border-left:5px solid #b26a00;background:#fff3dc}
        table{width:100%;border-collapse:collapse;margin:8px 0;font-size:14px}
        th,td{padding:6px 9px;border-bottom:1px solid #dbe2e4;text-align:left;vertical-align:top;overflow-wrap:break-word}
        th{background:#eef3f4}
        td.n,th.n{text-align:right;white-space:nowrap;font-variant-numeric:tabular-nums}
        thead{display:table-header-group}
        tr,figure,.finding{break-inside:avoid}
        .finding{margin:10px 0;padding:10px 14px;border:1px solid #dbe2e4;border-radius:6px}
        .graphs{display:grid;grid-template-columns:repeat(auto-fit,minmax(440px,1fr));gap:14px}
        figure{margin:0;padding:10px 12px;border:1px solid #dbe2e4;border-radius:6px}
        figcaption{font-size:14px}
        svg{display:block;width:100%;height:auto}
        svg text{font-size:12px;fill:#52646a}
        @media print{body{padding:0;font-size:12px}table{font-size:11px}.graphs{grid-template-columns:1fr 1fr}
        *{print-color-adjust:exact;-webkit-print-color-adjust:exact}}
        """;

    public static void Write(SessionReport session, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(output);
        ImmutableArray<ReportReading> readings = ReportReading.From(session.Report);
        ImmutableArray<DiagnosticSensorCatalogRow> rows =
            [.. DiagnosticSensorCatalogBuilder.Build(session.Report).Where(static r => r.ServiceId != 0x09)];

        output.WriteLine("<!DOCTYPE html>");
        output.WriteLine("<html lang=\"en\"><head><meta charset=\"utf-8\"/>");
        output.WriteLine("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\"/>");
        output.WriteLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"/>");
        output.WriteLine($"<title>OpenVehicleLab recording report</title><style>{Style}{HtmlCheckUpBlock.Style}</style></head><body>");
        WriteHeading(session, readings, output);
        HtmlCheckUpBlock.Write(CheckUpBuilder.Build(session), output);
        WriteSavedRecords(session.Report, output);
        WriteNotRead(session, rows, output);
        WriteSensors(rows, output);
        WriteGraphs(readings, session.Report, output);
        WriteUnmeasured(rows, output);
        output.WriteLine("</body></html>");
    }

    private static void WriteHeading(SessionReport session, ImmutableArray<ReportReading> readings, TextWriter output)
    {
        output.WriteLine("<h1>Recording report</h1>");
        var facts = new List<string> { "Source: " + session.Source };
        if (session.RecordedUtc is { } time)
        {
            facts.Add(string.Create(CultureInfo.InvariantCulture, $"Recorded: {time.UtcDateTime:d MMMM yyyy, HH:mm} UTC"));
        }

        double[] times = [.. readings.Where(static r => r.Seconds is not null).Select(static r => r.Seconds!.Value)];
        if (times.Length > 1 && readings.Select(static r => r.ClockSegment).Distinct().Count() == 1)
        {
            facts.Add(string.Create(CultureInfo.InvariantCulture, $"Length: {Duration(times.Max() - times.Min())}"));
        }

        facts.Add("Recording state: " + session.Completeness);
        output.WriteLine($"<p class=\"muted\">{string.Join(" &#183; ", facts.Select(Text))}</p>");
        output.WriteLine(session.AppliedThresholds?.Thresholds is { IsDefaultOrEmpty: false } limits && limits.Any(static t => t.IsCited)
            ? "<p class=\"muted\">Made from the saved recording. Includes cited limits loaded in the app. Codes typed by hand are not included.</p>"
            : "<p class=\"muted\">Made from the saved recording only. Codes typed by hand and limits loaded in the app are not included.</p>");
        if (session.Completeness != nameof(CompletenessStatus.Complete))
        {
            output.WriteLine("<p class=\"muted\">Not complete: the app had to end the reading, by Stop or its time limit, or some readings are missing.</p>");
        }

        if (session.Report.IsPartialAnalysis)
        {
            output.WriteLine("<p class=\"note\"><b>Only part of this recording was analysed.</b> The numbers and graphs here may miss readings or codes. The recording itself was not changed.</p>");
        }

        if (session.Report.DamagedRepliesNote is { } damaged)
        {
            output.WriteLine($"<p class=\"muted\">{damaged}</p>");
        }
    }

    private static void WriteNotRead(SessionReport session, ImmutableArray<DiagnosticSensorCatalogRow> rows, TextWriter output)
    {
        output.WriteLine("<h2>What was read</h2><table><tbody>");
        foreach ((byte service, string name) in ShareSafeSummary.FaultReads)
        {
            output.WriteLine($"<tr><td>{name} fault codes</td><td>{ShareSafeSummary.DescribeFaultRead(session.FaultReads, service, session.Report.Answers)}</td></tr>");
        }

        int unmeasured = rows.Count(static r => !IsMeasured(r));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"<tr><td>Sensors with a value</td><td>{rows.Length - unmeasured}</td></tr>"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"<tr><td>Sensors without a value</td><td>{unmeasured}</td></tr>"));
        output.WriteLine("</tbody></table><p class=\"muted\">Only standard engine and transmission items are asked. ABS, airbag, body and other modules were not asked.</p>");
    }

    internal static void WriteList(string title, ImmutableArray<string> items, TextWriter output)
    {
        if (!items.IsDefaultOrEmpty)
        {
            output.WriteLine($"<p><b>{title}</b></p><ul>{string.Concat(items.Select(static i => $"<li>{Text(i)}</li>"))}</ul>");
        }
    }

    private static void WriteSensors(ImmutableArray<DiagnosticSensorCatalogRow> rows, TextWriter output)
    {
        output.WriteLine("<h2>All sensors</h2>");
        WriteRows(rows.Where(static r => IsMeasured(r) && r.FrameNumber is null), "No live value was recorded.", output);
        DiagnosticSensorCatalogRow[] frozen = [.. rows.Where(static r => IsMeasured(r) && r.FrameNumber is not null)];
        if (frozen.Length > 0)
        {
            output.WriteLine("<h2>Freeze frame</h2><p class=\"muted\">Values the car saved when it set a fault code. They are not live.</p>");
            WriteRows(frozen, string.Empty, output);
        }
    }

    private static void WriteSavedRecords(DiagnosticInvestigationReport report, TextWriter output)
    {
        foreach (MultiFreezeFrameTimeline timeline in MultiFreezeFrameBuilder.Build(report))
        {
            output.WriteLine($"<h2>Saved records of {Text(timeline.DisplayCode)}, module {Text(ShareSafeSummary.Module(timeline.SourceEcu))}</h2>"
                + "<p class=\"muted\">One column for each record number. A record number is not a time.</p>");
            output.Write("<table><thead><tr><th>Sensor</th><th>Unit</th>");
            foreach (FreezeFrameSnapshotRow frame in timeline.Frames)
            {
                output.Write(string.Create(CultureInfo.InvariantCulture, $"<th class=\"n\">Record {frame.RecordNumber}</th>"));
            }

            output.WriteLine("<th class=\"n\">Last less first</th></tr></thead><tbody>");
            foreach (FreezeFrameSignalDelta signal in timeline.Signals)
            {
                output.Write($"<tr><td>{Text(DiagnosticSensorCatalogBuilder.FormatSignalName(signal.SignalId))}</td><td>{Text(signal.Unit)}</td>");
                foreach (FreezeFrameSnapshotRow frame in timeline.Frames)
                {
                    string value = signal.ValuesByRecord.TryGetValue(frame.RecordNumber, out decimal found)
                        ? found.ToString("0.############", CultureInfo.InvariantCulture)
                        : "-";
                    output.Write($"<td class=\"n\">{value}</td>");
                }

                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"<td class=\"n\">{signal.SignedDelta:+0.############;-0.############;0}</td></tr>"));
            }

            output.WriteLine("</tbody></table>");
        }
    }

    private static void WriteUnmeasured(ImmutableArray<DiagnosticSensorCatalogRow> rows, TextWriter output)
    {
        DiagnosticSensorCatalogRow[] without = [.. rows.Where(static r => !IsMeasured(r))];
        if (without.Length > 0)
        {
            output.WriteLine("<h2>Sensors without a value</h2><table><thead><tr><th>Sensor</th><th>Module</th><th>State</th></tr></thead><tbody>");
            DiagnosticSensorCatalogRow[] listed = [.. without.Where(static r => r.AvailabilityState != DiagnosticSensorAvailabilityState.Unsupported)];
            foreach (DiagnosticSensorCatalogRow row in listed.Take(MaxRows))
            {
                output.WriteLine($"<tr><td>{Text(row.DisplayName)}</td><td>{Text(ShareSafeSummary.Module(row.SourceEcu))}</td><td>{Text(row.AvailabilityDisplay)}</td></tr>");
            }

            foreach ((string module, string names, int count) in ShareSafeSummary.NotOfferedByModule(without))
            {
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"<tr><td>{Text(names)}</td><td>{Text(module)}</td><td>{count} the car says it does not have</td></tr>"));
            }

            output.WriteLine("</tbody></table>");
            WriteLeftOut(listed.Length, output);
        }
    }

    private static void WriteRows(IEnumerable<DiagnosticSensorCatalogRow> rows, string whenEmpty, TextWriter output)
    {
        DiagnosticSensorCatalogRow[] all = [.. rows];
        if (all.Length == 0)
        {
            output.WriteLine($"<p>{whenEmpty}</p>");
            return;
        }

        // Values in words get their own table, so that they do not squeeze the numbers.
        DiagnosticSensorCatalogRow[] numbers = [.. all.Where(static r => r.Unit != ReportReading.StateUnit)];
        if (numbers.Length > 0)
        {
            output.WriteLine("<table><thead><tr><th>Sensor</th><th>Module</th><th class=\"n\">Latest</th><th class=\"n\">Lowest</th><th class=\"n\">Highest</th><th>Unit</th><th class=\"n\">Readings</th></tr></thead><tbody>");
            foreach (DiagnosticSensorCatalogRow row in numbers.Take(MaxRows))
            {
                output.WriteLine(
                    $"<tr><td>{Text(row.DisplayName)}</td><td>{Text(ShareSafeSummary.Module(row.SourceEcu))}</td><td class=\"n\">{Text(row.ValueDisplay)}</td>" +
                    $"<td class=\"n\">{Text(row.MinValueDisplay)}</td><td class=\"n\">{Text(row.MaxValueDisplay)}</td><td>{Text(row.Unit)}</td>" +
                    string.Create(CultureInfo.InvariantCulture, $"<td class=\"n\">{row.ObservationCount}</td></tr>"));
            }

            output.WriteLine("</tbody></table>");
            WriteLeftOut(numbers.Length, output);
        }

        DiagnosticSensorCatalogRow[] states = [.. all.Where(static r => r.Unit == ReportReading.StateUnit)];
        if (states.Length > 0)
        {
            output.WriteLine("<table><thead><tr><th>State</th><th>Module</th><th>Latest</th></tr></thead><tbody>");
            foreach (DiagnosticSensorCatalogRow row in states.Take(MaxRows))
            {
                output.WriteLine($"<tr><td>{Text(row.DisplayName)}</td><td>{Text(ShareSafeSummary.Module(row.SourceEcu))}</td><td>{Text(row.ValueDisplay)}</td></tr>");
            }

            output.WriteLine("</tbody></table>");
            WriteLeftOut(states.Length, output);
        }
    }

    internal static void WriteLeftOut(int count, TextWriter output)
    {
        if (count > MaxRows)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"<p class=\"muted\">{count - MaxRows} more rows are not shown.</p>"));
        }
    }

    private static void WriteGraphs(ImmutableArray<ReportReading> readings, DiagnosticInvestigationReport report, TextWriter output)
    {
        ImmutableArray<long> losses = report.LossGapAppendIndices;
        ILookup<int, SessionEventBookmark> marks = (report.Bookmarks.IsDefault ? [] : report.Bookmarks)
            .Where(static b => b.Seconds is not null).ToLookup(static b => b.ClockSegmentId);
        bool marked = false;
        output.WriteLine("<h2>Graphs</h2><div class=\"graphs\">");
        int drawn = 0;
        int possible = 0;
        foreach (var sensor in readings
            .Where(static r => !r.IsFreezeFrame && r.Seconds is not null)
            .GroupBy(static r => (r.Sensor, r.Module, r.Unit, r.ClockSegment)))
        {
            ReportGraph? graph = ReportGraph.Create([.. sensor], losses.IsDefault ? [] : losses);
            if (graph is null || ++possible > MaxRows)
            {
                continue;
            }

            string module = sensor.Key.Module == ShareSafeSummary.UnlabelledModule ? string.Empty : $" ({sensor.Key.Module})";
            output.WriteLine($"<figure><figcaption><b>{Text(sensor.Key.Sensor)}</b>{Text(module)}, {Text(sensor.Key.Unit)}</figcaption>");
            IEnumerable<SessionEventBookmark> own = sensor.Key.ClockSegment is int clock ? marks[clock] : [];
            marked |= graph.Write(output, Text($"Line graph of {sensor.Key.Sensor} over time"),
                own.Select(static b => (b.Seconds!.Value, Text(b.Tag))));
            output.WriteLine("</figure>");
            drawn++;
        }

        output.WriteLine("</div>");
        output.WriteLine(drawn == 0
            ? "<p>No sensor has two or more timed readings, so there is nothing to draw.</p>"
            : "<p class=\"muted\">Time is in seconds from the start of the recording's clock. A line is broken where readings were lost or damaged. Sensors read only once are in the table above.</p>");
        if (marked)
        {
            output.WriteLine("<p class=\"muted\">A dashed line is a marked moment.</p>");
        }

        WriteLeftOut(possible, output);
    }

    private static bool IsMeasured(DiagnosticSensorCatalogRow row) => row.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedDecoded;

    private static string Duration(double seconds) => seconds < 90
        ? string.Create(CultureInfo.InvariantCulture, $"{seconds:0} seconds")
        : string.Create(CultureInfo.InvariantCulture, $"{seconds / 60:0.#} minutes");

    // Control characters are not allowed in the page even when encoded.
    internal static string Text(string? value) =>
        WebUtility.HtmlEncode(string.Concat((value ?? string.Empty).Select(static c => char.IsControl(c) || c is '\uFFFE' or '\uFFFF' ? ' ' : c)));
}
