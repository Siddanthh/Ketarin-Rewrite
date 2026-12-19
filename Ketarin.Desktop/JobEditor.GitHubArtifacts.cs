using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private const string AnyRunFilter = "(Any)";
    private string? artifactFilterAddress;

    private void GitHubArtifactAddressChanged(object sender, TextChangedEventArgs e)
    {
        InvalidateReleaseAssets();
        if (GitHubArtifactFeedback is not null && DownloadKind() == GitHubAdditionalSources.Artifacts)
            RefreshArtifactFilterAddress();
    }

    private void RefreshArtifactFilterAddress()
    {
        if (artifactFilterAddress != GitHubRepository.Text.Trim())
            LoadArtifactFilterText(null);
    }

    private XElement ArtifactInput() => new(GitHubAdditionalSources.Artifacts,
        new XElement("Repository", GitHubRepository.Text.Trim()), new XElement("Name", GitHubArtifactName.Text.Trim()));

    private void LoadArtifactFilterText(XElement? saved)
    {
        artifactFilterAddress = GitHubRepository.Text.Trim();
        GitHubArtifactFeedback.Text = "";
        GitHubArtifactWorkflow.ItemsSource = new[] { AnyRunFilter };
        GitHubArtifactBranch.ItemsSource = new[] { AnyRunFilter };
        GitHubArtifactEvent.ItemsSource = new[] { AnyRunFilter, "push", "pull_request", "release", "schedule", "workflow_dispatch" };
        GitHubArtifactStatus.ItemsSource = new[]
        {
            AnyRunFilter, "success", "failure", "completed", "in_progress", "queued", "cancelled", "skipped",
            "timed_out", "action_required", "neutral", "stale", "requested", "waiting", "pending",
        };
        GitHubArtifactName.ItemsSource = null;
        GitHubAdditionalSources.ArtifactSelection? selection = null;
        try { selection = GitHubAdditionalSources.ReadArtifactSelection(saved ?? ArtifactInput(), requireName: false); }
        catch (InvalidDataException) { }
        GitHubArtifactWorkflow.Text = selection?.Workflow ?? AnyRunFilter;
        GitHubArtifactBranch.Text = selection?.RunFilters.GetValueOrDefault("branch") ?? AnyRunFilter;
        GitHubArtifactEvent.Text = selection?.RunFilters.GetValueOrDefault("event") ?? AnyRunFilter;
        GitHubArtifactStatus.Text = selection?.RunFilters.GetValueOrDefault("status") ?? AnyRunFilter;
    }

    private XElement GitHubArtifactSettings()
    {
        var input = ArtifactInput();
        var pasted = GitHubAdditionalSources.ReadArtifactSelection(input, requireName: false);
        var filters = new Dictionary<string, string>(pasted.RunFilters, StringComparer.Ordinal);
        SetFilter("branch", GitHubArtifactBranch);
        SetFilter("event", GitHubArtifactEvent);
        SetFilter("status", GitHubArtifactStatus);
        var address = GitHubAdditionalSources.ArtifactAddress(pasted.Repository, SelectedFilter(GitHubArtifactWorkflow), filters);
        if (Job.Element(GitHubAdditionalSources.Artifacts) is { } original
            && string.Equals((string?)original.Element("Repository"), GitHubRepository.Text.Trim(), StringComparison.Ordinal))
        {
            var saved = GitHubAdditionalSources.ReadArtifactSelection(original, requireName: false);
            if (address == GitHubAdditionalSources.ArtifactAddress(saved.Repository, saved.Workflow, saved.RunFilters))
            {
                input = new XElement(original);
                input.SetElementValue("Name", GitHubArtifactName.Text.Trim());
                return input;
            }
        }
        input.SetElementValue("Repository", address);
        return input;

        void SetFilter(string key, ComboBox box)
        {
            if (SelectedFilter(box) is { } value)
                filters[key] = value;
            else
                filters.Remove(key);
        }
    }

    private static string? SelectedFilter(ComboBox box) =>
        box.Text.Trim() is { Length: > 0 } value && value != AnyRunFilter ? value : null;

    private async void LoadGitHubArtifactFilters(object sender, RoutedEventArgs e)
    {
        await LoadArtifactPickerAsync(GitHubLoadFilters, async (client, selection, token) =>
        {
            var choices = await GitHubAdditionalSources.ListArtifactOptionsAsync(client, selection, token);
            return () =>
            {
                SetChoices(GitHubArtifactWorkflow, choices.Workflows.Prepend(AnyRunFilter));
                SetChoices(GitHubArtifactBranch, choices.Branches.Prepend(AnyRunFilter));
                SetChoices(GitHubArtifactEvent, choices.Events.Concat(new[] { "push", "pull_request", "release", "schedule", "workflow_dispatch" })
                    .Distinct(StringComparer.Ordinal).Prepend(AnyRunFilter));
                GitHubArtifactFeedback.Text = "";
            };
        });
    }

    private async void LoadGitHubArtifactNames(object sender, RoutedEventArgs e)
    {
        await LoadArtifactPickerAsync(GitHubLoadArtifactNames, async (client, selection, token) =>
        {
            var names = await GitHubAdditionalSources.ListArtifactNamesAsync(client, selection, token);
            return () =>
            {
                SetChoices(GitHubArtifactName, names);
                GitHubArtifactName.IsDropDownOpen = names.Length > 0;
                GitHubArtifactFeedback.Text = names.Length == 0 ? "No unexpired artifacts found for those filters." : "";
            };
        });
    }

    private static void SetChoices(ComboBox box, IEnumerable<string> choices)
    {
        var text = box.Text;
        box.ItemsSource = choices.ToArray();
        box.Text = text;
    }

    private async Task LoadArtifactPickerAsync(Button button,
        Func<HttpClient, GitHubAdditionalSources.ArtifactSelection, CancellationToken, Task<Action>> load)
    {
        button.IsEnabled = false;
        using var closed = new CancellationTokenSource();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        EventHandler close = (_, _) => closed.Cancel();
        Closed += close;
        try
        {
            var settings = GitHubArtifactSettings();
            var selection = GitHubAdditionalSources.ReadArtifactSelection(settings, requireName: false);
            using var client = JobVariables.CreateArtifactPickerClient(Job, selection);
            GitHubArtifactFeedback.Text = "Loading from GitHub…";
            var show = await load(client, selection, deadline.Token);
            if (!closed.IsCancellationRequested && DownloadKind() == GitHubAdditionalSources.Artifacts
                && XNode.DeepEquals(settings, GitHubArtifactSettings()))
                show();
            else
                GitHubArtifactFeedback.Text = "";
        }
        catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
        catch (OperationCanceledException) { GitHubArtifactFeedback.Text = "GitHub did not respond in time."; }
        catch (Exception error) when (error is HttpRequestException or InvalidDataException)
        {
            GitHubArtifactFeedback.Text = error.Message;
        }
        finally
        {
            Closed -= close;
            button.IsEnabled = true;
        }
    }
}
