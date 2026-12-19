# Troubleshooting
View > Show log and Last operation errors report details, including request URLs where available. Tools > Audit workspace and Job diagnostics identify issues and recurring failures.

| Symptom | Check |
|---|---|
| Variable missing | Load the URL and review extraction/selected value |
| HTTP 403 | Access requirements, URL and authorized session; browser verification may require interaction |
| HTTP 404 | Repo path, branch/reference, release asset |
| Asset not found / ambiguous | Load assets; use a unique filename pattern |
| Invalid JSON | Verify response is JSON, not HTML/login/error |
| Slow redirect to asset host | Detailed network timing, DNS, TCP, TLS |
| Existing file conflict | Target and recorded previous file; avoid overwriting unrelated files |
| Previous file retained | Retention, other job references and permissions |
| Missing install package | Download or select a saved version |
| Tool unavailable | Python/7-Zip installation and PATH |

If the legacy app behaves differently, prepare a minimal synthetic job and share the versions, expected behavior and sanitized logs. Do not upload full profiles, browser data, passwords or tokens. See the [original wiki](https://github.com/canneverbe/Ketarin/wiki) for historical context.
