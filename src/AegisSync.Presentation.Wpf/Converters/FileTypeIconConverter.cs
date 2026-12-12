using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;

namespace AegisSync.Presentation.Wpf.Converters;

// Projects file and folder markers into WPF shell icons.
public sealed class FileTypeIconConverter : IValueConverter
{
    private const string FolderIconKey = "<folder>";
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var extension = IsFolderIconRequest(parameter) ? FolderIconKey : GetExtension(value as string);
        return Cache.GetOrAdd(extension, LoadShellIcon);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        DependencyProperty.UnsetValue;

    private static string GetExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return ".file";

        var extension = Path.GetExtension(fileName.Trim());
        if (!string.IsNullOrWhiteSpace(extension))
            return extension;

        var trimmed = fileName.Trim();
        return trimmed.StartsWith(".", StringComparison.Ordinal) ? trimmed : ".file";
    }

    private static bool IsFolderIconRequest(object? parameter) =>
        parameter is string text
        && (string.Equals(text, "Folder", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "Directory", StringComparison.OrdinalIgnoreCase));

    private static ImageSource? LoadShellIcon(string cacheKey)
    {
        var isFolder = string.Equals(cacheKey, FolderIconKey, StringComparison.Ordinal);
        var shellPath = isFolder ? "folder" : cacheKey;
        var attributes = isFolder ? FileAttributeDirectory : FileAttributeNormal;

        var result = SHGetFileInfo(
            shellPath,
            attributes,
            out var info,
            (uint)Marshal.SizeOf<SHFILEINFO>(),
            ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes);

        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            return null;

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.hIcon,
                Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(16, 16));
            source.Freeze();
            return source;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        out SHFILEINFO psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    // Matches the Windows shell structure used to obtain icon information.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }
}
