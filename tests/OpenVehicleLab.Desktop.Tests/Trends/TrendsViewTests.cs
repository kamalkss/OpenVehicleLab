#pragma warning disable CA1861 // Expected values are clearest inline.
using System.Collections.Immutable;
using System.IO;
using System.Windows.Controls;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Trends;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Tests.Diagnostics;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Desktop.Tests.Workbench;
using OpenVehicleLab.Desktop.Trends;

namespace OpenVehicleLab.Desktop.Tests.Trends;

/// <summary>Wave 12. Every car, value and date is invented.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class TrendsViewTests
{
    private const string Workspace = @"C:\invented";

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [Test]
    public void TheChosenMetricGivesPointsRepairPinsAndEarliestAgainstLatest()
    {
        TrendsViewModel model = Load(
        [
            Entry("jan", 0x36), Entry("mar", 0x2E), Entry("broken", 0),
            Entry("", 0) with { EntryKind = VehicleHistoryEntryKind.RepairEvent, SessionId = null, Title = "New battery", UserEventDate = "2026-02-01" },
        ]);

        model.Select("Battery voltage");

        Assert.That(model.Points.Select(static p => p.SessionId), Is.EqualTo(new[] { "jan", "mar" }));
        Assert.That(model.Points[0].X, Is.LessThan(model.Pins.Single().X));
        Assert.That(model.Pins.Single().X, Is.LessThan(model.Points[1].X));
        Assert.That(model.Pins.Single().Label, Does.Contain("New battery"));
        Assert.That(model.EarliestText, Does.Contain("13.9 V"));
        Assert.That(model.LatestText, Does.Contain("11.852 V"));
        Assert.That(model.CountText, Is.EqualTo("2"));
        Assert.That(model.ExcludedText, Does.Contain("1 recording could not be opened"));
        Assert.That(model.SessionFor("mar")!.WorkspaceRoot, Is.Not.Empty);

        model.Select("Catalyst margin");
        Assert.That(model.Points, Is.Empty);
        Assert.That((model.EarliestText, model.LatestText), Is.EqualTo(("--", "--")));
    }

    [Test]
    public void TheViewDrawsAPointThatOpensItsRecording()
    {
        var view = new TrendsView();
        Run(view.Model.LoadAsync([Entry("jan", 0x36), Entry("mar", 0x2E)], "car", null, null, Open, CancellationToken.None));
        view.Model.Select("Battery voltage");
        SessionReference? opened = null;
        view.OpenRecording = reference => opened = reference;
        view.DrawAt(600, 300);

        Button last = ((Canvas)view.FindName("Plot")).Children.OfType<Button>().Last();
        last.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

        Assert.That(opened!.SessionId, Is.EqualTo("mar"));
    }

    private static TrendsViewModel Load(IReadOnlyList<VehicleHistoryEntry> history)
    {
        var model = new TrendsViewModel();
        Run(model.LoadAsync(history, "car", null, null, Open, CancellationToken.None));
        return model;
    }

    // The model continues on the thread that called it. A test has no message loop, so it must not capture one.
    private static void Run(Task work) => work.GetAwaiter().GetResult();

    [SetUp]
    public void NoContext() => SynchronizationContext.SetSynchronizationContext(null);

    private static Task<LoadedDiagnosticSession> Open(SessionReference reference, CancellationToken cancellationToken)
    {
        if (reference.SessionId == "broken")
        {
            throw new IOException("invented failure");
        }

        byte high = reference.SessionId == "jan" ? (byte)0x36 : (byte)0x2E;
        DiagnosticInvestigationReport report = new SyntheticRecording().Live(1, 0x42, high, 0x4C).Report(EvidenceOrigin.Synthetic);
        var snapshot = new SessionInspectionSnapshot(
            reference.SessionId, "1", new Provenance(EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, ProvenanceVerification.Verified, "ovl.acquisition.car-reader", "1"),
            new DateTimeOffset(2026, reference.SessionId == "jan" ? 1 : 3, 10, 12, 0, 0, TimeSpan.Zero), RuntimeSessionState.Finalized, null, CompletenessStatus.Complete, [],
            1, 1, 0, 1, 0, false, "wal");
        return Task.FromResult(new LoadedDiagnosticSession(reference.WorkspaceRoot!, reference.SessionId, snapshot, report with { SessionId = reference.SessionId }));
    }

    private static VehicleHistoryEntry Entry(string id, byte unused) => new(
        id + unused, VehicleHistoryEntry.SupportedFormatVersion, "car", "Car", VehicleHistoryEntryKind.DiagnosticRecording, "test",
        null, null, id, "", id, Workspace, null, ReferenceRecordingCategory.None, ReferenceValidationTier.UserDesignated, null, [],
        "2026-03-20 00:00:00 UTC");
}
