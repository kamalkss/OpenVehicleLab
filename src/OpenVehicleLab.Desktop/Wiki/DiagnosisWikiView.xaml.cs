using System.Collections.Immutable;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace OpenVehicleLab.Desktop.Wiki;

/// <summary>Shows what the model holds.</summary>
public partial class DiagnosisWikiView : UserControl
{
    private bool _rendering;
    private ImmutableArray<WikiSearchHit> _shown;
    private string? _shownArticle;

    public DiagnosisWikiView()
    {
        InitializeComponent();
        Model.Changed += (_, _) => Render();
        Render();
    }

    public DiagnosisWikiModel Model { get; } = new();

    /// <summary>Pins these signals in Replay and goes there.</summary>
    internal Action<IReadOnlyList<string>>? PlotWanted { get; set; }

    private void Render()
    {
        _rendering = true;
        try
        {
            SearchBox.Text = SearchBox.Text == Model.Query ? SearchBox.Text : Model.Query;
            RelevantOnly.IsEnabled = Model.HasRecording;
            RelevantOnly.IsChecked = Model.RelevantOnly;
            // The list is set anew only when it changed, so that choosing a line does not move it.
            if (!Model.Hits.Equals(_shown))
            {
                Results.ItemsSource = _shown = Model.Hits;
            }

            Results.SelectedItem = Model.Selected;
            CountText.Text = string.Create(CultureInfo.InvariantCulture, $"{Model.Hits.Length} found");
        }
        finally
        {
            _rendering = false;
        }

        WikiArticle? article = Model.Article;
        TitleText.Text = article?.Title ?? "Choose a guide, a code or a sensor";
        SubtitleText.Text = article?.Subtitle ?? string.Empty;
        Sections.ItemsSource = article?.Sections;
        SafetyList.ItemsSource = article?.Safety;
        SafetyBox.Visibility = article is { Safety.IsEmpty: false } ? Visibility.Visible : Visibility.Collapsed;
        FooterText.Text = article?.Footer ?? string.Empty;
        PlotButton.Visibility = article is { PlotSignalIds.IsEmpty: false } ? Visibility.Visible : Visibility.Collapsed;
        // Only another article starts at its top: a reload of the same one leaves the reader where they were.
        string? shown = article is null ? null : Model.Selected?.Id;
        if (shown != _shownArticle)
        {
            _shownArticle = shown;
            ArticleScroll.ScrollToTop();
        }

        if (Model.Selected is { } chosen)
        {
            Results.ScrollIntoView(chosen);
        }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_rendering)
        {
            Model.SetQuery(SearchBox.Text);
        }
    }

    private void RelevantClicked(object sender, RoutedEventArgs e) => Model.SetRelevantOnly(RelevantOnly.IsChecked == true);

    private void ResultChosen(object sender, SelectionChangedEventArgs e)
    {
        if (!_rendering && Results.SelectedItem is WikiSearchHit hit)
        {
            Model.Select(hit.Id);
        }
    }

    private void PlotClicked(object sender, RoutedEventArgs e)
    {
        if (Model.Article is { } article)
        {
            PlotWanted?.Invoke(article.PlotSignalIds);
        }
    }
}
