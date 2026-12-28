using System.Runtime.InteropServices;
using System.Windows;

namespace OpenVehicleLab.Desktop.CaseArchive;

/// <summary>Shows the result of a case check.</summary>
public partial class CaseArchiveVerifyDialog : Window
{
    private readonly string? _sum;

    public CaseArchiveVerifyDialog(CaseArchiveVerificationModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        InitializeComponent();
        _sum = model.ManifestSha256;
        FileText.Text = model.FileName;
        HeadlineText.Text = model.StatusHeadline;
        FindingList.ItemsSource = model.Findings;
        FindingList.Visibility = model.Findings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SumBox.Text = _sum ?? "(none)";
        CopyButton.IsEnabled = _sum is not null;
    }

    internal Action<string> CopyText { get; set; } = static text =>
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            // Another program holds the clipboard. The sum can still be selected in the box.
        }
    };

    private void CopyClicked(object sender, RoutedEventArgs e)
    {
        if (_sum is not null)
        {
            CopyText(_sum);
        }
    }
}
