# Changelog

## 1.0.0

- First stable release of Ketarin Rewrite.
- Reorganize global and profile settings, restore Tools and API categories, and remember sort order per profile.
- Update jobs independently with continuous progress, correct success icons, and safer destination conflict handling.
- Add rollback to verified retained downloads and improve previous-file cleanup.
- Improve local file integrity checks, including recorded SHA-256 checksums, unchanged version indicators, and GitHub asset metadata.
- Improve script hook permissions, imported-script protection, and error reporting.
- Expand regression coverage for downloads, rollback, settings, and desktop behavior.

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









