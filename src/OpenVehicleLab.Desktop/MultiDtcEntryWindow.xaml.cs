using System.Windows;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop;

/// <summary>Structured entry/paste dialog for adding multiple scan-tool or manual DTCs without fabricating ECU bytes.</summary>
public partial class MultiDtcEntryWindow : Window
{
    public MultiDtcEntryWindow()
    {
        InitializeComponent();
        StatusCombo.ItemsSource = Enum.GetValues<DtcStatusCategory>();
        StatusCombo.SelectedItem = DtcStatusCategory.ManualEntry;
    }

    public IReadOnlyList<ImportedDtcContext> ParsedEntries { get; private set; } = [];

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        string raw = CodesTextBox.Text ?? string.Empty;
        string[] tokens = raw.Split([' ', '\t', '\r', '\n', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            MessageBox.Show(this, "Enter at least one DTC code (for example P0171).", "OpenVehicleLab", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        DtcStatusCategory status = StatusCombo.SelectedItem is DtcStatusCategory st ? st : DtcStatusCategory.ManualEntry;
        string? ecu = Optional(EcuBox.Text);
        string? source = Optional(SourceBox.Text);
        string? desc = Optional(DescriptionBox.Text);
        string? ff = Optional(FreezeFrameBox.Text);
        string? notes = Optional(NotesBox.Text);

        var parsed = new List<ImportedDtcContext>();
        var errors = new List<string>();
        foreach (string token in tokens)
        {
            if (ObdDtcParser.TryParseManual(token, out ParsedDiagnosticTroubleCode? code, out string? error) && code is not null)
            {
                if (parsed.All(p => !string.Equals(p.Code, code.DisplayCode, StringComparison.OrdinalIgnoreCase)))
                {
                    parsed.Add(new ImportedDtcContext(code.DisplayCode, ecu, status, source, desc, ff, notes));
                }
            }
            else
            {
                errors.Add($"'{token}': {error}");
            }
        }

        if (errors.Count > 0)
        {
            MessageBox.Show(this, $"Invalid DTC code(s):\n{string.Join('\n', errors)}", "Invalid Fault Code", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ParsedEntries = parsed;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private static string? Optional(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
