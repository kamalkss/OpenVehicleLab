using System.Globalization;
using System.Security.Cryptography;

namespace OpenVehicleLab.Adapters.Wire;

[Flags]
public enum J2534Protocols
{
    None = 0,
    Iso15765 = 1,
    Can = 2,
    Iso9141 = 4,
    Iso14230 = 8,
    CanFd = 16,
    DoIp = 32,
}

/// <summary>One installed driver as Windows lists it, before its file is looked at.</summary>
public sealed record J2534DriverRegistration(
    string Version, string Vendor, string Name, string FunctionLibraryPath, J2534Protocols Protocols)
{
    public override string ToString() => $"J2534 driver {Version}";
}

public interface IJ2534DriverCatalog
{
    /// <summary>Lists what is installed. It loads no driver and touches no device.</summary>
    IReadOnlyList<J2534DriverRegistration> ReadInstalled();
}

/// <summary>One driver chosen to be opened. The permission names the DLL's contents, not its name or place.</summary>
public sealed record J2534Endpoint(
    string Version, string Vendor, string Name, string FunctionLibraryPath, J2534Bitness Bitness, string? DllSha256Hex)
{
    public string? DeviceIdentity => DllSha256Hex is null ? null : IdentityOf(Version, DllSha256Hex);

    public static string IdentityOf(string version, string sha256Hex) => $"j2534:{version}:{sha256Hex}";

    /// <summary>Never the path: it can hold the person's name.</summary>
    public override string ToString() => $"{Vendor} {Name} (J2534 {Version})";
}

public sealed record J2534DriverEntry(
    string Version, string Vendor, string Name, string FunctionLibraryPath, J2534Bitness Bitness, string? DllSha256Hex, J2534Protocols Protocols)
{
    /// <summary>The one programming interface this app speaks.</summary>
    public const string SupportedVersion = "04.04";

    public J2534Endpoint Endpoint => new(Version, Vendor, Name, FunctionLibraryPath, Bitness, DllSha256Hex);

    /// <summary>Why the app cannot use this driver, or null.</summary>
    public string? Problem => ProblemWith(Version, Bitness, DllSha256Hex);

    public bool CanConnect => Problem is null;

    public string Description =>
        $"{Vendor} – {Name} (J2534 {Version}, {Bits}, {(Protocols == J2534Protocols.None ? "protocols not stated" : Protocols.ToString())})" +
        (Problem is { } problem ? $". {problem}" : string.Empty);

    private string Bits => Bitness switch
    {
        J2534Bitness.X64 => "64-bit",
        J2534Bitness.X86 => "32-bit",
        J2534Bitness.Missing => "file missing",
        _ => "unknown type",
    };

    internal static string? ProblemWith(string version, J2534Bitness bitness, string? sha256Hex) =>
        version != SupportedVersion
            ? $"This driver offers J2534 {version}, a different programming interface that this app does not speak yet."
            : bitness switch
            {
                J2534Bitness.X86 => "This J2534 driver is 32-bit; this 64-bit app needs a 64-bit J2534 driver.",
                J2534Bitness.Missing => "The driver's file is not on this PC, or is not a local file.",
                J2534Bitness.X64 when sha256Hex is not null => null,
                _ => "The driver's file could not be read as a 64-bit Windows library.",
            };

    public override string ToString() => Description;
}

/// <summary>Says when a driver's name matches copies known to misbehave. It never vouches for any other.</summary>
public static class J2534CloneGuard
{
    private static readonly string[] KnownCopies = ["XHorse", "MVCI", "MINI-VCI", "MINI VCI", "v1.4.1"];

    public static string? Caution(string vendor, string name) =>
        KnownCopies.Any(known => $"{vendor} {name}".Contains(known, StringComparison.OrdinalIgnoreCase))
            ? "Caution: many copies of this cable are sold, and some drop data or misreport. Compare what you read with a second tool."
            : null;
}

public static partial class J2534Adapters
{
    private const long LargestDll = 256L << 20;
    private const int MaxName = 64;

    /// <summary>The installed drivers. Only their files are read; nothing is loaded.</summary>
    public static IReadOnlyList<J2534DriverEntry> List(IJ2534DriverCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return
        [
            .. catalog.ReadInstalled().Select(static driver =>
            {
                using FileStream? file = OpenDll(driver.FunctionLibraryPath, out J2534Bitness bitness, out string? hash);
                return new J2534DriverEntry(
                    Clean(driver.Version), Clean(driver.Vendor), Clean(driver.Name), driver.FunctionLibraryPath, bitness, hash, driver.Protocols);
            }),
        ];
    }

    /// <summary>
    /// Reads a driver's file and keeps it open, so that it cannot be changed or replaced until the stream is closed.
    /// Only a full path to a file on this PC is accepted. Null when the file cannot be read.
    /// </summary>
    internal static FileStream? OpenDll(string path, out J2534Bitness bitness, out string? sha256Hex)
    {
        bitness = J2534Bitness.Missing;
        sha256Hex = null;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }

        FileStream? file = null;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > LargestDll)
            {
                bitness = J2534Bitness.Unknown;
            }
            else
            {
                bitness = PeBitnessInspector.Inspect(file);
                file.Position = 0;
                sha256Hex = Convert.ToHexStringLower(SHA256.HashData(file));
            }

            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            file?.Dispose();
            bitness = J2534Bitness.Missing;
            sha256Hex = null;
            return null;
        }
    }

    /// <summary>A name from the registry or a driver, made safe to show: no control characters and never a path.</summary>
    internal static string Clean(string? text)
    {
        string kept = new string([.. (text ?? string.Empty)
            .Where(static c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)
            .Take(MaxName)]).Trim();
        return kept.Length == 0 || kept.Contains('\\') || kept.StartsWith('/') ? "(unnamed)" : kept;
    }
}
