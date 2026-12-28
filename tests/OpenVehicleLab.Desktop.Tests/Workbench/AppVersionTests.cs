using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Workbench;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class AppVersionTests
{
    [TestCase("2026-12-23+f10ca3bb7925d0e70746c83f3c3273251e889826", "2026-12-23 (f10ca3b)")]
    [TestCase("2026-12-23-changed+f10ca3bb7925d0e70746c83f3c3273251e889826", "2026-12-23-changed (f10ca3b)")]
    [TestCase("1.0.0", "1.0.0")]
    [TestCase("1.0.0+abc", "1.0.0 (abc)")]
    [TestCase("", "unknown")]
    [TestCase(null, "unknown")]
    public void TheVersionIsShort(string? full, string shown) => Assert.That(AppVersion.Describe(full), Is.EqualTo(shown));

    [Test]
    public void TheWindowTitleShowsTheVersion() => RunStaWpfTest(() =>
    {
        string directory = Directory.CreateTempSubdirectory("ovl-version-").FullName;
        try
        {
            using var window = new MainWindow(null, null, false, false, new LocalVehicleHistoryStore(Path.Combine(directory, "history.json")));
            Assert.That(AppVersion.Current, Is.Not.EqualTo("unknown"));
            Assert.That(window.Title, Does.StartWith($"OpenVehicleLab {AppVersion.Current}"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        return Task.CompletedTask;
    });
}
