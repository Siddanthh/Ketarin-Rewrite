# Building and releasing

Requirements: Windows x64, .NET 10 SDK, Python 3 for automated tests. Windows PowerShell, SQLite provided by Windows, and the WebView2 SDK NuGet package are used by the applications. For optional FTPS fixture testing, Git for Windows' OpenSSL is used by default (override with KETARIN_TEST_OPENSSL).

From the repository root:

    dotnet restore Ketarin.sln --configfile NuGet.Config
    dotnet build Ketarin.sln -c Release
    ./scripts/build.ps1
    python scripts/test.py

The build script packages the desktop and CLI alongside each other, with licenses, notices and docs. It creates a new output directory and refuses to reuse one; use -OutputDirectory to supply a different location. Use -NoRestore only when dependencies are already restored. The build is framework-dependent; end users need the .NET 10 Desktop Runtime. Use an x64 SDK to produce the x64 package.

The default test runner runs the core harnesses and the CLI smoke tests, including the packaged CLI. It requires the release build and published app, and writes results to artifacts/test-logs. Use --publish-dir to test a different published directory or --only to filter by test name. Local loopback connections and child processes are required. The clean-package smoke test extracts the distribution ZIP into a fresh folder; set KETARIN_CLEAN_GUI=1 to also open and close its desktop window twice. Desktop UI tests and FTPS are opt-in via --include-desktop and --include-ftps; live authenticated SSH transfers and real-world browser verification are not exercised by the automated suite. For the FTPS fixture's per-process test certificate, an OpenSSL-based curl can be selected via the absolute `KETARIN_CURL_PATH` environment variable if the system curl does not honor `CURL_CA_BUNDLE`. The test does not modify the Windows trust store.

To exercise the installed WebView2 runtime separately, build the desktop test project, copy its output into a fresh writable directory and run `dotnet DesktopBackupSmoke.dll` there with `KETARIN_TEST_WEBVIEW2=1` and isolated `TEMP` and `TMP` paths. It renders JavaScript and requests a synthetic ZIP from a loopback server, checks the saved bytes, and never uses a real profile or external site. It also needs permission for the browser process to write files; a sandbox that denies browser downloads cannot establish a successful transfer. Leave normal browser protections enabled.

The GitHub Actions workflow checks out the repository on a Windows x64 runner, restores, builds, packages, tests, and uploads the versioned binary ZIP, source ZIP and SHA-256 manifest as a single artifact. Normal branch and pull request builds do not create releases. Matching version-tag pushes prepare a draft release; no public release is published automatically. Review the build results and test the artifact before tagging a release. CI also runs the desktop regression harness. The release audit compares the published dependency manifests and notices with the restored NuGet packages, verifies runtime assets and checks that the source export contains no generated executables or profile data. Update the notices and audit inventory when changing dependencies.

Before public distribution, run `dotnet restore Ketarin.sln --configfile NuGet.Config -p:KetarinReleaseAudit=true` with working access to NuGet. This is also the CI restore command: it checks direct and transitive packages and treats high/critical vulnerabilities and audit-source failures as errors. Review lower-severity warnings too. You can list advisories with `dotnet package list --project Ketarin.sln --no-restore --vulnerable --include-transitive --configfile NuGet.Config`. Review dependency updates and verify the current license terms. The offline release tests are not a vulnerability scanner; a failed online advisory lookup is not a clean audit. Keep complete corresponding source and build instructions available at the exact release tag, and retain the upstream GPLv2 and third-party notices. GitHub provides automatic source ZIP and tar.gz downloads for the tag; the separate audited source ZIP remains in CI build artifacts.

To export clean source independently of ignored files:

    python scripts/export-source.py ../Ketarin-Source-Release-Ready.zip

The export explicitly allowlists projects, test source, scripts, documentation and notices. It refuses an existing archive. No private profiles, caches or generated packages are included. Review the archive before publishing; .gitignore is a secondary protection, not a secret scanner.


## Documentation screenshots

The screenshot harness renders WPF visual content offscreen using synthetic job definitions and isolated preferences. On Windows (after restoring the desktop test project), run:

    $env:KETARIN_TEST_SCREENSHOTS = (Join-Path (Get-Location) 'artifacts/screenshots')
    dotnet run --project tests/desktop-backup -c Release
    Remove-Item Env:KETARIN_TEST_SCREENSHOTS

Review the PNG files before copying them into docs/screenshots. Never use a personal profile for publication screenshots.

## Preparing a release bundle

After building and testing, run:

    python scripts/prepare-release.py

For a custom build output directory, use --output-dir with the same directory passed to build.ps1. The script checks the archive version against the source and changelog, creates a matching source archive, and writes versioned ZIPs and SHA256SUMS.txt under the release subdirectory. It refuses to reuse an existing release directory, and leaves the original unversioned ZIP intact. In PowerShell, compare Get-FileHash -Algorithm SHA256 <filename> against the corresponding manifest entry. Checksums detect corruption; they do not authenticate an untrusted publisher or replace code signing.

## Stable release checklist

- Review the source, changelog, credits, licenses and public-facing documentation.
- Install the current .NET 10 servicing SDK/runtime; retain the .NET 10 LTS target.
- Review NuGet upgrades and pass the online advisory gate. Update the exact dependency inventory and redistributed license notices.
- Run the full regression suite including --include-desktop on Windows, review individual test logs, and check the fresh distribution ZIP.
- Manually verify live WebView2 preview, permissions and downloads with an ordinary authorized site; review optional protocol limitations.
- Review the clean source export for personal information or secrets.
- Prepare the versioned bundle and verify its SHA-256 checksums.
- Confirm the git tag matches the project version; publish the Windows ZIP and its checksum manifest only after approval, ensuring the exact tagged source and build instructions are available. A GitHub Actions artifact is not a public release.


## GitHub tag-triggered draft releases

The repository uses global.json to select the newest installed stable .NET 10 SDK feature band; CI installs the current 10.0.x SDK. A branch push, pull request or manual workflow run builds and uploads ordinary test and release artifacts. Pushing a tag matching the project version (for example v1.0.0-rc.23 for this version) also prepares a GitHub draft release after the audited restore, build, regression suite and package verification succeed. The public draft attaches the Windows ZIP and a binary-only SHA-256 manifest; GitHub supplies automatic source archives for the tag. The tag must already exist on GitHub and match Directory.Build.props. The draft creation job has write permission only for repository contents, does not check out or execute the project, and checks the exact archive names and SHA-256 manifest before using GitHub CLI. Prerelease tags are marked as prereleases. No personal access token is necessary; GitHub supplies its workflow token.

Inspect the draft in GitHub Releases, review the notes copied from the current version of the [changelog](../CHANGELOG.md), and confirm the artifacts and test logs before publishing it manually. Never push a tag until the intended version and source have been reviewed. If a release already exists, the workflow leaves it unchanged. If draft creation fails, inspect the release before retrying. The workflow does not publish a release automatically. Review hosted workflow status before distributing any build.
