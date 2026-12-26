# Commands and scripting
Job editor > Commands contains before/after-download commands. Preferences provides workspace-level hooks and reusable snippets. Enable Run script hooks under Global settings > Commands only for trusted profiles. In Profile settings > Commands, clear Use global script hook permission to explicitly allow or block hooks for that profile. Newly imported commands are blocked until reviewed; Setup > Custom command is an explicit setup step.

| Label | Runtime |
|---|---|
| Batch Script | Windows cmd.exe |
| PowerShell Script | Windows PowerShell 5.1 (default), or installed PowerShell 7 |
| C# Script | .NET SDK for compilation |
| Python Script | Python 3 on PATH or the Python launcher |

To use PowerShell 7, enable **Use PowerShell 7 instead of Windows PowerShell 5.1** in Preferences > Global settings > Commands. The setting applies to PowerShell script hooks, custom setup commands and the CLI, without changing the saved script type. Ketarin locates an installed pwsh.exe in the standard installation directory or PATH; it does not bundle PowerShell or silently fall back to 5.1. Older scripts that depend on Windows PowerShell-specific modules or .NET Framework APIs may need changes. Internal Windows scheduled-task setup actions continue using Windows PowerShell.

Paths such as {file} should be quoted appropriately. Nonzero exits may fail the operation. Validate C# checks code; Run executes it and is not a preview.

Python is an external interpreter, not the live C#/PowerShell object API. It receives expanded script text and KETARIN_FILE, KETARIN_JOB_NAME, KETARIN_URL and KETARIN_ERROR where applicable. Windows Store-only aliases are skipped.

Example Python custom setup step (use only with a disposable package):

    from pathlib import Path
    import os
    p = Path(os.environ["KETARIN_FILE"])
    p.with_name("test-copy.bin").write_bytes(p.read_bytes())

Inspect the log for output. Do not execute imported scripts you do not trust. The [original scripting documentation](https://github.com/canneverbe/Ketarin/wiki) is useful background; arbitrary legacy object API compatibility is not guaranteed.

The before-download, after-download, custom setup and global/profile settings command editors share the right-click menu for variables, languages, snippets, editing, word wrap, C# validation (Ctrl+B) and confirmed execution (Ctrl+R). Each editor remembers its own word-wrap choice; in settings this is independent for each command event and for global versus profile commands. Settings snippets and script changes are staged until Settings is applied; word wrap is a UI preference saved immediately. Ctrl+Tab or Ctrl+Shift+Tab leaves the script field for the next or previous focusable control, while Tab inserts indentation.
