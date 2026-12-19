using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;

namespace Ketarin.Desktop;

/// <summary>One compact expandable row per job, with nested setup steps and output.</summary>
internal sealed class InstallLogView : ScrollViewer
{
    private readonly StackPanel rows = new();
    private readonly Dictionary<object, JobEntry> jobs = new();
    private readonly ActivityGroup batchActivity = new();
    private bool expandNew;

    private sealed class ActivityGroup
    {
        public (Expander Row, TextBox Body)? Detail;
        public int Count;
    }

    private sealed record JobEntry(Expander Row, StackPanel Steps, ActivityGroup Activity)
    {
        public Expander? LastStep { get; set; }
    }

    public InstallLogView()
    {
        Content = rows;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        MinHeight = 28;
        MaxHeight = 260;
        Background = System.Windows.Media.Brushes.Transparent;
        ContextMenu = CreateMenu();
    }

    public void UpdateJob(object key, string name, string status)
    {
        if (!jobs.TryGetValue(key, out var job))
        {
            var steps = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
            job = new JobEntry(AddRow(rows, name, steps), steps, new ActivityGroup());
            jobs.Add(key, job);
        }
        SetEventHeader(job.Row, name, status);
    }

    public void AddActivity(string message) => AddActivity(rows, batchActivity, "Batch activity", message);

    public void AddJobActivity(object key, string message) =>
        AddActivity(jobs[key].Steps, jobs[key].Activity, "Activity", message);

    private void AddActivity(StackPanel parent, ActivityGroup group, string label, string message)
    {
        group.Detail ??= AddDetail(parent, label);
        var detail = group.Detail.Value;
        group.Count++;
        SetHeader(detail.Row, $"{label} ({group.Count} {(group.Count == 1 ? "message" : "messages")})");
        Append(detail.Body, message);
    }

    public Action<string> BeginStep(object key, string summary)
    {
        var job = jobs[key];
        var row = AddDetail(job.Steps, summary);
        job.LastStep = row.Row;
        return text => Append(row.Body, text);
    }

    public void AddFailure(object key, string name, string message)
    {
        UpdateJob(key, name, "Setup failed: " + FirstLine(message));
        var job = jobs[key];
        var row = AddDetail(job.Steps, "Failure details");
        Append(row.Body, message);
        job.Row.IsExpanded = true;
        if (job.LastStep is { } last) last.IsExpanded = true;
        row.Row.IsExpanded = true;
        row.Row.BringIntoView();
    }

    private static string FirstLine(string text) => text.Split('\n')[0].TrimEnd();

    private (Expander Row, TextBox Body) AddDetail(StackPanel parent, string summary)
    {
        var body = new TextBox
        {
            TextWrapping = TextWrapping.Wrap, IsReadOnly = true, IsUndoEnabled = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 150, Margin = new Thickness(20, 2, 0, 3)
        };
        body.ContextMenu = CreateMenu(body);
        return (AddRow(parent, summary, body), body);
    }

    private Expander AddRow(StackPanel parent, string summary, UIElement content)
    {
        var follow = VerticalOffset >= ScrollableHeight - 2;
        var row = new Expander
        {
            Content = content, IsExpanded = expandNew, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 1, 0, 1)
        };
        row.SetResourceReference(ForegroundProperty, "Text");
        SetHeader(row, summary);
        parent.Children.Add(row);
        if (follow) ScrollToEnd();
        return row;
    }

    private static void SetEventHeader(Expander row, string name, string status)
    {
        var summary = $"{DateTime.Now:HH:mm:ss}   {name}: {status}";
        var indicator = status.StartsWith("Installed successfully", StringComparison.Ordinal) || status.StartsWith("Setup complete", StringComparison.Ordinal)
            ? JobIndicator.Success : status.Contains("failed", StringComparison.OrdinalIgnoreCase) ? JobIndicator.Failure
            : status is "Checking" or "Installing" or "Updating" ? JobIndicator.Running : JobIndicator.File;
        var header = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 400, ToolTip = summary };
        header.Inlines.Add(new InlineUIContainer(new Image { Source = JobIcons.Get(indicator, ""), Width = 16, Height = 16, Margin = new Thickness(0,0,5,0) })
        { BaselineAlignment = BaselineAlignment.Center });
        header.Inlines.Add(new Run(FirstLine(summary)));
        row.Header = header;
    }

    private static void SetHeader(Expander row, string summary)
    {
        row.Header = new TextBlock
        {
            Text = FirstLine(summary), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 375,
            ToolTip = summary
        };
    }

    private static void Append(TextBox body, string text)
    {
        var follow = body.VerticalOffset >= body.ExtentHeight - body.ViewportHeight - 2;
        body.AppendText(text + Environment.NewLine);
        if (follow) body.ScrollToEnd();
    }

    private void SetAll(bool expanded)
    {
        expandNew = expanded;
        SetExpanded(rows, expanded);
    }

    private static void SetExpanded(StackPanel panel, bool expanded)
    {
        foreach (var row in panel.Children.OfType<Expander>())
        {
            if (row.Content is StackPanel children) SetExpanded(children, expanded);
            row.IsExpanded = expanded;
        }
    }

    private ContextMenu CreateMenu(TextBox? body = null)
    {
        var menu = new ContextMenu();
        var expand = new MenuItem { Header = "Expand all" };
        expand.Click += (_, _) => SetAll(true);
        var collapse = new MenuItem { Header = "Collapse all" };
        collapse.Click += (_, _) => SetAll(false);
        menu.Items.Add(expand);
        menu.Items.Add(collapse);
        if (body is not null)
        {
            menu.Items.Add(new Separator());
            var copy = new MenuItem { Header = "Copy", Command = ApplicationCommands.Copy, CommandTarget = body };
            var select = new MenuItem { Header = "Select all", Command = ApplicationCommands.SelectAll, CommandTarget = body };
            menu.Items.Add(copy);
            menu.Items.Add(select);
        }
        return menu;
    }
}

