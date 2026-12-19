# Built-in variables and functions
Use {name} in expandable fields. Functions use {name:function:argument}, with colon-separated arguments. Escape literal colon, closing brace and backslash with a backslash. Cached-only contexts may not perform retrieval or execute scripts.

| Name | Meaning |
|---|---|
| appname | Job name |
| category | Job category |
| appguid | Job GUID |
| startuppath | Application startup directory |
| root | Root of startup directory |
| file | Current package path, where available |
| filesize | Current file size in bytes |
| version | Native source version where supplied, otherwise define it |
| downloadedversion | Version of last saved download |
| previousversion | During update, prior saved version; afterward, preceding recorded version |
| previousfile | During update, prior saved path; afterward, preceding recorded download path |
| preupdate-url | Resolved URL in pre-download command context |
| property:Name | Job property, e.g. {property:Name} |
| f:yyyy | File date component |

Version-history values may be empty before successful downloads; selected historical installs use saved variables, not arbitrary latest values.

Date components: dd, ddd, dddd, hh, HH, mm, MM, MMM, MMMM, ss, tt, yy, yyyy, zz, zzz. Local date/time uses .NET formats (MM is month, mm is minutes). {time} returns Unix seconds; {time+2} or {time-2} offsets hours (1–12). Use {f:dd}, {f:MM}, etc. for file dates when available.

| Syntax example | Behavior |
|---|---|
| {v:trim} | Trim whitespace or optional listed characters |
| {v:trimstart:v} / {v:trimend:0} | Trim one end |
| {v:tolower} / {v:toupper} | Change case |
| {v:replace:old:new} | Literal replacement |
| {v:regexreplace:v(.*):$1} | Case-insensitive regex replacement |
| {v:regex:([0-9.]+):1} | First match, optional group |
| {v:regexrandom:([^ ]+):1} | Random matching value, optional group |
| {v:multireplace:,:a,b:x,y} | Parallel replacement lists |
| {v:multireplacei:,:a,b:x,y} | Case-insensitive multi-replace |
| {v:ifempty:fallback} | Resolve fallback variable if empty |
| {v:ifemptythenerror} | Fail if empty |
| {v:empty} | Empty value |
| {url:filename} | Filename from URL/path |
| {url:filenameWithoutExtension} / {url:basefile} | Filename without final extension |
| {url:ext} | Extension without dot |
| {file:directory} | Directory component |
| {v:urlencode} / {v:urldecode} | URL encode/decode |
| {v:split:.:0} | Zero-based part (negative index from end) |
| {v:padleft:4:0} / {v:padright:4:0} | Width and optional padding character |
| {filesize:formatfilesize} | Human-readable byte count |
| {v:startuppath} | Startup directory |
| {v:ps} / {v:runpowershell} | Run PowerShell stored in v; last output line |

PowerShell variable functions require KETARIN_ALLOW_VARIABLE_SCRIPTS=1, are unavailable for cached-only contexts, and should only be enabled for trusted workspaces. Do not rely on unsupported functions.
