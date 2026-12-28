using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace OpenVehicleLab.Core.Authorization;

/// <summary>
/// The parsed local authorization file, or the reason it could not be used. Absence of the file is a normal,
/// locked state, never an error that falls back to permission.
/// </summary>
public sealed class OpenPolicy
{
    public const string SchemaId = "ovl.open-authorization.v1";

    /// <summary>Longest allowed grant lifetime; longer grants make the whole file invalid.</summary>
    public static readonly TimeSpan MaxGrantLifetime = TimeSpan.FromHours(24);

    /// <summary>Lifetime applied when a grant omits <c>expiresUtc</c>: issue time plus this value.</summary>
    public static readonly TimeSpan DefaultGrantLifetime = TimeSpan.FromHours(1);

    private static readonly string[] RootRequired = ["schema", "grants"];
    private static readonly string[] GrantRequired = ["scope", "role", "deviceIdentity", "buildId", "reviewedBy", "issuedUtc"];
    private static readonly string[] GrantOptional = ["expiresUtc"];

    private const int MaxFileBytes = 64 * 1024;
    private const int MaxGrants = 32;

    private OpenPolicy(IReadOnlyList<OpenGrant> grants, OpenDenialReason failure, string failureMessage)
    {
        Grants = grants;
        Failure = failure;
        FailureMessage = failureMessage;
    }

    public IReadOnlyList<OpenGrant> Grants { get; }

    /// <summary><see cref="OpenDenialReason.None"/> when the policy loaded.</summary>
    public OpenDenialReason Failure { get; }

    public string FailureMessage { get; }

    public bool IsLoaded => Failure == OpenDenialReason.None;

    public static OpenPolicy Locked(OpenDenialReason reason, string message) => new([], reason, message);

    /// <summary>Loads the file at <paramref name="path"/>; every failure yields a locked policy.</summary>
    public static OpenPolicy Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            if (OpenPolicyLocation.IsInsideGitWorkingTree(path))
            {
                return Locked(OpenDenialReason.PolicyInsideRepository, "The authorization file must live outside any Git working tree.");
            }

            if (!File.Exists(path))
            {
                return Locked(OpenDenialReason.PolicyMissing, "No local open authorization exists; physical opens are locked.");
            }

            var info = new FileInfo(path);
            if (info.Length > MaxFileBytes)
            {
                return Locked(OpenDenialReason.PolicyInvalid, "The authorization file is too large.");
            }

            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Locked(OpenDenialReason.PolicyUnreadable, "The authorization file could not be read.");
        }
    }

    public static OpenPolicy Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !HasExactProperties(root, RootRequired, optional: []) ||
                root.GetProperty("schema").ValueKind != JsonValueKind.String ||
                root.GetProperty("schema").GetString() != SchemaId ||
                root.GetProperty("grants").ValueKind != JsonValueKind.Array ||
                root.GetProperty("grants").GetArrayLength() > MaxGrants)
            {
                return Invalid("The authorization file does not match the expected schema.");
            }

            var grants = new List<OpenGrant>();
            foreach (JsonElement element in root.GetProperty("grants").EnumerateArray())
            {
                if (!TryParseGrant(element, out OpenGrant? grant))
                {
                    return Invalid("A grant in the authorization file is malformed, unreviewed or longer than the allowed lifetime.");
                }

                grants.Add(grant);
            }

            // One grant per scope, device and build. Two grants that disagree about the role must never be resolved
            // in favour of the more permissive one, so the whole file is refused.
            var seen = new HashSet<(OpenScope, string, string)>();
            foreach (OpenGrant grant in grants)
            {
                if (!seen.Add((grant.Scope, grant.DeviceIdentity.ToUpperInvariant(), grant.BuildId.ToUpperInvariant())))
                {
                    return Invalid("The authorization file holds more than one grant for the same scope, device and build.");
                }
            }

            return new OpenPolicy(grants, OpenDenialReason.None, string.Empty);
        }
        catch (JsonException)
        {
            return Invalid("The authorization file is not valid JSON.");
        }
    }

    private static OpenPolicy Invalid(string message) => Locked(OpenDenialReason.PolicyInvalid, message);

    private static bool TryParseGrant(JsonElement element, [NotNullWhen(true)] out OpenGrant? grant)
    {
        grant = null;
        if (element.ValueKind != JsonValueKind.Object ||
            !HasExactProperties(element, GrantRequired, GrantOptional) ||
            !TryReadEnum(element, "scope", out OpenScope scope) ||
            !TryReadEnum(element, "role", out DeviceRole role) ||
            !TryReadText(element, "deviceIdentity", out string identity) ||
            !TryReadText(element, "buildId", out string buildId) ||
            !TryReadText(element, "reviewedBy", out string reviewedBy) ||
            !TryReadTime(element, "issuedUtc", out DateTimeOffset issued))
        {
            return false;
        }

        // An omitted expiry is a short grant, not an open-ended one.
        DateTimeOffset expires = issued + DefaultGrantLifetime;
        if (element.TryGetProperty("expiresUtc", out _) && !TryReadTime(element, "expiresUtc", out expires))
        {
            return false;
        }

        if (expires <= issued || expires - issued > MaxGrantLifetime)
        {
            return false;
        }

        grant = new OpenGrant(scope, role, identity, buildId, issued, expires, reviewedBy);
        return true;
    }

    /// <summary>
    /// True when every required property is present and nothing else is. Duplicate names (after JSON unescaping) and
    /// names that differ only by case count as errors, so no value can hide behind a repeated or look-alike key.
    /// </summary>
    private static bool HasExactProperties(JsonElement element, string[] required, string[] optional)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name) || (!required.Contains(property.Name, StringComparer.Ordinal) && !optional.Contains(property.Name, StringComparer.Ordinal)))
            {
                return false;
            }
        }

        return required.All(seen.Contains);
    }

    private static bool TryReadText(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out JsonElement property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? text = property.GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 512)
        {
            return false;
        }

        value = text;
        return true;
    }

    private static bool TryReadEnum<T>(JsonElement element, string name, out T value) where T : struct, Enum
    {
        value = default;
        // One whole name only. Enum.TryParse alone would also take "+4", or add up a list like "A, B" into another scope.
        return TryReadText(element, name, out string text) &&
            Enum.GetNames<T>().Contains(text, StringComparer.OrdinalIgnoreCase) &&
            Enum.TryParse(text, ignoreCase: true, out value);
    }

    private static bool TryReadTime(JsonElement element, string name, out DateTimeOffset value)
    {
        value = default;
        return TryReadText(element, name, out string text) &&
            text.EndsWith('Z') &&
            DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);
    }
}
