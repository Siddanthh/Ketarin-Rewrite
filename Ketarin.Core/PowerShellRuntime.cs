internal static class PowerShellRuntime
{
    internal static volatile bool Use7;

    internal static string WindowsPowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
        "WindowsPowerShell", "v1.0", "powershell.exe");

    internal static string? Find7() => Find7(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetEnvironmentVariable("PATH"));

    internal static string? Find7(string programFiles, string? path)
    {
        var standard = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
        if (Path.IsPathFullyQualified(standard) && File.Exists(standard)) return standard;
        foreach (var entry in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(directory) || directory.Contains(@"\Microsoft\WindowsApps", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var candidate = Path.GetFullPath(Path.Combine(directory, "pwsh.exe"));
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    internal static string Required7() => Find7() ?? throw new InvalidDataException(
        "PowerShell 7 is enabled but pwsh.exe was not found. Install PowerShell 7 or turn off Use PowerShell 7 in global settings.");
}
