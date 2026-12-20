using System.Windows;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private IndividualJobRun? individualJobRun;

    private sealed class IndividualJobRun : IDisposable
    {
        private readonly MainWindow owner;
        private readonly Dictionary<XElement, CancellationTokenSource> sources;
        private readonly HashSet<XElement> completed = new();
        internal JobBatchPriority Priority { get; }
        internal bool CanSwitchOperations { get; }

        public IndividualJobRun(MainWindow owner, IEnumerable<XElement> jobs, CancellationToken parent, bool canSwitchOperations = false)
        {
            this.owner = owner;
            sources = jobs.Distinct().ToDictionary(job => job, _ => CancellationTokenSource.CreateLinkedTokenSource(parent));
            Priority = new JobBatchPriority(sources.Keys);
            CanSwitchOperations = canSwitchOperations;
            owner.individualJobRun = this;
        }

        public CancellationToken TokenFor(XElement job) => sources[job].Token;

        public bool CanCancel(XElement job) => sources.TryGetValue(job, out var source) &&
            !completed.Contains(job) && !source.IsCancellationRequested;

        public bool CanPrioritize(XElement job) => CanCancel(job) && Priority.CanPrioritize(job);
        public XElement[] Promote(IEnumerable<XElement> jobs, JobBatchMode? mode = null) =>
            mode is not null && !CanSwitchOperations ? [] : Priority.Promote(jobs.Where(CanPrioritize), mode);
        public void Complete(XElement job) => owner.Dispatcher.Invoke(() => completed.Add(job));

        public void Cancel(XElement job)
        {
            if (CanCancel(job)) sources[job].Cancel();
        }

        public void Dispose()
        {
            owner.individualJobRun = null;
            foreach (var source in sources.Values) source.Dispose();
        }
    }

    private void PrioritizeSelectedJobs(object sender, RoutedEventArgs e)
    {
        if (displayedSession is { } session) { session.PrioritizeSelectedJobs(sender, e); return; }
        if (individualJobRun is not { } run) return;
        var prioritized = run.Promote(SelectedJobsInSortOrder().Select(row => row.Xml));
        if (prioritized.Length == 0) return;
        foreach (var job in prioritized)
            WriteLog($"{(string?)job.Element("Name") ?? "Job"}: Prioritized in the pending queue.");
    }

    private void PrioritizeSelectedAs(object sender, RoutedEventArgs e)
    {
        if (displayedSession is { } session) { session.PrioritizeSelectedAs(sender, e); return; }
        if (individualJobRun is not { CanSwitchOperations: true } run ||
            sender is not System.Windows.Controls.MenuItem { Tag: string value } ||
            !Enum.TryParse<JobBatchMode>(value, out var mode))
            return;
        var action = mode == JobBatchMode.ForceDownload ? "force download" : mode.ToString().ToLowerInvariant();
        foreach (var job in run.Promote(SelectedJobsInSortOrder().Select(row => row.Xml), mode))
            WriteLog($"{(string?)job.Element("Name") ?? "Job"}: Prioritized for {action} in the pending queue.");
    }

    private void CancelSelectedJobs(object sender, RoutedEventArgs e)
    {
        if (individualJobRun is not { } run) return;
        foreach (var row in SelectedJobsInSortOrder().Where(row => run.CanCancel(row.Xml)))
        {
            run.Cancel(row.Xml);
            WriteLog($"{row.Name}: Cancellation requested.");
        }
    }
}
