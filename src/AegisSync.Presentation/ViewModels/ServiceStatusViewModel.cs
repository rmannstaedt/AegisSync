namespace AegisSync.Presentation;

// Backs the always-visible service status banner (UI-STATUS-003).
// Polls IOrchestratorControlClient.GetHealthAsync. For Phase 8 we only check orchestrator reachability;
// endpoint reachability is reported via job activity (we don't yet have an HTTP endpoint role).
public partial class ServiceStatusViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;

    [ObservableProperty]
    private OrchestratorConnectionState _orchestratorState = OrchestratorConnectionState.Unknown;

    [ObservableProperty]
    private string? _orchestratorMessage;

    [ObservableProperty]
    private DateTimeOffset? _lastSuccessAt;

    public ServiceStatusViewModel(IOrchestratorControlClient client) => _client = client;

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            var health = await _client.GetHealthAsync(ct);
            OrchestratorState = string.Equals(health.Status, "ok", StringComparison.OrdinalIgnoreCase)
                ? OrchestratorConnectionState.Ok
                : OrchestratorConnectionState.Degraded;
            var endpoints = health.EndpointJobRoots is { Count: > 0 }
                ? $"endpoints {string.Join(", ", health.EndpointJobRoots.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))}"
                : "endpoints not reported";
            OrchestratorMessage = $"{health.Role} v{health.Version} · {health.OrchestratorId ?? "orchestrator"} · {endpoints}";
            LastSuccessAt = DateTimeOffset.UtcNow;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            OrchestratorState = OrchestratorConnectionState.Disconnected;
            OrchestratorMessage = ex.Message;
        }
    }
}

public enum OrchestratorConnectionState
{
    Unknown,
    Ok,
    Degraded,
    Disconnected
}
