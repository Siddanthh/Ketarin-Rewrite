# Command line
Both executables support legacy operations. The packaged CLI can delegate legacy operations to the desktop host for supported browser/credential behavior. Run Ketarin.Cli.exe --help for exact grammar.

    Ketarin.Cli.exe list "C:\Example\jobs.xml"
    Ketarin.Cli.exe audit "C:\Example\jobs.db"
    Ketarin.Cli.exe resolve "C:\Example\jobs.xml" "Example app"
    Ketarin.Cli.exe variable "C:\Example\jobs.xml" "Example app" version
    Ketarin.Cli.exe check "C:\Example\jobs.xml" "Example app"
    Ketarin.Cli.exe download "C:\Example\jobs.xml" "Example app"
    Ketarin.Cli.exe update-profile "C:\Example\jobs.db" --category Tools
    Ketarin.Cli.exe setup "C:\Example\jobs.db" "Example app" "C:\Example\tool.zip"

Setup is a preview unless --execute is supplied; setup-list also accepts --execute and --update-first. --run-hooks is for trusted workspaces. Other commands include import-pad, import-legacy, import-globals, refresh-template, fill-template, convert, version-max, save-install-list, setup-list, download-all, resolve-all and preview-target. CLI convert (workspace format/remapping) differs from the GUI job conversion tool.

## Legacy switches

    Ketarin.Cli.exe /database="C:\Example\jobs.db" /silent /category=Tools
    Ketarin.Cli.exe /database="C:\Example\jobs.db" /silent /appname=Example* /log="C:\Example\run.log"
    Ketarin.Cli.exe /database="C:\Example\jobs.db" /export="C:\Example\backup.xml"
    Ketarin.Cli.exe /database="C:\Example\new.db" /import="C:\Example\backup.xml"
    Ketarin.Cli.exe /database="C:\Example\jobs.db" /update /appguid=GUID /PreviousLocation="C:\Example\tool.zip"

Silent supports /force, /notify, /run-hooks. /clear with import replaces jobs; back up first. /install=FILE-OR-URL [/exit] accepts supported setup manifests. Inspect process exit code/logs; no matching jobs is not a completed download. Do not embed secrets in command lines.
