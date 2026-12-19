# Profiles, interface and scoped variables
The dashboard lists workspaces. Multiple profiles can run updates independently. Global settings apply by default; Preferences > Profile settings (Ctrl+T) can enable customization. Each workspace has its own jobs and operation log.

Preferences > Shared global variables defines common values. Preferences > Profile variables has a scope selector for the whole profile or a category. Job editor > Variables adds a local definition. For ordinary names, job takes precedence over category, profile, then shared/default values. Legacy override data can affect the final fallback. Category matching ignores case; variable names are case-sensitive.

View > Theme offers Light, Dark and Black. Click headers to sort; Show groups groups by category. Custom columns can refresh without fetching new content. Size is the saved file's size, while Progress indicates active retrieval/download or known pending size.

| Shortcut | Action |
|---|---|
| Ctrl+N | New app |
| Ctrl+F / Ctrl+L | Find / log |
| Ctrl+U / Ctrl+Shift+U | Update / check selection |
| Ctrl+F5 | Force download |
| Delete | Remove |
| F2 / F9 | Rename file / properties |
| Ctrl+C / Ctrl+V | Copy/paste job XML |
| Ctrl+A / Ctrl+I | Select visible / invert selection |
| F1 | Documentation |

## Switching between active profiles

Profiles load on demand. Return to Profiles and open another profile at any time, including during a check or download. The job list, log, progress and cancel button use the same live session as its background operation, not another writable copy of the database. Idle background sessions are released when they have no pending changes or open job editors. A visible session stays open after its run finishes. SQLite saves use the existing transactions and reject stale snapshots; a failed save keeps the pending session available. Background XML profile runs save their changes only when the original file has not changed since loading.
