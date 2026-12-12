namespace AegisSync.Domain;

// Defines the operating modes for sync.
public enum SyncMode
{
    VerifyOnly,
    OneWayLeftToRight,
    OneWayRightToLeft,
    TwoWay
}
