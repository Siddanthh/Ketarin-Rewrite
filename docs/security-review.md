# RC20 security review (2026-12-13)

Scope: review of the RC19 dependency manifest and selected security-sensitive application paths, followed by RC20 hardening. This is not an independent penetration test or an exhaustive security assessment.

## Dependency inventory (updated in RC22)

| Package | Previous | RC22 | Result |
| --- | --- | --- | --- |
| Newtonsoft.Json | 13.0.1 | 13.0.4 | Updated using the supplied signed NuGet archive. The [GitHub-reviewed CVE-2024-21907 advisory](https://github.com/advisories/GHSA-5crp-9r3c-p9vr) identifies 13.0.1 as the patched version. The license text remains unchanged. |
| Microsoft.Web.WebView2 | 1.0.3595.46 | 1.0.4370.26 | Updated using the supplied signed NuGet archive. License and notice texts remain unchanged. The SDK is separate from the installed [Evergreen runtime](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/developer-guide), which receives its own security updates. |

Both archives passed ZIP integrity checks. NuGet signature verification returned success with warnings NU3018 and NU3028 because certificate revocation servers were unavailable; this is not full online trust verification. The previous online NuGet vulnerability query failed during TLS authentication. Local offline restoration and public advisory review are not substitutes for a successful live scan. The CI audit gate remains enabled.

## Reviewed controls and changes

- Remote variable extraction: existing regular-expression timeouts, JSON depth checks and HTML nesting checks; RC20 adds a 32 MiB ceiling to the job client's buffered responses. The remote setup-manifest reader has the same ceiling. Streaming package downloads are exempt. This does not bound all renderer memory or cumulative memory across jobs.
- HTTP: certificate checks have not been disabled in the normal HTTP client; redirects strip authorization, cookies supplied as explicit headers and cross-origin Referer headers. RC20 removes query strings from inferred cross-origin Referer values and suppresses inferred HTTPS-to-HTTP Referers. Explicit job settings and scripts remain trusted inputs.
- Browser: host objects and web messaging were already disabled. RC20 also denies site permission requests, external application launches, password autosave and general autofill. Browser cookies/site storage remain shared within Ketarin's browser profile. The WebView2 SDK builds with these settings; interactive permission behavior and live sites still need manual verification.
- XML and setup: existing XML loader prohibits DTDs and external entities; archive paths and file operations have link/junction checks. Setup instructions and imported scripts may execute arbitrary code with user permissions; no sandbox is claimed. A real symbolic-link fixture could not be created in the test environment.
- Packaging: dependency and license inventory tests compare shipped files against restored packages; source export excludes user databases, caches and binaries. Keep optional external tools, .NET, Windows and the WebView2 Runtime up to date. Hashes alone do not verify publisher identity.

## Release gate

Run the [online restore audit](build.md) before the stable release. The CI restore now enables direct/transitive audit checks and elevates high/critical advisories and audit-feed failure warnings to errors. Lower-severity advisories must still be reviewed. The CI gate has not been run online in this environment. Do not represent a failed or unavailable scan as zero vulnerabilities.
