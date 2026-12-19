# Security

Do not publish secrets, sensitive URLs, auth tokens, or unredacted profiles in issues.

For suspected vulnerabilities, use GitHub's private vulnerability reporting feature **if enabled** for the repository. If unavailable, contact the repository maintainer privately rather than posting an exploit or secret publicly. No dedicated security email or response-time guarantee is currently established.

Treat imported jobs, templates, scripts, plugins, downloads and checksum sources as untrusted until reviewed. Setup and script steps execute with the current user's Windows permissions; administrative execution increases the impact. Hash checks detect byte differences but do not establish the publisher's identity on their own.

GitHub tokens and saved proxy passwords use Windows DPAPI (current user). Job XML, shared variables, script contents, and explicit variable/URL inspection or export are not secret storage. Review exports and logs before sharing; diagnostic URL redaction is best-effort and cannot recognize every possible secret in an arbitrary URL or script output.

Buffered responses from the job HTTP client and remote setup-manifest reader are limited to 32 MiB. Streaming package downloads are not subject to this text-response limit. Browser-rendered pages use WebView2's separate renderer. Automatic Referer values omit cross-origin query strings and never disclose HTTPS source URLs to an HTTP destination; explicitly configured Referer values are trusted input.

WebView2 disables host-object and web-message access, password autosave, general autofill, device/other site permission grants and external application launches. Cookies and site storage are still shared inside Ketarin's own browser profile. Keep the installed Evergreen WebView2 runtime, Windows and .NET Desktop Runtime patched; periodically close/restart Ketarin to pick up installed runtime updates.
