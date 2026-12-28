using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Canonical;

/// <summary>
/// Normative OVL-CANON-1 canonical binary encoder and incremental SHA-256 evidence digester.
/// Provides both bounded streaming (<see cref="EncodeAndHashAsync"/>) and in-memory (<see cref="EncodeAndHash"/>) entry points
/// backed by a single authoritative primitive encoder. Writes to caller-owned streams without disposing them.
/// </summary>
public static class CanonicalEvidenceEncoder
{
    public const string FormatVersion = "OVL-CANON-1";
    public const string DigestPrefix = "ovl-evid-1:sha256:";
    internal static ReadOnlySpan<byte> HeaderMagic => "OVL-CANON-1\n"u8;
    internal static ReadOnlySpan<byte> TerminalMagic => "END-OVL-CANON-1\n"u8;

    /// <summary>
    /// Incrementally encodes and hashes a consistent read-only evidence snapshot without materializing all records.
    /// Does not dispose <paramref name="destination"/>.
    /// </summary>
    public static async Task<string> EncodeAndHashAsync(
        ICommittedEvidenceReader reader,
        Stream? destination = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(reader);
        using var hasher = new CanonicalEvidenceStreamHasher(reader.Header, destination);
        await foreach (
            AssembledRecord record in reader
                .ReadRecordsAsync(cancellationToken)
                .ConfigureAwait(false)
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasher.WriteRecord(record);
        }

        return hasher.Complete(cancellationToken);
    }

    /// <summary>
    /// Encodes an in-memory assembled session into <paramref name="destination"/> (if non-null)
    /// and returns the incremental SHA-256 digest. Does not dispose <paramref name="destination"/>.
    /// </summary>
    public static string EncodeAndHash(
        AssembledEvidenceSession session,
        Stream? destination = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Records.IsDefault)
        {
            throw new ArgumentException(
                "Session Records array must not be default.",
                nameof(session)
            );
        }

        if (session.TerminalAppendIndex != session.Records.Length)
        {
            throw new InvalidOperationException(
                $"TerminalAppendIndex ({session.TerminalAppendIndex}) does not match actual record count ({session.Records.Length})."
            );
        }

        var header = new EvidenceSnapshotHeader(
            session.RuntimeSessionId.ToString("N"),
            session.SchemaVersion,
            FormatVersion,
            session.Provenance,
            session.CreatedUtc,
            Recording.RuntimeSessionState.Finalized,
            session.OperationalOutcome,
            session.Completeness,
            session.CompletenessReasons,
            session.TerminalAppendIndex,
            session.ClockSegments
        );
        using var hasher = new CanonicalEvidenceStreamHasher(header, destination);
        foreach (AssembledRecord record in session.Records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasher.WriteRecord(record);
        }

        return hasher.Complete(cancellationToken);
    }

    public static byte[] EncodeToBytes(AssembledEvidenceSession session, out string digest)
    {
        using var ms = new MemoryStream();
        digest = EncodeAndHash(session, ms);
        return ms.ToArray();
    }

    internal static bool IsValidEvidenceDigest(string? digest)
    {
        if (
            string.IsNullOrEmpty(digest)
            || !digest.StartsWith(DigestPrefix, StringComparison.Ordinal)
        )
        {
            return false;
        }

        ReadOnlySpan<char> hex = digest.AsSpan(DigestPrefix.Length);
        if (hex.Length != 64)
        {
            return false;
        }

        foreach (char c in hex)
        {
            bool valid = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }
}
