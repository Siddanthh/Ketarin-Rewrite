using System.Text.RegularExpressions;
using System.Xml.Linq;

internal sealed partial class JobVariables
{
    internal static readonly string[] VersionBuiltIns = ["previousversion", "previousfile", "downloadedversion"];
    internal static bool IsBuiltIn(string name) => VersionBuiltIns.Contains(name) || DateParts.Contains(name)
        || TryReadTimeOffset(name, out _)
        || name is "time" or "appname" or "category" or "appguid" or "startuppath" or "root"
            or "file" or "filesize" or "preupdate-url" or "property" or "f";

    private static bool TryReadTimeOffset(string name, out int hours)
    {
        hours = 0;
        return name.Length is 6 or 7 && name.StartsWith("time", StringComparison.Ordinal)
            && name[4] is '+' or '-' && name[5] is >= '1' and <= '9'
            && int.TryParse(name.AsSpan(4), System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out hours) && hours is >= -12 and <= 12;
    }

    internal static readonly string[] FunctionNames = ["trim", "trimstart", "trimend", "tolower", "toupper", "replace", "regexreplace", "ifempty", "ext", "basefile", "filename", "filenameWithoutExtension",
        "directory", "urlencode", "urldecode", "split", "padleft", "padright", "empty", "ifemptythenerror",
        "regex", "regexrandom", "multireplace", "multireplacei", "formatfilesize", "startuppath", "ps", "runpowershell"];
    internal static bool IsSupportedFunction(string function) => FunctionNames.Contains(function.Split(':', 2)[0], StringComparer.Ordinal);

    private string ApplyFunction(string value, string expression)
    {
        if (expression.Length == 0)
            return value;

        var parts = SplitArguments(expression);
        var trimChars = parts.Length >= 2 ? parts[1].ToCharArray() : null;
        return parts[0] switch
        {
            "startuppath" => StartupPath,
            "formatfilesize" => FormatSize(long.TryParse(value, out var bytes) ? bytes : 0),
            "regex" or "regexrandom" when parts.Length >= 2 => SelectMatch(value, parts),
            "regex" or "regexrandom" or "regexreplace" when parts.Length == 1 => "",
            "multireplace" or "multireplacei" when parts.Length >= 4 && parts[1].Length > 0
                => MultiReplace(value, parts),
            "empty" => "",
            "ifempty" => value,
            "ifemptythenerror" => value.Length == 0
                ? throw new InvalidDataException("Required variable is empty.") : value,
            "urlencode" => System.Web.HttpUtility.UrlEncode(value),
            "urldecode" => System.Web.HttpUtility.UrlDecode(value),
            "directory" => DirectoryName(value),
            "filename" => FileName(value),
            "filenameWithoutExtension" => Path.GetFileNameWithoutExtension(FileName(value)),
            "split" when parts.Length >= 3 && parts[1].Length > 0 && int.TryParse(parts[2], out var index)
                => SplitValue(value, parts[1][0], index),
            "padleft" or "padright" when parts.Length is 2 or 3 && int.TryParse(parts[1], out var width)
                && width is >= 0 and <= 10000 && (parts.Length == 2 || parts[2].Length > 0)
                => parts[0] == "padleft" ? value.PadLeft(width, parts.Length == 3 ? parts[2][0] : ' ')
                    : value.PadRight(width, parts.Length == 3 ? parts[2][0] : ' '),
            "ext" => Path.GetExtension(FileName(value)).TrimStart('.'),
            "basefile" => Path.GetFileNameWithoutExtension(FileName(value)),
            "trim" => value.Trim(trimChars),
            "trimstart" => value.TrimStart(trimChars),
            "trimend" => value.TrimEnd(trimChars),
            "tolower" => value.ToLower(System.Globalization.CultureInfo.CurrentCulture),
            "toupper" => value.ToUpper(System.Globalization.CultureInfo.CurrentCulture),
            "regexreplace" when parts.Length >= 3 => ReplacePattern(value, parts[1], parts[2]),
            "regexreplace" => "",
            "replace" when parts.Length >= 3 && parts[1].Length != 0 => value.Replace(parts[1], parts[2]),
            _ => value,
        };
    }

    private string ReplacePattern(string value, string pattern, string replacement)
    {
        try
        {
            return Regex.Replace(value, pattern, match =>
            {
                var result = replacement;
                for (var index = 0; index < match.Groups.Count; index++)
                    result = result.Replace("$" + index, match.Groups[index].Value, StringComparison.Ordinal);
                return result;
            }, RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
        }
        catch (RegexParseException)
        {
            writeLog("Could not process an invalid regexreplace pattern.");
            return "";
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Bytes",
        < 1024L * 1024 => $"{bytes / 1024d:0.00} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024):0.00} MB",
        _ => $"{bytes / (1024d * 1024 * 1024):0.00} GB",
    };

    private static string DirectoryName(string value)
    {
        var quoted = value.Length >= 2 && value[0] == '"' && value[^1] == '"';
        var directory = Path.GetDirectoryName(value.Trim('"')) ?? "";
        return quoted ? '"' + directory + '"' : directory;
    }

    private static string MultiReplace(string value, string[] parts)
    {
        var search = parts[2].Split(parts[1][0]);
        var replacement = parts[3].Split(parts[1][0]);
        var comparison = parts[0] == "multireplacei" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var i = 0; i < search.Length; i++)
        {
            if (search[i].Length > 0)
                value = value.Replace(search[i], i < replacement.Length ? replacement[i] : "", comparison);
        }
        return value;
    }

    private string SelectMatch(string value, string[] parts)
    {
        Regex regex;
        try { regex = new Regex(parts[1], RegexOptions.Singleline, TimeSpan.FromSeconds(2)); }
        catch (RegexParseException)
        {
            writeLog($"Could not process an invalid '{parts[0]}' pattern.");
            return "";
        }
        var random = parts[0] == "regexrandom";
        var matches = random ? regex.Matches(value) : null;
        var match = matches is null ? regex.Match(value)
            : matches.Count == 0 ? Match.Empty : matches[Random.Shared.Next(matches.Count)];
        return parts.Length >= 3 && int.TryParse(parts[2], out var group) && group >= 0 && group < match.Groups.Count
            ? match.Groups[group].Value : match.Value;
    }

    internal static string[] SplitArguments(string expression)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        for (var index = 0; index < expression.Length; index++)
        {
            var character = expression[index];
            if (character == '\\' && index + 1 < expression.Length && expression[index + 1] is '\\' or ':' or '}')
                current.Append(expression[++index]);
            else if (character == ':')
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
                current.Append(character);
        }

        parts.Add(current.ToString());
        return parts.ToArray();
    }

    private static string SplitValue(string value, char delimiter, int index)
    {
        var parts = value.Split(delimiter);
        if (index < 0)
            index += parts.Length;
        return index >= 0 && index < parts.Length ? parts[index] : value;
    }

    private static string FileName(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme is "http" or "https" || FileTransferHandler.Supports(uri))
            ? Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath))
            : Path.GetFileName(value);
}
