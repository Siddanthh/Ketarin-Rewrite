internal static class SetupPathSafety
{
    internal static void EnsureNoLinks(string path, string message)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            // Exists() is false for some dangling links; inspect the entry itself.
            FileAttributes flags;
            try { flags = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if (flags.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException(message + current);
        }
    }
}
