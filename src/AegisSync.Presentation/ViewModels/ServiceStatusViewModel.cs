namespace AegisSync.Presentation;

// Backs the always-visible service status banner (UI-STATUS-003).
// Polls IOrchestratorControlClient.GetHealthAsync. Currently only checks orchestrator reachability;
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

    internal RuntimeConfigurationUpdates? ConfigurationUpdates { get; set; }

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            var publish = ConfigurationUpdates?.BeginRead();
            var health = await _client.GetHealthAsync(ct);
            OrchestratorState = string.Equals(health.RecoveryStatus, "recovering", StringComparison.OrdinalIgnoreCase)
                ? OrchestratorConnectionState.Recovering
                : string.Equals(health.RecoveryStatus, "failed", StringComparison.OrdinalIgnoreCase)
                    ? OrchestratorConnectionState.Degraded
                    : string.Equals(health.Status, "ok", StringComparison.OrdinalIgnoreCase)
                    ? OrchestratorConnectionState.Ok
                    : OrchestratorConnectionState.Degraded;
            var spools = health.EndpointReachability is { Count: > 0 } reachability
                ? $"spools {string.Join(", ", reachability.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key} ({pair.Value})"))}"
                : health.EndpointJobRoots is { Count: > 0 }
                    ? $"configured spools {string.Join(", ", health.EndpointJobRoots.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))}"
                    : "spool reachability unavailable";
            var recovery = string.IsNullOrWhiteSpace(health.RecoveryMessage)
                ? null
                : $" · {health.RecoveryMessage}";
            OrchestratorMessage = $"{health.Role} v{health.Version} · {health.OrchestratorId ?? "orchestrator"}{recovery} · {spools}";
            LastSuccessAt = DateTimeOffset.UtcNow;
            publish?.Invoke(health.Configuration ?? new());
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

// Defines the states for orchestrator connection.
public enum OrchestratorConnectionState
{
    Unknown,
    Ok,
    Recovering,
    Degraded,
    Disconnected
}
