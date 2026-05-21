namespace AegisSync.Application;

// Normalises a user-supplied directory path.
//
// Catches the Windows per-drive current-directory footgun where a bare drive letter ("D:")
// resolves to whatever the current directory on that drive happens to be, rather than the
// drive root. Rejects drive-relative paths ("D:foo") for the same reason — they resolve
// against the per-drive current directory, so their meaning is unpredictable.
//
// Applied at every CLI command that accepts a directory path so the rule lands consistently
// regardless of which entry point the user typed at.
public static class DirectoryPathInput
{
    public static string Normalize(string input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        var trimmed = input.Trim();

        // Bare drive letter: rewrite to drive root.
        if (IsBareDriveLetter(trimmed))
            return trimmed + Path.DirectorySeparatorChar;

        // Drive-relative path: reject. There is no single "right" interpretation we can
        // pick without surprising the user.
        if (IsDriveRelative(trimmed))
            throw new ArgumentException(
                $"Path '{input}' is drive-relative; on Windows this resolves against the " +
                $"per-drive current directory and is unpredictable. Use a rooted path like " +
                $"'{trimmed[..2]}{Path.DirectorySeparatorChar}{trimmed[2..]}'.",
                nameof(input));

        return trimmed;
    }

    private static bool IsBareDriveLetter(string s) =>
        s.Length == 2 && char.IsLetter(s[0]) && s[1] == ':';

    private static bool IsDriveRelative(string s) =>
        s.Length > 2 && char.IsLetter(s[0]) && s[1] == ':'
        && s[2] != '\\' && s[2] != '/';
}
