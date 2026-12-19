internal static class TransferUri
{
    internal static Uri Parse(Uri uri, bool allowDirectory = false)
    {
        if (uri.Scheme == "sf")
            uri = MigrateSourceForge(uri);
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (uri.Host.Length == 0 || uri.Host.StartsWith('-') || (!allowDirectory && (path.Length < 2 || path.EndsWith('/')))
            || path.Any(char.IsControl) || path.Contains('\\') || uri.Fragment.Length != 0 || uri.Query.Length != 0)
            throw new InvalidDataException("A transfer URL needs a host and a path to a single remote file.");
        if (uri.Scheme is "scp" or "sftp")
        {
            var user = Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[0]);
            if (uri.UserInfo.Split(':', 2) is [_, var password] && Uri.UnescapeDataString(password).Any(char.IsControl))
                throw new InvalidDataException("SSH password cannot contain control characters.");
            if (user.StartsWith('-') || user.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))
                || path.IndexOfAny(['*', '?', '[', ']', '{', '}']) >= 0)
                throw new InvalidDataException("SCP needs a valid username and a literal remote file path.");
        }
        return uri;
    }

    private static Uri MigrateSourceForge(Uri original)
    {
        var segments = original.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var slug = segments.Length >= 3 ? segments[1] : "";
        if (!(original.Host.Equals("sourceforge.net", StringComparison.OrdinalIgnoreCase)
                || original.Host.EndsWith(".sourceforge.net", StringComparison.OrdinalIgnoreCase))
            || slug.Length < 2 || slug.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new InvalidDataException("Use an SCP URL for this remote file.");

        var firstFile = segments[0] switch
        {
            "projects" when segments[2] == "files" => 3,
            "project" => 2,
            _ => segments.Length,
        };
        var end = segments.Length;
        if (end > firstFile + 1 && segments[^1] == "download")
            end--;
        if (firstFile >= end)
            throw new InvalidDataException("A legacy SourceForge URL needs a path to a file.");
        var path = string.Join('/', segments[firstFile..end]);
        var credentials = original.UserInfo.Length == 0 ? "" : original.UserInfo + "@";
        return new Uri($"scp://{credentials}frs.sourceforge.net/home/pfs/project/{slug[..1]}/{slug[..2]}/{slug}/{path}");
    }
}

