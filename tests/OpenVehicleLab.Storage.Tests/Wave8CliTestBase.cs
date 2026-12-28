using NUnit.Framework;
using OpenVehicleLab.Cli;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>A temporary workspace with one invented recording, and the command line run in this process.</summary>
public abstract class Wave8CliTestBase
{
    protected const string SessionId = "wave8-cli";

    protected string Folder { get; private set; } = string.Empty;

    protected string Workspace { get; private set; } = string.Empty;

    [SetUp]
    public async Task CreateRecordingAsync()
    {
        Folder = Path.Combine(Path.GetTempPath(), "ovl-wave8-" + Guid.NewGuid().ToString("N"));
        Workspace = Path.Combine(Folder, "workspace");
        Directory.CreateDirectory(Workspace);
        await RecordAsync(SessionId);
    }

    [TearDown]
    public void DeleteFolder()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(Folder, recursive: true);
    }

    protected async Task RecordAsync(string sessionId)
    {
        await using var source = new Wave8RecordingSource();
        await RecordingCoordinator.RecordAsync(source, new SqliteSessionStore(Workspace), sessionId: sessionId);
    }

    protected static (int Exit, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = CommandDispatcher.Run(args, output, error);
        return (exit, output.ToString(), error.ToString());
    }
}
