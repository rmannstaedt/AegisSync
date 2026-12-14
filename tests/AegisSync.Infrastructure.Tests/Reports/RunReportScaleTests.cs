using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace AegisSync.Infrastructure.Tests;

// Exercises projection and formatting separately from disk and endpoint transport speed.
public sealed class RunReportScaleTests(ITestOutputHelper output)
{
    [Fact]
    public async Task StreamedReportsMatchRenderedEvidenceAndObserveCancellation()
    {
        var actions = Enumerable.Range(0, 500).Select(i => new SyncAction
        {
            ActionId = $"act-{i}", RelativePath = RelativeFilePath.Parse($"data/{i}.bin"),
            Type = SyncActionType.CopyNew, Reason = ActionReason.MissingRight
        }).ToArray();
        var job = new JobHandle
        {
            RunId = "stream", JobFolder = "stream", EventLog = new History(actions),
            Metadata = new JobMetadata { RunId = "stream", CreatedAt = DateTimeOffset.UtcNow },
            Plan = new SyncPlan { Actions = actions, SyncMode = SyncMode.OneWayLeftToRight }
        };
        var ct = TestContext.Current.CancellationToken;
        var report = await new ReportBuilder(new SystemClock()).BuildAsync(job, ct);
        foreach (var writer in new IRunReportWriter[] { new MarkdownReportWriter(), new JsonReportWriter() })
        {
            using var stream = new MemoryStream();
            await writer.WriteAsync(report, stream, ct);
            stream.Position = 0;
            using var reader = new StreamReader(stream);
            Assert.Equal(writer.Render(report), await reader.ReadToEndAsync(ct));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                writer.WriteAsync(report, Stream.Null, new CancellationToken(canceled: true)));
        }
    }

    [PerformanceFact]
    public async Task LargeReportsPreserveCountsAndProof()
    {
        foreach (var count in new[] { 10_000, 100_000, 500_000 })
            await MeasureAsync(count, TestContext.Current.CancellationToken);
    }

    private async Task MeasureAsync(int count, CancellationToken ct)
    {
        var actions = Enumerable.Range(0, count).Select(i => new SyncAction
        {
            ActionId = $"act-{i}", RelativePath = RelativeFilePath.Parse($"data/{i}.bin"),
            Type = SyncActionType.CopyNew, Reason = ActionReason.MissingRight
        }).ToArray();
        var events = new History(actions);
        var job = new JobHandle
        {
            RunId = "scale", JobFolder = "scale", EventLog = events,
            Metadata = new JobMetadata { RunId = "scale", CreatedAt = DateTimeOffset.UtcNow },
            Plan = new SyncPlan { Actions = actions, SyncMode = SyncMode.OneWayLeftToRight }
        };
        var before = GC.GetTotalAllocatedBytes();
        var timer = Stopwatch.StartNew();
        var report = await new ReportBuilder(new SystemClock()).BuildAsync(job, ct);
        await new MarkdownReportWriter().WriteAsync(report, Stream.Null, ct);
        await new JsonReportWriter().WriteAsync(report, Stream.Null, ct);
        Assert.Equal(1, events.Reads);
        timer.Stop();
        using var process = Process.GetCurrentProcess();
        output.WriteLine($"rows={count} passes={events.Reads} ms={timer.ElapsedMilliseconds} " +
            $"allocatedMiB={(GC.GetTotalAllocatedBytes() - before) >> 20} peakMiB={process.PeakWorkingSet64 >> 20}");
        Assert.Equal(count, report.Summary.Finalized);
        Assert.Equal("digest", report.Actions[^1].ActualChecksum);
    }

    // Generate three transitions for every row on every pass without retaining the journal.
    private sealed class History(SyncAction[] actions) : IActionEventLog
    {
        public int Reads { get; private set; }

        public Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async IAsyncEnumerable<ActionEvent> ReadAllAsync([EnumeratorCancellation] CancellationToken ct)
        {
            Reads++;
            await Task.Yield();
            var stamp = DateTimeOffset.UnixEpoch;
            var evidence = new Dictionary<string, string> { ["actualHash"] = "digest" };
            foreach (var action in actions)
            {
                ct.ThrowIfCancellationRequested();
                var start = new ActionEvent { ActionId = action.ActionId, Timestamp = stamp,
                    FromState = ActionState.Approved, ToState = ActionState.CopyingToStaging };
                yield return start;
                yield return start with { FromState = ActionState.CopyingToStaging,
                    ToState = ActionState.DestinationVerifying, Details = evidence };
                yield return start with { FromState = ActionState.DestinationVerifying, ToState = ActionState.Finalized };
            }
        }
    }

    // Gates the opt-in scenario so the standard test run stays isolated.
    private sealed class PerformanceFactAttribute : FactAttribute
    {
        public PerformanceFactAttribute(
            [CallerFilePath] string? sourceFilePath = null,
            [CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (!string.Equals(
                Environment.GetEnvironmentVariable("AEGISSYNC_RUN_PERF_TESTS"),
                "1",
                StringComparison.Ordinal))
            {
                Skip = "Set AEGISSYNC_RUN_PERF_TESTS=1 to run representative report performance tests.";
            }
        }
    }
}
