namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Lets callers in this process use one file in the order they asked for it. The turn is handed directly to the
/// longest-waiting caller, so a caller that releases and immediately asks again cannot overtake the ones waiting.
/// </summary>
/// <remarks>
/// This gives fairness only. Exclusion between processes, or between different spellings of the same path, still
/// comes from the OS lock that <see cref="AtomicLockedJsonFile"/> takes while it holds the turn.
/// </remarks>
internal static class InProcessFileTurnQueue
{
    // A path has an entry only while a caller holds its turn, so the map does not grow with the files used.
    private static readonly Dictionary<string, LinkedList<TaskCompletionSource>> WaitersByHeldPath =
        new(StringComparer.Ordinal);

    /// <summary>Waits for the turn and returns whether it was obtained within <paramref name="timeout"/>.</summary>
    /// <remarks>After <see langword="true"/> the caller must call <see cref="Leave"/> exactly once.</remarks>
    /// <exception cref="OperationCanceledException">The wait was cancelled; the turn is not held.</exception>
    public static bool TryEnter(string path, TimeSpan timeout, CancellationToken cancellationToken)
    {
        LinkedListNode<TaskCompletionSource> place;
        lock (WaitersByHeldPath)
        {
            if (!WaitersByHeldPath.TryGetValue(path, out LinkedList<TaskCompletionSource>? waiters))
            {
                WaitersByHeldPath.Add(path, new LinkedList<TaskCompletionSource>());
                return true;
            }

            place = waiters.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        try
        {
            // Task.Wait accepts at most int.MaxValue milliseconds; the options accept any non-negative limit.
            double waitMs = Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue);
            if (place.Value.Task.Wait(TimeSpan.FromMilliseconds(waitMs), cancellationToken))
            {
                return true;
            }
        }
        catch (OperationCanceledException)
        {
            if (!TryGiveUpPlace(place))
            {
                // The turn arrived together with the cancellation: pass it on instead of losing it.
                Leave(path);
            }

            throw;
        }

        // If the turn arrived just as the time ran out, giving up fails and the caller holds the turn.
        return !TryGiveUpPlace(place);
    }

    /// <summary>Ends the caller's turn and hands it to the longest-waiting caller, if there is one.</summary>
    public static void Leave(string path)
    {
        lock (WaitersByHeldPath)
        {
            LinkedList<TaskCompletionSource> waiters = WaitersByHeldPath[path];
            if (waiters.First is not { } next)
            {
                WaitersByHeldPath.Remove(path);
                return;
            }

            waiters.RemoveFirst();
            next.Value.SetResult();
        }
    }

    private static bool TryGiveUpPlace(LinkedListNode<TaskCompletionSource> place)
    {
        lock (WaitersByHeldPath)
        {
            // A place that is no longer in a list has already been given the turn.
            if (place.List is null)
            {
                return false;
            }

            place.List.Remove(place);
            return true;
        }
    }
}
