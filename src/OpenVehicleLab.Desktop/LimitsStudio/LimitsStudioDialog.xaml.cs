using System.Windows;

namespace OpenVehicleLab.Desktop.LimitsStudio;

/// <summary>Where a person types their own cited limits. True when the saved file changed.</summary>
public partial class LimitsStudioDialog : Window
{
    private readonly LimitsStudioModel _model;
    private readonly string _path;

    internal LimitsStudioDialog(LimitsStudioModel model, string path)
    {
        _model = model;
        _path = path;
        InitializeComponent();
        LimitList.ItemsSource = model.Rows;
        model.Changed += (_, _) => Render();
        Render();
    }

    private void Render()
    {
        LoadProblemText.Text = _model.LoadProblem;
        LoadProblemText.Visibility = _model.LoadProblem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Text = _model.Summary;
        SaveButton.IsEnabled = _model.CanSave;
    }

    private void SaveClicked(object sender, RoutedEventArgs e)
    {
        if (_model.TrySave(_path, out IReadOnlyList<string> errors))
        {
            DialogResult = true;
        }
        else
        {
            SummaryText.Text = string.Join(Environment.NewLine, errors);
        }
    }

    private void ClearClicked(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Remove your saved limits of this car? This cannot be undone.", "Clear limits",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        if (_model.TryClear(_path, out IReadOnlyList<string> errors))
        {
            DialogResult = true;
        }
        else
        {
            SummaryText.Text = string.Join(Environment.NewLine, errors);
        }
    }
}
