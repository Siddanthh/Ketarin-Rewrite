using Microsoft.Win32;
using System.Globalization;

internal static class RegistrySetup
{
    internal static readonly string[] Actions = ["Import .reg file", "Set value", "Delete value", "Delete key"];
    internal static readonly string[] Hives = ["HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE", "HKEY_CLASSES_ROOT", "HKEY_USERS", "HKEY_CURRENT_CONFIG"];
    internal static readonly string[] Views = ["64-bit", "32-bit"];
    internal static readonly string[] Types = ["String", "Expandable string", "DWORD", "QWORD", "Multi-string", "Binary"];

    internal static (object Value, RegistryValueKind Kind) ParseData(string type, string data)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Registry setup requires Windows.");
        ulong Number(string value) => value.Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.Parse(value.Trim()[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : ulong.Parse(value.Trim(), CultureInfo.InvariantCulture);
        try
        {
            return type switch
            {
                "String" => (data, RegistryValueKind.String),
                "Expandable string" => (data, RegistryValueKind.ExpandString),
                "DWORD" => (unchecked((int)checked((uint)Number(data))), RegistryValueKind.DWord),
                "QWORD" => (unchecked((long)Number(data)), RegistryValueKind.QWord),
                "Multi-string" => (data.Replace("\r\n", "\n").Split('\n'), RegistryValueKind.MultiString),
                "Binary" => (Convert.FromHexString(string.Concat(data.Where(c => !char.IsWhiteSpace(c) && c != ','))), RegistryValueKind.Binary),
                _ => throw new InvalidDataException("Unsupported registry value type.")
            };
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        { throw new InvalidDataException("Invalid registry data for " + type + ".", error); }
    }

    internal static Task ExecuteAsync(string action, string hive, string key, string name, string type, string data,
        string view, string file, bool recursive, CancellationToken token, Action<string> log)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Registry setup requires Windows.");
        if (!Views.Contains(view) || !Actions.Contains(action)) throw new InvalidDataException("Invalid registry action or view.");
        if (action == "Import .reg file")
        {
            if (!File.Exists(file) || !Path.GetExtension(file).Equals(".reg", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Registry import requires an existing .reg file.");
            return SetupActions.RunAsync(Path.Combine(Environment.SystemDirectory, "reg.exe"), ["import", file, view == "64-bit" ? "/reg:64" : "/reg:32"], token, log);
        }
        if (string.IsNullOrWhiteSpace(key) || key.Trim('\\').Length == 0 || key.StartsWith('\\') || key.Split('\\').Any(part => string.IsNullOrWhiteSpace(part)))
            throw new InvalidDataException("Enter a nonempty registry subkey, without the hive.");
        var baseHive = hive switch
        {
            "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            "HKEY_USERS" => RegistryHive.Users,
            "HKEY_CURRENT_CONFIG" => RegistryHive.CurrentConfig,
            _ => throw new InvalidDataException("Unsupported registry hive.")
        };
        using var root = RegistryKey.OpenBaseKey(baseHive, view == "64-bit" ? RegistryView.Registry64 : RegistryView.Registry32);
        switch (action)
        {
            case "Set value":
                var (value, kind) = ParseData(type, data);
                using (var subkey = root.CreateSubKey(key, writable: true))
                    subkey.SetValue(name, value, kind);
                break;
            case "Delete value":
                using (var subkey = root.OpenSubKey(key, writable: true))
                    subkey?.DeleteValue(name, throwOnMissingValue: false);
                break;
            case "Delete key":
                if (recursive) root.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
                else root.DeleteSubKey(key, throwOnMissingSubKey: false);
                break;
        }
        log($"{action}: {hive}\\{key} ({view})");
        return Task.CompletedTask;
    }
}
