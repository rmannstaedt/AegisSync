namespace AegisSync.Domain;

public sealed record RelativeFilePath : IComparable<RelativeFilePath>
{
    public string Value { get; }

    private RelativeFilePath(string value) => Value = value;

    public static RelativeFilePath Parse(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var normalized = path.Replace('\\', '/').Trim();

        if (normalized.StartsWith('/'))
            throw new ArgumentException(
                "Relative path must not start with a slash.", nameof(path));

        var segments = normalized.Split('/');
        foreach (var segment in segments)
        {
            if (segment is "" or "." or "..")
                throw new ArgumentException(
                    $"Relative path contains an invalid segment '{segment}'.", nameof(path));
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
