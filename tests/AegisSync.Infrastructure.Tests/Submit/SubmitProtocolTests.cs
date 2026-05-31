namespace AegisSync.Infrastructure.Tests;

public sealed class SubmitProtocolTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task WriteAndReadAsync_RoundTripsSubmitRequest()
    {
        var request = new SubmitRequest
        {
            RunId = "run-1",
            PlanPath = @"C:\tmp\plan.json",
            EndpointJobsFolder = @"H:\AegisSyncJobs",
            SubmittedAt = new DateTimeOffset(2026, 5, 19, 12, 0, 0, TimeSpan.Zero)
        };

        await SubmitProtocol.WriteAsync(request, _dir.Root);

        var path = Path.Combine(_dir.Root, SubmitProtocol.SubmitFileName(request.RunId));
        var read = await SubmitProtocol.TryReadAsync(path);

        Assert.NotNull(read);
        Assert.Equal(request.RunId, read.RunId);
        Assert.Equal(request.PlanPath, read.PlanPath);
        Assert.Equal(request.EndpointJobsFolder, read.EndpointJobsFolder);
        Assert.Equal(request.SubmittedAt, read.SubmittedAt);
        Assert.Empty(Directory.GetFiles(_dir.Root, "*.tmp"));
    }

    [Fact]
    public async Task TryReadAsync_WhenCancelled_ThrowsOperationCanceled()
    {
        var request = new SubmitRequest
        {
            RunId = "run-1",
            PlanPath = @"C:\tmp\plan.json",
            SubmittedAt = new DateTimeOffset(2026, 5, 19, 12, 0, 0, TimeSpan.Zero)
        };
        await SubmitProtocol.WriteAsync(request, _dir.Root);
        var path = Path.Combine(_dir.Root, SubmitProtocol.SubmitFileName(request.RunId));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SubmitProtocol.TryReadAsync(path, cts.Token));
    }

    [Fact]
    public async Task WriteAsync_ExistingSubmitFile_ThrowsInsteadOfOverwriting()
    {
        var request = new SubmitRequest
        {
            RunId = "run-1",
            PlanPath = @"C:\tmp\plan.json",
            SubmittedAt = new DateTimeOffset(2026, 5, 19, 12, 0, 0, TimeSpan.Zero)
        };
        await SubmitProtocol.WriteAsync(request, _dir.Root);

        var replacement = request with { PlanPath = @"C:\tmp\other-plan.json" };

        await Assert.ThrowsAsync<IOException>(() =>
            SubmitProtocol.WriteAsync(replacement, _dir.Root));

        var path = Path.Combine(_dir.Root, SubmitProtocol.SubmitFileName(request.RunId));
        var read = await SubmitProtocol.TryReadAsync(path);
        Assert.NotNull(read);
        Assert.Equal(request.PlanPath, read.PlanPath);
        Assert.Empty(Directory.GetFiles(_dir.Root, "*.tmp"));
    }

    [Fact]
    public async Task WriteAsync_ExistingProcessingFile_ThrowsInsteadOfCreatingDuplicatePendingSubmit()
    {
        var request = new SubmitRequest
        {
            RunId = "run-1",
            PlanPath = @"C:\tmp\plan.json",
            SubmittedAt = new DateTimeOffset(2026, 5, 19, 12, 0, 0, TimeSpan.Zero)
        };
        await SubmitProtocol.WriteAsync(request, _dir.Root);
        var queue = new FileSubmitQueue(_dir.Root);
        var claim = await queue.TryClaimAsync(Assert.Single(queue.ListPendingSubmitFiles()));
        Assert.NotNull(claim);

        await Assert.ThrowsAsync<IOException>(() =>
            SubmitProtocol.WriteAsync(request, _dir.Root));

        Assert.Empty(queue.ListPendingSubmitFiles());
        Assert.True(File.Exists(claim!.ProcessingPath));
        Assert.Empty(Directory.GetFiles(_dir.Root, "*.tmp"));
    }

    [Fact]
    public async Task FileSubmitQueue_TryClaim_RenamesAndReadsSubmitFile()
    {
        var request = new SubmitRequest
        {
            RunId = "run-1",
            PlanPath = @"C:\tmp\plan.json",
            SubmittedAt = new DateTimeOffset(2026, 5, 19, 12, 0, 0, TimeSpan.Zero)
        };
        await SubmitProtocol.WriteAsync(request, _dir.Root);

        var queue = new FileSubmitQueue(_dir.Root);
        var pending = Assert.Single(queue.ListPendingSubmitFiles());
        var claim = await queue.TryClaimAsync(pending);

        Assert.NotNull(claim);
        Assert.Equal("run-1", claim.Request.RunId);
        Assert.EndsWith(".processing.json", claim.ProcessingPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(pending));
        Assert.True(File.Exists(claim.ProcessingPath));

        queue.Complete(claim);

        Assert.False(File.Exists(claim.ProcessingPath));
    }

    [Fact]
    public async Task FileSubmitQueue_TryRequeueProcessingFile_RestoresSubmitFile()
    {
        var request = new SubmitRequest
        {
            RunId = "run-1",
            PlanPath = @"C:\tmp\plan.json",
            SubmittedAt = new DateTimeOffset(2026, 5, 19, 12, 0, 0, TimeSpan.Zero)
        };
        await SubmitProtocol.WriteAsync(request, _dir.Root);

        var queue = new FileSubmitQueue(_dir.Root);
        var claim = await queue.TryClaimAsync(Assert.Single(queue.ListPendingSubmitFiles()));
        Assert.NotNull(claim);

        var requeued = queue.TryRequeueProcessingFile(claim.ProcessingPath, out var submitPath);

        Assert.True(requeued);
        Assert.True(File.Exists(submitPath));
        Assert.False(File.Exists(claim.ProcessingPath));
        Assert.Single(queue.ListPendingSubmitFiles());
    }

    [Fact]
    public async Task FileSubmitQueue_FailAsync_MovesClaimToFailedSubmissions()
    {
        var request = new SubmitRequest
        {
            RunId = "run-1",
            PlanPath = @"C:\tmp\missing-plan.json",
            SubmittedAt = new DateTimeOffset(2026, 5, 19, 12, 0, 0, TimeSpan.Zero)
        };
        await SubmitProtocol.WriteAsync(request, _dir.Root);

        var queue = new FileSubmitQueue(_dir.Root);
        var claim = await queue.TryClaimAsync(Assert.Single(queue.ListPendingSubmitFiles()));
        Assert.NotNull(claim);

        var failureDir = await queue.FailAsync(claim!, "Could not read submitted plan.");

        Assert.False(File.Exists(claim!.ProcessingPath));
        Assert.StartsWith(Path.Combine(_dir.Root, "failed-submissions"), failureDir, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(failureDir, Path.GetFileName(claim.ProcessingPath))));
        var failureJsonPath = Path.Combine(failureDir, "failure.json");
        Assert.True(File.Exists(failureJsonPath));

        using var doc = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(failureJsonPath));
        var root = doc.RootElement;
        Assert.Equal("run-1", root.GetProperty("runId").GetString());
        Assert.Equal(request.PlanPath, root.GetProperty("planPath").GetString());
        Assert.Equal("Could not read submitted plan.", root.GetProperty("message").GetString());
        Assert.Empty(queue.ListPendingSubmitFiles());
    }

    [Fact]
    public async Task FileSubmitQueue_TryFailUnreadableClaim_MovesMalformedClaimToFailedSubmissions()
    {
        var submitPath = Path.Combine(_dir.Root, "bad.submit.json");
        await File.WriteAllTextAsync(submitPath, "{ definitely-not-json");

        var queue = new FileSubmitQueue(_dir.Root);
        var claim = await queue.TryClaimAsync(submitPath);

        Assert.Null(claim);
        var failureDir = await queue.TryFailUnreadableClaimAsync(
            submitPath,
            "Submit file could not be read after the master claimed it.");

        Assert.NotNull(failureDir);
        Assert.True(File.Exists(Path.Combine(failureDir!, "bad.processing.json")));
        Assert.True(File.Exists(Path.Combine(failureDir, "failure.json")));
        Assert.False(File.Exists(submitPath));
        Assert.Empty(queue.ListOrphanedProcessingFiles());
    }

    [Fact]
    public void SubmitFileName_RejectsUnsafeRunId()
    {
        Assert.Throws<InvalidDataException>(() => SubmitProtocol.SubmitFileName(@"..\escape"));
    }
}
