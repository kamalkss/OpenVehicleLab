using System.Text.Json;

namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <summary>Keeps the results of guided tests on this PC, so that a later result can be read beside an earlier one.</summary>
public sealed class LocalGuidedTestStore
{
    public const int MaxResults = 200;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly AtomicLockedJsonFile _file;

    public LocalGuidedTestStore(string? path = null) => _file = new AtomicLockedJsonFile(
        path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVehicleLab", "guided-tests.json"),
        new LocalJsonStoreOptions());

    public string FilePath => _file.TargetPath;

    /// <summary>The results of one test of one car, the newest first.</summary>
    public IReadOnlyList<GuidedTestResult> Load(string carId, string testId) =>
    [
        .. _file.Read(static () => new List<GuidedTestResult>(), Problem, JsonOptions, CancellationToken.None)
            .Where(r => r.CarId == carId && r.TestId == testId)
            .OrderByDescending(static r => r.RecordedUtc),
    ];

    public void Add(GuidedTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _file.Update(
            static () => new List<GuidedTestResult>(),
            all =>
            {
                if (all.Count >= MaxResults)
                {
                    throw new LocalContextStorageException(
                        LocalContextStorageErrorKind.Full, FilePath, $"{MaxResults} test results are kept, and no more. Nothing was removed.");
                }

                all.Add(result);
                return (all, true);
            },
            Problem,
            JsonOptions,
            CancellationToken.None);
    }

    private static string? Problem(List<GuidedTestResult> all) =>
        all.Exists(static r => r is null || r.CarId is null || r.TestId is null || r.Steps.IsDefault || r.Marks.IsDefault) ? "A test result is incomplete." : null;
}
