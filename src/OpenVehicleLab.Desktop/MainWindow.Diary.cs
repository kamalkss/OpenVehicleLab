using System.IO;
using System.Text;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Diary;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Baselines;
using OpenVehicleLab.Desktop.Context;
using OpenVehicleLab.Desktop.Diary;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Desktop.Start;

namespace OpenVehicleLab.Desktop;

/// <summary>The car diary. It uses the same local history file as the Expert page, and stays on this PC.</summary>
public partial class MainWindow
{
    private const string DiaryLabel = "Local Vehicle History";

    /// <summary>From here on, the page says how much room is left.</summary>
    private const int RoomToMention = 50;

    private int _diaryGeneration;
    private DiaryCar? _diaryCarChosen;
    private string? _diaryCarBefore;
    private int _diaryWork;
    private string? _diarySlot;

    /// <summary>Asks where the table goes. Null when the person cancels.</summary>
    internal Func<string, string?> PickDiaryFile { get; set; } = static name =>
    {
        var dialog = new SaveFileDialog { Title = "Save the diary as a table", FileName = name, DefaultExt = ".csv", Filter = "Table (*.csv)|*.csv" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };

    internal DiaryView DiaryPanel => DiaryArea;

    internal bool DiaryIsIdle => _diaryWork == 0;

    /// <summary>The car of the window, else the car of the last reading.</summary>
    private DiaryCar? CarForDiary =>
        HealthyDesignation.IsCarNamed(_currentProfile) ? new DiaryCar(_currentProfile.ProfileId, CarWords() ?? _currentProfile.ProfileId)
        : _currentProfile == VehicleApplicabilityProfile.Unknown && CarKnowledge.FromScenario(_lastReading.Recording?.Label?.Provenance.ScenarioId)?.Car is { } last
            ? new DiaryCar(last.Id, last.Name)
            : null;

    private void InitializeDiary()
    {
        DiaryArea.EntryWanted = SaveDiaryEntry;
        DiaryArea.DeleteWanted = DeleteDiaryEntry;
        DiaryArea.CarWanted = car =>
        {
            (_diaryCarChosen, _diaryCarBefore) = (car, CarForDiary?.Id);
            RefreshDiary();
        };
        DiaryArea.SlotWanted = slot =>
        {
            _diarySlot = slot;
            RefreshDiary();
        };
        DiaryArea.OpenWanted = async reading => await DiaryWorkAsync(() => OpenFromDiaryAsync(reading)).ConfigureAwait(true);
        DiaryArea.CompareWanted = async around => await DiaryWorkAsync(() => CompareAroundAsync(around)).ConfigureAwait(true);
        DiaryArea.SaveTableWanted = SaveDiaryTable;
    }

    /// <summary>Reads the stored entries and the names of the recordings again, away from the window's own thread. It writes nothing.</summary>
    private async void RefreshDiary()
    {
        if (_isClosed || !ReferenceEquals(MainTabs.SelectedItem, DiaryTab))
        {
            return;
        }

        int generation = ++_diaryGeneration;
        DiaryCar? car = CarForDiary;
        if (_diaryCarChosen is not null && _diaryCarBefore == car?.Id)
        {
            car = _diaryCarChosen; // Until the window itself goes to another car.
        }
        else
        {
            _diaryCarChosen = null;
        }

        if (car?.Id != DiaryArea.Page.Car?.Id)
        {
            _diarySlot = null; // A label belongs to one car.
        }

        string? slot = _diarySlot;

        string?[] folders = [_carFolder, CarWorkspace];
        CancellationToken stop = _windowShutdownCts.Token;
        await DiaryWorkAsync(async () =>
        {
            DiaryPage page = await Task.Run(() => ReadDiary(car, folders, stop, slot), stop).ConfigureAwait(true);
            if (generation == _diaryGeneration && !_isClosed)
            {
                DiaryArea.Show(page);
            }
        }).ConfigureAwait(true);
    }

    private DiaryPage ReadDiary(DiaryCar? car, string?[] folders, CancellationToken stop, string? slot = null)
    {
        List<DiaryCar> cars = [.. CarKnowledge.Cars.Select(static c => new DiaryCar(c.Car!.Id, c.Car.Name))];
        if (car is not { } known)
        {
            return new DiaryPage(null, cars, CarDiary.Build([], []), [], CanWrite: false);
        }

        if (!cars.Contains(known))
        {
            cars.RemoveAll(c => c.Id == known.Id);
            cars.Add(known);
        }

        var cautions = new List<string>();
        ContextStorageOperationResult<IReadOnlyList<VehicleHistoryEntry>> stored = DesktopContextStorageCoordinator.Execute(DiaryLabel, _historyStore.FilePath, _historyStore.LoadAll);
        IReadOnlyList<VehicleHistoryEntry> all = stored.Value ?? [];
        int room = LocalVehicleHistoryStore.MaxEntries - all.Count;
        if (!stored.Succeeded)
        {
            cautions.Add(InPlainWords(stored.ErrorKind));
        }
        else if (room <= 0)
        {
            cautions.Add(InPlainWords(LocalContextStorageErrorKind.Full));
        }
        else if (room <= RoomToMention)
        {
            cautions.Add($"Your diary has room for {room} more entries. Save it as a table, then delete old entries. The app never deletes one by itself.");
        }

        DiaryReading[] readings = [];
        try
        {
            readings =
            [
                .. _recordings.Read(folders, DateTimeOffset.UtcNow, stop)
                    .Where(r => r.IsCarReading && r.Label!.State is RuntimeSessionState.Finalized or RuntimeSessionState.Faulted
                        && CarKnowledge.FromScenario(r.Label.Provenance.ScenarioId)?.Car?.Id == known.Id)
                    .Select(static r => new DiaryReading(r.Name, r.Label!.CreatedUtc.LocalDateTime, r.Reference.SessionId, r.Reference.WorkspaceRoot!)),
            ];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cautions.Add("The folder with your readings could not be read, so they are not in this list.");
        }

        VehicleHistoryEntry[] mine = [.. all.Where(e => string.Equals(e.VehicleProfileId, known.Id, StringComparison.OrdinalIgnoreCase))];
        string[] slots = [.. mine.Select(static e => e.GarageSlotId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        if (slot is not null && stored.Succeeded)
        {
            // Readings that the history gives to another label go too.
            var elsewhere = mine.Where(e => e.GarageSlotId is { } other && !other.Equals(slot, StringComparison.OrdinalIgnoreCase))
                .Select(static e => e.SessionId).ToHashSet(StringComparer.Ordinal);
            readings = [.. readings.Where(r => !elsewhere.Contains(r.SessionId))];
            mine = [.. _historyStore.LoadForVehicle(known.Id, slot)];
        }

        return new DiaryPage(known, cars, CarDiary.Build(mine, readings), cautions, stored.Succeeded, slots, slot);
    }

    private string? SaveDiaryEntry(DiaryDraft draft)
    {
        if (DiaryArea.Page.Car is not { } car)
        {
            return "Choose the car first.";
        }

        VehicleHistoryEntry entry = (draft.Changed ?? new VehicleHistoryEntry(
            string.Empty, VehicleHistoryEntry.SupportedFormatVersion, car.Id, car.Name,
            draft.Kind switch
            {
                DiaryKind.Fuel => VehicleHistoryEntryKind.FuelFillUp,
                DiaryKind.Repair => VehicleHistoryEntryKind.RepairEvent,
                DiaryKind.Symptom => VehicleHistoryEntryKind.Symptom,
                _ => VehicleHistoryEntryKind.UserNote,
            },
            "User Entry (unverified)", null, null, string.Empty, string.Empty, null, null, null,
            ReferenceRecordingCategory.None, ReferenceValidationTier.UserDesignated, null, [], string.Empty)) with
        {
            UserEventDate = draft.Day is { } day ? CarDiary.ForStorage(day) : null,
            Title = draft.Title,
            Notes = draft.Notes,
            AssociatedDtcs = draft.Codes,
            Odometer = draft.Odometer,
            Fuel = draft.Fuel,
            GarageSlotId = draft.GarageSlotId,
        };
        ContextStorageOperationResult<VehicleHistoryEntry> saved = DesktopContextStorageCoordinator.Execute(DiaryLabel, _historyStore.FilePath, () => _historyStore.Upsert(entry));
        if (!saved.Succeeded)
        {
            return InPlainWords(saved.ErrorKind);
        }

        FooterStatusText.Text = "Saved in your car diary.";
        RefreshHistoryAndCompareUi();
        return null;
    }

    private void DeleteDiaryEntry(VehicleHistoryEntry entry)
    {
        ContextStorageOperationResult<bool> deleted = DesktopContextStorageCoordinator.ExecuteAction(DiaryLabel, _historyStore.FilePath, () => _historyStore.Delete(entry.EntryId));
        if (!deleted.Succeeded)
        {
            ShowError("Entry Not Deleted", InPlainWords(deleted.ErrorKind));
            return;
        }

        FooterStatusText.Text = "Deleted from your car diary.";
        RefreshHistoryAndCompareUi();
    }

    private async Task OpenFromDiaryAsync(DiaryReading reading)
    {
        if (await OpenDiaryReadingAsync(reading).ConfigureAwait(true) && !_isClosed)
        {
            MainTabs.SelectedItem = CheckUpTab;
        }
    }

    /// <summary>Opens the later reading, and compares it with the earlier one on the page that already does that.</summary>
    private async Task CompareAroundAsync(RepairReadings around)
    {
        if (around is not { Before: { } before, After: { } after } || !await OpenDiaryReadingAsync(after).ConfigureAwait(true) || _isClosed)
        {
            return;
        }

        MainTabs.SelectedItem = HistoryCompareTab;
        HistoryRightTabs.SelectedIndex = 0;
        _suppressCompareChange = true;
        try
        {
            Choose(CompareSessionASelector, before);
            Choose(CompareSessionBSelector, after);
        }
        finally
        {
            _suppressCompareChange = false;
        }

        SyncComparisonSelectionFromUiAndInvalidateIfChanged();
        if (CompareSessionsSignalSelector.SelectedItem is not null)
        {
            await RunSessionCompareAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Selects a reading, also when its folder is not the one that is open.</summary>
    private static void Choose(ComboBox selector, DiaryReading reading)
    {
        var wanted = new SessionReference(reading.Folder, reading.SessionId);
        SessionReference[] offered = [.. selector.Items.Cast<SessionReference>()];
        SessionReference? known = Array.Find(offered, r => r.HasSameIdentity(wanted));
        if (known is null)
        {
            selector.ItemsSource = offered.Append(wanted).ToArray();
        }

        selector.SelectedItem = known ?? wanted;
    }

    private async Task<bool> OpenDiaryReadingAsync(DiaryReading reading) =>
        GuardNoActiveAcquisition("open a saved recording")
        && await OpenSessionCoreAsync(new SessionReference(reading.Folder, reading.SessionId)).ConfigureAwait(true);

    private async Task DiaryWorkAsync(Func<Task> work)
    {
        _diaryWork++;
        try
        {
            await work().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_windowShutdownCts.IsCancellationRequested)
        {
            // The window is closing.
        }
        finally
        {
            _diaryWork--;
        }
    }

    private void SaveDiaryTable()
    {
        if (PickDiaryFile($"Car diary {DiaryArea.Page.Car?.Name}.csv") is not { } file)
        {
            return;
        }

        try
        {
            // With a byte order mark, so that Excel shows every letter correctly.
            File.WriteAllText(file, DiaryTable(DiaryArea.Page.Diary), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            FooterStatusText.Text = $"Diary saved as '{Path.GetFileName(file)}'.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowError("Diary Not Saved", "The table could not be saved there. If it is open in another program, close it there, or choose another place. Your diary was not changed.");
        }
    }

    /// <summary>The diary of the car in the report, or why it is left out. Only used when the person ticked it.</summary>
    private (string? Table, string? WhyNot) DiaryForReport(LoadedDiagnosticSession session, CancellationToken stop)
    {
        VehicleApplicabilityProfile car = session.Report.VehicleProfile;
        if (!HealthyDesignation.IsCarNamed(car))
        {
            return (null, " Your diary is not in it, because this recording does not belong to a car you chose.");
        }

        DiaryPage page = ReadDiary(new DiaryCar(car.ProfileId, car.ProfileId), [_carFolder, session.WorkspaceRoot], stop);
        return page.CanWrite ? (DiaryTable(page.Diary), null) : (null, " Your diary is not in it, because the diary file could not be read.");
    }

    private static string DiaryTable(CarDiary diary)
    {
        using var writer = new StringWriter();
        DiaryCsv.Write(diary, writer);
        return writer.ToString();
    }

    private static string InPlainWords(LocalContextStorageErrorKind? kind) => kind switch
    {
        LocalContextStorageErrorKind.Full => "Your diary is full. Save it as a table, then delete old entries. The app never deletes one by itself.",
        LocalContextStorageErrorKind.LockTimeout => "The diary is in use by another program. Try again in a moment.",
        LocalContextStorageErrorKind.PermissionDenied => "Windows did not allow access to the diary file. It was not changed.",
        LocalContextStorageErrorKind.FileTooLarge or LocalContextStorageErrorKind.MalformedJson or LocalContextStorageErrorKind.InvalidContent =>
            "The diary file is damaged, or it is from a newer version of the app. It was not changed. The file is 'vehicle-history.json' in the app's data folder.",
        _ => "The diary file could not be read or saved. Check that the disk is not full. What was stored before is still there.",
    };
}
