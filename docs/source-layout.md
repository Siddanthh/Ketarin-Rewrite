# Source layout

The rewrite has three production projects. Desktop and CLI both reference Core; Core does not reference either frontend.

| Project | Responsibility |
| --- | --- |
| Ketarin.Core | Job definitions, variables, download planning and transfers, checksums, version retention, SQLite/XML persistence, setup execution and shared scripting support. |
| Ketarin.Desktop | WPF application, profile dashboard, job list and editor, configuration, scheduling, and WebView2 integration. |
| Ketarin.Cli | Command parsing, exit codes, console reporting and invoking the shared Core operations. |

## Desktop

The XAML files define the interface. Code-behind is organized by responsibility; related files are partial declarations of the same class, not separate windows or independent services.

- **MainWindow.xaml.cs**: construction, common window state, appearance and closing.
- **MainWindow.Workspace.cs**, **WorkspaceSettings.cs**: profile creation, loading, saving, checkpoints, import/export of settings and shared/profile variables.
- **MainWindow.ProfileSessions.cs**, **Dashboard.cs**, **Scheduler.cs**: active profile sessions, foreground navigation, background runs and scheduling.
- **MainWindow.JobViewState.cs**, **JobList.cs**, **CustomColumns.cs**: rows, filtering, sorting, selection and columns.
- **MainWindow.JobEditing.cs**, **JobImportExport.cs**: job lifecycle, draft merging, deletion, templates and clipboard/file import/export.
- **MainWindow.Checking.cs**, **Downloads.cs**, **Installation.cs**, **Operations.cs**: update checks, download and setup coordination, cancellation and operation lifecycle.
- **MainWindow.Activity.cs**: log and error display.
- **JobEditor.xaml.cs**: editor construction, field loading/saving and apply/cancel lifecycle.
- **JobEditor.VariableEditing.cs**, **VariablePreview.cs**: variable manipulation, scopes, insertion and preview.
- **JobEditor.Targets.cs**, **DownloadSources.cs**, **GitHubArtifacts.cs**, **AssetSearch.cs**: source and destination controls.
- **JobEditor.Setup.cs**, **Scripts.cs**, **Dependencies.cs**, **Registry.cs**, **Shortcut.cs**, **SilentArguments.cs**: setup and script editing.

Other partial files specialize in settings, install lists, tray behavior, plugins, window placement and conversions.

## Core

- **JobVariables.cs**: variable resolution, state, built-in value expansion.
- **JobVariables.Http.cs**, **Sources.cs**, **Functions.cs**, **Extraction.cs**: HTTP/preview requests, source resolution, modifiers, and regex/start-end extraction.
- **StructuredExtraction.cs**: CSS selectors and JSONPath.
- **BatchDownload.cs**, **DirectDownload.cs**: batch scheduling and individual download orchestration.
- **DirectDownload.State.cs**, **Retention.cs**, **Transfer.cs**: saved state and metadata, revision/ownership handling, and stream copying and hashing.
- **FileTransferHandler.cs**, **SegmentedDownload.cs**, **StaggeredConnect.cs**: protocol handling, parallel range transfers and address selection.
- **BackupFile.cs**, **JobDatabase.cs**: file format and durable persistence.
- **WorkspaceChangeTracker.cs**: revision and exact-snapshot comparison during an operation, independent of WPF. The desktop owns dirty-state, checkpoint and persistence policy.
- **JobDraftMerge.cs**: pure three-way merge of a job's original definition, live state and editor draft. Draft changes win for edited fields; untouched fields keep the live value.
- **XmlProfileSnapshot.cs**: fingerprint attached to the loaded XML document, rather than the window. The desktop checks it before replacing an existing profile; this check is not a cross-process filesystem lock.
- **SetupPlan.cs**, **SetupActions.cs**, **ScriptHook.cs** and the specialized setup and script files: installation planning and execution. **SetupPathSafety.cs** provides the common link/junction check for archive and file operations.
- **FileUpdateCheck.cs** and **JobVariables.cs** provide shared one-shot version comparison and resolution operations for the desktop and CLI; callers that need multiple values still reuse their own resolver.

## Important boundaries

- The same loaded profile document is used for UI and active background operations. Do not load a second writable copy just to display a running profile. Do not discard a session with pending changes.
- The SQLite writer uses a transaction and loaded-snapshot comparison. Retain these protections when changing autosaving or checkpoints.
- A transfer's temporary output, validation, replacement and retention are deliberately ordered. Do not move file deletion or ownership validation ahead of a successful replacement.
- Keep WPF-only dependencies in Desktop. Keep the common download and setup behavior in Core so the CLI can use it without UI dependencies.
- When extracting code from a partial class, preserve entry points and binding/event names; add regression coverage if behavior changes. Partial files improve discoverability but do not by themselves reduce coupling between methods. Extract independent services only where their state and ownership boundaries are clear.

Run the [build and test guide](build.md) for changes affecting these modules.
