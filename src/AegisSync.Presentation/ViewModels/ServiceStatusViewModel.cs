namespace AegisSync.Presentation;

// Backs the always-visible service status banner (UI-STATUS-003).
// Polls IOrchestratorControlClient.GetHealthAsync. For Phase 8 we only check orchestrator reachability;
// endpoint reachability is reported via job activity (we don't yet have an HTTP endpoint role).
public partial class ServiceStatusViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;

    [ObservableProperty]
    private MasterConnectionState _masterState = MasterConnectionState.Unknown;

    [ObservableProperty]
    private string? _masterMessage;

    [ObservableProperty]
    private DateTimeOffset? _lastSuccessAt;

    public ServiceStatusViewModel(IOrchestratorControlClient client) => _client = client;

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            var health = await _client.GetHealthAsync(ct);
            MasterState = string.Equals(health.Status, "ok", StringComparison.OrdinalIgnoreCase)
                ? MasterConnectionState.Ok
                : MasterConnectionState.Degraded;
            var trust = health.ReadyMarkerSigningEnabled
                ? $"pairing {health.MasterId}->{health.EndpointId} key {health.KeyId}"
                : "pairing not configured";
            MasterMessage = $"{health.Role} v{health.Version} · {trust}";
            LastSuccessAt = DateTimeOffset.UtcNow;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            MasterState = MasterConnectionState.Disconnected;
            MasterMessage = ex.Message;
        }
    }
}

public enum MasterConnectionState
{
    Unknown,
    Ok,
    Degraded,
    Disconnected
}
