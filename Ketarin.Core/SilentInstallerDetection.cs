using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Xml.Linq;

internal static class SilentInstallerDetection
{
    internal sealed record Suggestion(string Installer, string Arguments);

    // Inspect only the local file: no process execution, network lookup, unpacking or third-party tool.
    internal static async Task<string?> ResolvePathAsync(XElement job, string program, CancellationToken token)
    {
        var package = DownloadVersions.Available(job).FirstOrDefault()?.Path ?? BackupFile.PreviousPath(job);
        var variables = JobVariables.Cached(job, preserveUncached: true);
        if (!string.IsNullOrWhiteSpace(package))
            variables.SetSetupFile(package);
        var path = Environment.ExpandEnvironmentVariables(await variables.ExpandAsync(program.Trim(), token, keepUnknown: true));
        if (string.IsNullOrWhiteSpace(path) || JobVariables.Placeholder.IsMatch(path))
            return null;
        if (!Path.IsPathFullyQualified(path))
        {
            if (string.IsNullOrWhiteSpace(package) || !Path.IsPathFullyQualified(package))
                return null;
            path = Path.GetFullPath(path, Path.GetDirectoryName(package)!);
        }
        return File.Exists(path) ? path : null;
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiOpenDatabaseW")]
    private static extern uint MsiOpenDatabase(string path, IntPtr persist, out uint database);

    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);

    internal static Suggestion? Detect(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length < 8) return null;
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        // Validate the compound file as an MSI database, opened read-only (never an install session).
        if (Path.GetExtension(path).Equals(".msi", StringComparison.OrdinalIgnoreCase))
        {
            if (!header.SequenceEqual(new byte[] { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 }) || !OperatingSystem.IsWindows())
                return null;
            stream.Dispose();
            if (MsiOpenDatabase(path, IntPtr.Zero, out var database) != 0)
                return null;
            MsiCloseHandle(database);
            return new("Windows Installer (MSI)", "/qn /norestart");
        }

        if (!Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
            header[0] != (byte)'M' || header[1] != (byte)'Z')
            return null;
        stream.Position = 0;
        try
        {
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var headers = pe.PEHeaders;
            if (headers.PEHeader is null || headers.IsDll || !headers.IsExe)
                return null;
            // WiX Burn identifies its engine with a dedicated section and magic.
            foreach (var section in headers.SectionHeaders)
            {
                if (section.Name != ".wixburn" || section.SizeOfRawData < 4 ||
                    section.PointerToRawData < 0 || (long)section.PointerToRawData + 4 > stream.Length)
                    continue;
                stream.Position = section.PointerToRawData;
                stream.ReadExactly(header[..4]);
                if (header[..4].SequenceEqual(new byte[] { 0x00, 0x43, 0xf1, 0x00 }))
                    return new("WiX Burn", "/quiet /norestart");
            }

            // Both NSIS and Inno Setup append setup headers after the executable stub.
            // Restrict inspection to the beginning of that overlay; don't scan entire large installers.
            var overlay = headers.SectionHeaders.Aggregate((long)headers.PEHeader.SizeOfHeaders,
                (offset, section) => Math.Max(offset, (long)section.PointerToRawData + section.SizeOfRawData));
            if (overlay < 0 || overlay >= stream.Length) return null;
            stream.Position = overlay;
            var data = new byte[(int)Math.Min(stream.Length - overlay, 4 * 1024 * 1024)];
            stream.ReadExactly(data);
            ReadOnlySpan<byte> bytes = data;
            ReadOnlySpan<byte> nsis = [0xef, 0xbe, 0xad, 0xde, .. "NullsoftInst"u8];
            // The NSIS first header starts at a 512-byte aligned offset; its signature is four bytes in.
            var first = (int)((512 - overlay % 512) % 512) + 4;
            var isNsis = false;
            for (var i = first; i <= bytes.Length - nsis.Length; i += 512)
                if (bytes.Slice(i, nsis.Length).SequenceEqual(nsis))
                {
                    isNsis = true;
                    break;
                }
            var isInno = bytes.IndexOf("Inno Setup Setup Data ("u8) >= 0;
            if (isInno == isNsis) return null; // unknown or ambiguous
            return isNsis ? new("NSIS", "/S")
                : new("Inno Setup", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-");
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }
}
