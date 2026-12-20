using System.Xml.Linq;

internal enum JobBatchMode { Check, Update, ForceDownload }

// A run-local ordering override. Priority is retained between destination planning and actual
// execution; it never changes the profile's saved order or interrupts a dispatched job.
internal sealed class JobBatchPriority
{
    private readonly object gate = new();
    private readonly HashSet<XElement> membership;
    private readonly HashSet<XElement> waiting;
    private readonly Dictionary<XElement, (long Group, int Position)> ranks = new();
    private readonly Dictionary<XElement, JobBatchMode> modes = new();
    private long revision;
    private long modeRevision;

    internal JobBatchPriority(IEnumerable<XElement> jobs)
    {
        membership = jobs.ToHashSet();
        waiting = new HashSet<XElement>(membership);
    }

    internal bool CanPrioritize(XElement job)
    {
        lock (gate) return waiting.Contains(job);
    }

    internal JobBatchMode? ModeFor(XElement job)
    {
        lock (gate) return modes.TryGetValue(job, out var mode) ? mode : null;
    }

    internal long ModeRevision { get { lock (gate) return modeRevision; } }

    internal XElement[] Promote(IEnumerable<XElement> selection, JobBatchMode? mode = null)
    {
        lock (gate)
        {
            var selected = selection.Where(waiting.Contains).Distinct().ToArray();
            if (selected.Length == 0) return selected;
            var group = ++revision;
            for (var i = 0; i < selected.Length; i++)
            {
                ranks[selected[i]] = (group, i);
                if (mode is { } requested && (!modes.TryGetValue(selected[i], out var previous) || previous != requested))
                {
                    modes[selected[i]] = requested;
                    modeRevision++;
                }
            }
            return selected;
        }
    }

    internal void Defer(XElement job)
    {
        lock (gate)
            if (membership.Contains(job)) waiting.Add(job);
    }

    internal IEnumerable<T> Order<T>(IEnumerable<T> jobs, Func<T, XElement> definition, bool dispatch)
    {
        var remaining = new Queue<T>(jobs);
        long appliedRevision = 0;
        while (true)
        {
            T next;
            lock (gate)
            {
                if (remaining.Count == 0) yield break;
                // Rebuild only after an actual user priority change. Normal dispatch is O(1).
                if (appliedRevision != revision)
                {
                    remaining = new Queue<T>(remaining
                        .Select(item => (Item: item, Rank: ranks.GetValueOrDefault(definition(item))))
                        .OrderByDescending(item => item.Rank.Group).ThenBy(item => item.Rank.Position)
                        .Select(item => item.Item));
                    appliedRevision = revision;
                }
                next = remaining.Dequeue();
                if (dispatch) waiting.Remove(definition(next));
            }
            yield return next;
        }
    }
}
