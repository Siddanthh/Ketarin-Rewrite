# Job conversion
Open a profile and choose Tools > Convert jobs. Select all jobs or selected jobs; inspect the proposed change by application and category, including before/after fields. Check only proposals you accept and Apply after backing up.

Download-source conversion recognizes certain supported HTTPS release and repository paths; it deliberately skips ambiguous patterns, mirrors, unsupported expressions, browser jobs and cases where native version semantics could break other fields.

Setup conversion recognizes simple single-command Batch instructions such as supported extract/file operations. It does not execute unknown scripts to infer behavior; multiline, conditional and other complex scripts remain unchanged. Simple 7-Zip x/e commands with explicit overwrite switches (-y or -aoa) can use quoted %APPDATA% or %LOCALAPPDATA% destinations; other shell expansion remains unsupported. Unrelated job variables and setup steps remain intact. Review the resolved URL, version behavior and setup afterwards. Rules are generic, not tied to personal profiles.

