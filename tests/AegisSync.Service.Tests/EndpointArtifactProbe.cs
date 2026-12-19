using System.Reflection;
using System.Runtime.ExceptionServices;

namespace AegisSync.Service.Tests;

// Place deterministic barriers around real spool writes without replacing serialization or atomic publication.
public class EndpointArtifactProbe : DispatchProxy
{
    private readonly JsonEndpointWorkArtifactStore _store = new();
    public Func<EndpointWorkItemState, bool, Task>? ObserveMismatch { get; set; }
    public Action<EndpointWorkRequest>? AfterPublication { get; set; }
    public Action<string>? BeforeProgressRead { get; set; }
    public Action<string>? BeforeResultProbe { get; set; }
    public Func<string, bool>? UnavailableItem { get; set; }

    public static IEndpointWorkArtifactStore CreateStore(out EndpointArtifactProbe probe)
    {
        var store = Create<IEndpointWorkArtifactStore, EndpointArtifactProbe>();
        probe = (EndpointArtifactProbe)store;
        return store;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(IEndpointWorkArtifactStore.ResultExists) &&
            args is [string resultPath])
            BeforeResultProbe?.Invoke(resultPath);
        if (targetMethod.Name == nameof(IEndpointWorkArtifactStore.TryReadItemStateAsync) &&
            args is [string itemPath, CancellationToken] && UnavailableItem?.Invoke(itemPath) == true)
            return Task.FromResult<EndpointWorkItemState?>(null);
        if (targetMethod!.Name == nameof(IEndpointWorkArtifactStore.ReadProgressAsync) &&
            args is [string progress, CancellationToken])
            BeforeProgressRead?.Invoke(progress);
        if (targetMethod!.Name == nameof(IEndpointWorkArtifactStore.WriteRequestAsync) &&
            args is [EndpointWorkRequest request, string spoolPath, CancellationToken token] &&
            Path.GetFileName(Path.GetDirectoryName(spoolPath)) == Path.GetFileName(EndpointJobLayout.Incoming("root")) &&
            AfterPublication is { } published)
            return PublishAsync(request, spoolPath, token, published);
        if (targetMethod!.Name == nameof(IEndpointWorkArtifactStore.WriteItemStateAsync) &&
            args is [EndpointWorkItemState { Status: EndpointWorkItemStatus.DestinationVerificationFailed } state,
                string path, CancellationToken ct] && ObserveMismatch is { } observe)
            return WriteMismatchAsync(state, path, ct, observe);
        try { return targetMethod.Invoke(_store, args); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Throw(ex.InnerException);
            throw;
        }
    }

    private async Task PublishAsync(EndpointWorkRequest request, string path, CancellationToken ct,
        Action<EndpointWorkRequest> published)
    {
        await _store.WriteRequestAsync(request, path, ct);
        published(request);
    }

    private async Task WriteMismatchAsync(EndpointWorkItemState state, string path, CancellationToken ct,
        Func<EndpointWorkItemState, bool, Task> observe)
    {
        await observe(state, false);
        await _store.WriteItemStateAsync(state, path, ct);
        await observe(state, true);
    }
}
