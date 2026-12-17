using System.Runtime.InteropServices;

namespace AegisSync.Infrastructure;

// Read-only Restart Manager diagnostics. A process using the path is a candidate, not proof of ownership.
internal static class WindowsFileUsers
{
    public static string? Describe(string path)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            return null;
        try
        {
            if (new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network ||
                RmStartSession(out var session, 0, new System.Text.StringBuilder(33)) != 0)
                return null;
            try
            {
                if (RmRegisterResources(session, 1, [path], 0, IntPtr.Zero, 0, IntPtr.Zero) != 0)
                    return null;
                uint count = 0;
                if (RmGetList(session, out var needed, ref count, null, out _) != 234 || needed is 0 or > 256)
                    return null;
                var users = new ProcessInfo[needed];
                count = needed;
                if (RmGetList(session, out _, ref count, users, out _) != 0 || count == 0)
                    return null;
                return string.Join(", ", users.Take((int)Math.Min(count, 5)).Select(user =>
                    $"{user.Name} (PID {user.Id})"));
            }
            finally { RmEndSession(session); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        internal uint Id;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Started;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string Service;
        internal uint Type, Status, Session, Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmStartSession(out uint session, uint flags, [Out] System.Text.StringBuilder key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmRegisterResources(uint session, uint files, string[] paths,
        uint apps, IntPtr processes, uint services, IntPtr names);
    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmGetList(uint session, out uint needed, ref uint count,
        [In, Out] ProcessInfo[]? users, out uint reasons);
    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmEndSession(uint session);
}
