# Update checks, integrity and retention
Ketarin compares available source and local metadata: size, last-modified, ETag, source identity or checksum. An available matching source digest can avoid a transfer. Unknown metadata is not proof a file is current.

Advanced settings:
- Change indicator variable tracks an explicit changing value. It cannot alone detect a changed binary with the same version.
- Checksum type and variable specifies an expected hash.
- Verify using checksum URL is an opt-in comparison against a publisher checksum document. Hashing large files takes time.
- Delete the previous download removes the recorded prior package after successful replacement, subject to protection for retained/shared paths. Failed downloads should preserve previous packages.

Version retention can keep all versions, keep last N, or use existing deletion/revision settings. Right-click **Versions...** to inspect retained files or protect them. Install prompts allow selecting a saved version where several exist; historical setup uses recorded variable snapshots where available. Missing files cannot be installed.

Choose **Rollback...** from a single job’s right-click menu, select a retained version, and confirm. Ketarin verifies its recorded SHA-256 and makes it the current download without moving or deleting another package, changing the configured download source, or executing setup instructions. Install is optional and uses the retained version’s saved setup values. Check reports that a rollback is active; the next successful Update fetches the configured source again and clears rollback. Scheduled updates also resume the configured source; normal retention rules apply after an update. Missing, changed or unverified retained files cannot be selected for rollback.

The Size column shows the saved file size; the progress cell shows transfer/pending size when available. An unknown total uses indeterminate progress rather than a fabricated percentage. Hover the progress cell during a download to see its rolling speed and estimated transfer time remaining. Unknown sizes omit a numeric ETA; stalled downloads show zero speed after a short sampling window. The estimate excludes verification and installation.

Ordinary Update and Force download batches resolve each job's destination and immediately check or download it within the configured parallel-job limit. The first job to reserve an output (including its metadata path) keeps that reservation until the batch ends; later jobs targeting it fail rather than overwrite it. Previous-file and retained-version cleanup runs after the batch has resolved its destinations, and is skipped if the batch is canceled. Chosen-folder downloads and dependency-ordered update-and-install batches retain upfront destination conflict checks.

During an active check or download batch, right-click selected pending jobs and choose **Prioritize**. The selection moves ahead of other waiting jobs in displayed sort order without stopping active work. The most recently promoted selection takes precedence.

Prioritizing retains each job's current operation. It does not add jobs to the batch, interrupt active work, change saved order, or reorder dependency-controlled installs. Exclusive downloads still run alone, and deferred retries still wait until normal jobs complete.

In Settings > General, **Verify integrity of downloaded files** defaults to on and controls automatic comparisons against saved local hashes. Turning it off can miss same-size changes, but does not disable configured or source-provided checksum validation, retention protection or hashing newly downloaded packages. **Prevent overwriting unrecognized files** also defaults to on. Turning it off allows replacing an unrecognized existing output at the configured destination; known files belonging to other jobs, reparse points and destination conflicts remain protected. Both are available globally or as profile overrides.
