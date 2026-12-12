using System.Runtime.CompilerServices;

namespace AegisSync.Application.Tests;

// Provides a controllable action event log so the test can exercise its caller in isolation.
public sealed class FakeActionEventLog : IActionEventLog
{
    public List<ActionEvent> Events { get; } = [];

    public Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default)
    {
        Events.Add(ev);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<ActionEvent> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var ev in Events)
        {
            yield return ev;
            await Task.Yield();
        }
    }
}
