namespace AegisSync.Presentation;

// Shared by the shell's UI-thread observers. A settings change supersedes all previous
// health requests. A failed refresh must not suppress a successful one still in flight.
internal sealed class RuntimeConfigurationUpdates(Action<RuntimeConfigurationDto> apply)
{
    private long _next;
    private long _applied;

    public Action<RuntimeConfigurationDto> BeginRead()
    {
        var request = ++_next;
        return configuration => Publish(request, configuration);
    }

    public void SettingsChanged(object? sender, RuntimeConfigurationDto configuration) =>
        Publish(++_next, configuration);

    private void Publish(long request, RuntimeConfigurationDto configuration)
    {
        if (request <= _applied) return;
        var normalized = configuration.Validate();
        _applied = request;
        apply(normalized);
    }
}
