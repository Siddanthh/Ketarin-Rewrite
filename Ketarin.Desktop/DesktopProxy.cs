using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace Ketarin.Desktop;

internal static class DesktopProxy
{
    private static readonly IWebProxy SystemProxy = HttpClient.DefaultProxy;

    internal static Uri ReadAddress(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme is not ("http" or "https") || string.IsNullOrEmpty(endpoint.Host)
            || endpoint.UserInfo.Length > 0 || endpoint.AbsolutePath != "/" || endpoint.Query.Length > 0
            || endpoint.Fragment.Length > 0)
            throw new System.IO.InvalidDataException("Enter an HTTP or HTTPS proxy address such as http://proxy.example:8080.");
        return endpoint;
    }

    internal static string ProtectPassword(string password)
    {
        if (password.Length == 0)
            return "";
        var bytes = Encoding.UTF8.GetBytes(password);
        try { return Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static string ReadPassword(ProxyPreferences? settings) => Unprotect(settings?.ProtectedPassword);

    internal static string Unprotect(string? protectedValue)
    {
        if (string.IsNullOrEmpty(protectedValue))
            return "";
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static void Apply(ProxyPreferences? settings) => HttpClient.DefaultProxy = Create(settings);

    internal static IWebProxy Create(ProxyPreferences? settings)
    {
        if (settings is null)
            return SystemProxy;
        var proxy = new WebProxy(ReadAddress(settings.Address));
        if (settings.UserName.Length > 0)
            proxy.Credentials = new NetworkCredential(settings.UserName, ReadPassword(settings));
        return proxy;
    }
}
