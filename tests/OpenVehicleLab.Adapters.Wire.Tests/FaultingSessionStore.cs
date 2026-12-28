using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// Test-only <see cref="ISessionStore"/> and <see cref="ISessionInspector"/> wrapper that delegates
/// to a real store while injecting deterministic write, post-commit acknowledgement, or finalization failures.
/// </summary>
internal sealed class FaultingSessionStore : ISessionStore, ISessionInspector
{
    private readonly ISessionStore _innerStore;
    private readonly ISessionInspector? _innerInspector;
    private readonly int _failOnBatchNumber;
    private readonly bool _commitBeforeThrowingAckFailure;
    private readonly bool _failFinalization;

    public FaultingSessionStore(
        ISessionStore inner,
        int failOnBatchNumber = 0,
        bool commitBeforeThrowingAckFailure = false,
        bool failFinalization = false,
        bool exposeInspector = true)
    {
        _innerStore = inner;
        _innerInspector = exposeInspector ? inner as ISessionInspector : null;
        _failOnBatchNumber = failOnBatchNumber;
        _commitBeforeThrowingAckFailure = commitBeforeThrowingAckFailure;
        _failFinalization = failFinalization;
    }

    public async ValueTask<ISessionWriter> CreateSessionAsync(
        SessionInitRequest request,
        CancellationToken cancellationToken)
    {
        ISessionWriter innerWriter = await _innerStore
            .CreateSessionAsync(request, cancellationToken)
            .ConfigureAwait(false);
        return new FaultingWriter(
            innerWriter,
            _failOnBatchNumber,
            _commitBeforeThrowingAckFailure,
            _failFinalization);
    }

    public ValueTask<SessionInspectionSnapshot> InspectAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (_innerInspector is null)
        {
            throw new IOException("Simulated inspection failure during commit reconciliation.");
        }

        return _innerInspector.InspectAsync(sessionId, cancellationToken);
    }

    public ValueTask<Core.Assembly.AssembledEvidenceSession> ReadCommittedSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (_innerInspector is null)
        {
            throw new IOException("Simulated read failure during commit reconciliation.");
        }

        return _innerInspector.ReadCommittedSessionAsync(sessionId, cancellationToken);
    }

    private sealed class FaultingWriter(
        ISessionWriter inner,
        int failOnBatchNumber,
        bool commitBeforeThrowingAckFailure,
        bool failFinalization) : ISessionWriter
    {
        private int _batchCount;

        public string SessionId => inner.SessionId;
        public long CommittedCursor => inner.CommittedCursor;

        public ValueTask MarkRecordingAsync(CancellationToken cancellationToken) =>
            inner.MarkRecordingAsync(cancellationToken);

        public async ValueTask<CommitReceipt> AppendBatchAsync(
            EvidenceBatch batch,
            CancellationToken cancellationToken)
        {
            // Target observation-containing batches deterministically (ignoring clock-segment-only batches).
            if (batch.Records.Count > 0)
            {
                _batchCount++;
                if (failOnBatchNumber > 0 && _batchCount == failOnBatchNumber)
                {
                    if (commitBeforeThrowingAckFailure)
                    {
                        _ = await inner.AppendBatchAsync(batch, cancellationToken).ConfigureAwait(false);
                        throw new IOException("Simulated commit acknowledgement ambiguity after SQLite commit.");
                    }

                    throw new IOException("Simulated SQLite write failure before commit.");
                }
            }

            return await inner.AppendBatchAsync(batch, cancellationToken).ConfigureAwait(false);
        }

        public ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cancellationToken)
        {
            if (failFinalization)
            {
                throw new IOException("Simulated finalization persistence failure.");
            }

            return inner.FinalizeAsync(finalization, cancellationToken);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
