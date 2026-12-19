using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private void AddMegatoolsSettings(StackPanel panel, Window dialog, Button apply, Button close, StackPanel other)
    {
        var enabled = !HasRunningProfiles;
        panel.Children.Add(new TextBlock { Text = "Megatools", FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0,0,0,8) });
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(status);
        panel.Children.Add(new TextBlock { Text = "Optional component for public MEGA file links. Download and install the current official Windows x64 portable build. Ketarin prefers its portable copy; compatible installations on PATH are also supported.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,8) });
        panel.Children.Add(new TextBlock { Text = MegaTransfer.ToolDirectory, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,8) });
        var download = new Button { Content = "Download and install", HorizontalAlignment = HorizontalAlignment.Left };
        var import = new Button { Content = "Install from ZIP...", HorizontalAlignment = HorizontalAlignment.Left };
        var progress = new JobProgressCell { Height = 16, Active = true, Margin = new Thickness(0,8,0,4), Visibility = Visibility.Collapsed };
        var cancel = new Button { Content = "Cancel download", HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        CancellationTokenSource? downloading = null;
        panel.Children.Add(download); panel.Children.Add(import); panel.Children.Add(progress); panel.Children.Add(cancel);
        download.IsEnabled = import.IsEnabled = enabled;
        if (!enabled) panel.Children.Add(new TextBlock { Text = "Finish active jobs before modifying Megatools.", TextWrapping = TextWrapping.Wrap });
        void Refresh()
        {
            var executable = MegaTransfer.FindExecutable();
            status.Text = executable is null ? "Megatools is not installed."
                : (string.Equals(executable, MegaTransfer.Executable, StringComparison.OrdinalIgnoreCase)
                    ? "Using Ketarin's portable Megatools:" : "Using existing Megatools on PATH:") + Environment.NewLine + executable;
        }
        download.Click += async (_, _) =>
        {
            if (MessageBox.Show(dialog, "Download the official portable Megatools for Windows x64 from xff.cz and install it in Ketarin's Tools folder? Existing portable component files with the same names will be replaced. Your system installation is not changed.", "Megatools",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes) return;
            using var cancellation = new CancellationTokenSource();
            downloading = cancellation;
            other.IsEnabled = download.IsEnabled = import.IsEnabled = apply.IsEnabled = close.IsEnabled = false;
            progress.Visibility = cancel.Visibility = Visibility.Visible;
            progress.ReportStage("Fetching...");
            string? temporary = null;
            try
            {
                temporary = Path.GetTempFileName();
                status.Text = "Checking for the latest Megatools build...";
                using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                deadline.CancelAfter(TimeSpan.FromMinutes(5));
                var token = deadline.Token;
                string? latest = null;
                try
                {
                    using var metadata = await client.GetAsync(MegaTransfer.LatestVersionUrl, HttpCompletionOption.ResponseHeadersRead, token);
                    if (metadata.IsSuccessStatusCode)
                    {
                        using var source = await metadata.Content.ReadAsStreamAsync(token);
                        var buffer = new byte[256];
                        var used = 0;
                        while (used < buffer.Length)
                        {
                            var count = await source.ReadAsync(buffer.AsMemory(used), token);
                            if (count == 0) break;
                            used += count;
                        }
                        if (used < buffer.Length) latest = Encoding.UTF8.GetString(buffer, 0, used);
                    }
                }
                catch (HttpRequestException) { /* The pinned official build remains a safe fallback. */ }
                var url = MegaTransfer.OfficialBuildUri(latest);
                status.Text = "Downloading " + Path.GetFileName(url.AbsolutePath) + "...";
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                const long limit = 100 * 1024 * 1024;
                var size = response.Content.Headers.ContentLength;
                if (size > limit) throw new InvalidDataException("Megatools archive is unexpectedly large.");
                progress.ReportDownload(0, size);
                await using (var input = await response.Content.ReadAsStreamAsync(token))
                await using (var output = File.Open(temporary, FileMode.Truncate, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[64 * 1024];
                    long count = 0;
                    while (true)
                    {
                        var bytes = await input.ReadAsync(buffer, token);
                        if (bytes == 0) break;
                        count += bytes;
                        if (count > limit) throw new InvalidDataException("Megatools archive is unexpectedly large.");
                        await output.WriteAsync(buffer.AsMemory(0, bytes), token);
                        progress.ReportDownload(count, size);
                    }
                    if (count == 0 || size is not null && count != size) throw new InvalidDataException("Incomplete Megatools archive.");
                }
                token.ThrowIfCancellationRequested();
                cancel.IsEnabled = false;
                status.Text = "Installing the portable component...";
                progress.ReportStage("Installing...");
                await Task.Run(() => InstallMegaZip(temporary), token);
                Refresh();
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Refresh(); }
            catch (Exception error) when (IsExpected(error) || error is OperationCanceledException)
            {
                Refresh();
                MessageBox.Show(dialog, error is OperationCanceledException ? "Megatools download timed out." : error.Message,
                    "Megatools", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                if (temporary is not null)
                    try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                downloading = null;
                other.IsEnabled = download.IsEnabled = import.IsEnabled = apply.IsEnabled = close.IsEnabled = cancel.IsEnabled = true;
                progress.Visibility = cancel.Visibility = Visibility.Collapsed;
            }
        };
        cancel.Click += (_, _) => downloading?.Cancel();
        dialog.Closing += (_, args) => { if (downloading is not null) { args.Cancel = true; downloading.Cancel(); } };
        import.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = "Megatools archive|*.zip" };
            if (picker.ShowDialog(dialog) != true) return;
            if (MessageBox.Show(dialog, "Install this trusted Megatools ZIP into Ketarin's portable Tools folder? Existing component files with the same names will be replaced.", "Megatools",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try { InstallMegaZip(picker.FileName); Refresh(); }
            catch (Exception error) when (IsExpected(error)) { MessageBox.Show(dialog, error.Message, "Megatools", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        Refresh();
    }

    private static void InstallMegaZip(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        var executables = zip.Entries.Where(entry => entry.Name.Equals("megatools.exe", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (executables.Length != 1) throw new InvalidDataException("Choose the official Windows build containing megatools.exe.");
        var executable = executables[0];
        var prefix = executable.FullName[..^executable.Name.Length].Replace('\\','/');
        var root = Path.GetFullPath(MegaTransfer.ToolDirectory);
        var files = new List<(ZipArchiveEntry Entry, string Path)>();
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var full = entry.FullName.Replace('\\','/');
            if (!full.StartsWith(prefix, StringComparison.Ordinal) || entry.Name.Length == 0) continue;
            var relative = full[prefix.Length..];
            if (relative.Split('/').Any(part => part is "." or ".." || part.Length == 0 || part.EndsWith(' ') || part.EndsWith('.'))
                || Path.IsPathRooted(relative) || relative.Contains(':') || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("Unsafe path in Megatools ZIP.");
            var output = Path.GetFullPath(relative, root);
            if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unsafe destination in Megatools ZIP.");
            total += entry.Length;
            if (total > 100 * 1024 * 1024) throw new InvalidDataException("Megatools archive is unexpectedly large.");
            files.Add((entry, output));
        }
        if (files.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
            throw new InvalidDataException("Duplicate paths in Megatools ZIP.");
        foreach (var item in files)
            for (string? path = item.Path; path is not null; path = Path.GetDirectoryName(path))
                if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Megatools destination contains a symbolic link or junction.");
        foreach (var item in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(item.Path)!);
            item.Entry.ExtractToFile(item.Path, overwrite: true);
        }
    }
}
