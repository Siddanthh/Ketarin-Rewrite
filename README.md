# Ketarin (rewrite)

A Windows application for tracking, downloading and installing software updates. A modern .NET/WPF rewrite of [Ketarin](https://github.com/canneverbe/Ketarin), with support for existing Ketarin jobs and additional download sources.

[![Windows build](https://github.com/Siddanthh/Ketarin-Rewrite/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/Siddanthh/Ketarin-Rewrite/actions/workflows/windows.yml)

**Release candidate** — see the [changelog](CHANGELOG.md) for the current version. This is an independent rewrite, not an official upstream release.

[Downloads & releases](https://github.com/Siddanthh/Ketarin-Rewrite/releases) · [Documentation](docs/index.md) · [Changelog](CHANGELOG.md) · [Builds & tests](https://github.com/Siddanthh/Ketarin-Rewrite/actions) · [Credits](CREDITS.md) · [Original Ketarin wiki](https://github.com/canneverbe/Ketarin/wiki)

## Getting started

- Windows 11 x64; install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
- Download the Windows x64 ZIP from [Releases](https://github.com/Siddanthh/Ketarin-Rewrite/releases) when a reviewed release is available. During development, successful [Windows builds](https://github.com/Siddanthh/Ketarin-Rewrite/actions/workflows/windows.yml) provide a `Ketarin-release` artifact with the binary ZIP, matching source ZIP and SHA-256 manifest.
- Extract the Windows ZIP to a writable directory and start **Ketarin.Desktop.exe**. The CLI is included as **Ketarin.Cli.exe**.
- For browser-rendered variables and downloads, install the [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).
- Add a profile or import an existing Ketarin XML backup or SQLite database. See [migration](docs/migration.md).

## Checking for Ketarin updates

Open **Settings → Updates** to change the daily background check, choose weekly or monthly checks, or disable automatic checks. Release candidates initially follow the Release Candidate channel, which also includes stable releases. Stable installations initially follow Stable. Checks use the global proxy and the public [GitHub releases](https://github.com/Siddanthh/Ketarin-Rewrite/releases) API without a token. Failed checks leave the last successful result intact.

Click the status bar notification for release notes. **Remind me later** hides it until the next check or launch. **Skip this version** suppresses that release during automatic checks. **Check now** also shows skipped updates.

**RC88 and earlier, unknown versions and installations without a verified per-file manifest require manual installation.** Use **View release**, verify the Windows x64 ZIP against SHA256SUMS.txt and extract into a new folder. Finish active jobs and back up portable settings and databases before switching.

For supported later Windows x64 releases, save and close Settings and job editors, then click the update notification and **Install update…**. Preparation downloads both official release ZIPs, checks SHA-256 and verifies installed application files. You can cancel preparation. Confirm separately to close Ketarin, update and restart. See [application update requirements and recovery](docs/updates.md#updating-ketarin-itself).

## Features

- Multiple profiles, concurrent job updates, scheduling (off by default), per-profile settings, scoped variables and download speed limiting.
- Fixed URLs with mirror fallback, GitHub Releases/Actions artifacts/repository files/branch archives, SourceForge, forge and .NET release sources.
- Regex, start/end, text, JSONPath and CSS-selector variables; optional WebView2 rendering and download support.
- HTTP metadata and hash-based update checks, segmented downloads, version retention, file sizes and job health diagnostics.
- Setup steps for files, archives, processes, registry, scheduled tasks and services; Batch, PowerShell, C# and optional Python scripts.
- Installation ordering/dependencies, installation lists, and preview-based conversion of recognizable source and setup patterns.
- Find and Replace across selected jobs or the current profile, with field previews and undo.
- FTP/FTPS and SSH transfers; optional Megatools and 7-Zip integrations.

Job conversion is deliberately conservative: it recognizes supported patterns, does not guarantee that every custom script or site can be converted, and requires review before applying changes. This is a rewrite, not a claim of perfect legacy compatibility. FileHippo and the legacy online job catalog are not supported.

## Screenshots

Screenshots are rendered from the actual rewrite UI using synthetic jobs, with no personal profiles or credentials.

![Job list](docs/screenshots/jobs.png)

![GitHub job editor](docs/screenshots/job-editor.png)

## Build and test

Install the .NET 10 SDK on Windows x64 and Python 3 for tests (optional for normal app use).

    dotnet build Ketarin.sln -c Release
    ./scripts/build.ps1
    python scripts/test.py

The build script produces a framework-dependent ZIP in `artifacts`. The test runner uses synthetic fixtures and isolated settings. See [build and release](docs/build.md) for details and optional tests.

## CLI

    Ketarin.Cli.exe --help
    Ketarin.Cli.exe audit "C:\Example\jobs.xml"
    Ketarin.Cli.exe update-profile "C:\Example\jobs.xml"
    Ketarin.Cli.exe /database="C:\Example\jobs.db" /silent

Check commands and imported jobs before executing scripts. Only use setup instructions, hooks, and downloads you trust; scripts run with your Windows account's permissions. Do not treat a downloaded file as trusted solely because it is up to date.

## Credits

Thanks to Canneverbe Limited, the original project authors and community, and dependency contributors. See [full credits](CREDITS.md).

## License

Distributed under the upstream GNU GPL version 2 terms; see [LICENSE](LICENSE). Original Ketarin copyright Canneverbe Limited and contributors. This is an independent rewrite, not an official upstream release. Legacy redistribution-restricted artwork is not included; the replacement desktop and CLI icons are original. See [third-party notices](THIRD-PARTY-NOTICES.md).
