using System.Text;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Measures how fast and how well an adapter answers. It stands between the app and the link, passes everything on
/// unchanged and never sends anything itself. Safe to read from any thread.
/// </summary>
public sealed class ElmLinkMeter(TimeProvider? clock = null)
{
    /// <summary>A question that is left alone this long counts as not answered. The app always waits longer than this.</summary>
    private static readonly TimeSpan ReplyExpectedWithin = TimeSpan.FromSeconds(2.5);

    private const int MaxListedCommands = 16;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private Watched? _current;

    /// <summary>Starts a new measurement. What was measured on an earlier link is forgotten.</summary>
    public IElmTextTransport Watch(IElmTextTransport link)
    {
        ArgumentNullException.ThrowIfNull(link);
        var watched = new Watched(link, _clock, _gate);
        lock (_gate)
        {
            _current = watched;
        }

        return watched;
    }

    /// <summary>What was measured until now on the latest link.</summary>
    public ElmLinkStatistics Read()
    {
        lock (_gate)
        {
            return _current?.Read() ?? new ElmLinkStatistics(ElmReplyGroup.Empty, ElmReplyGroup.Empty, [], null, false);
        }
    }

    private sealed class Watched(IElmTextTransport link, TimeProvider clock, Lock gate) : IElmTextTransport
    {
        private readonly Group _adapter = new();
        private readonly Group _car = new();
        private readonly List<ElmCommandTime> _commands = [];
        private readonly StringBuilder _reply = new();
        private string? _asked;
        private long _askedAt;
        private long? _firstCarQuestion;
        private long _lastCarAnswer;
        private bool _lost;
        private bool _kLine;

        public async ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                GiveUp();
                _asked = commandWithTerminator.Trim();
                _askedAt = clock.GetTimestamp();
                if (_asked.StartsWith("ATSP", StringComparison.Ordinal))
                {
                    _kLine = _asked is "ATSP3" or "ATSP5";
                }

                if (!IsForAdapter(_asked))
                {
                    _firstCarQuestion ??= _askedAt;
                }
            }

            try
            {
                await link.WriteCommandAsync(commandWithTerminator, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                Lost();
                throw;
            }
        }

        public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
        {
            string? chunk;
            try
            {
                chunk = await link.ReadChunkAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                Lost();
                throw;
            }

            if (chunk is null)
            {
                Lost();
            }
            else
            {
                lock (gate)
                {
                    Received(chunk);
                }
            }

            return chunk;
        }

        public ValueTask DisposeAsync()
        {
            lock (gate)
            {
                GiveUp();
            }

            return link.DisposeAsync();
        }

        public ElmLinkStatistics Read()
        {
            int answered = _car.Count(ElmReplyKind.Answered);
            double seconds = _firstCarQuestion is { } first ? clock.GetElapsedTime(first, _lastCarAnswer).TotalSeconds : 0;
            return new ElmLinkStatistics(
                _adapter.Read(), _car.Read(), [.. _commands], answered > 1 && seconds > 0 ? answered / seconds : null, _lost);
        }

        private void Lost()
        {
            lock (gate)
            {
                _lost = true;
            }
        }

        private void Received(string chunk)
        {
            if (_asked is null)
            {
                return; // Text nobody asked for, for example noise after a restart.
            }

            int prompt = chunk.IndexOf('>', StringComparison.Ordinal);
            string part = prompt < 0 ? chunk : chunk[..prompt];
            if (_reply.Length + part.Length <= ElmResponseParser.MaxResponseChars)
            {
                _reply.Append(part);
            }

            if (prompt < 0)
            {
                return;
            }

            long now = clock.GetTimestamp();
            double milliseconds = clock.GetElapsedTime(_askedAt, now).TotalMilliseconds;
            if (IsForAdapter(_asked))
            {
                _adapter.Add(KindOfAdapterReply(_reply.ToString()), milliseconds);
                if (_commands.Count < MaxListedCommands)
                {
                    _commands.Add(new ElmCommandTime(_asked, milliseconds));
                }
            }
            else
            {
                ElmReplyKind kind = KindOfCarReply(_asked, _reply.ToString(), _kLine);
                _car.Add(kind, milliseconds);
                if (kind == ElmReplyKind.Answered)
                {
                    _lastCarAnswer = now;
                }
            }

            Forget();
        }

        /// <summary>The app no longer waits for the last question.</summary>
        private void GiveUp()
        {
            if (_asked is not null)
            {
                ElmReplyKind kind = clock.GetElapsedTime(_askedAt) >= ReplyExpectedWithin ? ElmReplyKind.NoReply : ElmReplyKind.Unfinished;
                (IsForAdapter(_asked) ? _adapter : _car).Add(kind, null);
                Forget();
            }
        }

        private void Forget()
        {
            _asked = null;
            _reply.Clear();
        }

        private static bool IsForAdapter(string command) =>
            command.StartsWith("AT", StringComparison.OrdinalIgnoreCase) || command.StartsWith("ST", StringComparison.OrdinalIgnoreCase);

        private static ElmReplyKind KindOfAdapterReply(string reply) =>
            reply.Trim() is var text && (text == "?" || text.EndsWith("\r?", StringComparison.Ordinal)) ? ElmReplyKind.NotUnderstood : ElmReplyKind.Answered;

        private static ElmReplyKind KindOfCarReply(string command, string reply, bool kLine)
        {
            string request = ElmOperationPolicy.IsReplyCountForm(command) ? command[..4] : command;
            if (!ElmOperationPolicy.TryGetApprovedByCommand(request, out ElmApprovedOperation? operation))
            {
                return ElmReplyKind.Problem;
            }

            ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(operation!, reply, kLine);
            return parsed.Status switch
            {
                ElmResponseStatus.Ok => parsed.Responders.All(static r => r.ApplicationPayload is [0x7F, ..]) ? ElmReplyKind.Refused : ElmReplyKind.Answered,
                ElmResponseStatus.NoData => ElmReplyKind.NoData,
                ElmResponseStatus.Timeout => ElmReplyKind.NoReply,
                ElmResponseStatus.Malformed or ElmResponseStatus.PartialWithAdapterError => ElmReplyKind.Damaged,
                ElmResponseStatus.UnknownCommand => ElmReplyKind.NotUnderstood,
                _ => ElmReplyKind.Problem,
            };
        }
    }

    private sealed class Group
    {
        private readonly int[] _counts = new int[Enum.GetValues<ElmReplyKind>().Length];
        private readonly List<double> _times = [];

        public int Count(ElmReplyKind kind) => _counts[(int)kind];

        /// <param name="milliseconds">Null without a reply.</param>
        public void Add(ElmReplyKind kind, double? milliseconds)
        {
            _counts[(int)kind]++;
            if (milliseconds is { } time)
            {
                _times.Add(time);
            }
        }

        public ElmReplyGroup Read()
        {
            double[] sorted = [.. _times.Order()];
            return new ElmReplyGroup(
                _counts.Sum(),
                [.. _counts.Select(static (count, kind) => new ElmReplyCount((ElmReplyKind)kind, count)).Where(static k => k.Count > 0)],
                sorted.Length == 0 ? null : sorted[(sorted.Length - 1) / 2],
                sorted.Length == 0 ? null : sorted[^1]);
        }
    }
}
