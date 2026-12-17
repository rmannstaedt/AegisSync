using System.Text.Json;

namespace AegisSync.Service.Tests;

// Verifies orchestrator deferred completion behavior against its callers' expectations.
public sealed class OrchestratorDeferredCompletionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExclusiveFileLockAllowsTheNextFileAndAppearsInJobStatus(bool sourceLock)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = limit.Token;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), endpointStartGate: gate.Task);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var (path, destination) = await WritePlanAsync(host.JobsRoot, "sharing", ct);
        var initial = await new JsonSyncPlanReader().ReadAsync(path, ct);
        var first = initial.Actions[0];
        var secondPath = Path.Combine(initial.LeftRoot, "next.bin");
        File.Copy(Path.Combine(initial.LeftRoot, "payload.bin"), secondPath);
        var second = first with { ActionId = "act-0002", RelativePath = RelativeFilePath.Parse("next.bin"),
            ExpectedLastModifiedUtc = File.GetLastWriteTimeUtc(secondPath) };
        if (!sourceLock)
        {
            await File.WriteAllTextAsync(destination, "old", ct);
            first = first with { Type = SyncActionType.CopyOverwrite, Reason = ActionReason.SizeDiffers,
                ExpectedDestinationSizeBytes = 3, ExpectedDestinationLastModifiedUtc = File.GetLastWriteTimeUtc(destination) };
        }
        var plan = initial with { Actions = [first, second] };
        await new JsonSyncPlanWriter().WriteAsync(plan, path, ct);
        var receipt = await client.SubmitAsync(
            new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid()), ct);
        await WaitForAsync(() => Task.FromResult(host.EndpointJobRoots.Values.All(root =>
            Directory.Exists(EndpointJobLayout.Incoming(root)) &&
            Directory.EnumerateFiles(EndpointJobLayout.Incoming(root), "*.endpoint-work.json").Any())), ct);

        var heldPath = sourceLock ? Path.Combine(initial.LeftRoot, "payload.bin") : destination;
        using (File.Open(heldPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            gate.SetResult();
            await WaitForAsync(() => Task.FromResult(File.Exists(Path.Combine(initial.RightRoot, "next.bin"))), ct);
            await WaitForAsync(async () => (await client.GetJobAsync(receipt.RunId, ct))?.ExecutionProgress?.FileWait
                ?.Contains("payload.bin", StringComparison.OrdinalIgnoreCase) == true, ct);
            var active = await client.GetJobAsync(receipt.RunId, ct);
            Assert.Equal(JobStatus.Running, active?.Status);
            Assert.Equal(0, active?.Failed);
            Assert.Contains("temporarily locked", active?.ExecutionProgress?.FileWait);
        }
        await WaitForAsync(async () => (await client.GetJobAsync(receipt.RunId, ct))?.Status == JobStatus.Completed, ct);
        Assert.Null((await client.GetJobAsync(receipt.RunId, ct))?.ExecutionProgress?.FileWait);
        Assert.Equal("Payload for sharing", await File.ReadAllTextAsync(destination, ct));
        Assert.Equal("Payload for sharing", await File.ReadAllTextAsync(Path.Combine(initial.RightRoot, "next.bin"), ct));
    }

    [Fact]
    public async Task ForeignSuccessCannotFinalizeTheCurrentRunOrItsReport()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = limit.Token;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), endpointStartGate: gate.Task,
            usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var (path, destination) = await WritePlanAsync(host.JobsRoot, "foreign-evidence", ct);
        var draft = await new JsonSyncPlanReader().ReadAsync(path, ct);
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("Payload for foreign-evidence"u8));
        var plan = draft with
        {
            CompareMode = CompareMode.Checksum,
            Actions = [draft.Actions[0] with { ExpectedChecksum = digest, ExpectedChecksumAlgorithm = "SHA-256" }]
        };
        await new JsonSyncPlanWriter().WriteAsync(plan, path, ct);
        var receipt = await client.SubmitAsync(
            new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid()), ct);

        var root = host.EndpointJobRoots[ManagedEndpointRoles.RightId];
        var operation = EndpointCopyBatchOperations.DestinationFor(receipt.RunId);
        var incoming = Path.Combine(EndpointJobLayout.Incoming(root), EndpointJobLayout.EndpointWorkRequestFileName(operation.Value));
        await WaitForAsync(() => Task.FromResult(File.Exists(incoming)), ct);
        var artifacts = new JsonEndpointWorkArtifactStore();
        var request = await artifacts.ReadRequestAsync(incoming, ct);
        var item = Assert.Single(request.Items!);
        var statePath = EndpointJobLayout.EndpointWorkItemStatePath(root, operation.Value, item.ActionId);
        var unrelated = new EndpointWorkItemState
        {
            OperationId = EndpointOperationId.Parse("prior-operation"), EndpointId = request.EndpointId,
            RunId = "prior-run", ActionId = "prior-action", RelativePath = item.RelativePath,
            SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
            Status = EndpointWorkItemStatus.Succeeded, ExpectedChecksum = digest, ActualChecksum = digest,
            ChecksumAlgorithm = "SHA-256", FinalSizeBytes = item.ExpectedSizeBytes,
            StagedPayloadPath = item.StagedPayloadPath, SourceProofPath = item.SourceProofPath,
            FinalDestinationPath = item.DestinationPath, UpdatedAt = DateTimeOffset.UtcNow
        };
        await artifacts.WriteItemStateAsync(unrelated, statePath, ct);
        gate.SetResult();

        await WaitForAsync(async () => (await client.GetJobAsync(receipt.RunId, ct))?.Status == JobStatus.Failed, ct);
        await AssertReportAsync(host, receipt.RunId, finalized: 0, failed: 1, ct);
        Assert.False(File.Exists(destination));
        Assert.Equal(unrelated, await artifacts.TryReadItemStateAsync(statePath, ct));
    }

    [Fact]
    public async Task DestinationMismatchRetainsBothDigestsAndPayloadInPublishedReports()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = limit.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var (path, destination) = await WritePlanAsync(host.JobsRoot, "mismatch", ct);
        var draft = await new JsonSyncPlanReader().ReadAsync(path, ct);
        var expected = new string('A', 64);
        var plan = draft with
        {
            CompareMode = CompareMode.Checksum,
            Actions = [draft.Actions[0] with { ExpectedChecksum = expected, ExpectedChecksumAlgorithm = "SHA-256" }]
        };
        await new JsonSyncPlanWriter().WriteAsync(plan, path, ct);
        var receipt = await client.SubmitAsync(
            new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid()), ct);
        await WaitForAsync(async () => (await client.GetJobAsync(receipt.RunId, ct))?.Status == JobStatus.Failed, ct);
        var report = Assert.IsType<RunReport>(await client.GetReportAsync(receipt.RunId, ct));
        Assert.Equal(1, report.Summary.VerificationFailed);
        var action = Assert.Single(report.Actions);
        Assert.Equal(ActionState.DestinationVerificationFailed, action.FinalState);
        Assert.Equal(expected, action.ExpectedChecksum);
        Assert.False(File.Exists(destination));
        Assert.True(File.Exists(action.FailedPayloadPath));
        Assert.Equal("Payload for mismatch", await File.ReadAllTextAsync(action.FailedPayloadPath, ct));
        var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("Payload for mismatch"u8));
        Assert.Equal(actual, action.ActualChecksum, ignoreCase: true);
        var markdown = await File.ReadAllTextAsync(ReportPath(host, receipt.RunId, "report.md"), ct);
        Assert.Contains(action.FailedPayloadPath, markdown);
        Assert.Contains(actual, markdown, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(expected, markdown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MissingProofAfterDeliveryKeepsConflictingWorkOutUntilSettlement()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), endpointStartGate: gate.Task);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var (path, destination) = await WritePlanAsync(host.JobsRoot, "reserved", ct);
        var plan = await new JsonSyncPlanReader().ReadAsync(path, ct);
        Task<SubmitResultDto> SubmitAsync() => client.SubmitAsync(
            new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid()), ct);

        var first = await SubmitAsync();
        await WaitForAsync(() => Task.FromResult(File.Exists(ReportPath(host, first.RunId, "report.json")) &&
            host.EndpointJobRoots.Values.All(root => Directory.EnumerateFiles(EndpointJobLayout.Incoming(root),
                "*.endpoint-work.json").Any())), ct);

        var file = Path.Combine(host.JobsRoot, first.RunId, "job.json");
        var original = await File.ReadAllTextAsync(file, ct);
        var damaged = System.Text.Json.Nodes.JsonNode.Parse(original)!.AsObject();
        Assert.True(damaged.Remove("executionDispatchProof"));
        await ReplaceMetadataAsync(damaged.ToJsonString());

        await WaitForAsync(async () => (await host.JobRecovery.CompleteDeferredJobsAsync([first.RunId],
            host.EndpointJobRoots.Values.ToArray(), ct)).Jobs.Any(job => job.Outcome == RecoveryOutcome.Running &&
                job.Message?.Contains("Reservations remain held", StringComparison.Ordinal) == true), ct);
        var second = await SubmitAsync();
        await WaitForAsync(async () => (await client.GetJobAsync(second.RunId, ct))?.Status == JobStatus.Failed, ct);
        Assert.Equal(JobStatus.Running, (await host.JobStore.ReadMetadataAsync(first.RunId, ct)).Status);
        Assert.False(File.Exists(destination));
        foreach (var root in host.EndpointJobRoots.Values)
            Assert.Single(Directory.EnumerateFiles(EndpointJobLayout.Incoming(root), "*.endpoint-work.json"));

        await ReplaceMetadataAsync(original);
        gate.SetResult();
        await WaitForAsync(async () => (await client.GetJobAsync(first.RunId, ct))?.Status == JobStatus.Completed, ct);
        Assert.Equal("Payload for reserved", await File.ReadAllTextAsync(destination, ct));
        Assert.DoesNotContain(await host.JobStore.InspectActiveJobsAsync(ct), job => job.RunId == first.RunId);

        async Task ReplaceMetadataAsync(string contents)
        {
            await File.WriteAllTextAsync(file + ".fixture", contents, ct);
            File.Replace(file + ".fixture", file, destinationBackupFileName: null);
        }
    }

    [Fact]
    public async Task UncommittedChildrenCannotStarveALaterApprovedSubmission()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = limit.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock());
        var (path, destination) = await WritePlanAsync(host.JobsRoot, "ready", ct);
        var plan = await new JsonSyncPlanReader().ReadAsync(path, ct);
        var queue = new FileSubmitQueue(host.SubmitFolder);
        var held = Enumerable.Range(1, 4).Select(index => $"aaa-{index}").ToArray();
        await using (await new FileSetupWorkGate(host.SubmitFolder).EnterAsync(ct))
        {
            foreach (var runId in held.Append("zzz-ready"))
            {
                var request = new SubmitRequest
                {
                    RunId = runId, PlanPath = path, SubmittedAt = DateTimeOffset.UtcNow,
                    GroupId = runId == "zzz-ready" ? null : "group-" + Guid.NewGuid().ToString("N")
                };
                var approved = await SubmitProtocol.SealPlanAsync(request, plan, host.SubmitFolder, ct);
                await SubmitProtocol.WriteAsync(approved, host.SubmitFolder, ct);
            }
        }

        await WaitForAsync(async () => (await host.JobStore.ListJobsAsync(ct))
            .Any(job => job.RunId == "zzz-ready" && job.Status == JobStatus.Completed), ct);
        await AssertReportAsync(host, "zzz-ready", finalized: 1, failed: 0, ct);
        Assert.Equal("Payload for ready", await File.ReadAllTextAsync(destination, ct));
        Assert.Equal(held.Select(id => queue.SubmitPath(id, groupChild: true)), queue.ListPendingSubmitFiles());
        Assert.Single(await host.JobStore.ListJobsAsync(ct));
    }

    [Fact]
    public async Task OrdinaryWorkProducesCompatibleHistoryForBothPhases()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = limit.Token;
        var clock = new SystemClock();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: clock);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var source = Path.Combine(host.JobsRoot, "timing-source");
        var destination = Path.Combine(host.JobsRoot, "timing-destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        var largeBytes = Environment.GetEnvironmentVariable("AEGISSYNC_RUN_DISK_TIMING_TEST") == "1"
            ? 2L * 1024 * 1024 * 1024
            : 64L * 1024 * 1024;
        var actions = new List<SyncAction>();
        for (var index = 0; index <= 64; index++)
        {
            var extension = index == 0 ? "bin" : new[] { "txt", "wav", "jpg", "png" }[index % 4];
            var name = $"file-{index:D3}.{extension}";
            var path = Path.Combine(source, name);
            await using (var stream = File.Create(path))
            {
                stream.SetLength(index == 0 ? largeBytes : index % 2 == 0 ? 0 : 4096);
            }
            var info = new FileInfo(path);
            actions.Add(new SyncAction
            {
                ActionId = $"file-{index:D3}",
                RelativePath = RelativeFilePath.Parse(name),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = info.Length,
                ExpectedLastModifiedUtc = info.LastWriteTimeUtc
            });
        }
        var plan = new SyncPlan
        {
            RunIdCandidate = "timing",
            LeftRoot = source,
            RightRoot = destination,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Fast,
            GeneratedAt = clock.UtcNow,
            Actions = actions
        };
        var pathToPlan = Path.Combine(host.JobsRoot, "timing.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(plan, pathToPlan, ct);
        var start = TimeProvider.System.GetTimestamp();
        var submitted = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
            [new SubmitGroupPlanDto(pathToPlan, "timed-pair", "Timed pair", JobDefinitionName: "timed-job")],
            Guid.NewGuid()), ct);
        var runId = Assert.Single(submitted.Children).RunId;
        var historyStore = new JsonPerformanceHistoryStore(host.ProfilesFolder, clock);
        var key = Assert.IsType<PerformanceHistoryKey>(PerformanceHistoryKeyBuilder.TryBuild(plan, "timed-job", "timed-pair"));
        PerformanceHistoryRecord? history = null;
        await WaitForAsync(async () =>
        {
            history = await historyStore.TryLoadAsync(key, ct);
            return history is not null;
        }, ct);
        var learned = Assert.IsType<AdaptiveRunTiming>(history!.AdaptiveTiming);
        var copy = Assert.IsType<EndpointTimingBuckets>(learned.Copy);
        var verify = Assert.IsType<EndpointTimingBuckets>(learned.Verify);
        Assert.Equal(64, copy.Tiny.Files);
        Assert.Equal(64, verify.Tiny.Files);
        Assert.Equal(largeBytes, copy.Large.Bytes);
        Assert.Equal(largeBytes, verify.Large.Bytes);
        Assert.True(copy.Large.StreamingSeconds > 0);
        Assert.True(verify.Large.StreamingSeconds > 0);
        Assert.Equal(largeBytes, new FileInfo(Path.Combine(destination, "file-000.bin")).Length);
        await AssertReportAsync(host, runId, finalized: actions.Count, failed: 0, ct);
        Assert.Null(await historyStore.TryLoadAsync(key with { DestinationRootIdentity = destination + "-changed" }, ct));
        var seeded = (JobProgressCheckpoint.Initial(plan) with { UseAdaptiveEta = true }).ToProgress(clock.UtcNow, history);
        Assert.Equal(ProgressEstimateSource.Historical, seeded.EtaEstimateSource);
        Assert.True(seeded.CautiousEtaSeconds > 0);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Both phases processed {largeBytes:N0} large-file bytes and {copy.Tiny.Files} tiny files in " +
            $"{TimeProvider.System.GetElapsedTime(start).TotalSeconds:N2} s end to end. " +
            $"Large copy measured {copy.Large.StreamingSeconds:N2} s and verify {verify.Large.StreamingSeconds:N2} s.");
    }

    [Fact]
    public async Task LocalControlRemainsAvailableWhileTheEndpointExchangeRootRecovers()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startWithAegisUnavailable: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        await WaitForAsync(async () =>
        {
            var health = await client.GetHealthAsync(limit.Token);
            Assert.Equal("ok", health.Status);
            return health.EndpointReachability?["aegis"] == "unavailable" &&
                   health.EndpointReachability["firebird"] == "reachable";
        }, limit.Token);
        var before = await client.ListJobsAsync(limit.Token);
        Assert.Empty(before);

        var unavailableRoot = (await client.GetHealthAsync(limit.Token)).EndpointJobRoots!["aegis"];
        File.Delete(unavailableRoot);
        await WaitForAsync(async () => (await client.GetHealthAsync(limit.Token))
            .EndpointReachability?["aegis"] == "reachable", limit.Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeferredGroup_PublishesFinalReportsAndStatusWithoutProgressPolling(bool destinationChanged)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var startEndpoints = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new AdvancingClock();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: clock, endpointStartGate: startEndpoints.Task);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var (firstPlan, firstDestination) = await WritePlanAsync(host.JobsRoot, "one", ct);
        var (secondPlan, secondDestination) = await WritePlanAsync(host.JobsRoot, "two", ct);
        var submitted = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
            [new SubmitGroupPlanDto(firstPlan, "one", "First"), new SubmitGroupPlanDto(secondPlan, "two", "Second")], Guid.NewGuid()), ct);

        // Both children can leave admission while the endpoints are still blocked.
        await WaitForAsync(() => Task.FromResult(submitted.Children.All(child =>
            File.Exists(ReportPath(host, child.RunId, "report.json")) &&
            !File.Exists(Path.Combine(host.SubmitFolder, $"{child.RunId}.processing.json")))), ct);
        if (destinationChanged)
            await File.WriteAllTextAsync(secondDestination, "A file appeared after plan approval.", ct);

        clock.Advance(TimeSpan.FromDays(14));
        foreach (var child in submitted.Children)
        {
            var pendingJob = await host.JobStore.LoadJobAsync(child.RunId, ct);
            Assert.Equal(JobStatus.Running, pendingJob.Metadata.Status);
            await AssertReportAsync(host, child.RunId, finalized: 0, failed: 0, ct);
        }

        startEndpoints.SetResult();

        // Observe the job files directly. The Orchestrator must complete before the UI queries it.
        await WaitForAsync(async () =>
        {
            var terminalRunIds = (await host.JobStore.ListJobsAsync(ct))
                .Where(job => JobStatuses.IsTerminal(job.Status))
                .Select(job => job.RunId)
                .ToHashSet(StringComparer.Ordinal);
            return submitted.Children.All(child => terminalRunIds.Contains(child.RunId));
        }, ct);

        await AssertReportAsync(host, submitted.Children[0].RunId, finalized: 1, failed: 0, ct);
        await AssertReportAsync(host, submitted.Children[1].RunId,
            finalized: destinationChanged ? 0 : 1, failed: destinationChanged ? 1 : 0, ct);
        Assert.Equal("Payload for one", await File.ReadAllTextAsync(firstDestination, ct));
        Assert.Equal(destinationChanged ? "A file appeared after plan approval." : "Payload for two",
            await File.ReadAllTextAsync(secondDestination, ct));

        var group = Assert.IsType<JobGroupSummaryDto>(
            await client.GetJobGroupAsync(submitted.GroupId, ct, includeExecutionProgress: true));
        Assert.Equal(destinationChanged ? JobStatus.Failed : JobStatus.Completed, group.Status);
        Assert.Equal(JobStatus.Completed, group.Children[0].Status);
        Assert.Equal(destinationChanged ? JobStatus.Failed : JobStatus.Completed, group.Children[1].Status);
        Assert.Equal(submitted.GroupFolder, group.GroupFolder);
        Assert.Equal(Path.Combine(group.GroupFolder, "pair-001"), group.Children[0].JobFolder);
        Assert.Equal(Path.Combine(group.GroupFolder, "pair-002"), group.Children[1].JobFolder);

        foreach (var child in submitted.Children)
        {
            var job = await host.JobStore.LoadJobAsync(child.RunId, ct);
            var revision = Assert.IsType<Guid>(job.Metadata.CompletionRevision);
            var report = Assert.IsType<RunReport>(await client.GetReportAsync(child.RunId, ct));
            Assert.Equal(revision, report.CompletionRevision);
            Assert.Equal(job.Metadata.Status, report.TerminalStatus);
            using var state = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(job.JobFolder, "current-state.json"), ct));
            Assert.Equal(revision, state.RootElement.GetProperty("completionRevision").GetGuid());
            Assert.Contains(revision.ToString(), await File.ReadAllTextAsync(ReportPath(host, child.RunId, "report.md"), ct));
            using var markdown = new MemoryStream();
            await client.DownloadRunMarkdownAsync(child.RunId, markdown, ct);
            Assert.Contains(revision.ToString(), System.Text.Encoding.UTF8.GetString(markdown.ToArray()));
        }
    }

    private static async Task<(string Plan, string Destination)> WritePlanAsync(
        string jobsRoot, string name, CancellationToken ct)
    {
        var left = Path.Combine(jobsRoot, name, "left");
        var right = Path.Combine(jobsRoot, name, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        var source = Path.Combine(left, "payload.bin");
        await File.WriteAllTextAsync(source, $"Payload for {name}", ct);
        var sourceInfo = new FileInfo(source);
        var planPath = Path.Combine(jobsRoot, $"{name}.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = name,
            LeftRoot = left,
            RightRoot = right,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Fast,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("payload.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = sourceInfo.Length,
                    ExpectedLastModifiedUtc = sourceInfo.LastWriteTimeUtc
                }
            ]
        }, planPath, ct);
        return (planPath, Path.Combine(right, "payload.bin"));
    }

    private static string ReportPath(OrchestratorHttpHostFixture host, string runId, string name) =>
        GroupedRunId.TryParse(runId, out var groupId, out var slot)
            ? Path.Combine(host.JobsRoot, "_groups", groupId, slot, "reports", name)
            : Path.Combine(host.JobsRoot, runId, "reports", name);

    private static async Task AssertReportAsync(
        OrchestratorHttpHostFixture host, string runId, int finalized, int failed, CancellationToken ct)
    {
        var json = await File.ReadAllTextAsync(ReportPath(host, runId, "report.json"), ct);
        using var report = JsonDocument.Parse(json);
        var summary = report.RootElement.GetProperty("summary");
        Assert.Equal(finalized, summary.GetProperty("finalized").GetInt32());
        Assert.Equal(failed, summary.GetProperty("failed").GetInt32());
        var markdown = await File.ReadAllTextAsync(ReportPath(host, runId, "report.md"), ct);
        Assert.Contains($"Finalized: {finalized}", markdown);
        Assert.Contains($"Failed: {failed}", markdown);
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition, CancellationToken ct)
    {
        while (!await condition())
            await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
    }

    // Controls timestamps in orchestrator deferred completion so the test can check time-dependent behavior.
    private sealed class AdvancingClock : IClock
    {
        private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
        private long _elapsedTicks;

        public DateTimeOffset UtcNow => _startedAt.AddTicks(Interlocked.Add(ref _elapsedTicks, TimeSpan.TicksPerMinute));

        public void Advance(TimeSpan duration) => Interlocked.Add(ref _elapsedTicks, duration.Ticks);
    }
}
