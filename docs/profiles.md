# Profiles, interface and scoped variables
The dashboard lists workspaces. Multiple profiles can run updates independently. Global settings apply by default. In Preferences > Profile settings (Ctrl+T), clear Use global next to a setting to override it just for that profile. Restore Use global to follow later global changes. Commands, snippets, custom columns and proxy settings have their own inheritance controls. Each workspace has its own jobs and operation log.

Preferences > Shared global variables defines common values. Preferences > Profile variables has a scope selector for the whole profile or a category. Job editor > Variables adds a local definition. For ordinary names, job takes precedence over category, profile, then shared/default values. Legacy override data can affect the final fallback. Category matching ignores case; variable names are case-sensitive.

View > Theme offers Light, Dark and Black. Click headers to sort; each profile remembers its own sort column and direction. Show groups groups by category. Custom columns can refresh without fetching new content. Size is the saved file's size, while Progress indicates active retrieval/download or known pending size.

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

Profiles load on demand. Return to Profiles and open another profile at any time, including during a check or download. The job list, log, progress and cancel button use the same live session as its background operation, not another writable copy of the database. Preferences > General > Maximum profiles in memory defaults to 5, and counts the main loaded workspace plus cached background profiles. Least-recently-used idle background profiles are released if the limit is exceeded; 0 disables idle background caching. Visible or running profiles, pending changes and open job editors are protected and may temporarily exceed the limit. Cached profiles keep their view and results; an evicted profile retains its last job results in memory until Ketarin exits. SQLite saves use the existing transactions and reject stale snapshots; a failed save keeps the pending session available. Background XML profile runs save their changes only when the original file has not changed since loading.

Mouse Back and Forward (XButton1/XButton2 or Browser Back/Forward) navigate profile history. The Profiles button returns to the previous dashboard when possible so Forward can reopen the same profile. Navigation does not cancel background runs. Profile mouse navigation is suspended while another Ketarin window is open. In a job editor, mouse Back/Forward switch to the previous/next visible tab in the current job without saving or discarding edits.


Mouse Back/Forward also switch Settings tabs. In Variables, use the list (or maximized variable editor body) to move between variables; use Find or the preview while a query is present to move between matches. Open asset dropdowns highlight candidates without changing the saved pattern until Enter or a click. The operation errors window moves through error rows. All list/tab navigation stops at the ends; Find wraps.

