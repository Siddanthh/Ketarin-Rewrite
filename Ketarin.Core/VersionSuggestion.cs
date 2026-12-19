using System.Text.RegularExpressions;

internal static class VersionSuggestion
{
    internal static string? FromPreviousFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var filename = Path.GetFileNameWithoutExtension(path);
        if (filename.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            filename = filename[..^4];
        var matches = Regex.Matches(filename, @"(?<![A-Za-z0-9.])[vV]?([0-9]+(?:\.[0-9]+)+)(?![A-Za-z0-9.]|[-_.]?(?:alpha|beta|rc|preview|nightly|dev)\b)", RegexOptions.IgnoreCase);
        return matches.Count == 1 ? matches[0].Groups[1].Value : null;
    }
}
