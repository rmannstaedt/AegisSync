namespace AegisSync.Application;

// BR-COMPARE-003: Checksum compare uses relative path + size + content checksum.
// Identical checksum with different size is a safety error — either a hash collision,
// a manifest corruption, or tampering. Treat it as a hard failure (SR-FILE).
public sealed class ChecksumComparer
{
    // Missing or differently sized counterparts are already conclusive without opening either file.
    internal static ManifestFileEntry[] Counterparts(
        IReadOnlyDictionary<RelativeFilePath, ManifestFileEntry> current,
        IReadOnlyDictionary<RelativeFilePath, ManifestFileEntry> other) =>
        current.Values.Where(file => other.TryGetValue(file.RelativePath, out var counterpart) &&
                file.SizeBytes == counterpart.SizeBytes)
            .OrderBy(file => file.RelativePath.Value, StringComparer.OrdinalIgnoreCase).ToArray();

    public DiffResult Compare(
        IEnumerable<ManifestFileEntry> left,
        IEnumerable<ManifestFileEntry> right) =>
        ManifestComparison.CompareEntries(left, right, CompareMode.Checksum, ClassifyPair);

    private static DiffKind ClassifyPair(ManifestFileEntry l, ManifestFileEntry r)
    {
        var sameSize = l.SizeBytes == r.SizeBytes;
        var comparableAlgorithm = l.ChecksumAlgorithm is null || r.ChecksumAlgorithm is null ||
            string.Equals(l.ChecksumAlgorithm, r.ChecksumAlgorithm, StringComparison.OrdinalIgnoreCase);
        var sameChecksum = comparableAlgorithm && !string.IsNullOrWhiteSpace(l.Checksum) &&
            string.Equals(l.Checksum, r.Checksum, StringComparison.OrdinalIgnoreCase);

        if (sameChecksum && !sameSize)
        {
            throw new InvalidOperationException(
                $"Safety error: '{l.RelativePath.Value}' has identical checksums but different sizes " +
                $"(left={l.SizeBytes}, right={r.SizeBytes}). Possible collision, manifest corruption, or tampering.");
        }

        if (!sameSize)
            return DiffKind.Different;

        // Same-size counterparts need content evidence even when modified times differ.
        if (string.IsNullOrWhiteSpace(l.Checksum) || string.IsNullOrWhiteSpace(r.Checksum))
        {
            throw new InvalidOperationException(
                $"Checksum compare requires both sides to have checksums; '{l.RelativePath.Value}' is missing one. " +
                $"Re-scan with --hash.");
        }

        if (!comparableAlgorithm)
            throw new InvalidOperationException($"Checksum compare requires matching checksum algorithms for '{l.RelativePath.Value}'. Re-scan with --hash.");

        return sameChecksum ? DiffKind.Same : DiffKind.Different;
    }
}
