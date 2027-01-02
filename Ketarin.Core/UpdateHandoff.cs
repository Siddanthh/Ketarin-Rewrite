namespace Ketarin;

internal sealed record UpdateHandoff(int ParentId, long StartUtcTicks, string InstalledTag, string TargetTag,
    bool Candidates)
{
    internal static bool SupportsOwnership(string tag)
    {
        try { return ReleaseVersion.Parse(tag).CompareTo(new ReleaseVersion(1, 0, 0, 88)) > 0; }
        catch (Exception e) when (e is FormatException or OverflowException) { return false; }
    }

    internal string Validate(int actualParent, long actualStart, string image, string helper)
    {
        if (!SupportsOwnership(InstalledTag) || ParentId <= 0 || ParentId != actualParent || StartUtcTicks <= 0 || StartUtcTicks != actualStart ||
            !Path.IsPathFullyQualified(image) || !Path.IsPathFullyQualified(helper) ||
            Path.GetFileName(image) != "Ketarin.Desktop.exe" || Path.GetFileName(helper) != "Ketarin.Updater.exe")
            throw new InvalidDataException("Unexpected updater process identity.");
        var root = Path.GetDirectoryName(Path.GetFullPath(image))!;
        var stage = Path.GetDirectoryName(Path.GetFullPath(helper))!;
        if (!string.Equals(Path.GetDirectoryName(stage), Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
                StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(stage).StartsWith("Ketarin-update-", StringComparison.Ordinal) ||
            (stage + Path.DirectorySeparatorChar).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            (root + Path.DirectorySeparatorChar).StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("External updater staging required.");
        _ = ReleaseAssetUrls.Official(InstalledTag, true);
        _ = ReleaseAssetUrls.Official(TargetTag, true);
        var target = ReleaseVersion.Parse(TargetTag);
        if ((!Candidates && target.Candidate.HasValue) || target.CompareTo(ReleaseVersion.Parse(InstalledTag)) <= 0)
            throw new InvalidDataException("Ineligible update.");
        return root;
    }

    internal static void AwaitExit(Func<int, bool> wait)
    {
        if (!wait(60_000)) throw new TimeoutException("Ketarin is still running. No files replaced.");
    }
}
