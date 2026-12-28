using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>
/// Shows what is allowed, for which device and until when. Only a person's click on Allow, after both ticks, writes a
/// permission (ADR 0005). It never renews one, and it opens nothing.
/// </summary>
internal sealed class PermissionPanel : UserControl
{
    private readonly PermissionWriter _writer;
    private readonly TextBlock _status = Text();
    private readonly TextBlock _advice = Text();
    private readonly TextBlock _note = Text();
    private readonly TextBlock _details = Text();
    private readonly StackPanel _ask = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel _detailsArea = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _detailsButton = new() { Content = "Details" };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    private string _car = string.Empty;
    private RefusalFix? _fix;

    public PermissionPanel(PermissionWriter writer)
    {
        _writer = writer;
        SetResourceReference(ForegroundProperty, "Ink");
        KeyboardNavigation.SetAcceptsReturn(AllowButton, false); // Enter alone must never give permission.
        AllowButton.SetResourceReference(StyleProperty, "Primary");
        AutomationProperties.SetName(this, "Permission");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        var copy = new Button { Content = "Copy details", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        _detailsArea.Children.Add(_details);
        _detailsArea.Children.Add(copy);
        foreach (UIElement element in new UIElement[] { Mine, Safe })
        {
            _ask.Children.Add(element);
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (UIElement element in new UIElement[] { AllowButton, FixButton, RemoveButton, _detailsButton })
        {
            buttons.Children.Add(element);
        }

        var content = new StackPanel();
        foreach (UIElement element in new UIElement[] { _status, _advice, _ask, buttons, _note, _detailsArea })
        {
            content.Children.Add(element);
        }

        var card = new Border { Child = content };
        card.SetResourceReference(StyleProperty, "Card");
        Content = card;

        Mine.Click += (_, _) => Refresh();
        Safe.Click += (_, _) => Refresh();
        Mine.Checked += (_, _) => Refresh();
        Safe.Checked += (_, _) => Refresh();
        AllowButton.Click += (_, _) => AllowClicked();
        RemoveButton.Click += (_, _) => RemoveClicked();
        FixButton.Click += (_, _) => FixClicked();
        copy.Click += (_, _) => CopyDetails();
        _detailsButton.Click += (_, _) => _detailsArea.Visibility =
            _detailsArea.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        _clock.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Refresh();
            _clock.Start();
        };
        Unloaded += (_, _) => _clock.Stop();
        Refresh();
    }

    /// <summary>A panel for the permission file at this path.</summary>
    public static PermissionPanel For(string policyPath) => new(new PermissionWriter(policyPath, static () => DateTimeOffset.UtcNow));

    /// <summary>Raised after a click on Allow was saved.</summary>
    internal event Action? Allowed;

    /// <summary>Whether the chosen device is allowed now, for long enough for one reading.</summary>
    internal bool IsAllowed { get; private set; }

    internal CheckBox Mine { get; } = new() { Margin = new Thickness(0, 0, 0, 4) };

    internal CheckBox Safe { get; } = new();

    internal Button AllowButton { get; } = new();

    internal Button RemoveButton { get; } = new() { Content = "Remove permission" };

    internal Button FixButton { get; } = new();

    internal string StatusText => _status.Text;

    internal string AdviceText => _advice.Text;

    internal string DetailsText => _details.Text;

    internal bool IsAsking => _ask.Visibility == Visibility.Visible;

    internal PermissionRequest? Request { get; private set; }

    /// <summary>The car chosen on screen. The permission itself names the device, not the car.</summary>
    internal string Car
    {
        get => _car;
        set
        {
            if (_car != value)
            {
                _car = value;
                ClearTicks();
                Refresh();
            }
        }
    }

    /// <summary>What "Search again" does. Whoever owns this panel sets it.</summary>
    internal Action? SearchAgain { get; set; }

    internal Action OpenBluetoothSettings { get; set; } = BluetoothSettings.Open;

    /// <summary>Shows the permission for this device, or that no device is chosen. The ticks count for one device only.</summary>
    internal void Show(PermissionRequest? request)
    {
        if (request?.Details != Request?.Details)
        {
            ClearTicks();
            _fix = null;
            _note.Text = string.Empty;
        }

        Request = request;
        Refresh();
    }

    internal void ShowRefusal(OpenDenialReason reason)
    {
        bool allowed = Request is { } request && _writer.Check(request).IsAllowed;
        _fix = RefusalAdvice.For(reason, Request?.Role is DeviceRole.BluetoothSerial or DeviceRole.BluetoothLeGatt, allowed);
        ClearTicks();
        Refresh();
    }

    internal void ClearRefusal()
    {
        _fix = null;
        Refresh();
    }

    /// <summary>Reads the file again and shows what it says now. It never writes.</summary>
    internal void Refresh()
    {
        PermissionStatus status = Request is { } request ? _writer.Check(request) : new PermissionStatus(null, OpenDenialReason.None);
        bool tooShort = status.ExpiresUtc is { } end && end - _writer.Now < CarLiveView.ConnectionLimit;
        bool asking = Request is not null && (!status.IsAllowed || tooShort || _fix == RefusalFix.AllowAgain);

        IsAllowed = status.IsAllowed && !tooShort;
        _status.Text = Describe(status, tooShort);
        _ask.Visibility = AllowButton.Visibility = Visible(asking);
        if (!asking)
        {
            ClearTicks();
        }

        AllowButton.IsEnabled = asking && Mine.IsChecked == true && Safe.IsChecked == true;
        RemoveButton.Visibility = Visible(status.IsAllowed);
        _detailsButton.Visibility = Visible(Request is not null);
        _details.Text = Request is null ? string.Empty : $"{Request.Details}{Environment.NewLine}Keep this on this PC: it names your device.";
        if (Request is null)
        {
            _detailsArea.Visibility = Visibility.Collapsed;
        }

        _advice.Text = _fix is { } fix ? RefusalAdvice.Text(fix) : string.Empty;
        AllowButton.Content = _fix == RefusalFix.AllowAgain ? "Allow again" : "Allow for 4 hours";
        FixButton.Content = _fix switch
        {
            RefusalFix.SearchAgain => "Search again",
            RefusalFix.OpenBluetoothSettings => "Open Bluetooth settings",
            _ => null,
        };
        FixButton.Visibility = Visible(FixButton.Content is not null);
        _advice.Visibility = Visible(_advice.Text.Length > 0);
        _note.Visibility = Visible(_note.Text.Length > 0);

        Mine.Content = Request?.Role == DeviceRole.UsbCaptureBridge ? "This is my board" : "This is my adapter";
        Safe.Content = Request?.Scopes.Contains(OpenScope.BenchPretendCar) == true ? "It is connected to the board on the desk, not to a car" : "Parked, handbrake on, nobody will drive";
    }

    private string Describe(PermissionStatus status, bool tooShort)
    {
        if (Request is not { } request)
        {
            return "Permission: choose your device first.";
        }

        string purpose = $"{request.Device}.{Environment.NewLine}The app may {Purpose(request)}";
        if (status.ExpiresUtc is { } end)
        {
            string until = $"Allowed until {end.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)}";
            return $"{until}: {purpose}" + (tooShort ? " This is too short for one reading. Tick both boxes and press Allow to start again." : string.Empty);
        }

        string why = status.Reason switch
        {
            OpenDenialReason.Expired => "The permission has ended.",
            OpenDenialReason.BuildMismatch => "The app was updated, so it needs a new permission.",
            OpenDenialReason.PolicyInvalid => "The permission file is damaged. Allow makes a new one and keeps a copy of the old one.",
            OpenDenialReason.PolicyUnreadable => "The permission file cannot be read now.",
            _ => "Not allowed yet.",
        };
        return $"{why} Device: {purpose} The permission ends by itself after {PermissionWriter.Lifetime.TotalHours:0} hours.";
    }

    private string Purpose(PermissionRequest request)
    {
        string car = _car.Length == 0 ? "the car" : _car;
        return request.Scopes.Contains(OpenScope.BenchPretendCar) ? "read the pretend car on the desk."
            : request.Scopes.Contains(OpenScope.G2CarListen) ? $"listen to {car}. It sends nothing to the car."
            : request.Role == DeviceRole.UsbCaptureBridge ? $"read values and fault codes from {car}. It cannot clear faults."
            : $"check the adapter, and read values and fault codes from {car}. The app never asks to clear faults.";
    }

    // The only place in the app that gives permission.
    private void AllowClicked()
    {
        if (Request is not { } request || !AllowButton.IsEnabled)
        {
            return;
        }

        PermissionChange change = _writer.Allow(request);
        _note.Text = change.Message;
        ClearTicks();
        if (change.Succeeded)
        {
            _fix = null;
        }

        Refresh();
        if (change.Succeeded)
        {
            Allowed?.Invoke();
        }
    }

    private void RemoveClicked()
    {
        if (Request is { } request)
        {
            _note.Text = _writer.Remove(request).Message;
            Refresh();
        }
    }

    private void FixClicked()
    {
        switch (_fix)
        {
            case RefusalFix.SearchAgain:
                ClearRefusal();
                SearchAgain?.Invoke();
                break;
            case RefusalFix.OpenBluetoothSettings:
                try
                {
                    OpenBluetoothSettings();
                }
                catch (Win32Exception ex)
                {
                    _note.Text = $"Windows settings could not be opened: {ex.Message}";
                    Refresh();
                }

                break;
        }
    }

    private void CopyDetails()
    {
        try
        {
            Clipboard.SetText(_details.Text);
            _note.Text = "Copied.";
        }
        catch (ExternalException ex)
        {
            _note.Text = ex.Message;
        }

        Refresh();
    }

    private void ClearTicks() => Mine.IsChecked = Safe.IsChecked = false;

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private static TextBlock Text() => new() { TextWrapping = TextWrapping.Wrap };
}

internal static class BluetoothSettings
{
    /// <exception cref="Win32Exception">Windows could not open its settings.</exception>
    public static void Open()
    {
        using Process? _ = Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
    }
}
