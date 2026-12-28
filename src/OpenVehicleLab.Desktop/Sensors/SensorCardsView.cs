using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenVehicleLab.Core.Diagnostics.SensorCards;

namespace OpenVehicleLab.Desktop.Sensors;

/// <summary>The sensors of a recording, or of a car that is being read now, as cards to search, mark, open and compare.</summary>
public sealed class SensorCardsView : UserControl
{
    private const string NothingOpen = "No recording is open. Read a car, or open a recording from the list at the top of the window.";
    private static readonly string[] SectionNames = ["Favourites", .. Enum.GetNames<SensorGroup>()];

    private readonly TextBlock _title = Words();
    private readonly TextBlock _status = Words("Muted");
    private readonly TextBlock _chosen = Words("Muted");
    private readonly WrapPanel _tools = new() { Margin = new Thickness(0, 8, 0, 8) };
    private readonly StackPanel _list = new();
    private readonly (TextBlock Heading, WrapPanel Cards)[] _sections;
    private readonly StackPanel _reasons = new() { Margin = new Thickness(4, 4, 0, 0) };
    private readonly ScrollViewer _listArea;
    private readonly ScrollViewer _detailArea;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, SensorCardView> _views = new(StringComparer.Ordinal);
    private readonly List<string> _compared = [];
    private IReadOnlyList<SensorCard> _cards = [];
    private Func<IReadOnlyList<SensorCard>>? _source;
    private SensorDetailView? _detail;
    private IInputElement? _openedFrom;
    private object? _recording;
    private string? _car;
    private string _reasonsShown = string.Empty;
    private bool _arranging;

    public SensorCardsView()
    {
        SetResourceReference(ForegroundProperty, "Ink");
        FontWeight = FontWeights.Normal; // The tab around it is semi-bold.
        _title.Text = "Sensors";
        _title.SetResourceReference(StyleProperty, "ScreenTitle");
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level1);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(SearchBox, "Search sensors");
        var search = new TextBlock { Text = "Search", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        _chosen.VerticalAlignment = VerticalAlignment.Center;
        foreach (UIElement tool in new UIElement[] { search, SearchBox, CompareButton, ClearButton, _chosen })
        {
            _tools.Children.Add(tool);
        }

        _sections = [.. SectionNames.Select(name =>
        {
            TextBlock heading = Words();
            heading.Text = name;
            heading.SetResourceReference(StyleProperty, "ScreenTitle");
            heading.Margin = new Thickness(0, 8, 0, 6);
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            var cards = new WrapPanel();
            _list.Children.Add(heading);
            _list.Children.Add(cards);
            return (heading, cards);
        })];
        WithoutValue.SetResourceReference(ForegroundProperty, "Ink");
        WithoutValue.Content = _reasons;
        _list.Children.Add(WithoutValue);

        _listArea = Scroll(_list);
        _detailArea = Scroll(null);
        var top = new StackPanel();
        foreach (UIElement element in new UIElement[] { _title, _status, _tools, BackButton })
        {
            top.Children.Add(element);
        }

        var root = new DockPanel { Margin = new Thickness(14, 12, 0, 8) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        var pages = new Grid();
        pages.Children.Add(_listArea);
        pages.Children.Add(_detailArea);
        root.Children.Add(pages);
        Content = root;

        SearchBox.TextChanged += (_, _) => Arrange();
        CompareButton.Click += (_, _) => Open(_compared, CompareButton);
        ClearButton.Click += (_, _) =>
        {
            _compared.Clear();
            Arrange();
            SearchBox.Focus();
        };
        BackButton.Click += (_, _) => CloseDetail();
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => _timer.IsEnabled = _source is not null;
        Unloaded += (_, _) => _timer.Stop();
        ShowNothing();
    }

    internal SensorFavourites Favourites { get; set; } = new(null);

    /// <summary>What a sensor means, from the car files.</summary>
    internal Func<string, string> Meaning { get; set; } = static _ => string.Empty;

    /// <summary>Opens the technical table at a sensor.</summary>
    internal Action<SensorCard>? DetailsWanted { get; set; }

    internal TextBox SearchBox { get; } = new() { Width = 200, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 10, 0) };

    internal Button CompareButton { get; } = new() { Content = "Compare graphs" };

    internal Button ClearButton { get; } = new() { Content = "Clear choice" };

