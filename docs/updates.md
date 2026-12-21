# Update checks, integrity and retention
Ketarin compares available source and local metadata: size, last-modified, ETag, source identity or checksum. An available matching source digest can avoid a transfer. Unknown metadata is not proof a file is current.

Advanced settings:
- Change indicator variable tracks an explicit changing value. It cannot alone detect a changed binary with the same version.
- Checksum type and variable specifies an expected hash.
- Verify using checksum URL is an opt-in comparison against a publisher checksum document. Hashing large files takes time.
- Delete the previous download removes the recorded prior package after successful replacement, subject to protection for retained/shared paths. Failed downloads should preserve previous packages.

Version retention can keep all versions, keep last N, or use existing deletion/revision settings. Right-click Manage downloaded versions to inspect retained files or protect them. Install prompts allow selecting a saved version where several exist; historical setup uses recorded variable snapshots where available. Missing files cannot be installed.

The Size column shows the saved file size; the progress cell shows transfer/pending size when available. An unknown total uses indeterminate progress rather than a fabricated percentage. Hover the progress cell during a download to see its rolling speed and estimated transfer time remaining. Unknown sizes omit a numeric ETA; stalled downloads show zero speed after a short sampling window. The estimate excludes verification and installation.

During an active check or download batch, right-click selected pending jobs and choose **Prioritize selected jobs**. The selection moves ahead of other waiting jobs in displayed sort order without stopping active work. The most recently promoted selection takes precedence.

For an active Check, Update or Force download batch, **Prioritize as** also lets you select a different operation for those pending jobs. When the operation changes, active work finishes before changed destinations are planned together and checked for conflicts. An ordinary priority change retains each job's selected operation. Neither option adds jobs to the batch, interrupts an active job, changes the saved order, or reorders dependency-controlled installs. Changing operations is unavailable for chosen-folder downloads. Exclusive downloads still run alone, and deferred retries still wait until normal jobs complete.

In Settings > General, **Verify integrity of downloaded files** defaults to on and controls automatic comparisons against saved local hashes. Turning it off can miss same-size changes, but does not disable configured or source-provided checksum validation, retention protection or hashing newly downloaded packages. **Prevent overwriting unrecognized files** also defaults to on. Turning it off allows replacing an unrecognized existing output at the configured destination; known files belonging to other jobs, reparse points and destination conflicts remain protected. Both are available globally or as profile overrides.
