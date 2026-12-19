using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private string TargetPath()
    {
        var path = UnquoteTarget(TargetLocation.Text.Trim());
        var isFolder = SaveInFolder.IsChecked == true;
        if (path.Length == 0 || (TargetLocation.Text.Trim() == originalTarget.Trim() && isFolder == originalFolderMode))
            return path;
        if (isFolder)
            return Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
        while (Path.EndsInDirectorySeparator(path) && Path.GetPathRoot(path)?.Length != path.Length)
            path = Path.TrimEndingDirectorySeparator(path);
        return path;
    }

    private void BrowseTarget(object sender, RoutedEventArgs e)
    {
        var path = UnquoteTarget(TargetLocation.Text.Trim());
        if (SaveInFolder.IsChecked == true)
        {
            var picker = new OpenFolderDialog { Title = "Select download folder" };
            if (TargetFolderPickerStart(path) is { } folder)
                picker.InitialDirectory = folder;
            if (picker.ShowDialog(this) == true)
            {
                TargetLocation.Text = picker.FolderName;
                (Owner as MainWindow)?.RememberTargetFolder(picker.FolderName);
            }
            return;
        }

        var filePicker = new SaveFileDialog
        {
            Title = "Select download file", Filter = "All files|*.*", OverwritePrompt = false, AddExtension = false,
        };
        if (!path.Contains('{') && Path.GetDirectoryName(path) is { } directory && Directory.Exists(directory))
        {
            filePicker.InitialDirectory = directory;
            filePicker.FileName = Path.GetFileName(path);
        }
        if (filePicker.ShowDialog(this) == true)
            TargetLocation.Text = filePicker.FileName;
    }

    private string? TargetFolderPickerStart(string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path);
        if (Directory.Exists(expanded))
            return expanded;
        var remembered = (Owner as MainWindow)?.LastTargetFolder;
        return Directory.Exists(remembered) ? remembered : null;
    }

    private static string UnquoteTarget(string path) => path.Length > 1 && path[0] == '"' && path[^1] == '"'
        ? path[1..^1] : path;

    private static async Task<string[]> FindTargetSuggestionsAsync(string input, bool folderOnly, XElement context)
    {
        try
        {
            var path = input.StartsWith('"') ? input[1..].TrimEnd('"') : input;
            var separator = path.LastIndexOfAny(['\\', '/']) + 1;
            var prefix = path[separator..];
            if (prefix.Contains('{') || prefix.Contains('}'))
                return [];
            var parentText = path[..separator];
            var expanded = Environment.ExpandEnvironmentVariables(parentText);
            if (expanded.Contains('{'))
            {
                var variables = JobVariables.Cached(context, preserveUncached: true);
                expanded = await variables.ExpandAsync(expanded, CancellationToken.None, keepUnknown: true);
                if (expanded.Contains('{') || expanded.Contains('}'))
                    return [];
            }
            var parent = parentText.Length == 0 ? AppContext.BaseDirectory
                : Path.GetFullPath(expanded, AppContext.BaseDirectory);
            var entries = folderOnly ? Directory.EnumerateDirectories(parent) : Directory.EnumerateFileSystemEntries(parent);
            return entries.Select(Path.GetFileName).OfType<string>()
                .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(name => parentText + name)
                .Where(suggestion => !string.Equals(suggestion, path, StringComparison.OrdinalIgnoreCase))
                .Take(30).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or RegexMatchTimeoutException)
        {
            return [];
        }
    }

    private void BrowsePreviousFile(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Select previous download", Filter = "All files|*.*" };
        if (File.Exists(PreviousFile.Text))
            picker.FileName = PreviousFile.Text;
        if (picker.ShowDialog(this) == true)
            PreviousFile.Text = picker.FileName;
    }
}
