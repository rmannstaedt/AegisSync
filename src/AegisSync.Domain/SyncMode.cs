namespace AegisSync.Domain;

// Defines the operating modes for sync.
public enum SyncMode
{
    VerifyOnly,
    OneWayLeftToRight,
    OneWayRightToLeft,
    TwoWay
}

public static class SyncModeExtensions
{
    public static bool IsOneWay(this SyncMode mode) =>
        mode is SyncMode.OneWayLeftToRight or SyncMode.OneWayRightToLeft;

    // Verify-only retains its left/right comparison orientation.
    public static EndpointSide SourceSide(this SyncMode mode) =>
        mode == SyncMode.OneWayRightToLeft ? EndpointSide.Right : EndpointSide.Left;

    public static EndpointSide DestinationSide(this SyncMode mode) => mode.SourceSide().Opposite();

    public static EndpointSide Opposite(this EndpointSide side) => side switch
    {
        EndpointSide.Left => EndpointSide.Right,
        EndpointSide.Right => EndpointSide.Left,
        _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Unknown endpoint side.")
    };

    public static ActionReason MissingReason(this EndpointSide side) =>
        side == EndpointSide.Left ? ActionReason.MissingLeft : ActionReason.MissingRight;
}
