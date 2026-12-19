internal static class PythonExecutable
{
    internal static (string Executable, bool Launcher) Find()
    {
        foreach (var name in new[] { "python.exe", "python3.exe", "py.exe" })
        {
            foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
                if (!Path.IsPathFullyQualified(dir) || dir.Contains(@"\Microsoft\WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var executable = Path.GetFullPath(Path.Combine(dir, name));
                    if (File.Exists(executable)) return (executable, name == "py.exe");
                }
                catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException) { }
            }
        }
        var launcher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
        if (File.Exists(launcher)) return (launcher, true);
        throw new InvalidDataException("Python is not installed or on PATH. Install Python 3 or the Python launcher to run Python scripts.");
    }
}
