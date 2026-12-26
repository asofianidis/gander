using System.Collections.Concurrent;

namespace Gander.Api.Reviews;

/// <summary>Lets a request stop a review that a worker is in the middle of.</summary>
public class RunningReviews
{
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _running = new();

    /// <returns>A source that is cancelled by <see cref="Cancel"/> or when the app stops.</returns>
    public CancellationTokenSource Add(int reviewId, CancellationToken stopping) =>
        _running[reviewId] = CancellationTokenSource.CreateLinkedTokenSource(stopping);

    public void Remove(int reviewId)
    {
        // Cancelling a disposed source throws, so Cancel has to allow for losing this race.
        if (_running.TryRemove(reviewId, out var source)) source.Dispose();
    }

    public bool Cancel(int reviewId)
    {
        if (!_running.TryGetValue(reviewId, out var source)) return false;
        try { source.Cancel(); }
        catch (ObjectDisposedException) { return false; }
        return true;
    }
}
