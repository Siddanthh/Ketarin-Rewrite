# Download sources
Job editor > Application > Download source

| Source | Configuration | Native version |
|---|---|---|
| URL or variable | Direct URL or {url} | Define version if required |
| GitHub Releases | Repository, latest stable or specific tag, asset | Release tag |
| GitHub Actions artifacts | Repository/Actions URL, workflow/event/status/branch, artifact | Numeric artifact ID |
| Repository file | Repository, optional ref, relative file path | Not supplied |
| Repository archive | Repository, optional ref, ZIP/TAR.GZ | Commit SHA |
| Microsoft .NET | Product, major version, Windows architecture, package format | Product version |
| SourceForge | Project, folder, filename/pattern, optional fallback | Not supplied |
| GitLab Releases / Forgejo Releases (Codeberg) | Repository, release and asset | Release tag |

For GitHub Releases, Load assets and search in the existing asset box. Pick the correct architecture and format. Replace version with * suggests replacing the loaded release tag in the filename; otherwise enter a pattern such as example-*-win64.zip manually. The pattern must match exactly one asset. Native version-producing sources supply {version}; other job variables remain available.

For Actions, paste a filtered Actions URL or repository, load workflow filters, adjust them and Load artifacts. Artifacts must be accessible and unexpired. The built-in version is the artifact ID, not the workflow run number or release version. API tokens configured in global settings affect supported metadata requests; asset downloads are separate requests.

Repository file example: use ref main and file path scripts/tool.py, not main/scripts/tool.py. Choose Repository archive to download an entire branch. Blank ref tracks the default branch; archives resolve to a specific commit.

## Mirrors
Separate alternatives with a slash surrounded by whitespace:
    
    {url} / {mirror2} / https://example.org/package.zip

The primary is tried first, then mirrors for eligible resolution/network/integrity failures. Prefer the same package at each mirror. Local filesystem failures and cancellation do not justify overwriting another file. SourceForge fallback applies when the file feed is unavailable.

URL jobs also support HTTP(S), FTP/FTPS and supported SSH schemes. SSH requires Windows OpenSSH, authorized credentials/keys and host verification. Public MEGA links require the [Megatools plugin](plugins.md). FileHippo and the original online job catalog are not supported.

