using System.Xml.Linq;

internal sealed class SharedJobLimits(XElement? settings)
{
    private readonly SemaphoreSlim checks = new(DownloadOptions.Read(settings, "CheckThreadCount",
        JobBatches.DefaultChecks, 1, DownloadOptions.MaxParallelJobs));
    private readonly SemaphoreSlim downloads = new(DownloadOptions.Read(settings, "ThreadCount",
        JobBatches.DefaultDownloads, 1, DownloadOptions.MaxParallelJobs));

    public async ValueTask<IDisposable> EnterAsync(bool checking, CancellationToken token)
    {
        var slots = checking ? checks : downloads;
        await slots.WaitAsync(token);
        return new Slot(slots);
    }

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        public void Dispose() => slots.Release();
    }
}

internal static class JobBatches
{
    internal const int DefaultChecks = 4;
    internal const int DefaultDownloads = 2;

    internal static int Parallelism(XElement? job, bool checking) =>
        DownloadOptions.Read(DownloadOptions.ForJob(job), checking ? "CheckThreadCount" : "ThreadCount",
            checking ? DefaultChecks : DefaultDownloads, 1, DownloadOptions.MaxParallelJobs);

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
