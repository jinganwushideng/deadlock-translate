using System.Diagnostics.CodeAnalysis;

namespace DeadlockTranslate;

// JobEngine owns this per-session collection and serializes access with its gate.
// The expiry deadline is a lower bound. A removed item may cause an extra scan
// but a completed result is never kept past the next poll after its deadline.
internal sealed class ReceiveHistory
{
    private const int LifetimeMs = 120_000;
    private const int Capacity = 500;
    private readonly Dictionary<string, JobState> entries = new(StringComparer.Ordinal);
    private long nextExpiry = long.MaxValue;

    internal int Count => entries.Count;
    internal bool Contains(string id) => entries.ContainsKey(id);
    internal bool TryGetValue(string id, [NotNullWhen(true)] out JobState? job) =>
        entries.TryGetValue(id, out job);

    internal void Clear()
    {
        entries.Clear();
        nextExpiry = long.MaxValue;
    }

    internal void Add(JobState job)
    {
        entries.Add(job.Input.Id, job);
        nextExpiry = Math.Min(nextExpiry, job.Created + LifetimeMs);
    }

    internal void Prune(long now)
    {
        if (now > nextExpiry)
        {
            nextExpiry = long.MaxValue;
            // .NET permits removal during dictionary enumeration. An overdue
            // job still in flight stays eligible for the next poll.
            foreach (var (id, job) in entries)
            {
                var deadline = job.Created + LifetimeMs;
                if (now > deadline && job.View.Done) entries.Remove(id);
                else nextExpiry = Math.Min(nextExpiry, deadline);
            }
        }
        if (entries.Count <= Capacity) return;
        foreach (var (id, job) in entries)
        {
            if (!job.View.Done) continue;
            entries.Remove(id);
            if (entries.Count <= Capacity) break;
        }
    }

    // Poll IDs precede newly observed messages. Keep the first occurrence and
    // skip unknown IDs, including when the request crosses the expiry boundary.
    internal JobView[] Read(string[] ids, Incoming[] inputs)
    {
        if (ids.Length == 0 && inputs.Length == 0) return [];
        if (ids.Length == 1 && inputs.Length == 0)
            return entries.TryGetValue(ids[0], out var hit) ? [hit.View] : [];

        var seen = new HashSet<string>(ids.Length + inputs.Length, StringComparer.Ordinal);
        var result = new List<JobView>(ids.Length + inputs.Length);
        void Append(string id)
        {
            if (seen.Add(id) && entries.TryGetValue(id, out var job)) result.Add(job.View);
        }
        foreach (var id in ids) Append(id);
        foreach (var input in inputs) Append(input.Id);
        return result.ToArray();
    }
}
