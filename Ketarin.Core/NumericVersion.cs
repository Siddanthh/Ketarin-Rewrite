internal static class NumericVersion
{
    public static int Compare(string available, string installed)
    {
        var remote = Parse(available, "available");
        var local = Parse(installed, "installed");
        for (var index = 0; index < Math.Max(remote.Length, local.Length); index++)
        {
            var left = index < remote.Length ? remote[index] : "0";
            var right = index < local.Length ? local[index] : "0";
            var comparison = left.Length.CompareTo(right.Length);
            if (comparison != 0)
                return comparison;

            comparison = string.CompareOrdinal(left, right);
            if (comparison != 0)
                return comparison;
        }

        return 0;
    }

    private static string[] Parse(string value, string label)
    {
        value = value.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
            value = value[1..];

        var parts = value.Split('.');
        for (var index = 0; index < parts.Length; index++)
        {
            if (parts[index].Length == 0 || !parts[index].All(char.IsAsciiDigit))
                throw new InvalidDataException($"The {label} version must contain dot-separated numbers, optionally prefixed with v.");

            var digits = parts[index].TrimStart('0');
            parts[index] = digits.Length == 0 ? "0" : digits;
        }

        return parts;
    }
}
