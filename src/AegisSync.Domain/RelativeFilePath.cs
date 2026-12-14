namespace AegisSync.Domain;

// Carries a root-relative name in the format shared by plans, manifests and endpoint records.
public sealed record RelativeFilePath : IComparable<RelativeFilePath>
{
    public string Value { get; }
    public static RelativeFilePath ConfiguredRoot { get; } = new(".");

    private RelativeFilePath(string value) => Value = value;

    // Trust boundary for path safety. Relative paths must not encode an absolute root,
    // a Windows drive letter, a UNC share, or an NTFS alternate data stream — any of which
    // could let a marker or plan smuggle an unintended target through code that combines
    // a root with a "relative" path.
    public static RelativeFilePath Parse(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // A filesystem-derived name can begin with a space. Separator normalization preserves its spelling.
        var normalized = path.Replace('\\', '/');

        // Leading slash → absolute root or UNC (e.g. "\\server\share\file" → "//server/share/file").
        if (normalized.StartsWith('/'))
            throw new ArgumentException(
                "Relative path must not start with a slash (absolute roots and UNC shares are not allowed).",
                nameof(path));

        var segments = normalized.Split('/');
        foreach (var segment in segments)
        {
            if (segment is "" or "." or "..")
                throw new ArgumentException(
                    $"Relative path contains an invalid segment '{segment}'.", nameof(path));

            // A colon in any segment catches:
            //   - Drive letters at the start: "C:\foo" → segment "C:"
            //   - Drive-relative paths: "C:foo.txt" → segment "C:foo.txt"
            //   - NTFS alternate data streams: "file.txt:stream" → segment "file.txt:stream"
            // The colon is also an invalid filename character on Windows, so rejecting it
            // here keeps RelativeFilePath aligned with NTFS legality.
            if (segment.Contains(':'))
                throw new ArgumentException(
                    $"Relative path segment '{segment}' contains ':' " +
                    $"(drive letters and alternate data streams are not allowed in relative paths).",
                    nameof(path));
        }

        return new RelativeFilePath(normalized);
    }

    // Case-insensitive equality matches Windows NTFS semantics.
    public bool Equals(RelativeFilePath? other) =>
        other is not null && StringComparer.OrdinalIgnoreCase.Equals(Value, other.Value);

    public override int GetHashCode() =>
        StringComparer.OrdinalIgnoreCase.GetHashCode(Value);

    public int CompareTo(RelativeFilePath? other) =>
        other is null ? 1 : StringComparer.OrdinalIgnoreCase.Compare(Value, other.Value);

    public override string ToString() => Value;
}
