using System.Text.RegularExpressions;
using System.Xml.Linq;

internal sealed partial class JobVariables
{
    private Uri? configuredUrl;
    private bool resolvingSourceFields;

    internal async Task<Uri> ResolveReleaseSelectionAsync(string repository, string? tag, CancellationToken token)
    {
        var source = await ResolveNativeSourceAsync(new XElement(GitHubReleaseSource.Kind,
            new XElement("Repository", repository), new XElement("Tag", tag ?? "")), token, selectionOnly: true);
        return GitHubReleaseSource.SelectionUrl((string?)source.Element("Repository") ?? "", (string?)source.Element("Tag"));
    }

    private async Task<string> ExpandSourceFieldAsync(string field, string value, CancellationToken token)
    {
        var expanded = await ExpandAsync(value, token, keepUnknown: true);
        if (Placeholder.Match(expanded) is { Success: true } missing)
            throw new InvalidDataException($"Download source {field} has an unresolved variable '{missing.Groups[1].Value}'.");
        if (field == "Tag" && !string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(expanded))
            throw new InvalidDataException("The configured release tag resolved to an empty value.");
        return expanded;
    }

    internal async Task<XElement> ResolveNativeSourceAsync(XElement source, CancellationToken token, bool selectionOnly = false)
    {
        if (resolvingSourceFields) throw new InvalidDataException("Circular dependency while resolving download source variables.");
        resolvingSourceFields = true;
        try
        {
            var kind = source.Name.LocalName;
            var result = new XElement(source);
            if (kind == GitHubAdditionalSources.Artifacts)
            {
                // Parse the Actions link before expanding filters, including URL-encoded
                // placeholders. Re-encode resolved values rather than interpolating into
                // the query grammar (a workflow/branch can itself contain spaces).
                var template = GitHubAdditionalSources.ReadArtifactSelection(source, requireName: false, template: true);
                var address = await ExpandSourceFieldAsync("Repository", template.Repository, token);
                var name = selectionOnly ? "" : await ExpandSourceFieldAsync("Name", (string?)source.Element("Name") ?? "", token);
                var baseSelection = GitHubAdditionalSources.ReadArtifactSelection(new XElement(kind,
                    new XElement("Repository", address), new XElement("Name", name)), requireName: !selectionOnly);
                var filters = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (key, value) in baseSelection.RunFilters.Concat(template.RunFilters))
                {
                    var expanded = await ExpandSourceFieldAsync(key, value, token);
                    if (string.IsNullOrWhiteSpace(expanded)) filters.Remove(key); else filters[key] = expanded;
                }
                var workflow = (template.Workflow ?? baseSelection.Workflow) is { } w ? await ExpandSourceFieldAsync("Workflow", w, token) : null;
                if (string.IsNullOrWhiteSpace(workflow)) workflow = null;
                var filterRuns = template.FilterRuns || baseSelection.FilterRuns;
                result.SetElementValue("Repository", GitHubAdditionalSources.ArtifactAddress(baseSelection.Repository,
                    filterRuns ? workflow : null, filterRuns ? filters : new Dictionary<string, string>()));
                result.SetElementValue("Branch", filterRuns ? null : filters.GetValueOrDefault("branch"));
                result.SetElementValue("Name", name);
                return result;
            }
            foreach (var field in NativeSourceTemplates.Fields(kind))
            {
                if (selectionOnly && field is "Asset" or "Pattern") continue;
                if (result.Element(field) is { } element)
                    element.Value = await ExpandSourceFieldAsync(field, element.Value, token);
            }
            return result;
        }
        finally { resolvingSourceFields = false; }
    }
    internal GitHubReleaseSource.Asset? ReleaseAsset { get; private set; }
    internal DownloadChecksum? SourceChecksum { get; private set; }
    internal SourceForgeSource.Asset? SourceForgeAsset { get; private set; }
    internal string? SourceVersion { get; private set; }

    internal FileMetadata? ConfiguredMetadata() => ReleaseAsset is { } asset
        ? new(asset.Size, asset.Modified, null, asset.Identity, asset.Sha256, SourceVersion: SourceVersion, FileName: asset.FileName)
        : SourceForgeAsset is { } sf
            ? new(sf.Size, sf.Published, null, SourceChecksum: SourceChecksum, SourceVersion: SourceVersion, FileName: sf.Name)
        : SourceChecksum is not null || SourceVersion is not null
            ? new(null, null, null, SourceChecksum: SourceChecksum, SourceVersion: SourceVersion) : null;

    internal void SetSourceVersion(string? version)
    {
        SourceVersion = version;
        if (version is not null)
        {
            if (!HasDefinition("version")) values["version"] = version;
            var attribute = BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion";
            if ((string?)job.Attribute(attribute) != version)
                job.SetAttributeValue(attribute, version);
        }
    }

    private async Task<Uri> FinishNativeSourceAsync(Uri url, CancellationToken token)
    {
        configuredUrl = url;
        if (!PrefetchOnly) await ResolveDisplayVersionAsync(token);
        return url;
    }

    internal async Task ResolveDisplayVersionAsync(CancellationToken token)
    {
        // The source identity continues to use the actual tag/commit/artifact ID.
        // A defined version is the user's display/indicator value instead.
        if (!cachedOnly && HasDefinition("version") && !resolving.Contains("version"))
        {
            try { await ResolveValueAsync("version", token); }
            catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or IOException
                or InvalidDataException or ArgumentException or InvalidOperationException or TimeoutException or OperationCanceledException)
            { writeLog($"Could not resolve the configured version variable: {error.Message}"); }
        }
    }

    private void LogAssetMatch(string message) => writeLog($"{(string?)job.Element("Name")}: {message}");

    public async Task<Uri> ResolveDownloadAsync(CancellationToken cancellationToken, int mirrorIndex = -1)
    {
        if (configuredUrl is not null)
        {
            if (mirrorIndex >= 0 && SourceForgeAsset is { } selected)
                configuredUrl = SourceForgeSource.MirrorUrl(selected.Url, MirrorSources.Templates(job)[mirrorIndex]);
            return configuredUrl;
        }
        if (mirrorIndex < 0) mirrorIndex = 0;
        if (resolvingSourceFields) throw new InvalidDataException("Circular dependency while resolving download source variables. Define a source-independent variable first.");
        switch (BackupFile.SourceType(job))
        {
            case GitHubReleaseSource.Kind:
            {
                var source = job.Element(GitHubReleaseSource.Kind) ?? throw new InvalidDataException("Configure a GitHub release source.");
                var resolved = await ResolveNativeSourceAsync(source, cancellationToken, selectionOnly: true);
                var selection = GitHubReleaseSource.SelectionUrl((string?)resolved.Element("Repository") ?? "", (string?)resolved.Element("Tag"));
                var assets = await GitHubReleaseSource.ListAsync(client, selection, cancellationToken, writeLog, GitHubReleaseSource.ReadChannel(source));
                if (assets.FirstOrDefault() is { } first && !HasDefinition("version")) values["version"] = first.Tag;
                ReleaseAsset = GitHubReleaseSource.Pick(assets, await ExpandReleaseAssetAsync(source, cancellationToken), LogAssetMatch);
                GitHubReleaseSource.ObserveRepository(job, selection, ReleaseAsset.Download, writeLog);
                SetSourceVersion(ReleaseAsset.Tag);
                return await FinishNativeSourceAsync(ReleaseAsset.Download, cancellationToken);
            }
            case GitHubAdditionalSources.Artifacts:
            {
                var source = job.Element(GitHubAdditionalSources.Artifacts)
                    ?? throw new InvalidDataException("Configure a GitHub Actions artifact.");
                source = await ResolveNativeSourceAsync(source, cancellationToken);
                (client as JobHttpClient)?.ArtifactAuthorization?.SetSelection(GitHubAdditionalSources.ConfigureArtifact(source));
                ReleaseAsset = await GitHubAdditionalSources.FindArtifactAsync(client, source, cancellationToken);
                SetSourceVersion(ReleaseAsset.Tag);
                return await FinishNativeSourceAsync(ReleaseAsset.Download, cancellationToken);
            }
            case GitHubAdditionalSources.Archive:
            {
                var source = job.Element(GitHubAdditionalSources.Archive)
                    ?? throw new InvalidDataException("Configure a GitHub repository archive.");
                source = await ResolveNativeSourceAsync(source, cancellationToken);
                ReleaseAsset = await GitHubAdditionalSources.FindArchiveAsync(client, source, cancellationToken);
                SetSourceVersion(ReleaseAsset.Tag);
                writeLog($"GitHub repository archive resolved commit {ReleaseAsset.Tag}.");
                return await FinishNativeSourceAsync(ReleaseAsset.Download, cancellationToken);
            }
            case GitHubAdditionalSources.RawFile:
            {
                var source = job.Element(GitHubAdditionalSources.RawFile)
                    ?? throw new InvalidDataException("Configure a GitHub repository file.");
                source = await ResolveNativeSourceAsync(source, cancellationToken);
                var raw = GitHubAdditionalSources.RepositoryFile(source);
                // Do not override a user-configured checksum.
                if (((string?)job.Element("HashType") is null or "" or "None")
                    && await GitHubAdditionalSources.FindRepositoryFileAsync(client, source, cancellationToken, writeLog) is { } file)
                {
                    ReleaseAsset = file.Asset;
                    SourceChecksum = file.Checksum;
                }
                return configuredUrl = raw;
            }
            case DotNetReleaseSource.Kind:
            {
                var source = job.Element(DotNetReleaseSource.Kind) ?? throw new InvalidDataException("Configure a Microsoft .NET source.");
                source = await ResolveNativeSourceAsync(source, cancellationToken);
                var selected = await DotNetReleaseSource.FindAsync(client, source, cancellationToken, writeLog);
                SourceChecksum = selected.Checksum;
                SetSourceVersion(selected.Version);
                writeLog($"Microsoft .NET release feed selected {selected.Version}.");
                return await FinishNativeSourceAsync(selected.Url, cancellationToken);
            }
            case SourceForgeSource.Kind:
            {
                var source = job.Element(SourceForgeSource.Kind) ?? throw new InvalidDataException("Configure a SourceForge source.");
                var resolved = await ResolveNativeSourceAsync(source, cancellationToken, selectionOnly: true);
                var feed = SourceForgeSource.FeedUri((string?)resolved.Element("Project") ?? "", (string?)resolved.Element("Folder") ?? "");
                if (await SourceForgeSource.ListAsync(client, feed, cancellationToken) is { Count: > 0 } assets)
                {
                    resolvingSourceFields = true;
                    string pattern;
                    try { pattern = await ExpandSourceFieldAsync("Pattern", (string?)source.Element("Pattern") ?? "", cancellationToken); }
                    finally { resolvingSourceFields = false; }
                    var selected = SourceForgeSource.Pick(assets, pattern);
                    SourceForgeAsset = selected;
                    // A feed-provided MD5 must not replace a checksum explicitly
                    // configured by the user. Explicit checks use the normal resolver.
                    SourceChecksum = (string?)job.Element("HashType") is null or "" or "None" ? selected.Checksum : null;
                    // A filename-derived version is for display and variables;
                    // the RSS checksum/date still determine package changes.
                    SetSourceVersion(VersionSuggestion.SourceForgeVersionFromFilename(selected.Name) ?? "");
                    writeLog($"SourceForge selected {selected.Name}.");
                    var mirror = MirrorSources.Templates(job)[mirrorIndex];
                    if (mirror.Length > 0) writeLog($"SourceForge preferred mirror: {mirror}.");
                    return await FinishNativeSourceAsync(SourceForgeSource.MirrorUrl(selected.Url, mirror), cancellationToken);
                }
                if ((string?)source.Element("Fallback") is not { Length: > 0 } fallback)
                    throw new InvalidDataException("The SourceForge file feed is unavailable or returned no usable files. Configure a fallback URL or try again later.");
                writeLog("SourceForge file feed unavailable or empty. Using the saved fallback URL.");
                Uri fallbackUrl;
                resolvingSourceFields = true;
                try { fallbackUrl = await ResolveUrlAsync(fallback, cancellationToken); }
                finally { resolvingSourceFields = false; }
                SetSourceVersion(VersionSuggestion.SourceForgeVersionFromFilename(Uri.UnescapeDataString(Path.GetFileName(fallbackUrl.AbsolutePath))) ?? "");
                return await FinishNativeSourceAsync(fallbackUrl, cancellationToken);
            }
            case ForgeReleaseSource.GitLab:
            case ForgeReleaseSource.Forgejo:
            {
                var kind = BackupFile.SourceType(job);
                var source = job.Element(kind) ?? throw new InvalidDataException("Configure a release repository.");
                var resolved = await ResolveNativeSourceAsync(source, cancellationToken, selectionOnly: true);
                var tag = (string?)resolved.Element("Tag");
                var api = ForgeReleaseSource.ApiUri(kind, (string?)resolved.Element("Repository") ?? "", tag);
                var release = prefetchedRelease is { } warm && warm.Api == api ? warm.Release
                    : await ForgeReleaseSource.ListAsync(client, kind, api, cancellationToken);
                if (PrefetchOnly) prefetchedRelease = (api, release);
                else
                {
                    var service = kind == ForgeReleaseSource.GitLab ? "GitLab" : "Forgejo";
                    var prefetch = prefetchedRelease?.Api == api ? ", prefetched" : "";
                    writeLog($"{service} Releases API found {release.Assets.Count} asset(s) on {api.Authority} ({release.Access}{prefetch}).");
                }
                if (!string.IsNullOrWhiteSpace(tag) && tag.Trim() != release.Tag)
                    throw new InvalidDataException("The server returned a release with a different tag than the saved selection.");
                if (!HasDefinition("version")) values["version"] = release.Tag;
                var selected = GitHubReleaseSource.PickByName(release.Assets, asset => asset.Name, await ExpandReleaseAssetAsync(source, cancellationToken), LogAssetMatch);
                SetSourceVersion(release.Tag);
                return await FinishNativeSourceAsync(selected.Download, cancellationToken);
            }
            case "FixedUrl":
                break;
            default:
                throw new InvalidDataException("This job uses an unsupported download source.");
        }

        return await ResolveUrlAsync(MirrorSources.Templates(job)[mirrorIndex], cancellationToken);
    }

    private async Task<string> ExpandReleaseAssetAsync(XElement source, CancellationToken token)
    {
        resolvingSourceFields = true;
        try { return await ExpandSourceFieldAsync("Asset", (string?)source.Element("Asset") ?? "", token); }
        finally { resolvingSourceFields = false; }
    }

    private async Task<Uri> ResolveUrlAsync(string template, CancellationToken cancellationToken)
    {
        var resolved = (await ExpandAsync(template, cancellationToken)).Trim();
        if (Uri.TryCreate(resolved, UriKind.Absolute, out var uri) && !Placeholder.IsMatch(resolved)
            && (FileTransferHandler.Supports(uri) || uri.Scheme == "sf"))
            return TransferUri.Parse(uri);
        var http = ParseHttpUrl(resolved, "Download");
        return MegaTransfer.IsMega(http) ? MegaTransfer.Validate(http) : http;
    }
}
