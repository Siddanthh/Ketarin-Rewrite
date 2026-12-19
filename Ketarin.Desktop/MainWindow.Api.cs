using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private IReadOnlyList<string> GitHubTokens()
    {
        var tokens = new List<string>();
        foreach (var value in preferences.ApiTokens.GetValueOrDefault("GitHub") ?? [])
        {
            try
            {
                var token = DesktopProxy.Unprotect(value);
                if (token.Length != 0)
                    tokens.Add(token);
            }
            catch (Exception error) when (error is CryptographicException or FormatException) { }
        }
        return tokens;
    }

    private Func<string[]> AddApiSettings(StackPanel panel)
    {
        var provider = new ComboBox { ItemsSource = new[] { "GitHub" }, SelectedIndex = 0, Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new Label { Content = "Service", Target = provider });
        panel.Children.Add(provider);
        panel.Children.Add(new TextBlock { Text = "api.github.com", Margin = new Thickness(0, 4, 0, 12) });
        var summary = new TextBlock { Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(summary);
        var list = new StackPanel();
        panel.Children.Add(list);
        void RefreshSummary()
        {
            var saved = 0;
            var number = 0;
            foreach (var row in list.Children.OfType<DockPanel>())
            {
                number++;
                var input = row.Children.OfType<PasswordBox>().Single();
                var stored = input.Tag is string;
                if (stored)
                    saved++;
                var status = stored
                    ? input.Visibility == Visibility.Collapsed ? "Saved" : "Replacement pending"
                    : "New";
                row.Children.OfType<TextBlock>().First().Text = $"Token {number} · {status}";
            }
            summary.Text = saved switch
            {
                0 => "No saved tokens. Public releases can use anonymous requests.",
                1 => "1 saved token.",
                _ => $"{saved} saved tokens. Ketarin tries them in order.",
            };
        }
        void Add(string? stored = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            var remove = new Button { Content = "Remove" };
            var replace = new Button { Content = "Replace", Visibility = stored is null ? Visibility.Collapsed : Visibility.Visible };
            var test = new Button { Content = "Test" };
            actions.Children.Add(test);
            actions.Children.Add(replace);
            actions.Children.Add(remove);
            var state = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            var result = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            var token = new PasswordBox { Tag = stored, Visibility = stored is null ? Visibility.Visible : Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetName(token, "GitHub personal access token");
            DockPanel.SetDock(state, Dock.Top);
            DockPanel.SetDock(actions, Dock.Bottom);
            DockPanel.SetDock(result, Dock.Bottom);
            row.Children.Add(state);
            row.Children.Add(actions);
            row.Children.Add(result);
            row.Children.Add(token);
            replace.Click += (_, _) =>
            {
                result.Text = "";
                token.Visibility = Visibility.Visible;
                RefreshSummary();
                token.Focus();
            };
            token.PasswordChanged += (_, _) => result.Text = "";
            remove.Click += (_, _) =>
            {
                list.Children.Remove(row);
                RefreshSummary();
            };
            test.Click += async (_, _) =>
            {
                test.IsEnabled = false;
                result.Text = "Testing with GitHub…";
                try
                {
                    var value = ReadTokenInput(token);
                    if (value.Length == 0)
                        value = DesktopProxy.Unprotect(stored);
                    result.Text = value.Length == 0 ? "Enter a token to test." : await TestGitHubTokenAsync(value);
                }
                catch (Exception error) when (error is System.IO.InvalidDataException or CryptographicException or FormatException)
                {
                    result.Text = error is System.IO.InvalidDataException
                        ? error.Message : "Windows could not read this saved token. Replace it and click OK.";
                }
                finally { test.IsEnabled = true; }
            };
            list.Children.Add(row);
            RefreshSummary();
            if (stored is null)
                token.Focus();
        }
        foreach (var token in preferences.ApiTokens.GetValueOrDefault("GitHub") ?? [])
            Add(token);
        var add = new Button { Content = "Add GitHub token", HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) => Add();
        panel.Children.Add(add);
        panel.Children.Add(new TextBlock { Text = "Click OK to save token changes.", Margin = new Thickness(0, 6, 0, 0) });
        RefreshSummary();
        return () => list.Children.OfType<DockPanel>().Select(row =>
        {
            var box = row.Children.OfType<PasswordBox>().Single();
            var token = ReadTokenInput(box);
            try { return token.Length == 0 ? box.Tag as string : DesktopProxy.ProtectPassword(token); }
            catch (CryptographicException error)
            {
                throw new System.IO.InvalidDataException("Windows could not encrypt the GitHub token.", error);
            }
        }).OfType<string>().ToArray();
    }

    private static string ReadTokenInput(PasswordBox box)
    {
        var token = box.Password.Trim();
        if (token.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
            throw new System.IO.InvalidDataException("Enter a GitHub token without spaces or punctuation.");
        return token;
    }

    private static async Task<string> TestGitHubTokenAsync(string token)
    {
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(10) };
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
        request.Headers.UserAgent.ParseAdd("Ketarin-Rewrite/0.1");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
                return $"GitHub returned HTTP {(int)response.StatusCode}.";
            return response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining)
                && int.TryParse(remaining.FirstOrDefault(), out var count)
                ? $"Token accepted. {count:N0} API requests remaining." : "Token accepted.";
        }
        catch (HttpRequestException) { return "Could not reach the GitHub API."; }
        catch (OperationCanceledException) { return "The GitHub API did not respond in time."; }
    }

    private void EnableGitHubReleases(object sender, RoutedEventArgs args)
    {
        if (operation is not null)
            return;
        var selection = Jobs.SelectedItems.OfType<JobRow>().ToArray();
        var source = selection.Length == 0 ? JobsInSortOrder() : selection;
        var candidates = source.Where(row => !GitHubReleaseSource.Enabled(row.Xml)
            && BackupFile.SourceType(row.Xml) == "FixedUrl"
            && TryFindGitHubUrl(row.Xml)).ToArray();
        if (candidates.Length == 0)
        {
            Status.Text = "No additional GitHub release URLs could be recognized.";
            return;
        }
        if (MessageBox.Show(UiOwner, $"Enable GitHub Releases API for {candidates.Length} job(s)?",
            "GitHub release jobs", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        TryAction(() =>
        {
            foreach (var row in candidates)
            {
                row.Xml.SetElementValue(GitHubReleaseSource.Setting, true);
                row.RefreshDefinition();
            }
            SetDirty();
            Status.Text = $"Enabled GitHub Releases API for {candidates.Length} job(s).";
        });
    }

    private static bool TryFindGitHubUrl(XElement job)
    {
        var url = ((string?)job.Element("FixedDownloadUrl") ?? "").Trim();
        for (var depth = 0; depth < 8; depth++)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && GitHubReleaseSource.TryParse(uri, out _, out _, out _, out _))
                return true;
            var match = JobVariables.Placeholder.Match(url);
            if (!match.Success || match.Value != url || match.Groups[2].Success)
                return false;
            var variable = job.Element("Variables")?.Elements("item")
                .FirstOrDefault(item => SharedVariables.Name(item) == match.Groups[1].Value)?.Element("value")?.Element("UrlVariable");
            var text = (string?)variable?.Element("TextualContent");
            if (text is null || (string?)variable?.Element("VariableType") is not (null or "Textual"))
                return false;
            url = text.Trim();
        }
        return false;
    }
}
