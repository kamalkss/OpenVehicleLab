using System.Globalization;
using System.Text;

namespace OpenVehicleLab.Core.Export;

/// <summary>Writes the report files of one recording into a new folder. An existing folder is never changed.</summary>
public static class SessionReportFolder
{
    public const string HtmlFileName = "report.html";
    public const string SummaryFileName = "summary.txt";
    public const string ReadingsFileName = "readings.csv";
    public const string AdapterFileName = "adapter.txt";
    public const string DiaryFileName = "diary.csv";

    /// <summary>The name itself says that readings are missing, because a note inside would break the table.</summary>
    public const string PartialReadingsFileName = "readings-partial.csv";

    private const int MaxSameName = 1_000;
    private const int MaxTries = 20;
    private static readonly TimeSpan BetweenTries = TimeSpan.FromMilliseconds(100);

    /// <summary>Makes all files or none. Returns the new folder.</summary>
    /// <param name="adapter">What <see cref="AdapterReport.Write"/> said about this reading, if that is known.</param>
    /// <param name="diary">The person's own diary as a table. Only given when the person asked for it.</param>
    public static async Task<string> WriteAsync(
        SessionReport session, string parentDirectory, string? adapter = null, string? diary = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(parentDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string parent = Path.GetFullPath(parentDirectory);
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, ".ovl-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            string readings = session.Report.IsPartialAnalysis ? PartialReadingsFileName : ReadingsFileName;
            await WriteFileAsync(Path.Combine(staging, HtmlFileName), writer => HtmlReportWriter.Write(session, writer), cancellationToken).ConfigureAwait(false);
            await WriteFileAsync(Path.Combine(staging, readings), writer => ReadingsCsvWriter.Write(session, writer), cancellationToken).ConfigureAwait(false);
            await WriteFileAsync(Path.Combine(staging, SummaryFileName), writer => writer.Write(session.WriteSummary()), cancellationToken).ConfigureAwait(false);
            if (adapter is not null)
            {
                await WriteFileAsync(Path.Combine(staging, AdapterFileName), writer => writer.Write(adapter), cancellationToken).ConfigureAwait(false);
            }

            if (diary is not null)
            {
                await WriteFileAsync(Path.Combine(staging, DiaryFileName), writer => writer.Write(diary), cancellationToken).ConfigureAwait(false);
            }

            return await MoveToFreeNameAsync(staging, parent, session.RecordedUtc ?? DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            CsvEvidenceExporter.TryDeleteDirectory(staging);
            throw;
        }
    }

    // With a byte order mark, so that Excel shows units such as °C correctly.
    private static async Task WriteFileAsync(string path, Action<TextWriter> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        write(writer);
    }

    private static async Task<string> MoveToFreeNameAsync(string staging, string parent, DateTimeOffset time, CancellationToken cancellationToken)
    {
        string name = string.Create(CultureInfo.InvariantCulture, $"OpenVehicleLab-report-{time.UtcDateTime:yyyyMMdd-HHmmss}");
        for (int number = 1; number <= MaxSameName; number++)
        {
            string target = Path.Combine(parent, number == 1 ? name : string.Create(CultureInfo.InvariantCulture, $"{name}-{number}"));
            if (!Path.Exists(target))
            {
                await RetryAsync(() => Directory.Move(staging, target), cancellationToken).ConfigureAwait(false);
                return target;
            }
        }

        throw new IOException("There are already too many reports of this recording in that folder.");
    }

    /// <summary>A virus scanner can hold the new files for a moment. Windows then refuses to rename their folder.</summary>
    internal static async Task RetryAsync(Action action, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < MaxTries && (ex is IOException or UnauthorizedAccessException))
            {
                await Task.Delay(BetweenTries, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
