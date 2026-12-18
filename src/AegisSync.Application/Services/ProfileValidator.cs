namespace AegisSync.Application;

// Static structural validation of a profile. Does not touch the filesystem;
// the preflight service does I/O checks.
public static class ProfileValidator
{
    public static IReadOnlyList<PreflightCheckResult> Validate(SyncProfile profile)
    {
        var results = new List<PreflightCheckResult>();

        if (profile.SchemaVersion != SyncProfile.CurrentSchemaVersion)
            results.Add(new PreflightCheckResult(PreflightSeverity.Error, "PROFILE_SCHEMA_UNSUPPORTED",
                $"Unsupported profile schema version '{profile.SchemaVersion}'.", "profile.schemaVersion"));

        if (string.IsNullOrWhiteSpace(profile.Id))
        {
            results.Add(new PreflightCheckResult(
                PreflightSeverity.Error, "PROFILE_NO_ID", "Profile has no Id."));
        }

        if (profile.FolderPairs.Count == 0)
        {
            results.Add(new PreflightCheckResult(
                PreflightSeverity.Warning, "PROFILE_NO_PAIRS",
                "Profile has no folder pairs; nothing to sync."));
        }

        // Duplicate folder-pair IDs.
        var duplicateIds = profile.FolderPairs
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => !string.IsNullOrWhiteSpace(g.Key) && g.Count() > 1)
            .Select(g => g.Key);
        foreach (var dupId in duplicateIds)
        {
            results.Add(new PreflightCheckResult(
                PreflightSeverity.Error, "PROFILE_DUPLICATE_PAIR_ID",
                $"Duplicate folder-pair Id '{dupId}'.", Subject: dupId));
        }

        // Per-pair checks.
        foreach (var pair in profile.FolderPairs)
        {
            if (pair.IsEnabled && !ManagedEndpointRoles.MatchesConfiguredPair(pair))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PROFILE_PAIR_ENDPOINTS_UNSUPPORTED",
                    $"Folder pair '{pair.Id}' must use FIREBIRD on the left and AEGIS on the right.",
                    Subject: pair.Id));
            }

            if (string.IsNullOrWhiteSpace(pair.Id))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PROFILE_PAIR_NO_ID",
                    "Folder pair has no Id."));
            }

            if (string.IsNullOrWhiteSpace(pair.LeftPath) || string.IsNullOrWhiteSpace(pair.RightPath))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PROFILE_PAIR_EMPTY_PATH",
                    $"Folder pair '{pair.Id}' has empty path(s).", Subject: pair.Id));
                continue;
            }

            if (PathsEqual(pair.LeftPath, pair.RightPath))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PROFILE_PAIR_SAME_PATHS",
                    $"Folder pair '{pair.Id}' has identical left and right paths.",
                    Subject: pair.Id));
            }
            else if (IsNestedUnder(pair.LeftPath, pair.RightPath))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PROFILE_PAIR_LEFT_INSIDE_RIGHT",
                    $"Folder pair '{pair.Id}': left path is nested inside right path.",
                    Subject: pair.Id));
            }
            else if (IsNestedUnder(pair.RightPath, pair.LeftPath))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PROFILE_PAIR_RIGHT_INSIDE_LEFT",
                    $"Folder pair '{pair.Id}': right path is nested inside left path.",
                    Subject: pair.Id));
            }
        }

        return results;
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    // Returns true when `inner` lies strictly inside `outer`.
    private static bool IsNestedUnder(string inner, string outer)
    {
        var n1 = Normalize(inner);
        var n2 = Normalize(outer);
        if (n1.Length <= n2.Length) return false;
        if (!n1.StartsWith(n2, StringComparison.OrdinalIgnoreCase)) return false;
        // Must be a directory boundary.
        return n1[n2.Length] == Path.DirectorySeparatorChar
            || n1[n2.Length] == Path.AltDirectorySeparatorChar;
    }

    private static string Normalize(string path)
    {
        var full = Path.IsPathRooted(path) ? path : Path.GetFullPath(path);
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
