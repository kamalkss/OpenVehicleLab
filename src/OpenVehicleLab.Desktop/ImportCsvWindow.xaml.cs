using System.Data;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Desktop;

/// <summary>Interactive CSV preview, column/unit mapping confirmation, and read-only SQLite import dialog.</summary>
public partial class ImportCsvWindow : Window, IDisposable
{
    private readonly List<CsvMappingGridItem> _mappings = [];
    private CsvPreviewResult? _preview;
    private CancellationTokenSource? _importCts;
    private bool _suppressReload;

    public ImportCsvWindow(string? defaultWorkspace)
    {
        InitializeComponent();

        WorkspaceBox.Text = string.IsNullOrWhiteSpace(defaultWorkspace)
            ? Path.Combine(Path.GetTempPath(), "ovl-imports")
            : defaultWorkspace;

        _suppressReload = true;
        FormatCombo.ItemsSource = new[] { "Auto", "GenericWide", "CarScannerLong" };
        FormatCombo.SelectedIndex = 0;

        DelimiterCombo.ItemsSource = new[] { "Auto", "Comma (,)", "Semicolon (;)", "Tab (\\t)" };
        DelimiterCombo.SelectedIndex = 0;

        DecimalCombo.ItemsSource = new[] { "Dot (.)", "Comma (,)" };
        DecimalCombo.SelectedIndex = 0;

        TimeKindCombo.ItemsSource = Enum.GetValues<CsvTimestampKind>();
        TimeKindCombo.SelectedItem = CsvTimestampKind.RelativeSeconds;

        OriginCombo.ItemsSource = Enum.GetValues<EvidenceOrigin>();
        OriginCombo.SelectedItem = EvidenceOrigin.Unknown;
        _suppressReload = false;

        Closed += (_, _) => Dispose();
    }

    public string? ImportedWorkspaceRoot { get; private set; }
    public string? ImportedSessionId { get; private set; }

    public void Dispose()
    {
        _importCts?.Cancel();
        _importCts?.Dispose();
        _importCts = null;
        GC.SuppressFinalize(this);
    }

