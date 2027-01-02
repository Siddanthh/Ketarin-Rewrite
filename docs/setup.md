# Setup instructions and dependencies
Job editor > Setup > Add instruction. Configure fields and use the arrows to change execution order. Instructions run with the current Windows user's permissions.

| Instruction | Purpose |
|---|---|
| Start process | Run installer/executable with arguments |
| Create shortcut | Create a Windows shortcut in the Start menu, user desktop or public desktop |
| Copy file | Copy chosen source to destination |
| Extract archive | Select files, flatten, overwrite, delete-after |
| Delete files or folders | Delete specified paths/matches |
| Move files or folders | Move specified paths/matches |
| Scheduled task | Manage selected Windows tasks |
| Windows service | Manage selected services |
| Registry | Import registry files or configure values |
| Close process | Close identified processes |
| Custom command | Batch, PowerShell, C# or Python |

**Windows service and Scheduled task**

Exact names are the default. Select **Use wildcards** for case-insensitive matching with `*` (zero or more characters) and `?` (one character). Include at least one letter or digit. Use service names, for example `VendorUpdater*`. A task pattern such as `Update?` matches names in any folder. Use `\Vendor\Update?` to restrict it to that folder, or `\Update?` for root tasks. Wildcards stay within one path segment.

**Preview matches** reads local names without changing anything. Use literal patterns for preview. Setup expands job variables and checks again at execution so it can find newly installed items. It logs the matched names and stops on no match or the first failure. Earlier changes remain in effect. Administrator permissions may be required.

**Stop and disable** stops each match before disabling it. Tasks also support **Enable and start**. For services choose **Manual and start**, **Automatic and start**, or **Automatic (delayed) and start**. These set the startup type and start the service immediately.

**Start process:** Put the program path in File name and its arguments in Parameters. A pair of surrounding double quotes on the program path is optional. Use explicit relative paths such as `.\tools\setup.exe` to launch a program under the selected package folder. Bare executable names continue to use normal system lookup. The child starts in the selected package folder. Quote parameter values containing spaces, for example "{file}".

**Create shortcut:** Enter a name (defaults to `{appname}`), target file or folder (defaults to `{file}`), optional arguments, working directory, and custom icon path/index. Select any combination of Start menu (current user), user desktop and public desktop. Leave working directory blank to use the target's folder. By default existing same-named shortcuts are replaced; uncheck overwrite to keep them. The target must exist at execution time, so place the instruction after installation or extraction. Public desktop may require administrator permissions. Windows known folders are used, including redirected desktops.

**Detect silent arguments:** In Start process, choose Detect silent arguments to inspect the saved installer or a selected sample without running it. Recognizes common MSI, Inno Setup, NSIS and WiX Burn formats; the suggestion is applied only after confirmation. Existing arguments are preserved if you decline or detection fails. Detection uses local file signatures, not the vendor's complete installer configuration, so verify the suggested options before installation. If no type is recognized, use Insert silent argument or vendor documentation.

ZIP is recognized by file content, including renamed archives. Other formats use compatible 7-Zip. Use {file} for the downloaded archive, configure include/exclude filters, and choose a destination. Filters accept case-insensitive filename or relative-path patterns separated by semicolons or newlines (for example, `avcodec-*.dll;avutil-*.dll;ffmpeg.exe`). Overwrite replaces identical destination filenames, not obsolete versioned names. Flattening fails on duplicate output names. Delete-after respects retention. Test destructive instructions in a disposable folder.

For a compressed TAR such as .tar.xz or .tar.gz, an explicit include pattern ending in .tar (for example, `package.tar` or `*.tar`) keeps the decompressed TAR container instead of unpacking it. Ordinary extraction still rejects symbolic links and hard links in archive contents.

Setup > Installation dependencies > Configure shows available/required jobs by Name and Category. Click either column header to sort that list; click again to reverse the order. Installation order defaults to 0; lower values are preferred subject to prerequisite order. At the start of a batch, confirm which prerequisites are already installed or include them in the installation. Included prerequisites need available files; failure blocks dependent jobs and cycles are rejected. Confirmation applies to the operation, not a permanent installed-state record.

Install selection uses saved files; Update and install selection downloads first. Tools > Choose applications to install allows installation lists. Review all operations before confirming.

Installation progress shows one compact summary per job. Expand a job to see its setup steps, then expand a step to inspect resolved paths, commands and output. Right-click the log for Expand all or Collapse all. The profile log still records the complete output.


Drag a setup instruction onto another row to reorder it, or use the arrow buttons. Hold the dragged instruction near the top or bottom of the list to automatically scroll through longer lists; scrolling speeds up closer to the edge. Neighboring rows animate during dragging when Windows animations are enabled; canceling a drag stops scrolling and leaves the order unchanged. Installation results include the time spent installing each job. A setup failure expands the job and its last step and failure details.

Use the checkbox beside an instruction to enable or disable it. Right-click an instruction to give it a description, or use Ctrl/Shift to select several instructions and run only those in list order; the latter performs real operations on your system with confirmation. The installation event log remembers Show/Hide.

Custom commands open a resizable script editor. Right-click for variables, language selection, snippets, editing commands and Word wrap (remembered). Ctrl+B validates C# scripts; Ctrl+R runs the command after confirmation. Validation does not execute a script. Running it can change files and system settings. Snippets use the active global or profile settings.

In the setup list, press Insert to add an instruction, Enter to edit, F2 to change its description, Ctrl+D to duplicate, Ctrl+Space to toggle enabled state, Ctrl+Up/Down to reorder and Delete to remove. These shortcuts operate on the draft and do not run setup code. In the dependency picker, Enter moves selected rows between the available and required lists; Delete removes a selected required application.
