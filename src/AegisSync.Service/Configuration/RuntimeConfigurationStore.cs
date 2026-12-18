using System.Text.Json.Nodes;

namespace AegisSync.Service.Configuration;

// Validates and persists runtime options before publishing them to active policy readers.
public sealed class RuntimeConfigurationStore :
    IRunTimingProvider,
    IPlanSafetyGuardOptionsProvider,
    IDestinationSpaceSchedulerOptionsProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly object _gate = new();
    private readonly string _configPath;
    private RuntimeConfigurationDto _current;

    public RuntimeConfigurationStore(string configPath, RuntimeConfigurationDto initialConfiguration)
    {
        _configPath = configPath;
        _current = initialConfiguration.Validate() with { Revision = Guid.NewGuid().ToString("N") };
    }

    public PlanSafetyGuardOptions PlanSafetyOptions => GetSnapshot().PlanSafety;
    public (int RecoveryHours, WaitLimits Waits) GetRunTiming()
    {
        var current = GetSnapshot();
        return (current.RecoveryHours, current.Waits);
    }
    public DestinationSpaceSchedulerOptions DestinationSpaceOptions => GetSnapshot().DestinationSpace;

    public RuntimeConfigurationDto GetSnapshot()
    {
        lock (_gate)
        {
            return _current;
        }
    }

    public RuntimeConfigurationDto? Update(RuntimeConfigurationDto configuration, CancellationToken ct = default)
    {
        var normalized = configuration.Validate();
        lock (_gate)
        {
            if (!string.Equals(normalized.Revision, _current.Revision, StringComparison.Ordinal))
                return null;

            var updated = normalized with { Revision = Guid.NewGuid().ToString("N") };
            Persist(updated, ct);
            _current = updated;
            return updated;
        }
    }

    private void Persist(RuntimeConfigurationDto configuration, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var directory = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var root = LoadExistingRoot();
        root["recoveryHours"] = configuration.RecoveryHours;
        root["waits"] = JsonSerializer.SerializeToNode(configuration.Waits, JsonOptions);
        root["planSafety"] = JsonSerializer.SerializeToNode(configuration.PlanSafety, JsonOptions);
        root["destinationSpace"] = JsonSerializer.SerializeToNode(configuration.DestinationSpace, JsonOptions);
        root["userInterface"] = JsonSerializer.SerializeToNode(configuration.UserInterface, JsonOptions);

        var tempPath = _configPath + ".tmp";
        File.WriteAllText(tempPath, root.ToJsonString(JsonOptions));
        File.Move(tempPath, _configPath, overwrite: true);
    }

    private JsonObject LoadExistingRoot()
    {
        if (!File.Exists(_configPath))
            return new JsonObject();

        var node = JsonNode.Parse(File.ReadAllText(_configPath));
        if (node is JsonObject obj)
            return obj;

        throw new InvalidDataException("Service configuration must be a JSON object.");
    }
}
