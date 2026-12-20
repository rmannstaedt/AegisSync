using System.Diagnostics;

namespace AegisSync.Application;

// This in-memory hold spans the gated attempt and any retry delays. A
// committed receipt always wins, and durable queue and job checks still run on retry.
internal sealed class AdmissionRecordWait
{
    private readonly object _sync = new();
    private string? _owner;
    private string? _fingerprint;
    private int _waiters;
    private long? _lastRetry;
    private readonly Dictionary<string, Attempt> _attempts = new(StringComparer.Ordinal);

    // Identical requests in flight must observe the same decision. A waiting caller can
    // disconnect independently, but cannot trigger a second attempt after a refusal.
    internal async Task<SubmitGroupResultDto> ShareAsync(string id, string fingerprint,
        Func<Task<SubmitGroupResultDto>> admit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Attempt attempt;
        bool owner;
        lock (_sync)
        {
            owner = !_attempts.TryGetValue(id, out var current);
            if (current is not null && current.Fingerprint != fingerprint)
                throw new JobAdmissionException("request-content-changed",
                    "This request ID is processing different content.", isConflict: true);
            attempt = current ?? (_attempts[id] = new Attempt(fingerprint));
        }
        if (!owner) return await attempt.Result.Task.WaitAsync(ct);
        try
        {
            attempt.Result.SetResult(await admit());
        }
        catch (OperationCanceledException ex) { attempt.Result.SetCanceled(ex.CancellationToken); }
        catch (Exception ex) { attempt.Result.SetException(ex); }
        finally
        {
            lock (_sync) _attempts.Remove(id);
        }
        return await attempt.Result.Task;
    }

    // One result belongs to one exact request during an in-flight admission.
    private sealed class Attempt(string fingerprint)
    {
        internal string Fingerprint { get; } = fingerprint;
        internal TaskCompletionSource<SubmitGroupResultDto> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // This is a transport liveness hint. Only a durable receipt proves admission.
    internal bool IsRetrying(string groupId)
    {
        lock (_sync)
            return _owner == groupId && _lastRetry is { } retry &&
                Stopwatch.GetElapsedTime(retry) < TimeSpan.FromSeconds(30);
    }

    internal void CheckOwner(string groupId, string fingerprint)
    {
        lock (_sync)
        {
            if (_owner is not null && _owner != groupId)
                throw new JobAdmissionException("job-active",
                    "Another approved submission is waiting for a locked record.", isConflict: true);
            if (_owner == groupId && _fingerprint != fingerprint)
                throw new JobAdmissionException("request-content-changed",
                    "This request ID is waiting for different group content.", isConflict: true);
        }
    }

    internal async Task<SubmitGroupResultDto> RunAsync(string groupId, string fingerprint, int minutes,
        Func<Action, Task<SubmitGroupResultDto>> admit, CancellationToken ct)
    {
        var starts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var held = false;
        void Reserve()
        {
            if (held) return;
            lock (_sync)
            {
                CheckOwner(groupId, fingerprint);
                _owner = groupId;
                _fingerprint = fingerprint;
                _waiters++;
                held = true;
            }
        }

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try { return await admit(Reserve); }
                catch (FileBusyException ex)
                {
                    Reserve();
                    starts.TryAdd(ex.FilePath, Stopwatch.GetTimestamp());
                    if (Stopwatch.GetElapsedTime(starts[ex.FilePath]) >= TimeSpan.FromMinutes(minutes))
                        throw;
                    lock (_sync) _lastRetry = Stopwatch.GetTimestamp();
                    // The previous attempt has disposed its setup lease.
                    await Task.Delay(FileBusyException.RecordInterval, ct);
                }
            }
        }
        finally
        {
            if (held)
            {
                lock (_sync)
                    if (--_waiters == 0)
                    {
                        _owner = _fingerprint = null;
                        _lastRetry = null;
                    }
            }
        }
    }
}
