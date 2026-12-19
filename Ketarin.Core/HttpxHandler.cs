using System.Net;

internal sealed class HttpxHandler(SocketsHttpHandler transport) : DelegatingHandler(transport)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { Scheme: "httpx" or "httpsx" } source)
        {
            var target = new UriBuilder(source)
            {
                Scheme = source.Scheme == "httpsx" ? "https" : "http",
                Port = source.IsDefaultPort ? -1 : source.Port,
            };
            var normalParameters = new List<string>();
            foreach (var part in source.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = part.Split('=', 2);
                var name = WebUtility.UrlDecode(fields[0]);
                var value = fields.Length == 2 ? WebUtility.UrlDecode(fields[1]) : "";
                if (name.StartsWith("cookie:", StringComparison.Ordinal))
                {
                    try
                    {
                        transport.CookieContainer.Add(target.Uri,
                            new Cookie(name["cookie:".Length..], value, "/") { Secure = target.Scheme == "https" });
                    }
                    catch (CookieException)
                    {
                        throw new InvalidDataException("Invalid cookie in HTTPX URL.");
                    }
                }
                else if (name == "header:accept")
                {
                    request.Headers.Accept.Clear();
                    if (!request.Headers.Accept.TryParseAdd(value))
                        throw new InvalidDataException("Invalid Accept header in HTTPX URL.");
                }
                else if (name == "header:referer")
                {
                    if (!Uri.TryCreate(value, UriKind.Absolute, out var referer)
                        || referer.Scheme is not ("http" or "https") || referer.UserInfo.Length != 0)
                        throw new InvalidDataException("Invalid Referer header in HTTPX URL.");
                    request.Headers.Referrer = referer;
                }
                else
                    normalParameters.Add(part);
            }
            target.Query = string.Join('&', normalParameters);
            request.RequestUri = target.Uri;
        }
        return base.SendAsync(request, cancellationToken);
    }
}
