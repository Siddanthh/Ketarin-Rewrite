using System.IO;
using System.Xml.Linq;
using Ketarin.Desktop;

internal static class CommandWorkspace
{
    internal static DesktopPreferences Preferences { get; } = DesktopPreferences.Load();
    internal static void Attach(XDocument document, string? path, Action<string> log)
    {
        PowerShellRuntime.Use7 = Preferences.UsePowerShell7;
        JobVariables.CacheFetchedPages = Preferences.CacheFetchedPages;
        XElement defaults = new("WorkspaceSettings");
        try { if (Preferences.GlobalWorkspaceSettings is { Length: > 0 } xml) defaults = XElement.Parse(xml); }
        catch (System.Xml.XmlException) { log("Could not load global workspace settings."); }
        WorkspaceDefaults.Attach(document, defaults);
#if DESKTOP_COMMAND
        try { DesktopProxy.Apply(Preferences.HttpProxy); }
        catch (Exception error) when (error is InvalidDataException or FormatException or System.Security.Cryptography.CryptographicException)
        { log("Could not load global proxy settings."); }
        if (path is not null && WorkspaceDefaults.IsCustomized(document.Root!) && Preferences.ProfileProxies.TryGetValue(Path.GetFullPath(path), out var proxy))
        {
            try { WorkspaceProxy.Attach(document, DesktopProxy.Create(proxy)); }
            catch (Exception error) when (error is InvalidDataException or FormatException or System.Security.Cryptography.CryptographicException)
            { log("Could not load profile proxy settings."); }
        }
        GitHubReleaseSource.Tokens = () => (Preferences.ApiTokens.GetValueOrDefault("GitHub") ?? []).Select(value =>
        {
            try { return DesktopProxy.Unprotect(value); }
            catch (Exception error) when (error is FormatException or System.Security.Cryptography.CryptographicException) { return ""; }
        }).Where(value => value.Length > 0).ToArray();
#endif
    }
    internal static bool HooksEnabled(string path) => Preferences.HookWorkspaces.Contains(Path.GetFullPath(path), StringComparer.OrdinalIgnoreCase);
}

