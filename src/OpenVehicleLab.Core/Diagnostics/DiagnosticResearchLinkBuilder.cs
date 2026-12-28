using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Constructs inspectable, privacy-filtered search queries and HTTPS links for user-initiated external research.
/// Strips VIN-like tokens and local file paths, and preserves UK vs US applicability caveats.
/// </summary>
public static class DiagnosticResearchLinkBuilder
{
    public static string BuildSanitizedQuery(
        VehicleApplicabilityProfile? profile,
        string? targetDtc,
        IEnumerable<string>? relatedSignalIds = null)
    {
        var parts = new List<string>();
        if (profile is not null)
        {
            if (profile.ModelYear.HasValue)
            {
                parts.Add(profile.ModelYear.Value.ToString(CultureInfo.InvariantCulture));
            }

            AddIfClean(parts, profile.Manufacturer);
            AddIfClean(parts, profile.Model);
            AddIfClean(parts, profile.Engine);
            AddIfClean(parts, profile.Market);
        }

        AddIfClean(parts, string.IsNullOrWhiteSpace(targetDtc) ? null : targetDtc.Trim().ToUpperInvariant());

        if (relatedSignalIds is not null)
        {
            foreach (string signal in relatedSignalIds.Take(3))
            {
                AddIfClean(parts, DiagnosticSensorCatalogBuilder.FormatSignalName(signal));
            }
        }

        return parts.Count == 0
            ? "OBD-II automotive diagnostic investigation"
            : SanitizeText(string.Join(' ', parts));
    }

    public static string SanitizeText(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return string.Empty;
        }

        string[] rawTokens = rawInput.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var cleanTokens = new List<string>(rawTokens.Length);
        foreach (string token in rawTokens)
        {
            if (IsPathToken(token))
            {
                cleanTokens.Add("[redacted-path]");
            }
            else if (ContainsVinLikeRun(token))
            {
                cleanTokens.Add("[redacted-vin]");
            }
            else
            {
                cleanTokens.Add(token);
            }
        }

        return string.Join(' ', cleanTokens);
    }

    public static ImmutableArray<DiagnosticResearchLink> BuildLinks(string? sanitizedOrRawQuery)
    {
        string cleanQuery = SanitizeText(sanitizedOrRawQuery);
        if (string.IsNullOrWhiteSpace(cleanQuery))
        {
            cleanQuery = "OBD-II diagnostic trouble code";
        }

        string encodedQuery = Uri.EscapeDataString(cleanQuery);
        return
        [
            new DiagnosticResearchLink(
                "Toyota / Lexus Europe (TechDoc EU)",
                "Official UK/EU Repair Manuals & Wiring Diagrams",
                "UK / EU",
                "Paid OEM subscription; manual user lookup only",
                "https://www.lexus-tech.eu/",
                "Authoritative source for RHD UK Lexus applicability, circuits, and DID specifications."),

            new DiagnosticResearchLink(
                "UK DVSA",
                "Check Vehicle Safety Recalls (UK)",
                "United Kingdom",
                "Public UK government portal; user-initiated check",
                "https://www.check-vehicle-recalls.service.gov.uk/",
                "Covers safety recalls for UK-market vehicles; does not include general TSB diagnostics."),

            new DiagnosticResearchLink(
                "US DOT / NHTSA",
                "NHTSA Recalls & Manufacturer Communications",
                "United States ONLY",
                "Public US dataset; check applicability mismatch risk",
                "https://www.nhtsa.gov/recalls",
                "WARNING: North American calibrations, emissions, and wiring may differ from UK/EU vehicles."),

            new DiagnosticResearchLink(
                "DuckDuckGo Web Search",
                $"Search technical discussions: {cleanQuery}",
                "General Web",
                "User-initiated browser launch; VIN and file paths stripped",
                $"https://duckduckgo.com/?q={encodedQuery}",
                "External search results are untrusted community/vendor material; verify against OEM specs."),
        ];
    }

    public static bool TryValidateLaunchUrl(string? url, out Uri? validatedUri)
    {
        validatedUri = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        validatedUri = parsed;
        return true;
    }

    // Characters after which a path may start inside a token (key=value, (path), "path", [path], file:path ...).
    private const string PathLeadIns = "=:(\"'[{<,;";

    /// <summary>
    /// Whitespace tokens are the redaction unit. A token is a path when a path start occurs at its beginning or right
    /// after a lead-in delimiter, or when it contains a backslash (a backslash never occurs in ordinary diagnostic text,
    /// so this also catches the tail of a Windows path whose directory names contain spaces).
    /// </summary>
    private static bool IsPathToken(string token)
    {
        if (token.Contains('\\', StringComparison.Ordinal))
        {
            return true;
        }

        if (token.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        for (int i = 0; i < token.Length; i++)
        {
            if (i > 0 && PathLeadIns.IndexOf(token[i - 1], StringComparison.Ordinal) < 0)
            {
                continue;
            }

            if (IsPathStart(token.AsSpan(i)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPathStart(ReadOnlySpan<char> s)
    {
        // Drive path with either separator: C:\x or C:/x
        if (s.Length >= 3 && char.IsAsciiLetter(s[0]) && s[1] == ':' && s[2] is '\\' or '/')
        {
            return true;
        }

        if (s.StartsWith("~/", StringComparison.Ordinal)
            || s.StartsWith("./", StringComparison.Ordinal)
            || s.StartsWith("../", StringComparison.Ordinal))
        {
            return true;
        }

        // Absolute POSIX path: "/" followed by a letter, e.g. /home/x, /Library/x, /root (a lone "/" or "/10" is not a path).
        return s.Length >= 2 && s[0] == '/' && char.IsAsciiLetter(s[1]);
    }

    /// <summary>
    /// True when any maximal ASCII-alphanumeric run in the token is a VIN-shaped 17-character token (optionally glued to
    /// a "VIN" prefix). Scanning runs instead of the whole token handles punctuation-wrapped and label-prefixed VINs
    /// such as "(1HGCM82633A004352)" or "VIN:1HGCM82633A004352".
    /// </summary>
    private static bool ContainsVinLikeRun(string token)
    {
        int i = 0;
        while (i < token.Length)
        {
            if (!char.IsAsciiLetterOrDigit(token[i]))
            {
                i++;
                continue;
            }

            int start = i;
            while (i < token.Length && char.IsAsciiLetterOrDigit(token[i]))
            {
                i++;
            }

            ReadOnlySpan<char> run = token.AsSpan(start, i - start);
            if (run.Length == 17 && IsVinLikeRun(run))
            {
                return true;
            }

            if (run.Length == 20 && run.StartsWith("VIN", StringComparison.OrdinalIgnoreCase) && IsVinLikeRun(run[3..]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsVinLikeRun(ReadOnlySpan<char> run)
    {
        bool hasLetter = false;
        bool hasDigit = false;
        foreach (char ch in run)
        {
            if (char.IsAsciiDigit(ch))
            {
                hasDigit = true;
                continue;
            }

            char upper = char.ToUpperInvariant(ch);
            if (upper is 'I' or 'O' or 'Q')
            {
                return false;
            }

            hasLetter = true;
        }

        return hasLetter && hasDigit;
    }

    private static void AddIfClean(List<string> parts, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        string cleaned = SanitizeText(value);
        if (!string.IsNullOrWhiteSpace(cleaned))
        {
            parts.Add(cleaned);
        }
    }
}