    private void BrowseCsvButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select CSV Diagnostic Recording (Read-Only)",
            Filter = "CSV Files (*.csv)|*.csv|Text / Log Files (*.txt;*.log)|*.txt;*.log|All Files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        FilePathBox.Text = dialog.FileName;
        string stem = Path.GetFileNameWithoutExtension(dialog.FileName);
        SessionIdBox.Text = BuildSafeSessionId(stem);
        LoadPreview();
    }

    private void BrowseWorkspaceButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose Destination Workspace Folder" };
        if (dialog.ShowDialog(this) == true)
        {
            WorkspaceBox.Text = dialog.FolderName;
        }
    }

    private void RefreshPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        LoadPreview();
    }

    private void OptionCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressReload && !string.IsNullOrWhiteSpace(FilePathBox.Text))
        {
            LoadPreview();
        }
    }

    private void LoadPreview()
    {
        string path = FilePathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            CsvFormatKind? forcedFormat = (FormatCombo.SelectedItem as string) switch
            {
                "GenericWide" => CsvFormatKind.GenericWide,
                "CarScannerLong" => CsvFormatKind.CarScannerLong,
                _ => null,
            };
            char? forcedDelimiter = (DelimiterCombo.SelectedItem as string) switch
            {
                "Comma (,)" => ',',
                "Semicolon (;)" => ';',
                "Tab (\\t)" => '\t',
                _ => null,
            };
            char forcedDecimal = (DecimalCombo.SelectedItem as string) == "Comma (,)" ? ',' : '.';

            CsvPreviewResult preview = CsvPreviewResult.InspectFile(
                path,
                forcedFormat,
                forcedDelimiter,
                forcedDecimal);
            _preview = preview;

            _suppressReload = true;
            try
            {
                var timeChoices = new List<string> { "(None — MissingTime)" };
                foreach (string h in preview.Headers)
                {
                    timeChoices.Add(h);
                }

                TimeColumnCombo.ItemsSource = timeChoices;
                TimeColumnCombo.SelectedIndex = preview.SuggestedTimestampColumnIndex.HasValue
                    ? preview.SuggestedTimestampColumnIndex.Value + 1
                    : 0;
                TimeKindCombo.SelectedItem = preview.SuggestedTimestampKind;
            }
            finally
            {
                _suppressReload = false;
            }

            _mappings.Clear();
            foreach (CsvColumnMapping m in preview.SuggestedMappings)
            {
                _mappings.Add(CsvMappingGridItem.FromCore(m));
            }

            MappingsGrid.ItemsSource = null;
            MappingsGrid.ItemsSource = _mappings;

            BuildPreviewDataTable(preview);

            string delimLabel = preview.Delimiter == '\t' ? "\\t" : preview.Delimiter.ToString();
            string warnings = preview.Warnings.Length == 0 ? string.Empty : $" | Notices: {string.Join("; ", preview.Warnings)}";
            FileSummaryText.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"File: {preview.FileName} ({preview.FileBytes:N0} bytes) | SHA-256: {preview.Sha256Hex} | Detected: {preview.DetectedFormat} (delim '{delimLabel}') | Provenance: FileImport / Unverified (original file unchanged){warnings}");
            StatusText.Text = string.Create(CultureInfo.InvariantCulture, $"Previewed {preview.SampleRows.Length} row(s) and {_mappings.Count} mappable signal(s).");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusText.Text = $"Preview failed: {ex.Message}";
            MessageBox.Show(this, ex.Message, "CSV Preview Error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BuildPreviewDataTable(CsvPreviewResult preview)
    {
        var table = new DataTable();
        foreach (string h in preview.Headers)
        {
            table.Columns.Add(h);
        }

        foreach (var row in preview.SampleRows)
        {
            object?[] values = new object[preview.Headers.Length];
            for (int c = 0; c < preview.Headers.Length; c++)
            {
                values[c] = c < row.Length ? row[c] : string.Empty;
            }

            table.Rows.Add(values);
        }

        PreviewGrid.ItemsSource = table.DefaultView;
    }

    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is null || string.IsNullOrWhiteSpace(FilePathBox.Text))
        {
            MessageBox.Show(this, "Choose and preview a CSV file first.", "OpenVehicleLab", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string workspace = WorkspaceBox.Text.Trim();
        string sessionId = SessionIdBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(sessionId))
        {
            MessageBox.Show(this, "Workspace folder and new session ID are required.", "OpenVehicleLab", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_mappings.All(static m => !m.IncludeInImport))
        {
            MessageBox.Show(this, "Select at least one signal to import.", "OpenVehicleLab", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        int? timeCol = TimeColumnCombo.SelectedIndex > 0 ? TimeColumnCombo.SelectedIndex - 1 : null;
        CsvTimestampKind timeKind = TimeKindCombo.SelectedItem is CsvTimestampKind tk
            ? tk
            : CsvTimestampKind.MissingTime;
        if (!timeCol.HasValue)
        {
            timeKind = CsvTimestampKind.MissingTime;
        }

        EvidenceOrigin origin = OriginCombo.SelectedItem is EvidenceOrigin eo ? eo : EvidenceOrigin.Unknown;
        char decimalSep = (DecimalCombo.SelectedItem as string) == "Comma (,)" ? ',' : '.';
        string sourceId = _preview.DetectedFormat == CsvFormatKind.CarScannerLong
            ? "ovl.import.csv.carscanner"
            : "ovl.import.csv.generic";

        var options = new CsvImportOptions(
            FilePathBox.Text.Trim(),
            _preview.DetectedFormat,
            _preview.Delimiter,
            decimalSep,
            timeCol,
            timeKind,
            [.. _mappings.Select(static m => m.ToCore())],
            origin,
            sourceId);

        _importCts?.Cancel();
        _importCts?.Dispose();
        _importCts = new CancellationTokenSource();

        ImportButton.IsEnabled = false;
        StatusText.Text = "Importing CSV into SQLite evidence store...";
        try
        {
            var result = await DesktopSessionService
                .ImportCsvAsync(workspace, sessionId, options, _importCts.Token)
                .ConfigureAwait(true);

            if (!result.Recording.FinalizationConfirmed || result.Recording.Completeness != Core.Quality.CompletenessStatus.Complete)
            {
                MessageBox.Show(
                    this,
                    $"Import finished with completeness={result.Recording.Completeness}: {result.Recording.FailureDetail ?? string.Join(", ", result.Recording.CompletenessReasons)}",
                    "Incomplete Import",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            ImportedWorkspaceRoot = workspace;
            ImportedSessionId = sessionId;
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "CSV import cancelled.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusText.Text = $"Import failed: {ex.Message}";
            MessageBox.Show(this, ex.Message, "CSV Import Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ImportButton.IsEnabled = true;
        }
    }

    private void CancelImportButton_Click(object sender, RoutedEventArgs e)
    {
        _importCts?.Cancel();
        DialogResult = false;
        Close();
    }

    private static string BuildSafeSessionId(string stem)
    {
        var sb = new System.Text.StringBuilder("csv-");
        foreach (char ch in stem)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else if (sb[^1] != '-')
            {
                sb.Append('-');
            }

            if (sb.Length >= 40)
            {
                break;
            }
        }

        return $"{sb.ToString().TrimEnd('-')}-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
    }
}
