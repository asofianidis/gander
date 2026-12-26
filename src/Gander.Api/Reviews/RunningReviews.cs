using System.Collections.Concurrent;

namespace Gander.Api.Reviews;

/// <summary>Lets somebody stop a review that a worker is in the middle of, until it starts posting.</summary>
public class RunningReviews
{
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _running = new();

    public void Add(int reviewId, CancellationTokenSource source) => _running[reviewId] = source;

    /// <summary>
    /// Rules out cancelling from here on. A review stopped halfway through posting would be on GitHub without Gander knowing.
    /// </summary>
    /// <returns>False if it was already cancelled.</returns>
    public bool Commit(int reviewId) => _running.TryRemove(reviewId, out _);

    /// <returns>False if it is not running, or already posting.</returns>
    public bool Cancel(int reviewId)
    {
        if (!_running.TryRemove(reviewId, out var source)) return false;
        try { source.Cancel(); }
        catch (ObjectDisposedException) { return false; } // It ended just now.
        return true;
    }
}
