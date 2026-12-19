# Migration and user data

1. Back up your legacy Ketarin database, XML exports, and important downloaded files. Keep your original installation.
2. Extract the rewrite to a writable directory. Start Ketarin.Desktop.exe without replacing your legacy installation.
3. On the profiles page, choose **File > Add profiles**, then select a legacy database or XML backup. Existing rewrite databases are registered directly; legacy databases and XML backups prompt for a new database filename. The original files are not modified. Use **File > Migrate legacy database** to migrate one profile and apply its supported legacy desktop layout settings immediately.
4. Review job paths, variables, proxy/API credentials, setup commands, custom columns, and global/profile settings. If you use a legacy database for global variables, use the import option on the profiles page. A profile's own settings remain separate from shared global variables.
5. Check a few jobs before running a full update or install. Updates may replace or remove an older recorded download according to the job's settings. Preview conversion proposals before applying them.

Keep backups when changing versions; copying the executable does not migrate every local setting automatically.

## State and privacy

- The application uses a 'Database' directory next to the executable when writable, with a per-user fallback. Profiles may also be located in other folders.
- Per-user desktop preferences: '%LOCALAPPDATA%\Ketarin\desktop.json'.
- Shared global variables: '%APPDATA%\Ketarin.Rewrite\GlobalVariables.xml'.
- Browser cookies and session data: 'WebView2' next to the executable.
- Optional portable tools: 'Tools' next to the executable.
- Profiles, preferences, logs and exports can contain private URLs, credentials, paths or executable scripts. Do not commit them to a public repository. Credentials protected by Windows may not be portable to another installation or account; configure them again as needed.
- Scheduling runs while Ketarin is open (including minimized to tray); it is disabled by default.

The clean source archive does not contain user data, dependencies' binaries, profiles, logs, or browser state.
