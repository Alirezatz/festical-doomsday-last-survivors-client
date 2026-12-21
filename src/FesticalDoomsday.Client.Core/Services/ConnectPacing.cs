using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// How an interface paces a bulk connect (Connect All, and the first round of
/// Auto Connect). Accounts are started a few at a time with a random pause
/// between launches instead of one after another: a large account list comes
/// online in a fraction of the time, and the servers still see a trickle of
/// logins rather than a burst. The backend's own connect queue bounds the
/// total the same way.
/// </summary>
public static class ConnectPacing
{
    private const double StaggerMinSeconds = 0.1;
    private const double StaggerMaxSeconds = 1.5;

    /// <summary>
    /// Accounts that may be connecting at the same time: the size of the
    /// backend's connect queue.
    /// </summary>
    public static int Concurrency => BackendService.ConnectConcurrency;

    /// <summary>The random pause before the next account is launched.</summary>
    public static TimeSpan NextStagger() => TimeSpan.FromSeconds(
        StaggerMinSeconds + Random.Shared.NextDouble() * (StaggerMaxSeconds - StaggerMinSeconds));

    /// <summary>
    /// Run <paramref name="connect"/> for every item, at most
    /// <see cref="Concurrency"/> at a time and with a random pause between two
    /// launches. Must be called from the interface thread: the connects are
    /// started from there, one at a time.
    /// </summary>
    /// <param name="cancelled">
    /// Checked before each launch; once it returns true nothing more is
    /// started and only the connects in flight are waited for.
    /// </param>
    /// <param name="nextStagger">The pause before each launch; defaults to <see cref="NextStagger"/>.</param>
    public static async Task RunAsync<T>(IReadOnlyCollection<T> items, Func<T, Task> connect,
        Func<bool>? cancelled = null, Func<TimeSpan>? nextStagger = null)
    {
        bool IsCancelled() => cancelled?.Invoke() ?? false;

        var queue = new Queue<T>(items);
        var running = new List<Task>();
        var launched = false;
        while (true)
        {
            while (queue.Count > 0 && running.Count < Concurrency && !IsCancelled())
            {
                if (launched)
                    await Task.Delay(nextStagger?.Invoke() ?? NextStagger());
                launched = true;
                running.Add(connect(queue.Dequeue()));
            }

            if (running.Count == 0)
                return; // nothing is in flight and nothing more may be started

            var finished = await Task.WhenAny(running);
            running.Remove(finished);
            try
            {
                // A connect reports its own failure; this only observes it.
                await finished;
            }
            catch (Exception)
            {
            }
        }
    }
}
