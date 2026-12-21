using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class SetupScriptConversion
{
    private static XElement Step(string type, params (string Key, string Value)[] fields) =>
        new("SetupInstruction", new XAttribute(SetupPlan.InstructionType, type + "Instruction"),
            fields.Select(field => new XElement(field.Key, field.Value)));

    internal static XElement? Convert(XElement item)
    {
        if ((string?)item.Attribute(SetupPlan.InstructionType) != "CustomSetupInstruction"
            || (string?)item.Element("Type") is not (null or "Batch")) return null;
        var code = ((string?)item.Element("Code") ?? "").Trim();
        // Reject shell control syntax. A narrowly validated quoted AppData destination is allowed below.
        if (code.Length == 0 || code.Length > 8192 || code.IndexOfAny(['\r','\n','&','|','<','>','^','!',';']) >= 0) return null;
        var matches = Regex.Matches(code, @"(?:[^\s""]+|""[^""]*"")+");
        if (string.Join(" ", matches.Select(m => m.Value)) != Regex.Replace(code, @"\s+(?=(?:[^""]*""[^""]*"")*[^""]*$)", " ")) return null;
        var args = matches.Select(m => m.Value.Replace("\"", "")).ToArray();
        if (args.Length == 0) return null;
        var command = args[0];
        var cmd = Path.GetFileNameWithoutExtension(command).ToLowerInvariant();
        var executableName = Path.GetFileName(command).ToLowerInvariant();
        if (cmd is "copy" or "move" or "del" or "rd" or "rmdir")
        {
            if (!command.Equals(cmd, StringComparison.OrdinalIgnoreCase)) return null;
        }
        else if (!command.Equals(cmd, StringComparison.OrdinalIgnoreCase) && !command.Equals(cmd + ".exe", StringComparison.OrdinalIgnoreCase)
            && !(cmd is "7z" or "7za" && executableName == cmd + ".exe")) return null;
        string[] a = args.Skip(1).ToArray();
        bool Same(string x, string y) => x.Equals(y, StringComparison.OrdinalIgnoreCase);
        bool Exact(string x) => x.Length > 0 && !x.Contains('*') && !x.Contains('?') && !x.StartsWith('/') && !x.StartsWith('-');
        bool FileLike(string x) => Exact(x) && (x == "{file}" || Path.GetExtension(x).Length > 1);
        if (cmd is "7z" or "7za" && a.Length >= 4 && (Same(a[0], "e") || Same(a[0], "x")))
        {
            var options = a.Skip(1).Where(x => x.StartsWith('-')).ToArray();
            var vals = a.Skip(1).Where(x => !x.StartsWith('-')).ToArray();
            var dest = options.Where(x => x.StartsWith("-o", StringComparison.OrdinalIgnoreCase)).ToArray();
            var safeExpansion = !code.Contains('%') || dest.Length == 1
                && !command.Contains('%') && a.Count(value => value.Contains('%')) == 1
                && Regex.IsMatch(dest[0][2..], @"\A%(?:APPDATA|LOCALAPPDATA)%(?:[\\/][^%]*)?\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                && matches.Any(match => match.Value.Replace("\"", "") == dest[0]
                    && Regex.IsMatch(match.Value, @"\A(?:-o""[^""]+""|""-o[^""]+"")\z", RegexOptions.IgnoreCase));
            if (dest.Length == 1 && dest[0].Length > 2 && vals.Length >= 1 && Exact(vals[0]) && safeExpansion
                && options.Any(x => Same(x, "-y") || Same(x, "-aoa")) &&
                options.All(x => Same(x, "-y") || Same(x, "-r") || Same(x, "-aoa") || x == dest[0])
                && (vals.Length == 1 || options.Any(x => Same(x, "-r")))
                && vals.Skip(1).All(x => x.Length > 0 && !x.StartsWith('@') && !x.StartsWith('/') && !x.Contains(':')))
                return Step("ExtractArchive", ("Archive", vals[0]), ("Destination", dest[0][2..]), ("Include", string.Join(';', vals.Skip(1))),
                    ("Flatten", Same(a[0], "e") ? "true" : "false"), ("Overwrite", "true"));
        }
        if (code.Contains('%'))
            return null;
        if (cmd is "copy" or "move" && a is [var flag, var from, var to] && Same(flag, "/y") && FileLike(from) && FileLike(to))
            return cmd == "copy" ? Step("CopyFile", ("Source", from), ("Target", to)) : Step("MovePath", ("Source", from), ("Target", to), ("Overwrite", "true"), ("SourceKind", "File"));
        if (cmd == "del" && a is [var quiet, var file] && Same(quiet, "/q") && FileLike(file))
            return Step("DeletePath", ("Source", file), ("SourceKind", "File"));
        if (cmd is "rd" or "rmdir" && a.Length == 3 && a.Take(2).Any(x => Same(x, "/s")) && a.Take(2).Any(x => Same(x, "/q")) && Exact(a[2]))
            return Step("DeletePath", ("Source", a[2]), ("Recursive", "true"), ("SourceKind", "Directory"));
        if (cmd == "reg" && a.Length is 2 or 3 && Same(a[0], "import") && Exact(a[1])
            && (a.Length == 2 || Same(a[2], "/reg:32") || Same(a[2], "/reg:64")) && a[1].EndsWith(".reg", StringComparison.OrdinalIgnoreCase))
            return Step("Registry", ("Action", "Import .reg file"), ("RegistryFile", a[1]), ("RegistryView", a.Length == 3 && Same(a[2], "/reg:32") ? "32-bit" : "64-bit"));
        if (cmd == "reg" && a.Length is 9 or 10 && Same(a[0], "add")
            && Same(a[2], "/v") && Same(a[4], "/t") && Same(a[6], "/d") && Same(a[8], "/f")
            && (a.Length == 9 || Same(a[9], "/reg:32") || Same(a[9], "/reg:64")))
        {
            var key = a[1].Split('\\', 2);
            var hive = key[0].ToUpperInvariant() switch { "HKCU" or "HKEY_CURRENT_USER" => "HKEY_CURRENT_USER", "HKLM" or "HKEY_LOCAL_MACHINE" => "HKEY_LOCAL_MACHINE",
                "HKCR" or "HKEY_CLASSES_ROOT" => "HKEY_CLASSES_ROOT", "HKU" or "HKEY_USERS" => "HKEY_USERS", "HKCC" or "HKEY_CURRENT_CONFIG" => "HKEY_CURRENT_CONFIG", _ => "" };
            var type = a[5].ToUpperInvariant() switch { "REG_SZ" => "String", "REG_EXPAND_SZ" => "Expandable string", "REG_DWORD" => "DWORD", "REG_QWORD" => "QWORD", _ => "" };
            if (key.Length == 2 && key[1].Length > 0 && hive.Length > 0 && type.Length > 0 && a[3].Length > 0)
                return Step("Registry", ("Action", "Set value"), ("Hive", hive), ("RegistryKey", key[1]), ("ValueName", a[3]), ("ValueType", type), ("ValueData", a[7]),
                    ("RegistryView", a.Length == 10 && Same(a[9], "/reg:32") ? "32-bit" : "64-bit"));
        }
        if (cmd == "schtasks" && a is [var operation, var tn, var task, var action] && Same(operation, "/change") && Same(tn, "/tn") && Exact(task)
            && (Same(action, "/enable") || Same(action, "/disable")))
            return Step("ScheduledTask", ("TaskName", task), ("Action", Same(action, "/enable") ? "Enable" : "Disable"));
        if (cmd == "schtasks" && a is [var taskOp, var taskFlag, var taskName] && Same(taskFlag, "/tn") && Exact(taskName)
            && (Same(taskOp, "/run") || Same(taskOp, "/end")))
            return Step("ScheduledTask", ("TaskName", taskName), ("Action", Same(taskOp, "/run") ? "Start" : "Stop"));
        if (cmd == "sc" && a is [var serviceOp, var service] && Exact(service) && (Same(serviceOp, "start") || Same(serviceOp, "stop")))
            return Step("WindowsService", ("ServiceName", service), ("Action", Same(serviceOp, "start") ? "Start" : "Stop"));
        if (cmd == "sc" && a is [var config, var serviceConfig, var startFlag, var mode] && Same(config, "config") && Exact(serviceConfig) && Same(startFlag, "start="))
        {
            var startup = mode.ToLowerInvariant() switch { "auto" => "Automatic", "delayed-auto" => "Automatic (delayed)", "demand" => "Manual", "disabled" => "Disabled", _ => "" };
            if (startup.Length > 0) return Step("WindowsService", ("ServiceName", serviceConfig), ("Action", startup));
        }
        return null;
    }
}

