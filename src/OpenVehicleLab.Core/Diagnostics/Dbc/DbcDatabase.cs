using System.Collections.Frozen;
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>Definitions read from one <c>.dbc</c> file, with where they came from. Loading a file never proves that it fits a car.</summary>
public sealed class DbcDatabase
{
    private readonly FrozenDictionary<(uint CanId, bool IsExtended), DbcMessage> _byIdentifier;

    internal DbcDatabase(string sourceName, string sha256Hex, string? licenseNotice, ImmutableArray<DbcMessage> messages)
    {
        SourceName = sourceName;
        Sha256Hex = sha256Hex;
        LicenseNotice = licenseNotice;
        Messages = messages;
        _byIdentifier = messages.ToFrozenDictionary(static m => (m.CanId, m.IsExtended));
    }

    /// <summary>File name or other short name. Never a full path.</summary>
    public string SourceName { get; }

    /// <summary>SHA-256 of the exact file bytes, in lower-case hexadecimal.</summary>
    public string Sha256Hex { get; }

    /// <summary>Licence of the file as given by the person who imported it, or null when unknown.</summary>
    public string? LicenseNotice { get; }

    public ImmutableArray<DbcMessage> Messages { get; }

    public DbcMessage? Find(uint canId, bool isExtended) => _byIdentifier.GetValueOrDefault((canId, isExtended));
}
