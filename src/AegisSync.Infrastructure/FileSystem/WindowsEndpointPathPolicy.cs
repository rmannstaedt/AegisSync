using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AegisSync.Infrastructure;

// Pins Windows payload paths and verifies each opened component against the applicable root scope.
public sealed class WindowsEndpointPathPolicy(IEnumerable<string> roots) : IPathAllowlist
{
    private readonly PathAllowlist _lexical = new(roots);

    public IReadOnlyList<string> AllowedRoots => _lexical.AllowedRoots;
    public bool RestrictedModeEnabled => true;

    public bool IsAllowed(string absolutePath)
    {
        try
        {
            using var pins = Pin(absolutePath, holdLeaf: false);
            return true;
        }
        catch (FileBusyException) { throw; }
        catch (FileStorageUnavailableException) { throw; }
        catch (IOException ex) when (FileContention.IsLock(ex)) { throw new FileBusyException(absolutePath, ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    // The caller holds the returned handles until path-based I/O can no longer traverse these components.
    public IDisposable Pin(string absolutePath, bool holdLeaf, bool createParents = false)
    {
        if (!OperatingSystem.IsWindows() || !_lexical.IsAllowed(absolutePath) ||
            absolutePath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            absolutePath.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new UnauthorizedAccessException($"Path '{absolutePath}' is outside the verified endpoint roots.");

        var full = Path.GetFullPath(absolutePath);
        var root = Path.GetPathRoot(full)!;
        var parts = full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var pins = new HandleSet();
        try
        {
            var current = root;
            pins.Add(OpenVerified(current) ?? throw new DirectoryNotFoundException(current));
            for (var index = 0; index < parts.Length; index++)
            {
                var leaf = index == parts.Length - 1;
                var part = parts[index];
                if (part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':'))
                    throw new UnauthorizedAccessException($"Path '{absolutePath}' uses an ambiguous Windows name.");

                current = Path.Combine(current, part);
                var handle = OpenVerified(current);
                if (handle is null && createParents && !leaf)
                {
                    Directory.CreateDirectory(current);
                    handle = OpenVerified(current) ?? throw new DirectoryNotFoundException(current);
                }
                if (handle is null)
                    break;
                if (leaf && !holdLeaf)
                    handle.Dispose();
                else
                    pins.Add(handle);
            }
            return pins;
        }
        catch (IOException ex) when (SystemFileSystem.IsStorageUnavailable(ex, full))
        {
            pins.Dispose();
            throw new FileStorageUnavailableException(ex);
        }
        catch
        {
            pins.Dispose();
            throw;
        }
    }

    public FileStream OpenPayload(string path, bool write, int bufferSize)
    {
        const uint genericRead = 0x80000000;
        const uint genericWrite = 0x40000000;
        const uint openReparsePointAsynchronous = 0x00200000 | 0x40000000;
        var handle = CreateFile(WindowsNativePath.ForFileIo(path), write ? genericWrite | 0x80 : genericRead,
            write ? FileShare.None : FileShare.Read, IntPtr.Zero,
            write ? 4u : 3u, openReparsePointAsynchronous, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid)
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                if (error.NativeErrorCode is 32 or 33)
                    throw new FileBusyException(path, error);
                throw new IOException($"Could not open payload '{path}'.", error);
            }
            VerifyHandle(handle, path);
            if (!GetFileInformationByHandleEx(handle, 1, out var information, Marshal.SizeOf<StandardFileInfo>()) ||
                information.NumberOfLinks != 1)
                throw new UnauthorizedAccessException($"A unique file object cannot be established for '{path}'.");
            var stream = new FileStream(handle, write ? FileAccess.Write : FileAccess.Read, bufferSize, isAsync: true);
            if (write)
            {
                try { stream.SetLength(0); }
                catch { stream.Dispose(); throw; }
            }
            return stream;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle? OpenVerified(string path)
    {
        const uint readAttributes = 0x80;
        const uint openExisting = 3;
        const uint openDirectoryWithoutFollowingReparsePoints = 0x02000000 | 0x00200000;
        var handle = CreateFile(WindowsNativePath.ForFileIo(path), readAttributes, FileShare.Read, IntPtr.Zero,
            openExisting, openDirectoryWithoutFollowingReparsePoints, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                if (error is 2 or 3)
                {
                    handle.Dispose();
                    return null;
                }
                if (error is 32 or 33)
                    throw new FileBusyException(path, new Win32Exception(error));
                throw new IOException($"Could not establish the Windows identity of '{path}'.", new Win32Exception(error));
            }
            VerifyHandle(handle, path);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static void VerifyHandle(SafeFileHandle handle, string path)
    {
        if ((File.GetAttributes(handle) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"Restricted path '{path}' contains a reparse point.");

        var name = new StringBuilder(512);
        var size = GetFinalPathNameByHandle(handle, name, (uint)name.Capacity, 0);
        if (size >= name.Capacity)
        {
            name.EnsureCapacity(checked((int)size + 1));
            size = GetFinalPathNameByHandle(handle, name, (uint)name.Capacity, 0);
        }
        if (size == 0 || size >= name.Capacity ||
            !string.Equals(NormalizeDevicePrefix(name.ToString()).TrimEnd('\\'), Path.GetFullPath(path).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException($"The resolved identity of restricted path '{path}' could not be established.");
    }

    private static string NormalizeDevicePrefix(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path[8..] :
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;

    // Keeps verified path components open until their filesystem operation has finished.
    private sealed class HandleSet : IDisposable
    {
        private readonly List<SafeFileHandle> _handles = [];
        public void Add(SafeFileHandle handle) => _handles.Add(handle);
        public void Dispose()
        {
            foreach (var handle in _handles)
                handle.Dispose();
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string path, uint access, FileShare shares, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(
        SafeFileHandle handle, StringBuilder path, uint length, uint flags);

    // Receives link and file-type information for an opened Windows object.
    [StructLayout(LayoutKind.Sequential)]
    private struct StandardFileInfo
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle handle, int informationClass, out StandardFileInfo info, int size);
}
