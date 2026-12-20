using System.Globalization;

namespace AegisSync.Application;

// A child can be looked up by ID alone, including after a restart. The slot is its
// position in the committed launch, independent of user-supplied folder names or IDs.
public static class GroupedRunId
{
    private const string Separator = "-pair-";

    // Only canonical child IDs from a single committed launch share the job slot.
    public static string Launch(string runId) =>
        TryParse(runId, out var groupId, out _) ? groupId : runId;

    public static string Create(Guid requestId, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return FormattableString.Invariant($"{requestId:N}{Separator}{checked(index + 1):D3}");
    }

    public static bool TryParse(string runId, out string groupId, out string slot)
    {
        groupId = slot = "";
        var separator = runId.IndexOf(Separator, StringComparison.Ordinal);
        if (separator < 0 ||
            !Guid.TryParseExact(runId.AsSpan(0, separator), "N", out var requestId) ||
            !int.TryParse(runId.AsSpan(separator + Separator.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number < 1 || runId != Create(requestId, number - 1))
            return false;

        groupId = $"group-{requestId:N}";
        slot = runId[(separator + 1)..];
        return true;
    }
}
