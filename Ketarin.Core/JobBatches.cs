using System.Xml.Linq;

internal static class JobBatches
{
    internal static int Parallelism(XElement? job) =>
        DownloadOptions.Read(DownloadOptions.ForJob(job), "ThreadCount", 1, 1, DownloadOptions.MaxParallelJobs);

    internal static async Task RunAsync<T>(IEnumerable<T> jobs, int limit, Func<T, XElement> definition,
        Func<T, Task> run, CancellationToken token, JobBatchPriority? priority = null, bool dispatch = true)
    {
        var active = new List<Task>(limit);
        async Task DrainAsync()
        {
            try { await Task.WhenAll(active); }
            finally { active.Clear(); }
        }
        try
        {
            foreach (var job in priority?.Order(jobs, definition, dispatch) ?? jobs)
            {
                token.ThrowIfCancellationRequested();
                if (DownloadOptions.ReadFlag(definition(job), "ExclusiveDownload", fallback: false))
                {
                    await DrainAsync();
                    token.ThrowIfCancellationRequested();
                    await run(job);
                    continue;
                }
                active.Add(run(job));
                if (active.Count >= limit)
                {
                    var finished = await Task.WhenAny(active);
                    active.Remove(finished);
                    await finished;
                }
            }
        }
        finally { await DrainAsync(); }
    }
}
