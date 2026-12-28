using System.IO;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using OpenVehicleLab.Desktop.Findings;
using OpenVehicleLab.Desktop.LimitsStudio;
using OpenVehicleLab.Desktop.Tests.Findings;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.LimitsStudio;

/// <summary>The dialog and its button, without showing a window. Every limit here is invented.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class LimitsStudioViewTests
{
    private string _folder = string.Empty;

    private string Target => Path.Combine(_folder, "limits.json");

    [SetUp]
    public void CreateFolder() => _folder = Directory.CreateTempSubdirectory("ovl-studio-ui-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void TheDialogShowsEveryLimitAndSavesOnlyWhenValid() => RunStaWpfTest(() =>
    {
        LimitsStudioModel model = LimitsStudioModel.Load(Target);
        var dialog = new LimitsStudioDialog(model, Target);
        Assert.That(dialog.LimitList.Items, Has.Count.EqualTo(model.Rows.Count));
        Assert.That(dialog.BannerText.Text, Does.Contain("Saved locally on this PC only"));
        Assert.That(dialog.SaveButton.IsEnabled, Is.False);

        LimitDraftRow row = model.Rows.Single(r => r.ThresholdName == "min_running_voltage");
        row.ValueText = "13";
        Assert.That(dialog.SummaryText.Text, Does.Contain("R8"));
        Assert.That(dialog.SaveButton.IsEnabled, Is.False);

        (row.Source, row.Citation) = ("Invented Handbook", "page 1");
        Assert.That(dialog.SaveButton.IsEnabled, Is.True);
        dialog.Close();
        return Task.CompletedTask;
    });

    [Test]
    public void TheButtonOpensTheStudioForTheActiveCarAndLoadsWhatWasSaved() => RunStaWpfTest(async () =>
    {
        var view = new ProductionRulesView();
        view.Model.Show(ProductionRulesModelTests.LowVoltageCar().Report(Core.Evidence.EvidenceOrigin.Physical));
        view.ActiveCarLimitsPath = () => Target;
        view.ShowLimitsStudio = (model, path) =>
        {
            LimitDraftRow row = model.Rows.Single(r => r.ThresholdName == "min_running_voltage");
            (row.ValueText, row.Source, row.Citation) = ("13", "Invented Handbook", "page 1");
            return model.TrySave(path, out _);
        };

        await view.EditLimitsAsync();
        Assert.That(view.Model.Findings.Select(static f => f.RuleId), Has.Member("R8"));

        view.ShowLimitsStudio = static (model, path) => model.TryClear(path, out _);
        await view.EditLimitsAsync();
        Assert.That(view.Model.HasLimits, Is.False);
    });

    [Test]
    public void WithoutACarThereIsNothingToEdit() => RunStaWpfTest(async () =>
    {
        var view = new ProductionRulesView();
        bool shown = false;
        view.ShowLimitsStudio = (_, _) => shown = true;

        await view.EditLimitsAsync();

        Assert.That(shown, Is.False);
        Assert.That(view.EditLimitsButton.IsEnabled, Is.False);
    });
}
