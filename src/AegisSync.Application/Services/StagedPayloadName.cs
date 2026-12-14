namespace AegisSync.Application;

// SR-STAGE-002/003: staged files use a reserved AegisSync suffix and never plain '.part' semantics.
// Artifact ownership and the approved path distinguish a payload from ordinary files.
public static class StagedPayloadName
{
    public const string Suffix = ".aegissync-part";

    public static string Generate(string runId, string actionId, RelativeFilePath finalRelativePath)
    {
        if (string.IsNullOrWhiteSpace(runId)) throw new ArgumentException("runId required", nameof(runId));
        if (string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException("actionId required", nameof(actionId));

        var sanitized = Sanitize(finalRelativePath.Value);
        var name = $"{Sanitize(runId)}.{Sanitize(actionId)}.{sanitized}{Suffix}";
        // Keep existing short paths stable and reserve space for the receiver's overwrite backup.
        if (EndpointFinalization.BackupPath(name).Length <= 255)
            return name;

        var identity = $"{runId.Length}:{runId}{actionId.Length}:{actionId}{finalRelativePath.Value}";
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity));
        return Convert.ToHexStringLower(digest) + Suffix;
    }

    public static bool HasReservedSuffix(string fileName) =>
        fileName.EndsWith(Suffix, StringComparison.Ordinal);

    // Keep an isolated, bounded file name beside the final file, even for long relative paths.
    public static string GenerateDiagnostic(string runId, string actionId)
    {
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(actionId));
        return $"{Sanitize(runId)}.{Convert.ToHexStringLower(digest)}{Suffix}";
    }

    private static string Sanitize(string input)
    {
        var sb = new System.Text.StringBuilder(input.Length);
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '/', '\\' };
        foreach (var ch in input)
        {
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        }
        return sb.ToString();
    }
}
