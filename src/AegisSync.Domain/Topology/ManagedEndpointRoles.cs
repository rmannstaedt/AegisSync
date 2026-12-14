namespace AegisSync.Domain;

// Binds the two display sides to their managed endpoint identities.
public static class ManagedEndpointRoles
{
    public const string LeftId = "firebird";
    public const string RightId = "aegis";

    public static EndpointIdentity Left { get; } = EndpointIdentity.Parse(LeftId);
    public static EndpointIdentity Right { get; } = EndpointIdentity.Parse(RightId);

    public static EndpointIdentity ForSide(EndpointSide side) => side switch
    {
        EndpointSide.Left => Left,
        EndpointSide.Right => Right,
        _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Unknown endpoint side.")
    };

    public static bool Matches(string? left, string? right) =>
        string.Equals(left, LeftId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(right, RightId, StringComparison.OrdinalIgnoreCase);

    public static bool MatchesConfiguredPair(FolderPair pair) =>
        Matches(string.IsNullOrWhiteSpace(pair.LeftEndpointId) ? LeftId : pair.LeftEndpointId.Trim(),
            string.IsNullOrWhiteSpace(pair.RightEndpointId) ? RightId : pair.RightEndpointId.Trim());
}
