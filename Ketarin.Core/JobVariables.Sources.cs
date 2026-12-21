using System.Text.RegularExpressions;
using System.Xml.Linq;

internal sealed partial class JobVariables
{
    private Uri? configuredUrl;
    internal GitHubReleaseSource.Asset? ReleaseAsset { get; private set; }
    internal DownloadChecksum? SourceChecksum { get; private set; }
    internal string? SourceVersion { get; private set; }

    internal FileMetadata? ConfiguredMetadata() => ReleaseAsset is { } asset
        ? new(asset.Size, asset.Modified, null, asset.Identity, asset.Sha256, SourceVersion: SourceVersion)
        : SourceChecksum is not null || SourceVersion is not null
            ? new(null, null, null, SourceChecksum: SourceChecksum, SourceVersion: SourceVersion) : null;

    internal void SetSourceVersion(string? version)
    {
        SourceVersion = version;
        if (version is not null)
        {
            values["version"] = version;
            var attribute = BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion";
            if ((string?)job.Attribute(attribute) != version)
                job.SetAttributeValue(attribute, version);
        }
    }

    public async Task<Uri> ResolveDownloadAsync(CancellationToken cancellationToken, int mirrorIndex = 0)
    {
        if (configuredUrl is not null)
            return configuredUrl;
        switch (BackupFile.SourceType(job))
        {
            case GitHubReleaseSource.Kind:
            {
                var source = job.Element(GitHubReleaseSource.Kind) ?? throw new InvalidDataException("Configure a GitHub release source.");
                var selection = GitHubReleaseSource.SelectionUrl((string?)source.Element("Repository") ?? "", (string?)source.Element("Tag"));
                ReleaseAsset = GitHubReleaseSource.Pick(await GitHubReleaseSource.ListAsync(client, selection, cancellationToken, writeLog, GitHubReleaseSource.ReadChannel(source)),
                    (string?)source.Element("Asset") ?? "");
                GitHubReleaseSource.ObserveRepository(job, selection, ReleaseAsset.Download, writeLog);
                SetSourceVersion(ReleaseAsset.Tag);
                return configuredUrl = ReleaseAsset.Download;
            }
            case GitHubAdditionalSources.Artifacts:
            {
                var source = job.Element(GitHubAdditionalSources.Artifacts)
                    ?? throw new InvalidDataException("Configure a GitHub Actions artifact.");
                ReleaseAsset = await GitHubAdditionalSources.FindArtifactAsync(client, source, cancellationToken);
                SetSourceVersion(ReleaseAsset.Tag);
                return configuredUrl = ReleaseAsset.Download;
            }
            case GitHubAdditionalSources.Archive:
            {
                var source = job.Element(GitHubAdditionalSources.Archive)
                    ?? throw new InvalidDataException("Configure a GitHub repository archive.");
                ReleaseAsset = await GitHubAdditionalSources.FindArchiveAsync(client, source, cancellationToken);
                SetSourceVersion(ReleaseAsset.Tag);
                writeLog($"GitHub repository archive resolved commit {ReleaseAsset.Tag}.");
                return configuredUrl = ReleaseAsset.Download;
            }
            case GitHubAdditionalSources.RawFile:
            {
                var source = job.Element(GitHubAdditionalSources.RawFile)
                    ?? throw new InvalidDataException("Configure a GitHub repository file.");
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
                var selected = await DotNetReleaseSource.FindAsync(client, source, cancellationToken);
                SourceChecksum = selected.Checksum;
                SetSourceVersion(selected.Version);
                writeLog($"Microsoft .NET release feed selected {selected.Version}.");
                return configuredUrl = selected.Url;
            }
            case SourceForgeSource.Kind:
            {
                var source = job.Element(SourceForgeSource.Kind) ?? throw new InvalidDataException("Configure a SourceForge source.");
                var feed = SourceForgeSource.FeedUri((string?)source.Element("Project") ?? "", (string?)source.Element("Folder") ?? "");
                if (await SourceForgeSource.ListAsync(client, feed, cancellationToken) is { } assets)
                {
                    var selected = SourceForgeSource.Pick(assets, (string?)source.Element("Pattern") ?? "");
                    SourceChecksum = selected.Checksum;
                    writeLog($"SourceForge selected {selected.Name}.");
                    return configuredUrl = selected.Url;
                }
                if ((string?)source.Element("Fallback") is not { Length: > 0 } fallback)
                    throw new InvalidDataException("The SourceForge file feed is unavailable. Configure a fallback URL or try again later.");
                writeLog("SourceForge file feed unavailable. Using the saved fallback URL.");
                return await ResolveUrlAsync(fallback, cancellationToken);
            }
            case ForgeReleaseSource.GitLab:
            case ForgeReleaseSource.Forgejo:
            {
                var kind = BackupFile.SourceType(job);
                var source = job.Element(kind) ?? throw new InvalidDataException("Configure a release repository.");
                var selected = await ForgeReleaseSource.ResolveAsync(client, kind, source, cancellationToken);
                SetSourceVersion(selected.Tag);
                return configuredUrl = selected.Url;
            }
            case "FixedUrl":
                break;
            default:
                throw new InvalidDataException("This job uses an unsupported download source.");
        }

        return await ResolveUrlAsync(MirrorSources.Templates(job)[mirrorIndex], cancellationToken);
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

