# Browser rendering and downloads
The rewrite uses the installed Edge WebView2 Evergreen Runtime; it is not bundled.

- On a URL variable, enable Render with WebView2 and set Wait (seconds) for rendering delay.
- On a URL job, enable Use WebView2 for web requests for the file download. Individual variables may still use ordinary HTTP.
- Browser retrieval is GET-only; POST data requires ordinary HTTP.
- If access is denied with HTTP 403, Ketarin may display a verification window. Complete the site's ordinary access procedure, then Continue. Reload repeats navigation. The wait timer is not a way to override rejected requests.
- Cookies and session data are shared in WebView2 beside the application. Do not publish or share that directory.

Browser downloads use the browser's download events; update detection depends on available metadata and configured values/checksums. If access cannot be verified before timeout, retry after authorized access is established. Not every site supports automated downloads.