    internal Button BackButton { get; } = new()
    {
        Content = "Back to all sensors", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 8),
    };

    internal Expander WithoutValue { get; } = new() { Margin = new Thickness(0, 8, 0, 8) };

    internal string StatusText => _status.Text;

    /// <summary>The cards on the page, from top to bottom.</summary>
    internal IReadOnlyList<SensorCardView> Cards => [.. _sections.SelectMany(static s => s.Cards.Children.Cast<SensorCardView>())];

    internal void ShowNothing()
    {
        _source = null;
        Take([], null, null);
    }

    /// <summary>The sensors of a recording. The same recording again keeps what the person was looking at.</summary>
    internal void Show(IReadOnlyList<SensorCard> cards, object recording, string? car)
    {
        _source = null;
        Take(cards, recording, car);
    }

    /// <summary>The sensors of a car that is being read now, while this page is on screen.</summary>
    internal void Follow(Func<IReadOnlyList<SensorCard>> source, string? car)
    {
        _source = source;
        Take(source(), source, car);
        _timer.IsEnabled = IsLoaded;
    }

    internal void Refresh()
    {
        if (_source is { } source)
        {
            Take(source(), source, _car);
        }
    }

    private void Take(IReadOnlyList<SensorCard> cards, object? recording, string? car)
    {
        bool same = recording is not null && recording.Equals(_recording);
        (_cards, _recording, _car) = (cards, recording, car);
        if (!same)
        {
            _compared.Clear();
            _views.Clear();
            _reasonsShown = string.Empty;
            WithoutValue.IsExpanded = false;
            SearchBox.Text = string.Empty;
            Leave();
            _listArea.ScrollToTop();
        }

        _compared.RemoveAll(key => !cards.Any(c => c.Key == key && c.WhyNoGraph is null));
        if (_detail is { } detail)
        {
            SensorCard?[] open = [.. detail.Keys.Select(key => cards.FirstOrDefault(c => c.Key == key))];
            if (open.Contains(null))
            {
                Leave();
            }
            else
            {
                detail.Update([.. open.OfType<SensorCard>()]);
            }
        }

        Arrange();
    }

    /// <summary>Puts every card where it belongs. A card that is already there is not touched, so a person can keep using it.</summary>
    private void Arrange()
    {
        if (_arranging)
        {
            return;
        }

        _arranging = true;
        try
        {
            string words = SearchBox.Text.Trim();
            SensorCard[] found = Find(words);
            bool Marked(SensorCard card) => Favourites.Contains(_car, card.SignalId);
            SensorCard[] shown = [.. found.Where(c => c.HasReading || Marked(c))];
            SensorCard[] empty = [.. found.Except(shown)];
            IInputElement? focused = Keyboard.FocusedElement;
            for (int i = 0; i < _sections.Length; i++)
            {
                SensorCard[] cards = [.. shown.Where(c => (Marked(c) ? 0 : (int)c.Group + 1) == i)];
                Fill(_sections[i].Cards, cards);
                _sections[i].Heading.Visibility = Visible(cards.Length > 0);
            }

            if (focused is UIElement { IsKeyboardFocused: false } moved && IsAncestorOf(moved))
            {
                moved.Focus(); // Its card went to another group.
            }

            ShowReasons(empty, words.Length > 0);
            _status.Text = _recording is null ? NothingOpen
                : words.Length > 0 ? found.Length switch
                {
                    0 => $"No sensor fits '{words}'.",
                    1 => $"1 sensor fits '{words}'.",
                    int many => $"{many} sensors fit '{words}'.",
                }
                : shown.Length == 0 ? "No value was read yet."
                : _source is null ? "The newest value of each sensor. Lowest and highest are from the whole recording."
                : "The newest answer of each sensor. The car answers one question after another. Lowest and highest are since this reading began.";
            CompareButton.Visibility = ClearButton.Visibility = _chosen.Visibility = Visible(_cards.Count(static c => c.WhyNoGraph is null) >= 2);
            CompareButton.IsEnabled = _compared.Count >= 2;
            ClearButton.IsEnabled = _compared.Count > 0;
            _chosen.Text = _compared.Count switch
            {
                0 => $"Tick 2 to {SensorComparison.Most} sensors to see their graphs together.",
                SensorComparison.Most => $"{SensorComparison.Most} chosen. That is the most.",
                int count => $"{count} chosen.",
            };
            ShowPage();
        }
        finally
        {
            _arranging = false;
        }
    }

    /// <summary>Sensors with all the words in their name. When there are none, those that are explained with these words.</summary>
    private SensorCard[] Find(string search)
    {
        string[] words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Fits(string text) => words.All(word => text.Contains(word, StringComparison.CurrentCultureIgnoreCase));
        SensorCard[] named = [.. _cards.Where(c => Fits(c.FullName))];
        return named.Length > 0 ? named : [.. _cards.Where(c => Fits($"{c.FullName} {c.Unit} {Meaning(c.SignalId)}"))];
    }

    private void Fill(WrapPanel panel, SensorCard[] cards)
    {
        for (int i = 0; i < cards.Length; i++)
        {
            SensorCard card = cards[i];
            if (!_views.TryGetValue(card.Key, out SensorCardView? view))
            {
                _views[card.Key] = view = NewCard();
            }

            if (i >= panel.Children.Count || !ReferenceEquals(panel.Children[i], view))
            {
                (view.Parent as Panel)?.Children.Remove(view);
                panel.Children.Insert(i, view);
            }

            view.Show(card, Favourites.Contains(_car, card.SignalId), _compared.Contains(card.Key), _compared.Count < SensorComparison.Most);
        }

        if (panel.Children.Count > cards.Length)
        {
            panel.Children.RemoveRange(cards.Length, panel.Children.Count - cards.Length);
        }
    }

    private SensorCardView NewCard()
    {
        var view = new SensorCardView();
        view.OpenButton.Click += (_, _) => Open([view.Card.Key], view.OpenButton);
        view.FavouriteButton.Click += (_, _) =>
        {
            bool saved = Favourites.TrySet(_car, view.Card.SignalId, view.FavouriteButton.IsChecked == true);
            Arrange();
            if (!saved)
            {
                _status.Text = "Your favourites could not be saved for next time.";
            }
        };
        view.CompareBox.Checked += (_, _) => Choose(view, true);
        view.CompareBox.Unchecked += (_, _) => Choose(view, false);
        return view;
    }

    private void Choose(SensorCardView view, bool chosen)
    {
        if (_arranging)
        {
            return;
        }

        _compared.Remove(view.Card.Key);
        if (chosen && _compared.Count < SensorComparison.Most)
        {
            _compared.Add(view.Card.Key);
        }

        Arrange();
    }

    private void ShowReasons(SensorCard[] cards, bool searching)
    {
        WithoutValue.Header = $"Without a value ({cards.Length})";
        WithoutValue.Visibility = Visible(cards.Length > 0);
        string text = $"{searching}|" + string.Join('|', cards.Select(static c => $"{c.WhyNoValue}{c.FullName}"));
        if (text == _reasonsShown)
        {
            return;
        }

        bool searched = _reasonsShown.StartsWith(bool.TrueString, StringComparison.Ordinal);
        _reasonsShown = text;
        if (searching || searched)
        {
            WithoutValue.IsExpanded = searching;
        }

        _reasons.Children.Clear();
        foreach (IGrouping<string?, SensorCard> reason in cards.GroupBy(static c => c.WhyNoValue))
        {
            TextBlock why = Words();
            why.Text = reason.Key;
            why.FontWeight = FontWeights.SemiBold;
            _reasons.Children.Add(why);
            TextBlock names = Words("Muted");
            names.Text = string.Join(Environment.NewLine, reason.Select(static c => c.FullName));
            names.Margin = new Thickness(10, 2, 0, 8);
            _reasons.Children.Add(names);
        }
    }

    private void Open(IReadOnlyList<string> keys, IInputElement from)
    {
        SensorCard[] cards = [.. keys.Select(key => _cards.FirstOrDefault(c => c.Key == key)).OfType<SensorCard>()];
        if (cards.Length == 0)
        {
            return;
        }

        _openedFrom = from;
        _detailArea.Content = _detail = new SensorDetailView(cards, Meaning, _source is null ? DetailsWanted : null) { Margin = new Thickness(0, 0, 14, 0) };
        _detailArea.ScrollToTop();
        ShowPage();
        BackButton.Focus();
    }

    private void CloseDetail()
    {
        Leave();
        ShowPage();
        UpdateLayout();
        _openedFrom?.Focus();
    }

    private void Leave() => _detailArea.Content = _detail = null;

    private void ShowPage()
    {
        bool list = _detail is null;
        _title.FontSize = Math.Max(22, FontSize * 1.5);
        foreach ((TextBlock heading, _) in _sections)
        {
            heading.FontSize = Math.Max(16, FontSize * 1.2);
        }

        _listArea.Visibility = _status.Visibility = Visible(list);
        _tools.Visibility = Visible(list && _cards.Count > 0);
        _detailArea.Visibility = BackButton.Visibility = Visible(!list);
    }

    private static ScrollViewer Scroll(UIElement? content) => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
        Content = content,
    };

    private static Visibility Visible(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static TextBlock Words(string? color = null)
    {
        var words = new TextBlock { TextWrapping = TextWrapping.Wrap };
        if (color is not null)
        {
            words.SetResourceReference(TextBlock.ForegroundProperty, color);
        }

        return words;
    }
}
