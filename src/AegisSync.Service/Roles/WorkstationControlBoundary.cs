using System.Runtime.Versioning;
using System.Security.Principal;

namespace AegisSync.Service.Roles;

// Configures the local operator channel and validates workstation and endpoint-spool ownership.
[SupportedOSPlatform("windows")]
public sealed class WorkstationControlBoundary
{
    private readonly SecurityIdentifier _orchestrator;
    private readonly SecurityIdentifier _operators;
    private readonly IReadOnlyDictionary<string, SecurityIdentifier> _endpointWriters;

    public WorkstationControlBoundary(string? operators, IReadOnlyDictionary<string, string>? endpointWriters)
    {
        using var identity = WindowsIdentity.GetCurrent();
        _orchestrator = identity.User ?? throw new InvalidOperationException("The Orchestrator process has no Windows user SID.");
        _operators = string.IsNullOrWhiteSpace(operators) ? _orchestrator : WindowsLocalControlChannel.ResolvePrincipal(operators);
        _endpointWriters = (endpointWriters ?? new Dictionary<string, string>()).ToDictionary(
            pair => pair.Key, pair => WindowsLocalControlChannel.ResolvePrincipal(pair.Value), StringComparer.OrdinalIgnoreCase);
        if (IsShared && (_endpointWriters.Count < 2 ||
            _endpointWriters.Values.Append(_orchestrator).Distinct().Count() != _endpointWriters.Count + 1 ||
            _endpointWriters.Values.Contains(_operators)))
        {
            throw new InvalidOperationException("Shared operation requires distinct Orchestrator and endpoint writer identities.");
        }
    }

    public bool IsShared => _operators != _orchestrator;

    public void Configure(WebApplicationBuilder builder, int selector)
    {
        builder.WebHost.UseNamedPipes(options =>
        {
            options.CurrentUserOnly = false;
            options.PipeSecurity = WindowsLocalControlChannel.AccessList(_orchestrator, _operators);
        });
        builder.WebHost.ConfigureKestrel(options => options.ListenNamedPipe(WindowsLocalControlChannel.PipeName(selector)));
    }

    public void RequireLocalStorage(IEnumerable<string> paths)
    {
        if (!IsShared)
            return;
        foreach (var path in paths.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase))
            WindowsArtifactWriterPolicy.RequireKnownWriters(path, _orchestrator);
    }

    public void RequireEndpointStorage(string endpointId, string root)
    {
        if (!IsShared)
            return;
        if (!_endpointWriters.TryGetValue(endpointId, out var writer))
            throw new InvalidOperationException($"Shared endpoint '{endpointId}' has no configured writer principal.");

        WindowsArtifactWriterPolicy.RequireKnownWriters(root, _orchestrator, writer);
        WindowsArtifactWriterPolicy.RequireKnownWriters(EndpointJobLayout.Incoming(root), _orchestrator, writer);
        WindowsArtifactWriterPolicy.RequireKnownWriters(Path.Combine(root, "control"), _orchestrator);
        foreach (var directory in new[] { "working", "completed", "failed" })
            WindowsArtifactWriterPolicy.RequireKnownWriters(Path.Combine(root, directory), writer, _orchestrator);
    }
}
