namespace AegisSync.Domain;

// Defines the source and destination roles supported by managed one-way runs.
public static class ManagedEndpointRoles
{
    public const string SourceId = "firebird";
    public const string DestinationId = "aegis";

    public static EndpointIdentity Source { get; } = EndpointIdentity.Parse(SourceId);
    public static EndpointIdentity Destination { get; } = EndpointIdentity.Parse(DestinationId);

    public static bool Matches(string? left, string? right) =>
        string.Equals(left, SourceId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(right, DestinationId, StringComparison.OrdinalIgnoreCase);

    public static bool MatchesConfiguredPair(FolderPair pair) =>
        Matches(string.IsNullOrWhiteSpace(pair.LeftEndpointId) ? SourceId : pair.LeftEndpointId.Trim(),
            string.IsNullOrWhiteSpace(pair.RightEndpointId) ? DestinationId : pair.RightEndpointId.Trim());
}
