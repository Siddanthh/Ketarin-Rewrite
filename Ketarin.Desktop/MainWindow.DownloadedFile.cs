using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private void UpdateDownloadedFileMenu(object sender, RoutedEventArgs e)
    {
        BulkEditAction.Visibility = Jobs.SelectedItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        var row = Selected;
        PrioritizeSelectedJobsAction.IsEnabled = individualJobRun is { } priorityRun && SelectedJobsInSortOrder().Any(item => priorityRun.CanPrioritize(item.Xml));
        CancelSelectedJobsAction.IsEnabled = individualJobRun is { } run && SelectedJobsInSortOrder().Any(item => run.CanCancel(item.Xml));
        var hasFile = row is not null && File.Exists(BackupFile.PreviousPath(row.Xml));
        OpenDownloadedFileAction.IsEnabled = OpenFileCandidates(SelectedJobsInSortOrder()).Length > 0;
        DownloadedPropertiesAction.IsEnabled = hasFile;
        RenameDownloadedFileAction.IsEnabled = hasFile && operation is null;
        RollbackDownloadedVersionAction.Visibility = Jobs.SelectedItems.Count == 1 && row is not null
            && DownloadVersions.Available(row.Xml).Any(file => file.Entry is not null && file.Hash is not null
                && (bool?)file.Entry.Attribute("unverified") != true
                && !DownloadVersions.SamePath(BackupFile.PreviousPath(row.Xml), file.Path)) ? Visibility.Visible : Visibility.Collapsed;
        RollbackDownloadedVersionAction.IsEnabled = operation is null;
    }

    private void RenameDownloadedFile(object sender, RoutedEventArgs e)
    {
        if (operation is not null || Selected is not { } row)
            return;
        var path = BackupFile.PreviousPath(row.Xml);
        if (!File.Exists(path))
        {
            Status.Text = "No downloaded file is available";
            return;
        }
        var folder = Path.GetDirectoryName(path)!;
        var name = new TextBox { Name = "DownloadedFileName", Text = Path.GetFileName(path) };
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var save = new Button { Content = "Rename", IsDefault = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var content = new StackPanel { Margin = new Thickness(12) };
        content.Children.Add(new Label { Content = "File name", Target = name });
        content.Children.Add(name);
        content.Children.Add(feedback);
        content.Children.Add(buttons);
        var dialog = new Window
        {
            Title = "Rename file", Owner = UiOwner, Content = content,
            SizeToContent = SizeToContent.Height, Width = 420, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        dialog.Loaded += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
        };
        save.Click += (_, _) =>
        {
            if (!BatchDownload.IsSafeFileName(name.Text))
            {
                feedback.Text = "Enter a valid file name.";
                return;
            }
            var destination = Path.Combine(folder, name.Text);
            if (File.Exists(destination) || Directory.Exists(destination))
            {
                feedback.Text = "That name is already in use in this folder.";
                return;
            }
            if (operation is not null || row.Xml.Document != backup || (dirty || backupPath is null) && !Save())
                return;
            if (TryAction(() => BackupFile.RenameDownload(row.Xml, destination, backupPath, WriteLog)))
            {
                row.OutputFolder = folder;
                row.RefreshDefinition();
                Status.Text = "Downloaded file location saved";
                dialog.DialogResult = true;
            }
        };
        dialog.ShowDialog();
    }

    private void ShowFileProperties(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row)
            return;
        var path = BackupFile.PreviousPath(row.Xml);
        if (!File.Exists(path))
        {
            Status.Text = "No downloaded file is available";
            return;
        }
        TryAction(() =>
        {
            var request = new ShellExecuteInfo
            {
                Size = Marshal.SizeOf<ShellExecuteInfo>(), Mask = 12, Owner = new WindowInteropHelper(UiOwner).Handle,
                Verb = "properties", File = Path.GetFullPath(path!), Show = 5,
            };
            if (!ShellExecuteEx(ref request))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Owner;
        public string? Verb;
        public string? File;
        public string? Parameters;
        public string? Directory;
        public int Show;
        public IntPtr Instance;
        public IntPtr ItemList;
        public string? Class;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr IconOrMonitor;
        public IntPtr Process;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo request);
}

