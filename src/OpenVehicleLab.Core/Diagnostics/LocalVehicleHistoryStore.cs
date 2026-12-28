using System.Globalization;
using System.Text.Json;
using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Cross-process locked, bounded, atomic JSON persistence for local vehicle history, session associations,
/// reference recordings, and maintenance/repair events outside SQLite raw evidence databases.
/// </summary>
public sealed class LocalVehicleHistoryStore
{
    public const int MaxEntries = 500;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly AtomicLockedJsonFile _file;

    public LocalVehicleHistoryStore(string? filePath = null, LocalJsonStoreOptions? options = null)
    {
        string resolvedPath = !string.IsNullOrWhiteSpace(filePath)
            ? Path.GetFullPath(filePath)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OpenVehicleLab",
                "vehicle-history.json");

        _file = new AtomicLockedJsonFile(resolvedPath, options);
    }

    public string FilePath => _file.TargetPath;

    internal AtomicLockedJsonFile StorageFile => _file;

    public IReadOnlyList<VehicleHistoryEntry> LoadAll() => LoadAll(CancellationToken.None);

    public IReadOnlyList<VehicleHistoryEntry> LoadAll(CancellationToken cancellationToken) =>
        _file.Read(
                static () => new List<VehicleHistoryEntry>(),
                ValidateEntries,
                JsonOptions,
                cancellationToken)
            .ConvertAll(static e => e with
            {
                VehicleProfileId = CarKnowledge.CurrentId(e.VehicleProfileId),
                GarageSlotId = GarageSlotValidator.Problem(e.GarageSlotId) is null ? e.GarageSlotId : null,
            });

    public IReadOnlyList<VehicleHistoryEntry> LoadForVehicle(string? vehicleProfileId, string? garageSlotId = null) =>
        LoadForVehicle(vehicleProfileId, CancellationToken.None, garageSlotId);

    public IReadOnlyList<VehicleHistoryEntry> LoadForVehicle(
        string? vehicleProfileId,
        CancellationToken cancellationToken,
        string? garageSlotId = null)
    {
        IReadOnlyList<VehicleHistoryEntry> all = LoadAll(cancellationToken);
        if (!string.IsNullOrWhiteSpace(garageSlotId))
        {
            // Entries of another car's slot are left out. Entries without a slot stay: they are from before slots.
            all = [.. all.Where(e => e.GarageSlotId is null || string.Equals(e.GarageSlotId, garageSlotId.Trim(), StringComparison.OrdinalIgnoreCase))];
        }

        if (string.IsNullOrWhiteSpace(vehicleProfileId))
        {
            return all;
        }

        string key = vehicleProfileId.Trim();
        return all
            .Where(e => string.Equals(e.VehicleProfileId, key, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public VehicleHistoryEntry Upsert(VehicleHistoryEntry entry) => Upsert(entry, CancellationToken.None);

    public VehicleHistoryEntry Upsert(VehicleHistoryEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        string effectiveId = string.IsNullOrWhiteSpace(entry.EntryId)
            ? Guid.NewGuid().ToString("N")[..12]
            : entry.EntryId.Trim();

        VehicleHistoryEntry stamped = entry with
        {
            EntryId = effectiveId,
            FormatVersion = VehicleHistoryEntry.SupportedFormatVersion,
            CreatedUtc = string.IsNullOrWhiteSpace(entry.CreatedUtc)
                ? DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
                : entry.CreatedUtc,
        };

        string? entryError = GarageSlotValidator.Problem(stamped.GarageSlotId) ?? ValidateEntry(stamped, 0);
        if (!string.IsNullOrEmpty(entryError))
        {
            throw new ArgumentException(entryError, nameof(entry));
        }

        _file.Update(
            static () => new List<VehicleHistoryEntry>(),
            all =>
            {
                bool isNew = all.RemoveAll(e => string.Equals(e.EntryId, effectiveId, StringComparison.Ordinal)) == 0;
                if (isNew && all.Count >= MaxEntries)
                {
                    throw new LocalContextStorageException(
                        LocalContextStorageErrorKind.Full,
                        FilePath,
                        $"The history already has {all.Count} entries. The most is {MaxEntries}. Delete entries that you no longer need.");
                }

                all.Insert(0, stamped);

                return (all, true);
            },
            ValidateEntries,
            JsonOptions,
            cancellationToken);

        return stamped;
    }

    public void Delete(string entryId) => Delete(entryId, CancellationToken.None);

    public void Delete(string entryId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return;
        }

        _file.Update(
            static () => new List<VehicleHistoryEntry>(),
            all =>
            {
                int removed = all.RemoveAll(e => string.Equals(e.EntryId, entryId, StringComparison.Ordinal));
                return (all, removed > 0);
            },
            ValidateEntries,
            JsonOptions,
            cancellationToken);
    }

    private static string? ValidateEntries(List<VehicleHistoryEntry> entries)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            string? error = ValidateEntry(entries[i], i);
            if (!string.IsNullOrEmpty(error))
            {
                return error;
            }
        }

        return null;
    }

    private static string? ValidateEntry(VehicleHistoryEntry? entry, int index)
    {
        if (entry is null)
        {
            return $"Vehicle history entry at index {index} is null.";
        }

        if (!string.Equals(entry.FormatVersion, VehicleHistoryEntry.SupportedFormatVersion, StringComparison.Ordinal))
        {
            return $"Vehicle history entry at index {index} has unsupported FormatVersion '{entry.FormatVersion}'.";
        }

        if (string.IsNullOrWhiteSpace(entry.EntryId))
        {
            return $"Vehicle history entry at index {index} has a missing or blank EntryId.";
        }

        if (entry.VehicleProfileId is null
            || entry.VehicleSummary is null
            || entry.EntrySource is null
            || entry.Title is null
            || entry.Notes is null
            || entry.CreatedUtc is null)
        {
            return $"Vehicle history entry '{entry.EntryId}' at index {index} is missing a required string field.";
        }

        if (!Enum.IsDefined(entry.EntryKind))
        {
            return $"Vehicle history entry '{entry.EntryId}' at index {index} has invalid EntryKind '{entry.EntryKind}'.";
        }

        if (!Enum.IsDefined(entry.ReferenceCategory))
        {
            return $"Vehicle history entry '{entry.EntryId}' at index {index} has invalid ReferenceCategory '{entry.ReferenceCategory}'.";
        }

        if (!Enum.IsDefined(entry.ReferenceTier))
        {
            return $"Vehicle history entry '{entry.EntryId}' at index {index} has invalid ReferenceTier '{entry.ReferenceTier}'.";
        }

        if ((entry.EntryKind == VehicleHistoryEntryKind.FuelFillUp) != (entry.Fuel is not null) || entry.Fuel is { Litres: <= 0 } || entry.Odometer is { Value: < 0 })
        {
            return $"Vehicle history entry '{entry.EntryId}' at index {index} has an impossible fuel amount or mileage.";
        }

        if (!entry.AssociatedDtcs.IsDefaultOrEmpty)
        {
            foreach (string dtc in entry.AssociatedDtcs)
            {
                if (dtc is null)
                {
                    return $"Vehicle history entry '{entry.EntryId}' at index {index} contains a null DTC element.";
                }
            }
        }

        return null;
    }
}
