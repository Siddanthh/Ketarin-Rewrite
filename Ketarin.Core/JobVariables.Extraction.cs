using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

internal sealed partial class JobVariables
{
    internal readonly record struct VariableExtraction(int Start, int Length, int Prefix = 0, int Suffix = 0);

    internal static bool TryRegexMatchIndex(string? value, out int index)
    {
        if (string.IsNullOrWhiteSpace(value)) { index = 1; return true; }
        return int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out index) && index > 0;
    }

    internal async Task<VariableExtraction?> ExtractRegexAsync(string name, XElement variable, string page,
        CancellationToken cancellationToken, bool preview = false)
    {
        var pattern = await ExpandAsync((string?)variable.Element("Regex") ?? "", cancellationToken);
        if (pattern.Length == 0)
            throw new InvalidDataException($"Variable '{name}' has an empty regex.");

        if (!TryRegexMatchIndex((string?)variable.Element("RegexMatchIndex"), out var matchIndex))
            throw new InvalidDataException($"Regex match number for variable '{name}' must be a positive whole number (1 or greater).");

        var options = RegexOptions.Singleline | RegexOptions.IgnoreCase;
        if (bool.TryParse((string?)variable.Element("RegexRightToLeft"), out var rightToLeft) && rightToLeft)
            options |= RegexOptions.RightToLeft;

        Match match;
        var found = 0;
        try
        {
            var timer = Stopwatch.StartNew();
            match = Regex.Match(page, pattern, options, TimeSpan.FromSeconds(2));
            if (match.Success) found = 1;
            while (match.Success && found < matchIndex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (timer.Elapsed >= TimeSpan.FromSeconds(2))
                    throw new RegexMatchTimeoutException();
                match = match.NextMatch();
                if (match.Success) found++;
            }
        }
        catch (Exception error) when (error is ArgumentException or RegexMatchTimeoutException)
        {
            throw new InvalidDataException($"Regex for variable '{name}' is invalid or timed out.", error);
        }

        if (!match.Success)
        {
            if (matchIndex > 1)
                throw new InvalidDataException($"Regex for variable '{name}' requested match {matchIndex}, but found only {found}.");
            writeLog($"Regex for variable '{name}' did not match the response.");
            return null;
        }

        var selected = preview && match.Groups.Count > 1 ? match.Groups[1]
            : match.Groups.Cast<Group>().Skip(1).FirstOrDefault(group => group.Success) ?? match;
        if (!selected.Success)
            return new(match.Index + match.Length, 0, match.Length);
        return new(selected.Index, selected.Length,
            Math.Max(0, selected.Index - match.Index),
            Math.Max(0, match.Index + match.Length - selected.Index - selected.Length));
    }

    internal static VariableExtraction? TryExtractBetween(XElement variable, string page)
    {
        var start = (string?)variable.Element("StartText");
        var end = (string?)variable.Element("EndText");
        if (string.IsNullOrEmpty(start) || string.IsNullOrEmpty(end))
            return new(0, page.Length);

        var startIndex = page.IndexOf(start, StringComparison.Ordinal);
        if (startIndex >= 0)
        {
            startIndex += start.Length;
            var endIndex = page.IndexOf(end, startIndex, StringComparison.Ordinal);
            if (endIndex >= 0)
                return new(startIndex, endIndex - startIndex, start.Length, end.Length);
        }

        return null;
    }
}
