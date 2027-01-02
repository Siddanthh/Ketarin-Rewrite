using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Ketarin;

internal static class StageCleanup
{
    internal const string Variable = "KETARIN_STAGE_RECEIPT";
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    internal static Process Server(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) || pid != ParentId())
            throw new InvalidDataException("Unexpected update server.");
        var process = Process.GetProcessById((int)pid);
        _ = process.Handle;
        return process;
    }

    internal static string Root(string image)
    {
        var root = Path.GetDirectoryName(image)!;
        if (Path.GetFullPath(image) != image || Path.GetFileName(image) != "Ketarin.Updater.exe" ||
            !string.Equals(Path.GetDirectoryName(root), Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
                StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("Ketarin-update-", StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected helper directory.");
        return root;
    }

    internal static string[] Names() => [.. UpdatePackage.Inventory(), UpdatePackage.Manifest, "installed.zip", "proposed.zip"];

    internal static IEnumerable<string> Directories(string root)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in Names())
        {
            var folder = root;
            foreach (var part in name.Split('/').SkipLast(1))
            {
                folder = Path.Combine(folder, part);
                known.Add(folder);
            }
        }
        return known.OrderByDescending(p => p.Length).ThenBy(p => p, StringComparer.Ordinal).Append(root);
    }

    internal static string Receipt(string root, string nonce, IEnumerable<FileStream> files,
        Func<string, PackageFileGuard.Identity>? directoryId = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(root + "\0" + nonce));
        if (OperatingSystem.IsWindows())
        {
            foreach (var folder in Directories(root))
            {
                var id = directoryId == null ? PackageFileGuard.DirectoryId(folder) : directoryId(folder);
                hash.AppendData(BitConverter.GetBytes(id.Volume));
                hash.AppendData(BitConverter.GetBytes(id.Index));
            }
        }
        foreach (var file in files)
        {
            if (OperatingSystem.IsWindows())
            {
                var id = PackageFileGuard.Inspect(file.SafeFileHandle);
                hash.AppendData(BitConverter.GetBytes(id.Volume));
                hash.AppendData(BitConverter.GetBytes(id.Index));
            }
            file.Position = 0;
            hash.AppendData(SHA256.HashData(file));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static void Reclaim(string image, string nonce, string receipt, bool committed)
    {
        if (!OperatingSystem.IsWindows() || !committed) throw new InvalidDataException("Update not committed.");
        var root = Root(image);
        var directories = Directories(root).Select(path => (Path: path, Id: PackageFileGuard.DirectoryId(path))).ToArray();
        var files = new List<FileStream>();
        try
        {
            foreach (var name in Names())
                files.Add(PackageFileGuard.OpenWindows(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)),
                    false, deleteAccess: true));
            if (Receipt(root, nonce, files, path => directories.Single(d => d.Path == path).Id) != receipt) throw new InvalidDataException("Staging receipt changed.");
            foreach (var file in files) PackageFileGuard.DeleteOpen(file);
        }
        finally { foreach (var file in files) file.Dispose(); }
        foreach (var directory in directories)
            PackageFileGuard.DeleteEmptyDirectory(directory.Path, directory.Id);
    }
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass,
        [Out] IntPtr[] info, int length, out int returned);

    internal static int ParentId()
    {
        var info = new IntPtr[6]; // PROCESS_BASIC_INFORMATION, InheritedFromUniqueProcessId
        var size = info.Length * IntPtr.Size;
        if (NtQueryInformationProcess(new IntPtr(-1), 0, info, size, out var read) != 0 || read != size)
            throw new IOException("Cannot identify launcher.");
        return info[5].ToInt32();
    }

}
