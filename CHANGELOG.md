# Changelog

## 1.0.0-rc.91

**Windows x64 prerelease · .NET 10 · Changes since RC90**

### Ketarin updates

- Review available updates from **Help → Check for Updates…** or **Global settings → Updates → Check now**. In Settings, **Save settings and review update…** applies your changes before opening the release notes. Eligible installations can then choose **Install update…**.
- Fetch both release checksums in parallel. Preparation now shows which ZIP or verification step is in progress. Installation still requires confirmation.
- The activity log shows GitHub response times, release selection time and total check time. During preparation it records checksum retrieval, both ZIP downloads, package validation, extraction and installed file checks. These diagnostics start in RC91.

### Downloads and profiles

- Microsoft .NET jobs automatically try Microsoft’s Azure Blob host when the usual feed or initial package request encounters a connection failure, timeout or server error. Ketarin logs the fallback and still verifies SHA-512.
- Forgejo and GitLab release jobs log the server, asset count, anonymous access or successful token number, and whether cached or prefetched data was used. Token values stay private.
- In **Custom** profile order, the dragged row follows the pointer and surrounding rows slide into place. Cancelling preserves the original order. The animation respects the Windows animation setting.

Back up profiles and portable settings before upgrading. RC89 and RC90 users with intact packages can use the Release Candidate channel. RC88 and earlier require manual installation. [Update and recovery instructions](https://github.com/Siddanthh/Ketarin-Rewrite/blob/v1.0.0-rc.91/docs/updates.md)

[Full comparison since RC90](https://github.com/Siddanthh/Ketarin-Rewrite/compare/v1.0.0-rc.90...v1.0.0-rc.91)

## 1.0.0-rc.90

**Windows x64 prerelease · .NET 10 · Changes since RC89**

### Profiles

- See job counts such as **Main (219)** after opening or running a profile. The last full check or update shows its operation, date, updates available, failures and elapsed time. Selected jobs log their time separately and keep the previous full run intact.
- Sort by name, custom order, last run, job count, updates available or failures. Choose Custom and drag profiles to reorder them. Batches follow the displayed order at the time they start.
- Use Ctrl+click to select profiles and Escape or a click on empty space to clear the selection. Multi-profile batches show combined totals and elapsed time, with incomplete profiles identified separately.
- Right-click a profile to open it, check or update all jobs, retry failed checks or downloads, open its folder, edit settings or remove it from the list while keeping the database on disk. Hover for backup and schedule details.

### Downloads and updates

- **Global settings → Downloads → Share parallel job limits across profiles** optionally shares separate check and download limits across active profiles. Lower profile limits still apply. The option is off by default.
- **Help → Check for Updates…** checks the selected channel even when automatic checks are disabled. Installation still requires confirmation.
- RC89 users with an intact package can use the Release Candidate channel. RC88 and earlier require manual installation. Keep a backup of profiles and portable settings. [Update and recovery instructions](https://github.com/Siddanthh/Ketarin-Rewrite/blob/v1.0.0-rc.90/docs/updates.md)

[Full comparison since RC89](https://github.com/Siddanthh/Ketarin-Rewrite/compare/v1.0.0-rc.89...v1.0.0-rc.90)

## 1.0.0-rc.89

**Windows x64 prerelease · .NET 10 · Changes since RC88**

**Install RC89 manually.** Finish active jobs, back up profiles and portable settings, verify the Windows ZIP against SHA256SUMS.txt and extract it into a fresh folder. RC88 and earlier lack the per-file manifest required for in-app installation. Keep Ketarin.package with the application.

### Application updates

- RC89 can prepare an update to a future compatible Windows x64 release. Download progress and cancellation are available before you confirm installation. Ketarin checks for active work and keeps normal save prompts.
- The updater checks the official current and target ZIPs, SHA-256 checksums, per-file manifests and installed files. Only verified application files can be replaced. Profiles, portable settings and unrelated downloads stay in place.
- The helper waits for Ketarin to close, records changes, verifies startup and attempts rollback on failure. If safe recovery cannot be confirmed, keep the backups for manual recovery.
- Use **View release** for a manual install when files have been modified, inventories differ, either package cannot be verified, or a custom proxy needs authentication. [Update and recovery details](https://github.com/Siddanthh/Ketarin-Rewrite/blob/v1.0.0-rc.89/docs/updates.md)

### Workspace audit

- Filter findings by severity or text, see the affected job and field, and open the job with Enter or a double-click. Audit preserves existing editor drafts and the job list filter.
- Check variable scope, source settings, extraction syntax, missing dependencies, setup cycles and potential destination conflicts offline. Audit suggests corrections without running commands or changing jobs.

### Setup instructions

- Running selected setup steps now uses the same workspace drive mappings as a full installation when locating saved and retained packages. Literal paths in arguments and copy steps stay unchanged.
- Start Process now respects legacy XML values 0 (do not wait) and 1 (wait) in the editor, setup engine and script interfaces. Missing or invalid values still default to waiting.

### GitHub, GitLab and Forgejo

- The GitHub Actions picker skips expired or unusable artifacts and continues searching eligible runs. Rate-limit and permission errors now provide guidance without echoing server-supplied text or private filters.
- A malformed GitHub release or asset entry no longer hides valid results later in the response.
- GitLab and Forgejo reject mismatched pinned release tags before displaying or caching assets.

Thanks to [@Aalind-S](https://github.com/Aalind-S) for PRs #23 through #30.

[Full comparison since RC88](https://github.com/Siddanthh/Ketarin-Rewrite/compare/v1.0.0-rc.88...v1.0.0-rc.89)

## 1.0.0-rc.88

**Windows x64 prerelease · .NET 10 · Changes since RC87**

### Profiles and downloads

- Ctrl-click profile rows to select a batch. **Check** and **Update** show the count and run the selected profiles one at a time in display order. Clear the selection to target all profiles again. Changing the selection leaves an active queue intact.
- Set separate limits for parallel checks (default **4**) and downloads (default **2**) globally or per profile. Update and Force download share the download limit. Segment count still controls connections within a file.
- Added hover help across global settings and the job editor.

### Database maintenance

- Find backups, storage and maintenance under **Global settings → Database**. **Compact database** reclaims unused SQLite space while idle. Back up the profile first and allow up to twice its size in free space.
- Saving a job deletion now removes unreferenced download records in the same transaction. **Clean up obsolete metadata** previews older orphaned records for confirmation and protects paths still in use. It leaves downloaded files alone.
- Optional database compression reduces job XML size on save when beneficial. It defaults to **off**. **Older builds cannot read compressed profiles or backups.** Before downgrading, turn compression off and save each profile again in this build.

### Ketarin update notifications

- **Settings → Updates** checks official GitHub releases daily by default, with weekly, monthly, manual and disabled options. Choose Stable or Release Candidate. RC builds initially include both stable releases and prereleases. Checks use the global proxy without a GitHub token.
- Open the status bar notification for notes, reminders or **Skip this version**. **Check now** can show skipped releases. Installation remains manual. **Download and install** asks before opening the official release page.

### Setup and installation

- Relative executable paths with folders resolve beside the selected package, including retained versions. Bare program names still use PATH. Quoted MSI and batch paths now dispatch correctly.
- CLI setup lists skip jobs with every step disabled, including preview and update-first runs. Canceling extraction protects the archive from delete-after and waits for the tool to stop.

Thanks to [@Aalind-S](https://github.com/Aalind-S) for [update notifications](https://github.com/Siddanthh/Ketarin-Rewrite/pull/21) and [setup fixes](https://github.com/Siddanthh/Ketarin-Rewrite/pull/22).

Verify the Windows x64 ZIP against **SHA256SUMS.txt**, finish active jobs and back up portable settings and profiles before switching builds.

## 1.0.0-rc.87

**Windows x64 prerelease · .NET 10 · Changes since RC86**

### Profiles and the live queue

- Profile cards show updates available alongside the last-run time and failure count. Sort jobs alphabetically by **Status** using the icon column. Each profile remembers its sort order.
- Type a letter as soon as you open a profile to jump to a job. Returning to a cached profile starts a fresh search.
- Select more jobs and use **Check**, **Update** or **Force download** while a profile is running. Each addition keeps its requested action. Fixed a race that could lose a request as the last job finished.
- **Prefetch the next download link** can prepare one queued link with about five seconds remaining. It is off by default and respects the parallel download limit.

### Interrupted downloads and large files

- Run **Update** again after interruption or cancellation, even after restarting Ketarin, to resume eligible single-stream HTTP(S) downloads. This requires at least 1 MiB, a known size, a strong ETag, byte-range support and unencoded content.
- Ketarin authenticates partials locally and checks the job, destination, URLs, ETag, size and remaining range before appending. A failed fallback preserves the verified partial. Leave the partial and local recovery key in place. Abrupt power loss can prevent recovery.
- **Force download** starts fresh. Segments retry separately. Browser, MEGA and FTP downloads use their existing transfer paths.
- Failed HTTP/2 segments can restart as a verified HTTP/1.1 stream. Protocol resets before headers also retry over HTTP/1.1.
- Progress shows resume, retry and saving stages. Speed and ETA discard stale samples after stalls. Large-file hashing, transfer I/O and revision copying run off the UI thread, and Ketarin reuses eligible checksum results before hooks.

### Update detection and file cleanup

- **Use ETags for update detection** is enabled by default and can be turned off per job. Check and Update compare mirror validators with verified origins for the saved package. Matching older metadata can still confirm an unchanged file. Inconclusive comparisons explain why the status is unknown.
- Optional **fast integrity checks** reuse a verified SHA-256 during Check when file size and timestamps match. This can miss edits that preserve both. The option defaults to off and explicit checksum checks still read the file.
- With **Delete previous file** enabled, a successful batch job can free the old file after its hooks finish, even if the remaining queue is later cancelled. Known shared destinations, pinned files and retention rules remain protected, including static targets using environment variables or drive mappings. Unresolved future filenames no longer delay cleanup.

### Variables, imports and performance

- Imported legacy global variables stay shared while profile overrides keep their scope through portable export. Stale hook edits can no longer cross scopes after an override is removed.
- XML variable text preserves carriage returns across saves. Requests and previews decode declared legacy character sets. A nesting-limit error no longer leaves a column marked as recursive.
- CSS extraction handles matching script and style end tags, treats title and textarea contents as decoded text, and tracks sibling positions during parsing.
- Large variable pages use compact in-memory snapshots without extra requests. Repeated expansions reuse immutable results, and `regexrandom` samples matches uniformly without retaining the entire collection.
- The GitHub release cache expires idle entries and evicts least-recently-used data to bound memory use.

Thanks to [@Aalind-S](https://github.com/Aalind-S) for PRs #10–#20 covering variables, imports, extraction and caching.

[Full comparison from RC86 to RC87](https://github.com/Siddanthh/Ketarin-Rewrite/compare/v1.0.0-rc.86...v1.0.0-rc.87)

## 1.0.0-rc.86

**Windows x64 prerelease · .NET 10 · Changes since RC78**

### Update checks and release assets

- Fixed-URL jobs now refresh a defined `{version}` for the job list even when the URL doesn't use it. The change indicator remains optional.
- When HEAD returns neither size nor modification date, Ketarin tries a one-byte request to recover the full file size. This covers servers such as FydeOS. Checks also handle rejected HEAD requests, partial or encoded responses, and weak ETags more consistently.
- Ambiguous GitHub, GitLab and Forgejo matches now log every remaining filename. Use `*.img;!(plus, partition)` to exclude either fragment regardless of case. Existing wildcard exclusions such as `;!*-debug.img` still work alongside them.
- Improved version suggestions for filenames with dotted version labels and channel suffixes. A failed mirror no longer leaves its PAD version on the next attempt.

### Downloads and recovery

- Improved HTTP 408 retries and handling of expired Retry-After dates. Parallel transfers report progress in order and fall back to a single stream for invalid ranges.
- Protected temporary files owned by other jobs, including MEGA and WebView2 transfers. Ketarin checks for destination changes before replacement and protects retained files during revision cleanup.
- Browser workers now close after the last job or preview, with session cookies carried in memory. Late completions after cancellation or timeout are ignored.
- Improved cancellation of individual jobs, queued retries and setup steps. Fixed stale results when switching profiles and checked for archive destination conflicts before extraction.
- SQLite saves detect conflicting edits with a smaller in-memory fingerprint. Backup rotation checks retained copies before pruning, and lock errors explain how to retry. Shared variable saves better preserve concurrent edits.

### Job editor and desktop

- Keep multiple matching jobs selected across refreshes and bulk edits. Filtering dependencies preserves required applications, and environment-variable folders reopen in folder mode.
- Variable renames update native source and shortcut references while preserving pending XML edits. Loading replacement XML clears stale repository drafts.
- Create a regular expression from selected text only in regex mode. Improved keyboard navigation in suggestions and dialog sizing at fractional display scaling.
- Improved handling of sensitive headers across redirects and redaction of credentials in copied requests and diagnostic URLs. Reduced retention of expired .NET channel metadata.

Thanks to @Aalind-S for PRs #1–#9, including desktop regression coverage for the editor, snippets, WebView2 and job selection.

[Full comparison with RC78](https://github.com/Siddanthh/Ketarin-Rewrite/compare/v1.0.0-rc.78...v1.0.0-rc.86)

## 1.0.0-rc.85

- Consolidate the download, editor, recovery, memory and credential-handling changes since RC78. See the RC79–RC84 entries below for details.

## 1.0.0-rc.84

- Protect access keys, subscription keys and bearer credentials when copying cURL requests or following cross-origin redirects. Redact additional credential parameters in diagnostic URLs.

## 1.0.0-rc.83

- Retain a fixed-size SHA-256 fingerprint for each open SQLite profile and check it inside the write transaction to detect conflicting saves.

## 1.0.0-rc.82

- Keep Shift+Tab and modified arrow keys available while variable suggestions are open. Close suggestions across line breaks and constrain dialogs to whole display units at fractional scaling.

## 1.0.0-rc.81

- Update native download source templates when a variable rename is confirmed. Preserve unrelated metadata and legacy form data.

## 1.0.0-rc.80

- Retry HTTP 408 responses for GET and HEAD within the configured retry limit, including after redirects.
- Fall back to a single stream when a server sends more bytes than requested or declares an inconsistent range length.
- Keep parallel progress ordered and report 100% only after every range finishes. Reset percentage on retries with unknown size.

## 1.0.0-rc.79

- Reject late browser download completions after a stall or cancellation. Keep the previous file and clean up staging files.
- Protect older SQLite backups when the current backup fails validation. Future-dated files no longer displace the current backup.
- Explain database lock timeouts and how to retry the save.
- Release expired .NET channel metadata when fetching another channel during long sessions.

## 1.0.0-rc.78

- Skip redundant database checks and dashboard construction at startup.
- Combine job filtering and sorting during profile loading. Reuse an unchanged, unfiltered name sort when returning to a cached profile.
- Share empty custom-column arrays across jobs when no custom columns are configured.
- Speed up job searches by resolving versions only when needed and checking shared version availability once per filter refresh.

## 1.0.0-rc.77

- Remember moved editor positions within the current display work area. Improve keyboard navigation and button wrapping in Settings.
- Avoid re-filtering the outgoing profile and repeatedly reattaching status handlers during refresh.
- Preserve malformed desktop preferences in a backup on the next save. Attempt every rollback step after a failed settings migration.
- Switch settings storage with automatic copying and backup of replaced files.
- Configure a custom temporary folder, retry delay and per-profile activity limits. Check available space for known-size downloads.
- Choose daily or hourly SQLite backups and retention. Verify database integrity or recover to a new profile file.
- Explain rejected API credentials and rate limits, including server retry timing when available.
- Check or update all profiles in display order, one profile at a time, with each profile’s existing job parallelism.
- Align the dashboard actions with their profile buttons and match their styling.
- Separate the alphabetical Service list from the Forgejo and GitLab Server lists.
- Optionally stage downloads in Windows Temp and verify a local copy before replacing the destination.
- Use desktop.json and GlobalVariables.xml beside Ketarin when present. New settings default to roaming AppData, with existing local preferences preserved.
- Add optional, server-specific Forgejo and GitLab tokens for release checks and asset lists in Global Settings → API.
- Keep previous downloads when saved metadata cannot verify their contents. Legacy files without metadata retain the existing cleanup behavior.
- Reject unsupported workspace roots and document types before writing SQLite profiles.
- Flag duplicate job GUIDs in audit output and avoid recommending ambiguous identifiers.
- Reduce repeated XML searches when validating bulk Find and Replace edits.

## 1.0.0-rc.76

- Keep auditing later jobs when an imported source type contains invalid XML name characters.
- Block stale Find and Replace edits and undo when fields move or become structured. Check replacement sizes against cumulative output, including unchanged text.

## 1.0.0-rc.75

- Retrieve public MEGA file size, filename and available metadata fingerprint before downloading; show determinate progress and verify received size.
- Detect changed MEGA links, sizes and saved metadata fingerprints automatically; fall back to Megatools when metadata is unavailable and avoid size-only unchanged claims.

## 1.0.0-rc.74

- Audit jobs in the current profile sort order, including all jobs hidden by filters.

## 1.0.0-rc.73

- Make Find and Replace preview checkboxes toggle immediately with one click; update bulk checks without refreshing the preview.

## 1.0.0-rc.72

- Report undefined URL variables in saved download URLs and SourceForge fallbacks, even on native-source jobs.
- Preserve the job list viewport after renaming or applying sorted job edits.
- Normalize job name and icon alignment; hand focus back before closing a modeless job editor without restoring the main window afterward.

## 1.0.0-rc.71

- Limit the SourceForge fallback audit exception to the undefined legacy `url` variable; report other undefined fallback variables normally.

## 1.0.0-rc.70

- Add an optional bounded SourceForge mirror speed test to global Connection settings, filling the preferred list with the fastest candidates.
- Exclude optional fallback fields from static audit regardless of their saved XML location; include the audit engine version in the log.
- Share search and caret editing across all editable loaded source pickers.
- Display an unambiguous filename date for date-based SourceForge builds without a semantic version.

## 1.0.0-rc.69

- Generalize changing versions, dates, timestamps, build numbers and hashes consistently in generated regular expressions, including complete URLs.
- Add ordered global SourceForge mirror preferences under Connection; use Automatic as a fallback.
- Download GitHub repository archives by branch or tag name while retaining commit-based update detection and checking downloaded archive commit identity.

## 1.0.0-rc.68

- Add Replace version with * to SourceForge and infer unambiguous versions from filenames without replacing file-based change detection.
- Avoid audit warnings for optional SourceForge fallback URLs until they are needed.

## 1.0.0-rc.67

- Add horizontal scrolling and optional line wrapping to Find and Replace.
- Support job and inherited variables throughout native download source text fields and picker requests, preserving saved templates.

## 1.0.0-rc.66

- Add Copy cURL to the variable Request dialog to transfer request settings between jobs, preserving variable references and omitting literal credential headers.

## 1.0.0-rc.65

- Support POST bodies and custom headers in WebView2 variable requests, using shared browser cookies and raw JSON responses.
- Preserve browser session cookies between requests; prevent cross-origin navigation and unintended POST replay.

## 1.0.0-rc.64

- Replace the variable POST data dialog with Request settings: GET/POST, custom headers, form/JSON/raw bodies, and safe cURL import.
- Include request method, timing, status and redirects in variable HTTP diagnostics; isolate cached responses by headers and scope custom requests to their origin.

## 1.0.0-rc.63

- Recognize ZIP packages incorrectly labelled HTML, including MiXplorer themes, and inspect the GET response when metadata reports HTML.

## 1.0.0-rc.62

- Compare verified remote Last-Modified timestamps instead of stale local file dates after an identical download; log metadata discrepancies.

## 1.0.0-rc.61

- Retry conditional downloads that return HTML without ETag or Last-Modified headers; preserve the existing package if the retry is not valid.

## 1.0.0-rc.60

- Support n/newest and o/oldest in the regex Match box for chronological date comparison, with optional explicit date or Unix timestamp formats.

## 1.0.0-rc.59

- Use h/highest and l/lowest in the regex Match box; remove the separate button.
- Fix SourceForge RSS dates, media metadata, and package filename resolution.
- Stabilize job-list icon and name alignment.

## 1.0.0-rc.58

- Support excluding release assets using ` ;! ` patterns and suggest wildcards for Actions artifact versions.
- Select the highest numeric version among regex matches; generalize compact timestamps and versioned context.
- Update edited job rows in place rather than rebuilding the job list.
- Run setup instructions after the first configured step from the Commands menu.

## 1.0.0-rc.57

- Fix false symbolic- or hard-link errors with newer 7-Zip versions when extracting ordinary TAR files, while retaining real link and unsafe-path protection.

## 1.0.0-rc.56

- Support wildcard GitHub Actions artifact names and release tags.
- Allow job and inherited variables in GitHub release repository URLs and prefer a defined version variable over a native source version.
- Respect explicit TAR-container extraction filters without opening the nested archive.
- Generalize embedded version numbers in generated regexes and preserve job-list scroll position after Apply.
- Add Find and Replace with scoped previews, checked replacements, validation and undo.

## 1.0.0-rc.55

- Prepare the next release candidate for final manual testing. No functional changes since RC54.

## 1.0.0-rc.54

- Detect changes to saved files using their recorded checksum even without an ETag or when a version indicator is unchanged.
- Honor configured checksums and GitHub asset metadata when checking jobs with unchanged version indicators.
- Report script temporary-directory cleanup failures without replacing the command's actual result.
- Expand automated regression coverage and keep the test runner going after locked fixture cleanup failures.

## 1.0.0-rc.53

- Add rollback to a verified retained download without installing it or deleting other versions.
- Preserve historical setup values, restore current download metadata, and allow the next update to return to the configured source.

## 1.0.0-rc.52

- Move custom columns into General and restore separate API and Tools settings categories.
- Improve settings sidebar tab size and selection styling.
- Remember job sort column and direction independently for each profile.
- Fix previous-download cleanup blocked by inactive legacy migration databases and improve cleanup logging.

## 1.0.0-rc.51

- Fix settings page sizing and layout at smaller window sizes.
- Correct profile proxy inheritance and resetting to global.
- Extend imported-script protection to template refreshes and first-time workspace saves.
- Update settings documentation.

## 1.0.0-rc.50

- Reorganize settings into sidebar categories and distinguish global and profile settings.
- Add individual profile overrides for downloads, connection settings, commands and columns.
- Add global script hook permission with per-profile overrides and imported-script protection.

## 1.0.0-rc.49

- Resolve and update each job independently without waiting for a batch-wide preparation pass.
- Reserve download destinations for the entire batch and postpone previous-version cleanup until destinations are known.

## 1.0.0-rc.48

- Show destination preparation progress separately from completed updates in the profile and status bars.

## 1.0.0-rc.47

- Remove the Prioritize as submenu while keeping queue prioritization.
- Show the success icon when an update check completes without downloading to a new target path.

## 1.0.0-rc.46

- Contextual mouse navigation for settings, variables, Find matches, asset dropdowns and operation errors.

## 1.0.0-rc.45

- Block profile mouse and browser-key navigation while another Ketarin window is open.
- Use mouse Back and Forward to switch visible tabs in the current job editor.

## 1.0.0-rc.44

- Run multiple selected setup instructions in list order from the job editor.
- Remove the duplicate job Commands setup entry.
- Convert 7-Zip explicit overwrite commands and quoted AppData output paths; retain instruction metadata.

## 1.0.0-rc.43

- Add Run setup instructions to the job Commands menu.
- Show Bulk edit only when multiple jobs are selected.

## 1.0.0-rc.42

- Align profile row controls and hide empty progress bars.
- Support mouse Back and Forward navigation across profiles.
- Add global and profile settings for automatic integrity checks and overwrite protection.

## 1.0.0-rc.41

- Repair locally modified downloads when saved job ownership and destination match.
- Suppress the script hook audit warning when hooks are enabled for the workspace.

## 1.0.0-rc.40

- Place Specific tag last in the GitHub release selector.
- Keep asset filename editing independent of the dropdown search; do not reopen the popup on edits.
- Compare GitHub repository files against their Git blob hash when available, falling back to HTTP metadata.

## 1.0.0-rc.39

- Place the caret at the clicked position in editable asset filename fields rather than selecting the entire filename.
- Audit version-specific asset filenames on automatically tracked releases and suggest wildcard patterns for review.

## 1.0.0-rc.38

- Preserve download status when installing applications; report setup results separately.
- Open multiple downloaded files, with confirmation when opening more than five.
- Simplify job menu labels and preserve list position when deleting jobs.
- Follow the latest GitHub prerelease or latest release including prereleases.
- Ignore inactive fixed download URLs in workspace audits.
- Return focus to the main window when closing an active job editor.

## 1.0.0-rc.37

- Keep recently used profiles in memory with a configurable limit (default 5), preserving their view and job results. Retain lightweight job results when an idle profile is evicted; never evict active or unsaved sessions.
- Simplify GitHub release drafts: attach only the Windows ZIP and its checksum, use the version changelog, and preserve existing releases.

## 1.0.0-rc.36

- Report the WebView2 download interruption reason and preserve the original failure or cancellation when its native download object has already been disposed. Check the initial download state as well as subsequent changes.
- Improve the optional real-runtime WebView2 test with an isolated, valid ZIP download and keep its test dispatcher alive between browser windows.

## 1.0.0-rc.35

- Prioritize pending jobs as Check for update, Update or Force download during a running batch. Replan changed destinations with the normal conflict and ownership protections, without interrupting active jobs or adding new jobs to the batch.

## 1.0.0-rc.34

- Fix inline C# script compilation when the SDK embeds mapped source files (including GitHub Actions), preserving diagnostic line numbers in the user's script.
- Remember the normal size of individual resizable editors and dialogs by type, including job, settings, dependency, script and setup editors. Respect the existing remember-window preference and fit restored sizes to the current monitor.

## 1.0.0-rc.33

- Use the shared script-editor menu and autocomplete in global and profile command settings, with language-aware snippets, validation/run shortcuts and remembered word wrap per command event and settings scope.
- Keep scrolling while a setup instruction is dragged near the top or bottom of a long list; stop on leaving the edge, dropping or canceling.

## 1.0.0-rc.32

- Prioritize selected pending jobs during active check, update, force-download and chosen-folder download batches. Priority is run-local and preserves parallel limits, exclusive downloads, output conflict validation and dependency-ordered installs.
- Apply the priority order to pending destination planning and downloads, and reorder deferred retries within the retry phase only.

## 1.0.0-rc.31

- Share setup-script context menus and remembered word wrap with before/after-download scripts.
- Expand setup and variable context menus and add keyboard shortcuts for editing, duplication, reordering, toggling and removal. Add undo, redo and select-all to variable-aware text menus.
- Fit owned dialogs within their monitor working area; make dependency lists resize their columns and support keyboard transfers.
- Theme checkboxes, radio buttons, list and dropdown items and respect Windows contrast colours.

## 1.0.0-rc.30

- Sort available and required installation dependencies by Name or Category.
- Animate setup instruction drag reordering when Windows animations are enabled.
- Add a resizable custom setup script editor with remembered word wrap, language selection, validation, execution, snippets and editing commands.
- Theme menu and context menu templates consistently across Windows styles.

## 1.0.0-rc.29

- Show rolling download speed and estimated transfer time remaining in the job progress tooltip, including rate-only reporting for unknown-size downloads and stalled-transfer feedback.
- Report aggregate segmented-download bytes periodically even between percentage changes, and reset speed estimates when retrying from a new stream.

## 1.0.0-rc.28

- Add an enabled-by-default global fetched-page cache option and reuse GET responses across variable previews. Manual Load refreshes the source.
- Save an optional positive regex match number per variable, defaulting to the first match and respecting right-to-left order.

## 1.0.0-rc.27

- Add safe duplicate job metadata reset, bulk editing, retry failed jobs menus, and unused-variable review.
- Add optional setup descriptions, enabled toggles, single-step execution, timestamped installation events and persistent event/diagnostics visibility.
- Suggest variable functions in autocomplete.

## 1.0.0-rc.26

- Add variable-name autocomplete, setup drag-and-drop, installation duration and automatic failure expansion.
- Cancel individual jobs in standard check and download batches, while preserving other jobs.
- Add download information and fresh resolved URL copying, and group before/after download commands under Commands.

## 1.0.0-rc.25

- Group installation activity into one collapsed row per job, with nested setup steps and their output. Display job results on the parent row.

## 1.0.0-rc.24

- Keep installation dialogs concise with expandable per-step output, readable failure summaries, and right-click Expand all / Collapse all. Preserve the full profile and CLI logs.

## 1.0.0-rc.23

- On matching version tags, automatically build, test and prepare a draft GitHub Release with the binary, source and checksum manifest. Keep normal branch and pull request builds read-only and require manual publication.
- Pin SDK selection to the .NET 10 feature bands and validate the tag, bundle filenames and checksums before creating a draft.

## 1.0.0-rc.22

- Upgrade Newtonsoft.Json to 13.0.4 and Microsoft.Web.WebView2 SDK to 1.0.4370.26 while retaining .NET 10 LTS.
- Review and retain the unaltered license and notice texts; update the release inventory checks to require the new versions.
- Retain the online advisory gate. Local package signatures were checked with certificate revocation availability warnings.

## 1.0.0-rc.21

- Prepare matching versioned binary and source release archives with a SHA-256 manifest; reject stale builds and existing release directories.
- Update the GitHub Actions workflow to current action major versions, disable persisted checkout credentials, run desktop regression tests, and upload the complete release bundle without publishing it.
- Document the stable-release checklist and remaining online/runtime validation.

## 1.0.0-rc.20

- Bound buffered HTTP page and manifest responses to 32 MiB without limiting streamed package downloads.
- Remove query strings from automatically inferred cross-origin Referer values and omit inferred HTTPS-to-HTTP Referer values. Preserve explicit Referer configuration.
- Disable WebView2 site permission grants, password autosave, form autofill and external application launches. Keep the shared browser session and standard page rendering.
- Make online direct/transitive NuGet advisory checks a release CI restore gate for high/critical vulnerabilities and unavailable advisory data. Existing dependency versions remain pinned until updates can be downloaded, reviewed and tested.

## 1.0.0-rc.19

- Extract workspace change tracking and concurrent job draft merging into UI-independent Core components; retain the desktop checkpoint and save policies.
- Associate an XML profile's on-disk fingerprint with its loaded document so opening or canceling another profile cannot replace the active document's fingerprint. SQLite transaction and snapshot protections remain unchanged.
- Add isolated coverage for checkpoint tracking, merge conflicts and XML snapshot ownership.

## 1.0.0-rc.18

- Share one-shot job variable and URL resolution, numeric version checks, and install dependency download checks between the desktop and CLI while retaining their existing messages and rules.
- Reuse the setup path link/junction guard for both archive extraction and file operations, and consolidate normal job editor initialization.

## 1.0.0-rc.17

- Organize the main window, job editor, direct-download engine and variable resolver into responsibility-focused partial source files. Existing method bodies, public entry points, XAML event handlers and persistence semantics are preserved.
- Document source ownership and the profile, download and persistence boundaries for contributors.

## 1.0.0-rc.16

- Open and switch between running profiles in the same window, using their existing workspace sessions and live progress, logs and cancellation controls.
- Load other profiles on demand, release idle sessions, and retain sessions with running operations, open editors or unsaved changes. Preserve transactional SQLite saves and stale-snapshot protection.
- Add concurrent profile navigation and conflicting-save regression tests.

## 1.0.0-rc.15

- Document the exact redistributed SDK and library licenses, and distinguish the separately installed WebView2 runtime and external tools.
- Include the security policy in the distribution, and add release checks for dependency notices, runtime assets, clean source exports and consistent versions.

## 1.0.0-rc.14

- Detect legacy versus rewrite databases when adding or dropping profiles. Offer migration to a separate database, preserve the original, and do not register unrelated or unreadable database files.
- Use exclusive destination creation for CLI migration and conversion.
- Extend profile import tests to cover automatic format detection and canceled migration, and test a fresh extracted ZIP with optional desktop relaunch.

## 1.0.0-rc.13

- Keep background profile activity histories outside the worker's WPF log control. Append only the new run's entries, retaining the complete session log and latest error list.
- Add repeated multi-profile scheduler, cancellation, actual timer, preserved-log and managed-memory soak tests.

## 1.0.0-rc.12

- Reject unsafe ZIP members before extracting, including excluded entries; do not fall back to another extractor when ZIP validation fails. Reject Windows device filenames and preflight destination links before copying.
- Redact userinfo, fragments and common signed or credential-bearing query parameters in variable, HTTP and browser diagnostics.
- Do not forward proxy authorization, overridden Host headers or cross-origin referrers during redirects.
- Validate received size against known HTTP content length before replacing an existing package. Inspect dangling reparse points in structured file operations.

## 1.0.0-rc.11

- Skip full-profile XML serialization at unchanged operation checkpoints while preserving immediate and cancellation-time autosave. Avoid redundant writes of unchanged source versions and structured variable caches.
- Avoid materializing an entire job list for the selection count and a redundant full SQLite payload for daily-backup schema validation.
- Disable undo history in read-only activity and setup logs without truncating logs.
- Add a 3,000-job checkpoint allocation and persistence regression test.

## 1.0.0-rc.10

- Improve resizing and high-DPI layouts: reflow variable fields and WebView2 options, preserve preview space, wrap Find and settings command controls, and allow smaller main/profile windows.
- Keep setup form buttons accessible with scrollable forms and monitor-aware height limits; let conversion previews resize with the dialog.
- Match proxy password styling to other input fields and disable C# validation for non-C# job commands.
- Add responsive layout and theme regression tests at 125%, 150%, 200% simulated display scaling and compact window sizes.

## 1.0.0-rc.9

- Fix selected ComboBox labels for script languages and retained download versions by respecting the item's display template selector.

## 1.0.0-rc.8

- Use the same compact, rounded progress display with centered labels across job rows, the profile dashboard, setup dialogs and plugin downloads. Show byte counts for both plugin downloads and animate operations with unknown progress.

## 1.0.0-rc.7

- Add an optional global PowerShell 7 runtime setting for PowerShell scripts and setup commands, shared by desktop and CLI. Windows PowerShell 5.1 remains the default.

## 1.0.0-rc.6

- Add Create shortcut setup instructions for Start menu, user desktop and public desktop, with variables, arguments, working directory and custom icons.

## 1.0.0-rc.5

- Adopt the supplied terminal-style CLI icon and use the containing application icon for command-line tray notifications.

## 1.0.0-rc.4

- Adopt the supplied two-leaf green application icon (all seven sizes), retaining the Ketarin name.

## 1.0.0-rc.3

- Add offline silent-argument detection to Start process setup instructions, with confirmation before changing arguments.

## 1.0.0-rc.2 - performance and reliability audit

- Avoid constructing HTTP clients for cached-only display expansions.
- Reuse parsed job search terms and avoid temporary arrays for filtered job counts.
- Bound the shell file-icon cache and retain recently accessed icons.
- Reuse progress-bar geometry and formatted labels between animation frames.
- Avoid formatting detailed connection timing messages when detailed logging is disabled.

## 1.0.0-rc.1 — first public release candidate

- Modern .NET 10/WPF application with light, dark and black themes, profile dashboard, grouping, custom columns, keyboard shortcuts, and legacy job import.
- Concurrent downloads, segmented transfers, HTTP metadata and checksum checks, mirror fallback, FTP/FTPS and SSH transfer support, and detailed network timing.
- Native GitHub release, artifact, repository file and archive sources, SourceForge, GitLab, Forgejo and .NET releases.
- WebView2 page rendering and downloads, JSONPath and CSS-selector extraction, automatic regex suggestions.
- Shared, profile and category variables, version-history built-ins, retention and version-aware installs.
- Scheduling, bandwidth limitation, job health, installation dependencies and ordered installation lists.
- Structured archive, file, registry, service and task setup instructions; Batch, PowerShell, C# and Python commands.
- Optional 7-Zip and Megatools, conservative source and setup conversion, legacy CLI compatibility.
- Public-source packaging, original icon, credits, documentation and automated Windows build/test workflow.
- Fixed disabled single-job silent update behavior.

Known limitations: FileHippo and the legacy online job catalog are not supported. Browser verification may require user interaction. Compatibility with arbitrary legacy scripts and sites is not guaranteed.
