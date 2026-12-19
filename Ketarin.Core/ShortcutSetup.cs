using System.Runtime.InteropServices;
using System.Xml.Linq;

internal static class ShortcutSetup
{
    internal enum Location { StartMenu, UserDesktop, PublicDesktop }

    internal static readonly (Location Location, string Label)[] Locations =
    [
        (Location.StartMenu, "Start menu (current user)"),
        (Location.UserDesktop, "User desktop"),
        (Location.PublicDesktop, "Public desktop"),
    ];

    internal static Location[] Selected(XElement instruction) =>
        Locations.Where(item => (bool?)instruction.Element(item.Location.ToString()) == true)
            .Select(item => item.Location).ToArray();

    internal static string DescribeLocations(IEnumerable<Location> locations) =>
        string.Join(", ", locations.Select(location => Locations.Single(item => item.Location == location).Label));

    internal static Environment.SpecialFolder SpecialFolder(Location location) => location switch
    {
        Location.StartMenu => Environment.SpecialFolder.Programs,
        Location.UserDesktop => Environment.SpecialFolder.DesktopDirectory,
        Location.PublicDesktop => Environment.SpecialFolder.CommonDesktopDirectory,
        _ => throw new InvalidDataException("Unknown shortcut destination."),
    };

    internal static string ShortcutFileName(string name)
    {
        name = name.Trim();
        if (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            name = name[..^4].Trim();
        if (name.Length == 0 || name.EndsWith('.') || name.EndsWith(' ') ||
            name.Any(c => c < 32 || "<>:\"/\\|?*".Contains(c)) ||
            name.Split('.')[0].TrimEnd().ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            System.Text.RegularExpressions.Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"^(COM|LPT)[1-9¹²³]$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidDataException("Enter a valid shortcut name without a folder or reserved Windows filename.");
        return name + ".lnk";
    }

    internal static Task CreateAsync(Location[] locations, string name, string target, string arguments,
        string workingDirectory, string iconPath, int iconIndex, bool overwrite, CancellationToken token, Action<string> log)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidDataException("Windows shortcuts require Windows.");
        if (locations.Length == 0) throw new InvalidDataException("Choose at least one shortcut destination.");
        var folders = locations.Select(location =>
        {
            var folder = Environment.GetFolderPath(SpecialFolder(location), Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
                throw new IOException("The Windows shortcut folder could not be resolved: " + location);
            return folder;
        }).ToArray();
        CreateInDirectories(folders, name, target, arguments, workingDirectory, iconPath, iconIndex, overwrite, token, log);
        return Task.CompletedTask;
    }

    internal static void CreateInDirectories(IEnumerable<string> folders, string name, string target, string arguments,
        string workingDirectory, string iconPath, int iconIndex, bool overwrite, CancellationToken token, Action<string> log)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidDataException("Windows shortcuts require Windows.");
        var filename = ShortcutFileName(name);
        token.ThrowIfCancellationRequested();
        if (!File.Exists(target) && !Directory.Exists(target))
            throw new FileNotFoundException("Shortcut target does not exist. Create or extract the target first.", target);
        if (string.IsNullOrWhiteSpace(workingDirectory))
            workingDirectory = Directory.Exists(target) ? target : Path.GetDirectoryName(target)!;
        if (!Directory.Exists(workingDirectory))
            throw new DirectoryNotFoundException("Shortcut working directory does not exist: " + workingDirectory);
        if (!string.IsNullOrWhiteSpace(iconPath) && !File.Exists(iconPath))
            throw new FileNotFoundException("Shortcut icon does not exist.", iconPath);

        var destinations = folders.Select(folder => Path.Combine(folder, filename)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (destinations.Any(path => string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Shortcut target and output must be different files.");
        foreach (var path in destinations)
        {
            if (Directory.Exists(path))
                throw new IOException("A folder already exists at the shortcut path: " + path);
        }

        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("Windows Shell shortcut creation is unavailable.");
        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType) ?? throw new IOException("Could not create Windows Shell object.");
            foreach (var path in destinations)
            {
                token.ThrowIfCancellationRequested();
                if (!overwrite && File.Exists(path))
                {
                    log("Kept existing shortcut: " + path);
                    continue;
                }
                var folder = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(folder);
                var temporary = Path.Combine(folder, ".ketarin-" + Guid.NewGuid().ToString("N") + ".lnk");
                object? shortcut = null;
                try
                {
                    shortcut = ((dynamic)shell).CreateShortcut(temporary);
                    dynamic link = shortcut;
                    link.TargetPath = target;
                    link.Arguments = arguments;
                    link.WorkingDirectory = workingDirectory;
                    if (!string.IsNullOrWhiteSpace(iconPath))
                        link.IconLocation = iconPath + "," + iconIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    link.Save();
                    token.ThrowIfCancellationRequested();
                    File.Move(temporary, path, overwrite);
                    log("Created shortcut: " + path);
                }
                finally
                {
                    if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
                    File.Delete(temporary);
                }
            }
        }
        catch (COMException error)
        {
            throw new IOException("Could not create Windows shortcut: " + error.Message, error);
        }
        finally
        {
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }
}
