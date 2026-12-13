namespace AegisSync.Infrastructure;

// Formats long paths for native file APIs after callers validate the ordinary Windows path.
internal static class WindowsNativePath
{
    private const int LegacyPathLimit = 260;

    public static string ForFileIo(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (fullPath.Length < LegacyPathLimit ||
            fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
            return fullPath;

        return fullPath.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + fullPath[2..]
            : @"\\?\" + fullPath;
    }
}
