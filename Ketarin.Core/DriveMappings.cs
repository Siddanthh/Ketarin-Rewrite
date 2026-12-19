using System.Xml.Linq;

internal static class DriveMappings
{
    internal sealed record PrefixMapping(string Source, string Target);

    internal static PrefixMapping[] Prepare(IEnumerable<(string From, string To)> entries)
    {
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return entries.Select(entry =>
        {
            var source = NormalizePrefix(entry.From);
            var target = NormalizePrefix(entry.To);
            if (!sources.Add(source))
                throw new InvalidDataException($"The source {source} appears more than once.");
            if (source.Equals(target, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Choose a different destination for {source}.");
            return new PrefixMapping(source, target);
        }).OrderByDescending(mapping => mapping.Source.Length).ToArray();
    }

    internal static string Replace(string path, IReadOnlyList<PrefixMapping> mappings)
    {
        foreach (var mapping in mappings)
        {
            var replacement = ReplacePrefix(path, mapping.Source, mapping.Target);
            if (replacement != path)
                return replacement;
        }
        return path;
    }

    internal static string NormalizePrefix(string path)
    {
        var value = path.Trim().Replace('/', '\\');
        if (ReadLetter(value) is { } drive)
            return $"{drive}:\\";
        if (value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] != '\\'
            || value.Contains('{') || value.Contains('}') || value.Contains('%'))
            throw new InvalidDataException("Enter a full drive or folder path, such as D:\\A.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    internal static string ReplacePrefix(string path, string source, string target)
    {
        if (!path.Replace('/', '\\').StartsWith(source, StringComparison.OrdinalIgnoreCase))
            return path;
        if (!Path.EndsInDirectorySeparator(source) && path.Length > source.Length && path[source.Length] is not ('\\' or '/'))
            return path;
        if (path.Length == source.Length)
            return target;
        var suffix = path[source.Length..].TrimStart('\\', '/');
        return Path.EndsInDirectorySeparator(target) ? target + suffix : target + "\\" + suffix;
    }

    internal static string Apply(XElement? job, string path)
    {
        if (path.Length < 3 || path[1] != ':' || path[2] is not ('\\' or '/'))
            return path;
        var from = char.ToUpperInvariant(path[0]);
        var mapping = job?.Parent?.Element("DriveMappings")?.Elements("Map")
            .FirstOrDefault(entry => ReadLetter((string?)entry.Attribute("From")) == from);
        return ReadLetter((string?)mapping?.Attribute("To")) is { } to ? to + path[1..] : path;
    }

    internal static char? ReadLetter(string? value)
    {
        var text = value?.Trim().TrimEnd(':');
        return text is { Length: 1 } && char.IsAsciiLetter(text[0]) ? char.ToUpperInvariant(text[0]) : null;
    }
}
