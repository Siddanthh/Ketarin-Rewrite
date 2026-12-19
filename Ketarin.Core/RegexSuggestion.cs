using System.Text;
using System.Text.RegularExpressions;

internal static class RegexSuggestion
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);

    internal static string Create(string source, int start, int length)
    {
        if (start < 0 || length <= 0 || start > source.Length - length)
            throw new ArgumentOutOfRangeException(nameof(length), "Select some response text first.");

        var selected = source.Substring(start, length);
        var capture = Generalize(selected);
        var prefix = ContextBefore(source, start);
        var suffix = ContextAfter(source, start + length);
        var candidates = new[]
        {
            (prefix.Length == 0 ? "" : EscapeContext(prefix)) + $"({capture})" +
                (suffix.Length == 0 ? "" : EscapeContext(suffix)),
            (prefix.Length == 0 ? "" : EscapeContext(prefix)) + $"({capture})",
            $"({capture})" + (suffix.Length == 0 ? "" : EscapeContext(suffix)),
            $"({capture})",
        }.Distinct(StringComparer.Ordinal);

        foreach (var candidate in candidates)
        {
            var match = new Regex(candidate, RegexOptions.CultureInvariant, Timeout).Match(source);
            if (match.Success && match.Groups.Count > 1
                    && match.Groups[1].Index == start && match.Groups[1].Length == length)
                return candidate;
        }
        return $"({Regex.Escape(selected)})";
    }

    private static string EscapeContext(string value) => Regex.Escape(value).Replace(@"\ ", " ", StringComparison.Ordinal);

    private static string Generalize(string value)
    {
        if (Regex.IsMatch(value, @"^\d{4}([-/.])\d{1,2}\1\d{1,2}(?:[ T]\d{1,2}:\d{2}(?::\d{2})?)?$",
                RegexOptions.CultureInvariant, Timeout))
        {
            return Regex.Replace(value, @"\d+", match => $@"\d{{{match.Length}}}", RegexOptions.CultureInvariant, Timeout);
        }

        if (value.Length >= 7 && value.Any(char.IsDigit) && value.Any(character => character is >= 'a' and <= 'f' or >= 'A' and <= 'F')
            && value.All(Uri.IsHexDigit))
            return $"[0-9A-Fa-f]{{{value.Length}}}";

        if (value.All(char.IsDigit))
            return @"\d+";

        // A dotted numeric version with optional numeric build metadata can change its component count.
        if (Regex.IsMatch(value, @"^\d+(?:\.\d+)+(?:\+\d+)?$", RegexOptions.CultureInvariant, Timeout))
            return @"\d+(?:\.\d+)+" + (value.Contains('+') ? @"\+\d+" : "");

        var version = Regex.IsMatch(value, @"^[vVrR]?\d+(?:[._-][0-9A-Za-z]+)+(?:[+._-][0-9A-Za-z]+)*$",
            RegexOptions.CultureInvariant, Timeout);
        var filename = Regex.IsMatch(value, @"^[^\r\n/\\]+\.[A-Za-z0-9]{1,10}$",
            RegexOptions.CultureInvariant, Timeout);
        if (!version && !filename)
            return Regex.Escape(value);

        var pattern = new StringBuilder(value.Length * 2);
        for (var index = 0; index < value.Length;)
        {
            if (char.IsDigit(value[index]))
            {
                while (index < value.Length && char.IsDigit(value[index])) index++;
                pattern.Append(@"\d+");
            }
            else if (version && char.IsAsciiLetter(value[index]) && !(index == 0 && value[index] is 'v' or 'V' or 'r' or 'R'))
            {
                while (index < value.Length && char.IsAsciiLetter(value[index])) index++;
                pattern.Append("[A-Za-z]+");
            }
            else
            {
                pattern.Append(Regex.Escape(value[index].ToString()));
                index++;
            }
        }
        return pattern.ToString();
    }

    private static string ContextBefore(string source, int start)
    {
        var from = Math.Max(0, start - 32);
        var value = source[from..start];
        var boundary = value.LastIndexOfAny(['\r', '\n', '>', '"', '\'']);
        if (boundary >= 0) value = value[(boundary + 1)..];
        return value.Length > 24 ? value[^24..] : value;
    }

    private static string ContextAfter(string source, int end)
    {
        var value = source.Substring(end, Math.Min(16, source.Length - end));
        var boundary = value.IndexOfAny(['\r', '\n', '<', '"', '\'']);
        if (boundary >= 0) value = value[..boundary];
        // Do not anchor the generated regex to a neighbouring commit hash that changes every release.
        foreach (Match token in Regex.Matches(value, @"[0-9A-Za-z]+", RegexOptions.CultureInvariant, Timeout))
        {
            if (token.Length >= 7 && token.Value.All(Uri.IsHexDigit) && token.Value.Any(char.IsDigit) && token.Value.Any(char.IsLetter))
                return value[..token.Index];
        }
        return value;
    }
}
