using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Ketarin;

// Windows updater paths are local DOS paths. Inspect each component without
// following reparse points, holding parents against rename until the file opens.
internal static class PackageFileGuard
{
    internal readonly record struct Identity(uint Volume, ulong Index);

    [StructLayout(LayoutKind.Sequential)]
    private struct Information
    {
        internal FileAttributes Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle Open(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Information info);

    internal static Identity Validate(FileAttributes attributes, uint links, uint volume, ulong index, bool directory)
    {
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
            attributes.HasFlag(FileAttributes.Directory) != directory ||
            (!directory && links != 1) || volume == 0 || index == 0)
            throw new InvalidDataException("Unsafe or unverifiable package file identity.");
        return new(volume, index);
    }

    internal static Identity Inspect(SafeFileHandle handle, bool directory = false)
    {
        if (!GetFileInformationByHandle(handle, out var info))
            throw new IOException("Cannot inspect package file.", new Win32Exception(Marshal.GetLastWin32Error()));
        return Validate(info.Attributes, info.Links, info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow, directory);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
        ref byte deleteFile, uint size);

    internal static void DeleteStagedFile(string path, Identity original)
    {
        using var file = OpenWindows(path, create: false, deleteAccess: true);
        if (Inspect(file.SafeFileHandle) != original) return;
        DeleteOpen(file);
    }

    internal static void DeleteOpen(FileStream file) => DeleteOpen(file.SafeFileHandle);

    private static void DeleteOpen(SafeFileHandle handle)
    {
        // FILE_DISPOSITION_INFO targets this handle even if the path changes.
        byte delete = 1;
        if (!SetFileInformationByHandle(handle, 4, ref delete, 1))
            throw new IOException("Cannot clean up staged file.", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    internal static FileStream OpenWindows(string path, bool create, bool deleteAccess = false, bool exclusiveWrite = false)
    {
        var file = OpenChecked(path, create, deleteAccess, exclusiveWrite, false);
        try { return new FileStream(file, exclusiveWrite ? FileAccess.ReadWrite : create ? FileAccess.Write : FileAccess.Read); }
        catch { file.Dispose(); throw; }
    }

    internal static Identity DirectoryId(string path)
    {
        using var directory = OpenChecked(path, false, false, false, true);
        return Inspect(directory, directory: true);
    }

    internal static void DeleteEmptyDirectory(string path, Identity expected)
    {
        using var directory = OpenChecked(path, false, true, false, true);
        if (Inspect(directory, directory: true) != expected)
            throw new InvalidDataException("Staging directory replaced.");
        // FileDispositionInfo fails for a nonempty directory. Never enumerate its children.
        DeleteOpen(directory);
    }

    private static SafeFileHandle OpenChecked(string path, bool create, bool deleteAccess, bool exclusiveWrite, bool directory)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path.AsSpan(2).Contains(':') || Path.GetFullPath(path) != path ||
            path[3..].Split('\\').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')))
            throw new InvalidDataException("Expected a canonical local package path.");
        const uint openReparsePoint = 0x00200000, backupSemantics = 0x02000000;
        const uint readAttributes = 0x80, read = 0x80000000, write = 0x40000000;
        var parents = new Stack<SafeFileHandle>();
        try
        {
            var directories = new Stack<string>();
            for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
                directories.Push(parent);
            foreach (var parent in directories)
            {
                var handle = Open(parent, readAttributes, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open,
                    openReparsePoint | backupSemantics, IntPtr.Zero);
                parents.Push(handle);
                Inspect(handle, directory: true);
            }
            const uint delete = 0x00010000;
            var access = directory ? readAttributes | (deleteAccess ? delete : 0u) : exclusiveWrite ? read | write : create ? write | readAttributes | (deleteAccess ? delete : 0u) : deleteAccess ? read | delete : read;
            var file = Open(path, access, directory ? FileShare.ReadWrite : create || exclusiveWrite ? FileShare.None : FileShare.Read,
                IntPtr.Zero, create ? FileMode.CreateNew : FileMode.Open, directory ? openReparsePoint | backupSemantics : openReparsePoint, IntPtr.Zero);
            try
            {
                if (file.IsInvalid)
                    throw new IOException("Cannot open package file.", new Win32Exception(Marshal.GetLastWin32Error()));
                Inspect(file, directory);
                return file;
            }
            catch { file.Dispose(); throw; }
        }
        finally { foreach (var parent in parents) parent.Dispose(); }
    }
}
