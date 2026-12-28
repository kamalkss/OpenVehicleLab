using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace OpenVehicleLab.Desktop.AskAi;

/// <summary>
/// Says what an AI assistant would see, and copies the one command that connects it to the read-only server.
/// The app itself sends nothing to anyone and changes no setting of the assistant.
/// </summary>
internal sealed class AskAiWindow : Window
{
    private const string ServerName = "ovl-mcp.exe";

    /// <param name="server">The installed server, or null when there is none.</param>
    /// <param name="workspace">The folder with the saved readings.</param>
    /// <param name="copy">Puts a text on the clipboard.</param>
    public AskAiWindow(string? server, string workspace, Action<string> copy)
    {
        Title = "Ask AI";
        Width = 640;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Ink");

        var page = new StackPanel { Margin = new Thickness(18) };
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page };
        page.Children.Add(Words("Claude Code or Codex can look at your saved readings and help you understand them."));
        page.Children.Add(Words("It can read: fault codes, sensor values, the check-up, and how two readings differ. " +
            "It cannot reach the car, and it cannot change or delete anything."));
        page.Children.Add(Words("What it reads goes to that AI's provider. That includes your own notes about a fault code, " +
            "when it asks what a code means for your car. It does not read your diary. " +
            "Readings made by this app hold no VIN and no location."));
        page.Children.Add(Words($"Folder it may read: {workspace}"));

        string? arguments = server is null ? null : $"-- {Quoted(server)} --workspace {Quoted(workspace)}";
        ClaudeButton = Add(page, "Claude Code", "Copy the command for Claude Code", "claude mcp add openvehiclelab ", arguments, copy);
        CodexButton = Add(page, "Codex", "Copy the command for Codex", "codex mcp add openvehiclelab ", arguments, copy);
        page.Children.Add(Words(server is null
            ? "The AI connection is not installed with this copy of the app. Close the app, double-click 'Install car app.cmd' in the project folder, and open this page again."
            : "Paste the command in PowerShell and press Enter. This is needed once. Then ask, for example: " +
              "\"List my recordings and tell me what the newest one shows.\""));
    }

    internal Button ClaudeButton { get; }

    internal Button CodexButton { get; }

    /// <summary>
    /// The installed app keeps the server beside its version folders, so that the command still works after an update.
    /// </summary>
    public static string? FindServer(string appFolder)
    {
        string app = Path.TrimEndingDirectorySeparator(appFolder);
        return new[] { Path.Combine(Path.GetDirectoryName(app) ?? app, "mcp", ServerName), Path.Combine(app, "mcp", ServerName) }
            .FirstOrDefault(File.Exists);
    }

    /// <summary>A PowerShell string in which nothing is expanded.</summary>
    private static string Quoted(string path) => $"'{path.Replace("'", "''", StringComparison.Ordinal)}'";

    private static Button Add(Panel page, string name, string label, string start, string? arguments, Action<string> copy)
    {
        var command = new TextBox
        {
            Text = arguments is null ? string.Empty : start + arguments,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 4),
            Visibility = arguments is null ? Visibility.Collapsed : Visibility.Visible,
        };
        AutomationProperties.SetName(command, $"Command for {name}");
        var button = new Button { Content = label, IsEnabled = arguments is not null, HorizontalAlignment = HorizontalAlignment.Left };
        var done = Words(string.Empty);
        AutomationProperties.SetLiveSetting(done, AutomationLiveSetting.Polite);
        button.Click += (_, _) =>
        {
            try
            {
                copy(command.Text);
                done.Text = "Copied.";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                done.Text = "Windows did not allow copying just now. Select the text above and press Ctrl+C.";
            }
        };
        page.Children.Add(command);
        page.Children.Add(button);
        page.Children.Add(done);
        return button;
    }

    private static TextBlock Words(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
}
