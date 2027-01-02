# Update checks, integrity and retention
Ketarin compares available source and local metadata: size, last-modified, ETag, source identity or checksum. An available matching source digest can avoid a transfer. Unknown metadata is not proof a file is current.

**Use ETags for update detection** is checked by default in each job’s Advanced settings. Clear it for mirrors that change ETags for identical downloads. Check and Update can then use size and modification date, which can miss same-size replacements with unchanged dates. Configure a publisher checksum when available. Segmented transfers still use strong ETags to keep ranges consistent.

For direct HTTP downloads, Ketarin remembers up to eight verified combinations of source URL and final server for the current file. Configured mirrors are tried in order on network failures. A redirecting service chooses its own destination. When a different mirror has no verified history, Check can report unknown even if the size matches. Update can download the file once to compare SHA-256 and learn that mirror. A changed file starts a new history.

Advanced settings:
- Change indicator variable tracks an explicit changing value. It cannot alone detect a changed binary with the same version.
- Checksum type and variable specifies an expected hash.
- Verify using checksum URL is an opt-in comparison against a publisher checksum document. Hashing large files takes time.
- Delete the previous download removes the recorded prior package after successful replacement, subject to protection for retained/shared paths. Failed downloads should preserve previous packages.

**Settings → Downloads → Use fast integrity checks for unchanged files** is off by default. After full verification, Check can reuse the saved SHA-256 when the file size and timestamps match. Edits preserving both can go undetected. Explicit checksum checks still read the file.

## Interrupted downloads

After a network interruption or cancellation, run **Update** again, even after restarting Ketarin. Eligible single-stream HTTP(S) downloads need a known size of at least 1 MiB, a strong ETag, advertised byte ranges and no HTTP content encoding. **Force download** starts fresh. Segments retry separately. Browser, MEGA and FTP transfers use other paths.

Keep the `.partial` file in the configured temporary location (the destination folder by default). Ketarin authenticates it for the same job and destination using `%LOCALAPPDATA%\Ketarin\resume-v1.key`, even in portable mode. Recovery after abrupt power loss is not guaranteed.

Ketarin appends only if the requested and final URLs, ETag and size match the checkpoint and the server returns the exact remaining range. Otherwise it tries a full download. If that replacement fails, the authenticated checkpoint remains available. Ketarin leaves unrecognized partials alone.

## Version retention

Version retention can keep all versions, keep last N, or use existing deletion/revision settings. Right-click **Versions...** to inspect retained files or protect them. Install prompts allow selecting a saved version where several exist; historical setup uses recorded variable snapshots where available. Missing files cannot be installed.

Choose **Rollback...** from a single job’s right-click menu, select a retained version, and confirm. Ketarin verifies its recorded SHA-256 and makes it the current download without moving or deleting another package, changing the configured download source, or executing setup instructions. Install is optional and uses the retained version’s saved setup values. Check reports that a rollback is active; the next successful Update fetches the configured source again and clears rollback. Scheduled updates also resume the configured source; normal retention rules apply after an update. Missing, changed or unverified retained files cannot be selected for rollback.

The Size column shows the saved file size; the progress cell shows transfer/pending size when available. An unknown total uses indeterminate progress rather than a fabricated percentage. Hover the progress cell during a download to see its rolling speed and estimated transfer time remaining. Unknown sizes omit a numeric ETA; stalled downloads show zero speed after a short sampling window. The estimate excludes verification and installation.

Ordinary Update and Force download batches resolve each job's destination and immediately check or download it within the configured parallel-job limit. The first job to reserve an output (including its metadata path) keeps that reservation until the batch ends; later jobs targeting it fail rather than overwrite it. Previous-file and retained-version cleanup runs after the batch has resolved its destinations, and is skipped if the batch is canceled. Chosen-folder downloads and dependency-ordered update-and-install batches retain upfront destination conflict checks.

While a profile is checking or updating, select other enabled jobs and right-click **Check for update**, **Update** or **Force download**. Each new selection joins the end of the queue with its chosen action. Jobs already in the run are skipped. The profile’s parallel limit still applies. Installation, chosen-folder downloads and the final retry phase do not accept additions.

During an active check or download batch, right-click selected pending jobs and choose **Prioritize**. The selection moves ahead of other waiting jobs in displayed sort order without stopping active work. The most recently promoted selection takes precedence.

Prioritizing retains each job's current operation. It does not add jobs to the batch, interrupt active work, change saved order, or reorder dependency-controlled installs. Exclusive downloads still run alone, and deferred retries still wait until normal jobs complete.

In Settings > General, **Verify integrity of downloaded files** defaults to on and controls automatic comparisons against saved local hashes. Turning it off can miss same-size changes, but does not disable configured or source-provided checksum validation, retention protection or hashing newly downloaded packages. **Prevent overwriting unrecognized files** also defaults to on. Turning it off allows replacing an unrecognized existing output at the configured destination; known files belonging to other jobs, reparse points and destination conflicts remain protected. Both are available globally or as profile overrides.

## Updating Ketarin itself

Use **Help → Check for Updates…** or **Global settings → Updates → Check now**. When an update is available in Settings, choose **Save settings and review update…** to apply your changes and open the release notes. Choose **Install update…** to download and verify both packages. You can also open the update from the status bar. The selected channel controls eligibility. Preparation is cancellable and installation requires confirmation. Finish active jobs and close other instances first. Keep a backup of portable data.

The updater supports official Windows x64 releases after RC88 with matching application inventories. Both official ZIPs and their SHA256SUMS.txt files must still be available. The installed Ketarin.package and every listed file must match the verified original. A downloaded ZIP cannot substitute for a missing installed manifest. The updater uses the system proxy or an unauthenticated custom proxy. Limits are 64 KiB per checksum manifest, 256 MiB per ZIP and 512 MiB expanded per package. Allow additional space for staging and backups.

Use **View release** for RC88 or older, unknown builds, different inventories, modified files, authenticated custom proxies or insufficient permissions. Verify the official ZIP and extract to a fresh directory. SHA-256 detects corruption but cannot authenticate a compromised release source.

The helper waits for the original process to exit and backs up changed application files before replacement. It attempts rollback if startup fails. If interrupted, keep the pending marker and temporary backups. Retrying with the same pair of releases can offer recovery when the journal, identities and old or new file hashes still match. If Ketarin cannot launch or recovery cannot verify the files, use a fresh manual installation and preserve the old directory for data recovery.
