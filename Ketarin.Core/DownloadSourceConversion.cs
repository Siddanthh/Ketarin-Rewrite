using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class DownloadSourceConversion
{
    private static XElement? Definition(XElement job, string name) =>
        (job.Element("Variables")?.Elements("item") ?? []).Concat(SharedVariables.ForJob(job))
        .FirstOrDefault(item => SharedVariables.Name(item) == name)?.Element("value")?.Element("UrlVariable");

    private static string ExpandText(XElement job, string text, HashSet<string> chain)
    {
        for (var i = 0; i < 8; i++)
        {
            var next = JobVariables.Placeholder.Replace(text, match =>
            {
                if (match.Groups[2].Success || match.Groups[1].Value == "version") return match.Value;
                var name = match.Groups[1].Value;
                var variable = Definition(job, name);
                if ((string?)variable?.Element("VariableType") is not (null or "Textual")
                    || variable?.Element("TextualContent") is not { } value) return match.Value;
                chain.Add(name);
                return value.Value.Length <= 2048 ? value.Value : match.Value;
            });
            if (next.Length > 2048) return "";
            if (next == text) break;
            text = next;
        }
        return text.Trim();
    }

    private static bool VersionSafe(XElement job, HashSet<string> urlVariables)
    {
        // Native sources expose a tag/version. Do not replace a custom version that other fields depend on.
        if (Definition(job, "version") is null) return true;
        if (string.Equals((string?)job.Element("VariableChangeIndicator"), "version", StringComparison.Ordinal)) return false;
        static bool Referenced(string value) => Regex.IsMatch(value, @"\{version(?=[:}])", RegexOptions.CultureInvariant);
        foreach (var field in job.Elements().Where(field => field.Name.LocalName is not ("FixedDownloadUrl" or "Variables")))
            if (Referenced(field.Value) || urlVariables.Any(name => field.Value.Contains("{" + name + "}", StringComparison.Ordinal)
                || field.Value.Contains("{" + name + ":", StringComparison.Ordinal))) return false;
        foreach (var item in job.Element("Variables")?.Elements("item") ?? [])
            if (SharedVariables.Name(item) is { } name && name != "version" && !urlVariables.Contains(name)
                && (Referenced(item.Value) || urlVariables.Any(v => item.Value.Contains("{" + v + "}", StringComparison.Ordinal)))) return false;
        return true;
    }

    private static XElement Release(string kind, string repo, string tag, string asset) => new(kind,
        new XElement("Repository", repo), new XElement("Tag", tag), new XElement("Asset", asset));

    internal static XElement? Convert(XElement job)
    {
        if (BackupFile.SourceType(job) != "FixedUrl" || MirrorSources.Templates(job) is not [var input]
            || JobVariables.UseBrowserForJob(job)) return null;
        var chain = new HashSet<string>(StringComparer.Ordinal);
        var url = ExpandText(job, input, chain);
        if (url.Length > 2048 || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || url.Any(char.IsWhiteSpace) || url.Contains('#') || url.Contains('?')) return null;
        var versionSafe = VersionSafe(job, chain);
        var version = Definition(job, "version");
        // A native release source cannot preserve a deliberate later match.
        if (!JobVariables.TryRegexMatchIndex((string?)version?.Element("RegexMatchIndex"), out var matchIndex) || matchIndex != 1) return null;
        var versionUrl = ((string?)version?.Element("Url") ?? "").TrimEnd('/');
        var regex = (string?)version?.Element("Regex") ?? "";
        bool LatestVersionFor(string address) => (string?)version?.Element("VariableType") == "RegularExpression"
            && regex.Contains("Release", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace((string?)version?.Element("PostData"))
            && string.Equals(versionUrl, address, StringComparison.OrdinalIgnoreCase);
        if (!url.Contains('{') && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri is { IsDefaultPort: true, UserInfo.Length: 0 })
        {
            if (GitHubReleaseSource.TryParse(uri, out var owner, out var repo, out var tag, out var name)
                && versionSafe && !name.Contains('*'))
                return Release(GitHubReleaseSource.Kind, $"https://github.com/{owner}/{repo}", tag ?? "", name);
            var raw = Regex.Match(url, @"\Ahttps://raw\.githubusercontent\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)/([^/]+)/(.+)\z", RegexOptions.IgnoreCase);
            if (raw.Success)
            {
                var source = new XElement(GitHubAdditionalSources.RawFile, new XElement("Repository", "https://github.com/" + raw.Groups[1].Value + "/" + raw.Groups[2].Value),
                    new XElement("Ref", Uri.UnescapeDataString(raw.Groups[3].Value)), new XElement("Path", Uri.UnescapeDataString(raw.Groups[4].Value)));
                try { if (GitHubAdditionalSources.RepositoryFile(source) == uri) return source; } catch (InvalidDataException) { }
            }
            var zip = Regex.Match(url, @"\Ahttps://github\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)/archive/refs/(?:heads|tags)/([A-Za-z0-9_.-]+)\.(zip|tar\.gz)\z", RegexOptions.IgnoreCase);
            if (zip.Success && versionSafe)
                return new XElement(GitHubAdditionalSources.Archive, new XElement("Repository", "https://github.com/" + zip.Groups[1].Value + "/" + zip.Groups[2].Value),
                    new XElement("Ref", (url.Contains("/refs/heads/") ? "refs/heads/" : "refs/tags/") + zip.Groups[3].Value), new XElement("Format", zip.Groups[4].Value));
            var nightly = Regex.Match(url, @"\Ahttps://nightly\.link/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)/workflows/([A-Za-z0-9_.-]+\.ya?ml)/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)\.zip\z", RegexOptions.IgnoreCase);
            if (nightly.Success && versionSafe)
            {
                var repository = nightly.Groups[1].Value + "/" + nightly.Groups[2].Value;
                return new XElement(GitHubAdditionalSources.Artifacts,
                    new XElement("Repository", GitHubAdditionalSources.ArtifactAddress(repository, nightly.Groups[3].Value,
                        new Dictionary<string, string> { ["branch"] = nightly.Groups[4].Value, ["status"] = "success" })),
                    new XElement("Name", nightly.Groups[5].Value));
            }
            var forgejo = Regex.Match(url, @"\Ahttps://codeberg\.org/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)/releases/download/([^/]+)/([^/]+)\z", RegexOptions.IgnoreCase);
            if (forgejo.Success && versionSafe)
                return Release(ForgeReleaseSource.Forgejo, "https://codeberg.org/" + forgejo.Groups[1].Value + "/" + forgejo.Groups[2].Value,
                    Uri.UnescapeDataString(forgejo.Groups[3].Value), Uri.UnescapeDataString(forgejo.Groups[4].Value));
            var gitlab = Regex.Match(url, @"\Ahttps://gitlab\.com/([A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)+)/-/releases/([^/]+)/downloads/([^/]+)\z", RegexOptions.IgnoreCase);
            if (gitlab.Success && versionSafe)
                return Release(ForgeReleaseSource.GitLab, "https://gitlab.com/" + gitlab.Groups[1].Value, Uri.UnescapeDataString(gitlab.Groups[2].Value), Uri.UnescapeDataString(gitlab.Groups[3].Value));
        }
        // Only infer latest when the tag is extracted from that repository's /releases/latest page.
        var github = Regex.Match(url, @"\Ahttps://github\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)/releases/download/v?\{version\}/([^/]+)\z", RegexOptions.IgnoreCase);
        if (github.Success && versionSafe)
        {
            var repo = "https://github.com/" + github.Groups[1].Value + "/" + github.Groups[2].Value;
            var asset = github.Groups[3].Value.Replace("{version}", "*");
            if (LatestVersionFor(repo + "/releases/latest") && !asset.Contains('{') && !asset.Contains('}') && asset.Length <= 255)
                return Release(GitHubReleaseSource.Kind, repo, "", asset);
        }
        var sourceforge = Regex.Match(url, @"\Ahttps://sourceforge\.net/projects/([A-Za-z0-9_-]+)/files/(.+)/download\z", RegexOptions.IgnoreCase);
        if (sourceforge.Success)
        {
            var path = sourceforge.Groups[2].Value.Split('/');
            var folder = string.Join('/', path[..^1]);
            var asset = path[^1].Replace("{version}", "*");
            if (!folder.Contains('{') && !asset.Contains('{') && !asset.Contains('}') && asset.Length <= 255 && asset != "*"
                && (!url.Contains("{version}") || versionUrl.StartsWith("https://sourceforge.net/projects/" + sourceforge.Groups[1].Value + "/", StringComparison.OrdinalIgnoreCase)))
                return new XElement(SourceForgeSource.Kind, new XElement("Project", sourceforge.Groups[1].Value),
                    new XElement("Folder", Uri.UnescapeDataString(folder)), new XElement("Pattern", Uri.UnescapeDataString(asset)), new XElement("Fallback", input));
        }
        var dotnet = Regex.Match(url, @"\Ahttps://(?:builds\.dotnet\.microsoft\.com|download\.visualstudio\.microsoft\.com|dotnetcli\.azureedge\.net)/dotnet/(?:Sdk|Runtime|WindowsDesktop|aspnetcore)/\{version\}/(dotnet-sdk|dotnet-runtime|windowsdesktop-runtime|aspnetcore-runtime)-\{version\}-win-(x64|x86|arm64)\.(exe|zip)\z", RegexOptions.IgnoreCase);
        var channel = Regex.Match(versionUrl, @"\Ahttps://dotnet\.microsoft\.com/(?:[a-z]{2}-[a-z]{2}/)?download/dotnet/([0-9]{1,2}\.0)\z", RegexOptions.IgnoreCase);
        if (dotnet.Success && channel.Success && versionSafe && (string?)version?.Element("VariableType") == "RegularExpression")
            return new XElement(DotNetReleaseSource.Kind, new XElement("Product", dotnet.Groups[1].Value.ToLowerInvariant() switch { "dotnet-sdk" => "sdk", "dotnet-runtime" => "runtime", "windowsdesktop-runtime" => "windowsdesktop", _ => "aspnetcore-runtime" }),
                new XElement("Channel", channel.Groups[1].Value), new XElement("Architecture", dotnet.Groups[2].Value.ToLowerInvariant()), new XElement("Format", dotnet.Groups[3].Value.ToLowerInvariant()));
        return null;
    }

}
