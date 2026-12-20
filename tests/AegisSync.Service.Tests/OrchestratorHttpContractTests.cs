using System.Net.Http.Json;
using AegisSync.Infrastructure;

namespace AegisSync.Service.Tests;

// Phase 8: contract tests exercising the orchestrator service's HTTP control channel end-to-end
// (Kestrel + minimal-API handlers + HttpOrchestratorControlClient round-trip).
public sealed class OrchestratorHttpContractTests
{
    [Fact]
    public async Task PublishedMarkdown_StreamsOnLocalControlChannelAndRejectsAnUnpublishedOrStaleFile()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync(localControlSelector: Random.Shared.Next(20000, 64000));
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var plan = CopyPlan("markdown-report", "file.bin", 10);
        var job = await host.JobStore.CreateJobAsync(plan);
        var revision = new JobCompletion(Guid.NewGuid(), JobStatus.Completed, plan.GeneratedAt);
        var report = await new ReportBuilder(new SystemClock()).BuildAsync(job);
        var markdown = new MarkdownReportWriter();
        var rendered = markdown.Render(report with { CompletionRevision = revision.Revision, TerminalStatus = revision.Status });
        using var destination = new MemoryStream();
        await host.JobStore.WriteCompletionAsync(job, revision, null, CancellationToken.None);
        await host.JobStore.WriteReportAsync(job, "report.md", rendered);

        var pending = await Assert.ThrowsAsync<HttpRequestException>(() => client.DownloadRunMarkdownAsync(job.RunId, destination));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, pending.StatusCode);
        await host.JobStore.WriteCompletionAsync(job, revision, JobActionFailureSummary.None, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(job.JobFolder, "plan.json"), "not read by report streaming");

        await client.DownloadRunMarkdownAsync(job.RunId, destination);
        Assert.Equal(rendered, System.Text.Encoding.UTF8.GetString(destination.ToArray()).TrimStart('\ufeff'));

        var stale = markdown.Render(report with { CompletionRevision = Guid.NewGuid(), TerminalStatus = revision.Status });
        await host.JobStore.WriteReportAsync(job, "report.md", stale);
        var mismatch = await Assert.ThrowsAsync<HttpRequestException>(() => client.DownloadRunMarkdownAsync(job.RunId, destination));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, mismatch.StatusCode);
    }

    [Fact]
    public async Task StatusAndEventReads_LeaveEndpointEvidenceForTheRunWriter()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        const string runId = "read-only";
        const string operation = "read-only-copy-batch-destination";
        var plan = CopyPlan(runId, "file.bin", 10);
        var job = await host.JobStore.CreateJobAsync(plan, dispatchProof: new JobExecutionDispatchProof
        {
            ProofId = "read-only-proof",
            CreatedAt = plan.GeneratedAt,
            PlanRevision = PlanRevision.Compute(plan),
            DestinationSpaceProofSatisfied = true,
            PlanSafetyProofSatisfied = true,
            EndpointOperationIds = [operation]
        });
        var artifact = new EndpointWorkItemState
        {
            OperationId = EndpointOperationId.Parse(operation),
            EndpointId = EndpointIdentity.Parse("aegis"),
            RunId = runId,
            ActionId = plan.Actions[0].ActionId,
            RelativePath = "file.bin",
            SourceSide = EndpointSide.Left,
            DestinationSide = EndpointSide.Right,
            Status = EndpointWorkItemStatus.Succeeded,
            FinalDestinationPath = Path.Combine(plan.RightRoot, "file.bin"),
            ExpectedChecksum = "abc",
            ActualChecksum = "abc",
            ChecksumAlgorithm = "SHA-256",
            FinalSizeBytes = 10,
            UpdatedAt = plan.GeneratedAt
        };
        await new JsonEndpointWorkArtifactStore().WriteItemStateAsync(artifact,
            EndpointJobLayout.EndpointWorkItemStatePath(host.EndpointJobRoots["aegis"], operation, artifact.ActionId));

        using var http = new HttpClient { BaseAddress = new Uri(host.BaseAddress) };
        for (var index = 0; index < 2; index++)
        {
            using var status = await http.GetAsync($"/jobs/{runId}");
            status.EnsureSuccessStatusCode();
            using var events = await http.GetAsync($"/jobs/{runId}/events");
            events.EnsureSuccessStatusCode();
            Assert.Equal("[]", await events.Content.ReadAsStringAsync());
        }

        Assert.Empty(await File.ReadAllTextAsync(Path.Combine(job.JobFolder, "action-events.jsonl")));
    }

    // Inject receipt write failures after lookup, when the store creates its intent.
    private sealed class ReceiptObstructionClock : IClock
    {
        public string? Obstruction { get; set; }
        public DateTimeOffset UtcNow
        {
            get
            {
                if (Obstruction is { } path && Directory.Exists(Path.GetDirectoryName(path)))
                {
                    Obstruction = null;
                    Directory.CreateDirectory(path);
                }
                return DateTimeOffset.UtcNow;
            }
        }
    }

    [Theory]
    [InlineData("intent", 0)]
    [InlineData("second-plan", 1)]
    [InlineData("second-envelope", 1)]
    [InlineData("commit", 2)]
    public async Task SubmitGroup_PublicationCanRetryWithoutExposingAPartialGroup(string fault, int stagedCount)
    {
        var clock = new ReceiptObstructionClock();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(serviceClock: clock);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var request = await CreateGroupRequestAsync(host);
        var groupId = $"group-{request.RequestId:N}";
        var groupFolder = Path.Combine(host.JobsRoot, "_groups", groupId);
        var queue = new FileSubmitQueue(host.SubmitFolder, new FileSystemJobGroupStore(host.JobsRoot, new SystemClock()));
        var secondId = GroupedRunId.Create(request.RequestId, 1);
        var obstruction = fault switch
        {
            "intent" => Path.Combine(groupFolder, "group.preparing.json"),
            "second-plan" => queue.ApprovedPlanPath(secondId),
            "second-envelope" => queue.SubmitPath(secondId, groupChild: true),
            "commit" => Path.Combine(groupFolder, "group.json"),
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        if (fault is "commit" or "intent") clock.Obstruction = obstruction;
        else Directory.CreateDirectory(obstruction);

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitGroupAsync(request));

        Assert.Null(clock.Obstruction);
        Assert.True(Directory.Exists(obstruction));
        Assert.Contains("submit-write-failed", failure.Message);
        Assert.False(SubmissionRejection.Confirmed(failure, new(request.RequestId, true)));
        Assert.Empty(await client.ListJobGroupsAsync());
        Assert.Empty(await queue.ListAcceptedRunIdsAsync());
        var staged = queue.ListPendingSubmitFiles();
        Assert.Equal(stagedCount, staged.Count);
        foreach (var path in staged)
            Assert.Null(await queue.TryClaimAsync(path));
        Assert.Empty(queue.ListOrphanedProcessingFiles());

        Directory.Delete(obstruction);
        var receipt = await client.SubmitGroupAsync(request);
        Assert.Equal(groupId, receipt.GroupId);
        Assert.Equal(2, receipt.Children.Count);
        Assert.Single(await client.ListJobGroupsAsync());
        Assert.Equal(2, (await queue.ListAcceptedRunIdsAsync()).Count);

        var accepted = receipt.Children[0];
        var claim = Assert.IsType<ClaimedSubmitRequest>(await queue.TryClaimAsync(accepted.SubmitFile));
        var restartedQueue = new FileSubmitQueue(
            host.SubmitFolder, new FileSystemJobGroupStore(host.JobsRoot, new SystemClock()));
        var recovered = Assert.IsType<ClaimedSubmitRequest>(
            await restartedQueue.ReadClaimAsync(claim.ProcessingPath, CancellationToken.None));
        Assert.Equal(accepted.RunId, recovered.Request.RunId);
        Assert.Null(await restartedQueue.TryFailUnreadableClaimAsync(accepted.SubmitFile, "Another worker saw an old listing."));
        var requeued = await restartedQueue.RequeueInterruptedAsync(recovered, TestContext.Current.CancellationToken);
        Assert.Equal(accepted.SubmitFile, requeued);
        Assert.Equal(2, restartedQueue.ListPendingSubmitFiles().Count);
    }

    [Fact]
    public async Task SubmitGroup_LostResponseCanRetryFromTheReceiptAndRejectsChangedContent()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        var request = await CreateGroupRequestAsync(host);
        using var http = new HttpClient(new DropFirstResponseHandler()) { BaseAddress = new Uri(host.BaseAddress) };
        using var client = new HttpOrchestratorControlClient(http);

        var dropped = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitGroupAsync(request));
        Assert.Contains("Test dropped the accepted reply", dropped.Message);
        var accepted = Assert.Single(await client.ListJobGroupsAsync());
        foreach (var plan in request.Plans)
            File.Delete(plan.PlanPath);

        var receipt = await client.SubmitGroupAsync(request);
        Assert.Equal(accepted.GroupId, receipt.GroupId);
        Assert.Equal(accepted.Children.Select(c => c.RunId), receipt.Children.Select(c => c.RunId));
        Assert.Equal(2, Directory.GetFiles(host.SubmitFolder, "*.staged-submit.json").Length);

        var changed = request with { Plans = [request.Plans[0] with { FolderPairId = "changed" }, request.Plans[1]] };
        var conflict = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitGroupAsync(changed));
        Assert.Contains("request-content-changed", conflict.Message);
        Assert.False(SubmissionRejection.Confirmed(conflict, new(request.RequestId, true)));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Single(await client.ListJobGroupsAsync());
    }

    [Fact]
    public async Task FailedSingleAdmissionSurvivesQueueCleanupAndDuplicateSubmission()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var path = Path.Combine(host.ScratchFolder, "failed-single.plan.json");
        var plan = CopyPlan("single", "file.bin", 16);
        await new JsonSyncPlanWriter().WriteAsync(plan, path);
        var request = new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid());
        var receipt = await client.SubmitAsync(request);
        var queue = new FileSubmitQueue(host.SubmitFolder, new FileSystemJobGroupStore(host.JobsRoot, new SystemClock()));
        var claim = Assert.IsType<ClaimedSubmitRequest>(await queue.TryClaimAsync(receipt.SubmitFile));
        await queue.FailAsync(claim, "The sealed payload could not be opened.");
        var cleaner = new FileSystemSetupDataCleaner();
        var target = new SetupDataResetCleanupTarget("Submit queue", host.SubmitFolder,
            SetupDataResetTargetKind.SubmitQueue, SetupDataResetCleanupMode.OwnedArtifactsOnly);
        var outcome = await cleaner.CleanAsync(target, await cleaner.PreviewAsync(target));
        Assert.Equal(SetupDataResetPathStatus.Cleared, outcome.Status);
        Assert.False(queue.HasFailedSubmission(receipt.RunId));
        Assert.Equal(receipt, await client.SubmitAsync(request));
        Assert.Empty(queue.ListPendingSubmitFiles());
        Assert.Equal(JobStatus.Failed, Assert.Single(await client.ListJobsAsync()).Status);
        var status = Assert.IsType<JobStatusDto>(await client.GetJobAsync(receipt.RunId));
        Assert.Equal(JobStatus.Failed, status.Status);
        Assert.Contains("sealed payload", status.SubmissionFailure);
        var restarted = new FileSystemJobGroupStore(host.JobsRoot, new SystemClock());
        Assert.NotNull(await restarted.ReadFailureAsync(receipt.RunId, TestContext.Current.CancellationToken));
        var preview = await cleaner.PreviewAsync(new SetupDataResetCleanupTarget("Jobs", host.JobsRoot,
            SetupDataResetTargetKind.JobsRoot, SetupDataResetCleanupMode.OwnedArtifactsOnly));
        Assert.Contains(preview.Entries, entry => entry.Path.EndsWith(".submission-failure.json", StringComparison.Ordinal));
        Assert.NotNull(await restarted.ReadFailureAsync(receipt.RunId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Group_ChildWithRecordedSubmissionFailureIsFailed()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var receipt = await client.SubmitGroupAsync(await CreateGroupRequestAsync(host));
        var queue = new FileSubmitQueue(host.SubmitFolder, new FileSystemJobGroupStore(host.JobsRoot, new SystemClock()));
        var claim = Assert.IsType<ClaimedSubmitRequest>(await queue.TryClaimAsync(receipt.Children[0].SubmitFile));
        var failure = await queue.FailAsync(claim, "The sealed payload could not be opened.");

        var group = Assert.IsType<JobGroupSummaryDto>(await client.GetJobGroupAsync(receipt.GroupId));

        Assert.Equal(JobStatus.Failed, group.Children[0].Status);
        Assert.Equal(JobStatus.Created, group.Children[1].Status);
        Assert.True(File.Exists(Path.Combine(failure, "failure.json")));
        Assert.True(File.Exists(claim.Request.PlanPath));
        Directory.Move(failure, Path.Combine(host.ScratchFolder, "archived-failure"));
        group = Assert.IsType<JobGroupSummaryDto>(await client.GetJobGroupAsync(receipt.GroupId));
        Assert.Equal(JobStatus.Failed, group.Children[0].Status);
        Assert.Contains("sealed payload", group.Children[0].SubmissionFailure);
    }

    [Theory]
    [InlineData(@"C:\Shared\Tree", @"c:\shared\TREE\Originals", @"C:\OtherTarget", "Originals/file.bin", "other.bin", false)]
    [InlineData(@"C:\Shared\Tree", @"c:\shared\TREE\Originals", @"C:\OtherTarget", "Originals/file.bin", "other.bin", true)]
    [InlineData(@"C:\Shared\Tree", @"C:\OtherSource", @"c:\shared\tree", "same.bin", "SAME.BIN", false)]
    [InlineData(@"C:\Shared\Tree", @"C:\OtherSource", @"C:\Shared\Tree\Folder", "Folder", "nested.bin", false)]
    public async Task SubmitGroup_RejectsCrossPairConflictBeforeStaging(
        string firstDestination, string secondSource, string secondDestination, string firstPath, string secondPath,
        bool reverseSecond)
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var plans = new[]
        {
            CopyPlan("pair-a", firstPath, 10) with { LeftRoot = @"C:\FirstSource", RightRoot = firstDestination },
            CopyPlan("pair-b", secondPath, 10) with
            {
                LeftRoot = reverseSecond ? secondDestination : secondSource,
                RightRoot = reverseSecond ? secondSource : secondDestination,
                SyncMode = reverseSecond ? SyncMode.OneWayRightToLeft : SyncMode.OneWayLeftToRight
            }
        };
        var children = new List<SubmitGroupPlanDto>();
        var writer = new JsonSyncPlanWriter();
        foreach (var plan in plans)
        {
            var path = Path.Combine(host.ScratchFolder, $"{plan.RunIdCandidate}.plan.json");
            await writer.WriteAsync(plan, path);
            children.Add(new(path, plan.RunIdCandidate, plan.RunIdCandidate, PlanRevision: PlanRevision.Compute(plan)));
        }

        var request = new SubmitGroupDto(children, Guid.NewGuid());
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitGroupAsync(request));

        Assert.Contains("group-path-conflict", failure.Message);
        Assert.Empty(await client.ListJobGroupsAsync());
        Assert.False(Directory.Exists(Path.Combine(host.JobsRoot, "_groups", $"group-{request.RequestId:N}")));
        var queue = new FileSubmitQueue(host.SubmitFolder, new FileSystemJobGroupStore(host.JobsRoot, new SystemClock()));
        Assert.Empty(queue.ListPendingSubmitFiles());
        Assert.Empty(await queue.ListAcceptedRunIdsAsync());
    }

    [Fact]
    public async Task AdmissionDoesNotHoldTheSetupGateDuringPlanAccessAndRejectsAnInterveningClear()
    {
        using var temp = new TempDirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var plan = CopyPlan("approval", "payload.bin", 16) with
        {
            LeftRoot = Path.Combine(temp.Root, "source"),
            RightRoot = Path.Combine(temp.Root, "destination")
        };
        var reader = new WaitingPlanReader(plan);
        var submitFolder = Path.Combine(temp.Root, "queue");
        var gate = new FileSetupWorkGate(submitFolder);
        var clock = new SystemClock();
        var service = new JobAdmissionService(reader, new SuspiciousBatchPlanSafetyGuard(),
            new DestinationSpaceScheduler(new SystemFileSystem()), new FileSystemJobGroupStore(temp.Root, clock),
            new FileSubmitQueue(submitFolder), gate, new FileSystemJobStore(temp.Root, clock));
        var submission = service.SubmitAsync(
            new SubmitDto("approved.plan.json", PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid()), deadline.Token);

        try
        {
            await reader.Reading.Task.WaitAsync(deadline.Token);
            await using (await gate.EnterAsync(deadline.Token))
                await gate.AdvanceRevisionAsync(deadline.Token);
        }
        finally
        {
            reader.AllowRead.TrySetResult();
        }

        var rejection = await Assert.ThrowsAsync<JobAdmissionException>(() => submission);
        Assert.Equal("setup-changed", rejection.Code);
        Assert.Empty(Directory.GetFiles(submitFolder, "*.submit.json"));
    }

    // Keeps a prepared plan read in progress while the test uses the real setup gate.
    private sealed class WaitingPlanReader(SyncPlan plan) : IAdmissionPlanReader
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<SyncPlan> ReadForAdmissionAsync(string sourcePath, CancellationToken cancellationToken = default)
        {
            Reading.TrySetResult();
            await AllowRead.Task.WaitAsync(cancellationToken);
            return plan;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparateSubmissions_RespectDurablePathAndVolumeReservations(bool competeForCapacity)
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        var clock = new SystemClock();
        var scope = host.ScratchFolder;
        var executor = new DeferredReservationTestExecutor();
        var storage = new SystemFileSystem();
        var available = storage.GetAvailableFreeSpace(scope) ?? throw new IOException("Test volume is unavailable.");
        var largeBytes = competeForCapacity ? available - available / 3 : 10;
        var firstStore = new FileSystemJobStore(host.JobsRoot, clock);
        var secondStore = new FileSystemJobStore(host.JobsRoot, clock);

        var first = await CreateRequestAsync("first", "a", "b", largeBytes);
        var second = await CreateRequestAsync("second", competeForCapacity ? "x" : "b", "c", largeBytes);
        var outcomes = await Task.WhenAll(
            Processor(firstStore).ProcessAsync(first), Processor(secondStore).ProcessAsync(second));
        var admitted = Assert.Single(outcomes, outcome => outcome.IsDeferred);
        var rejected = Assert.Single(outcomes, outcome => outcome.TerminalStatus == JobStatus.Failed);
        Assert.Equal(SubmissionClaimDisposition.Release, rejected.Disposition);
        var warning = competeForCapacity ? "insufficient unreserved space" : "conflicting path reservation";
        Assert.True(rejected.Message?.Contains(warning, StringComparison.Ordinal) == true,
            $"Expected '{warning}'. Admission returned '{rejected.Message}'.");
        Assert.Equal(1, executor.DispatchCount);

        var reopenedStore = new FileSystemJobStore(host.JobsRoot, clock);
        var retained = await reopenedStore.ReadMetadataAsync(admitted.RunId, CancellationToken.None);
        Assert.Equal(largeBytes, Assert.Single(retained.ExecutionDispatchProof!.VolumeReservations).Bytes);
        var conflicting = competeForCapacity
            ? await CreateRequestAsync("conflicting", "y", "z", largeBytes)
            : admitted.RunId == "first"
                ? await CreateRequestAsync("conflicting", "b", "c")
                : await CreateRequestAsync("conflicting", "a", "b");
        using (File.Open(Path.Combine(host.JobsRoot, admitted.RunId, "job.json"),
                   FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var blocked = await Processor(reopenedStore).ProcessAsync(conflicting);
            Assert.Equal(SubmissionClaimDisposition.ArchiveRejected, blocked.Disposition);
            Assert.Equal(1, executor.DispatchCount);
            Assert.Equal(Path.Combine(host.JobsRoot, admitted.RunId, "job.json"), blocked.WaitingForFile);
            await Assert.ThrowsAsync<FileBusyException>(() => reopenedStore.ReservationProbe.InspectActiveJobsAsync(TestContext.Current.CancellationToken));
        }
        var metadataPath = Path.Combine(host.JobsRoot, admitted.RunId, "job.json");
        var original = await File.ReadAllTextAsync(metadataPath);
        var damaged = System.Text.Json.Nodes.JsonNode.Parse(original)!;
        damaged["executionDispatchProof"]!["endpointOperationIds"] = new System.Text.Json.Nodes.JsonArray();
        try
        {
            foreach (var invalid in new[] { damaged.ToJsonString(), "{invalid" })
            {
                await File.WriteAllTextAsync(metadataPath, invalid);
                var blocked = await Processor(reopenedStore).ProcessAsync(conflicting);
                Assert.Equal(SubmissionClaimDisposition.ArchiveRejected, blocked.Disposition);
                Assert.Equal(1, executor.DispatchCount);
            }
        }
        finally
        {
            await File.WriteAllTextAsync(metadataPath, original);
        }
        var afterRestart = await Processor(reopenedStore).ProcessAsync(conflicting);
        Assert.Equal(JobStatus.Failed, afterRestart.TerminalStatus);
        Assert.Equal(SubmissionClaimDisposition.Release, afterRestart.Disposition);
        Assert.Contains(warning, afterRestart.Message);

        var independent = await CreateRequestAsync("independent", "d", "e");
        var busy = await Processor(reopenedStore).ProcessAsync(independent);
        Assert.Equal(JobStatus.Failed, busy.TerminalStatus);
        Assert.Equal(SubmissionClaimDisposition.Release, busy.Disposition);
        Assert.Contains("active job", busy.Message);

        var settled = await reopenedStore.LoadJobAsync(admitted.RunId);
        var sampled = clock.UtcNow;
        await reopenedStore.UpdateStatusAsync(settled, JobStatus.Completed);
        Assert.Contains(await reopenedStore.InspectReservationsAsync(sampled, CancellationToken.None),
            job => job.RunId == admitted.RunId && job.Status == JobStatus.Completed);
        var released = competeForCapacity
            ? await CreateRequestAsync("released", "y", "z", largeBytes)
            : admitted.RunId == "first"
                ? await CreateRequestAsync("released", "b", "c")
                : await CreateRequestAsync("released", "a", "b");
        Assert.True((await Processor(reopenedStore).ProcessAsync(released)).IsDeferred);
        Assert.Equal(2, executor.DispatchCount);

        OrchestratorPlanSubmissionService Processor(IJobStore store) => new(
            store, new JsonSyncPlanReader(), executor, new ReportBuilder(clock),
            new MarkdownReportWriter(), new JsonReportWriter(),
             new DestinationSpaceScheduler(storage), clock, new FileSetupWorkGate(host.SubmitFolder));

        async Task<OrchestratorPlanSubmissionRequest> CreateRequestAsync(string id, string left, string right, long bytes = 10)
        {
            var plan = CopyPlan(id, "payload.bin", bytes) with
            {
                LeftRoot = Path.Combine(scope, left),
                RightRoot = Path.Combine(scope, right)
            };
            var path = Path.Combine(scope, id + ".plan.json");
            await new JsonSyncPlanWriter().WriteAsync(plan, path);
            return new() { RunId = id, PlanPath = path, PlanRevision = PlanRevision.Compute(plan), SubmittedAt = clock.UtcNow };
        }
    }

    // Supplies deferred reservation test executor state for orchestrator HTTP contract.
    private sealed class DeferredReservationTestExecutor : IStagedPlanExecutor
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public int DispatchCount => _dispatched;
        private int _dispatched;

        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _dispatched);
            throw new EndpointWorkStillRunningException("Endpoint work remains active.");
        }
    }

    private static async Task<SubmitGroupDto> CreateGroupRequestAsync(OrchestratorHttpHostFixture host)
    {
        var writer = new JsonSyncPlanWriter();
        var children = new List<SubmitGroupPlanDto>();
        foreach (var pair in new[] { "photos", "documents" })
        {
            var path = Path.Combine(host.ScratchFolder, $"{pair}.plan.json");
            var plan = CopyPlan($"review-{pair}", $"{pair}.bin", 10);
            await writer.WriteAsync(plan, path);
            children.Add(new SubmitGroupPlanDto(path, pair, pair, PlanRevision: PlanRevision.Compute(plan)));
        }

        return new SubmitGroupDto(children, Guid.NewGuid());
    }

    // Supplies drop first response handler state for orchestrator HTTP contract.
    private sealed class DropFirstResponseHandler() : DelegatingHandler(new HttpClientHandler())
    {
        private bool _drop = true;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (_drop && response.IsSuccessStatusCode)
            {
                _drop = false;
                response.Dispose();
                throw new HttpRequestException("Test dropped the accepted reply.");
            }

            return response;
        }
    }

    [Fact]
    public async Task Health_ReportsOkAndOrchestratorRole()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var health = await client.GetHealthAsync();

        Assert.Equal("ok", health.Status);
        Assert.Equal("orchestrator", health.Role);
        Assert.Equal("orchestrator", health.TopologyRole);
        Assert.Equal("EndpointWork", health.ExecutionMode);
        Assert.Equal("test-orchestrator", health.OrchestratorId);
        Assert.Equal("test-endpoint", health.EndpointId);
        Assert.Equal("test-key", health.KeyId);
        Assert.NotNull(health.EndpointJobRoots);
        foreach (var root in host.EndpointJobRoots)
            Assert.Equal(root.Value, health.EndpointJobRoots[root.Key]);
        Assert.Equal(host.SubmitFolder, health.SubmitFolder);
        Assert.Equal(host.JobsRoot, health.JobsRoot);
        Assert.Equal(host.ProfilesFolder, health.ProfilesFolder);
        Assert.Equal(host.ScratchFolder, health.ScratchFolder);
        Assert.Equal(host.DeepVerificationRoot, health.DeepVerificationRoot);
        Assert.Contains("--pairing-key <redacted>", health.ServiceCommandLine);
    }

    [Fact]
    public async Task Health_CanBeReadThroughOrchestratorClientAlias()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var health = await client.GetHealthAsync();

        Assert.Equal("ok", health.Status);
        Assert.Equal("orchestrator", health.Role);
        Assert.Equal("orchestrator", health.TopologyRole);
    }

    [Fact]
    public async Task Health_ReportsStartupRecoveryState()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        host.RecoveryStatus.MarkRecovering("Recovering previous jobs.");

        var health = await client.GetHealthAsync();

        Assert.Equal("recovering", health.RecoveryStatus);
        Assert.Equal("Recovering previous jobs.", health.RecoveryMessage);
    }

    [Fact]
    public async Task ListJobs_NoJobs_ReturnsEmpty()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var jobs = await client.ListJobsAsync();
        Assert.Empty(jobs);
    }

    [Fact]
    public async Task ListJobs_UsesSummaryMetadataWithoutLoadingPlan()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var job = await host.JobStore.CreateJobAsync(
            CopyPlan("run-summary-only", "photo.jpg", 10),
            profileId: "backup",
            displayName: "Backup");
        File.Delete(Path.Combine(job.JobFolder, "plan.json"));

        var jobs = await client.ListJobsAsync();

        var listed = Assert.Single(jobs);
        Assert.Equal("run-summary-only", listed.RunId);
        Assert.Equal("Backup", listed.DisplayName);
        Assert.Equal("backup", listed.JobDefinitionName);
    }

    [Fact]
    public async Task GetJob_UnknownRunId_ReturnsNull()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var job = await client.GetJobAsync("nope");
        Assert.Null(job);
    }

    [Fact]
    public async Task GetJob_MaterializingJobDirectoryWithoutJobJson_ReturnsNull()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        Directory.CreateDirectory(Path.Combine(host.JobsRoot, "run-materializing"));

        var job = await client.GetJobAsync("run-materializing");

        Assert.Null(job);
    }

    [Fact]
    public async Task Submit_WritesSubmitFile()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var planPath = Path.Combine(host.JobsRoot, "plan.json");
        await new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = "run-from-plan",
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        }, planPath);

        var result = await client.SubmitReviewedAsync(new SubmitDto(
            PlanPath: planPath));

        Assert.NotEqual("run-from-plan", result.RunId);
        Assert.Matches("^[a-f0-9]{32}$", result.RunId);
        Assert.True(File.Exists(result.SubmitFile));

        var submit = await SubmitProtocol.TryReadAsync(result.SubmitFile);
        Assert.NotNull(submit);
        Assert.Equal(result.RunId, submit.RunId);
        Assert.Equal(SubmitProtocol.ApprovedPlanPath(host.SubmitFolder, result.RunId), submit.PlanPath);
        var reader = new JsonSyncPlanReader();
        var reviewed = await reader.ReadAsync(planPath);
        await new JsonSyncPlanWriter().WriteAsync(reviewed with { RightRoot = @"C:\Different" }, planPath);
        var queued = await reader.ReadAsync(submit.PlanPath);
        Assert.Equal(reviewed.RightRoot, queued.RightRoot);
        Assert.Equal(submit.PlanRevision, PlanRevision.Compute(queued));
    }

    [Fact]
    public async Task Submit_WhenReviewedPlanChanges_RejectsInsteadOfQueuingCurrentFile()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var path = Path.Combine(host.JobsRoot, "reviewed.plan.json");
        await WritePlanAsync(path, "reviewed");
        var reviewed = await new JsonSyncPlanReader().ReadAsync(path);
        var request = new SubmitDto(path, PlanRevision: PlanRevision.Compute(reviewed), RequestId: Guid.NewGuid());
        await new JsonSyncPlanWriter().WriteAsync(reviewed with { RightRoot = @"C:\Different" }, path);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitAsync(request));

        Assert.Contains("plan-revision-changed", error.Message);
        Assert.True(SubmissionRejection.Confirmed(error, new(request.RequestId, false)));
        Assert.False(SubmissionRejection.Confirmed(error, new(request.RequestId, true)));
        Assert.Empty(Directory.EnumerateFiles(host.SubmitFolder, "*.submit.json"));
        Assert.Empty(Directory.EnumerateFiles(host.SubmitFolder, "*.approved-plan.json"));
    }

    [Fact]
    public async Task SubmitGroup_StaleReviewRejectsTheWholeRequest()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var request = await CreateGroupRequestAsync(host);
        var stale = request with { Plans = [request.Plans[0], request.Plans[1] with { PlanRevision = "stale" }] };
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitGroupAsync(stale));
        Assert.Contains("plan-revision-changed", error.Message);
        Assert.True(SubmissionRejection.Confirmed(error, new(request.RequestId, true)));
        Assert.Empty(await client.ListJobGroupsAsync());
        Assert.Empty(new FileSubmitQueue(host.SubmitFolder).ListPendingSubmitFiles());
        var corrected = await client.SubmitGroupAsync(request with { RequestId = Guid.NewGuid() });
        Assert.Equal(2, corrected.Children.Count);
    }

    [Fact]
    public async Task Submit_SuspiciousPlanWithoutOverride_ReturnsDetailedFailure()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var planPath = Path.Combine(host.JobsRoot, "suspicious.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(SuspiciousNewExtensionPlan(), planPath);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitReviewedAsync(new SubmitDto(
            PlanPath: planPath)));

        Assert.Contains("suspicious-plan", ex.Message);
        Assert.Contains("SUSPICIOUS_NEW_EXTENSION_WAVE", ex.Message);
        Assert.Empty(Directory.EnumerateFiles(host.SubmitFolder, "*.submit.json"));
    }

    [Fact]
    public async Task Submit_SuspiciousPlanWithOverride_WritesSubmitFileAndCarriesApproval()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var planPath = Path.Combine(host.JobsRoot, "reviewed-suspicious.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(SuspiciousNewExtensionPlan(), planPath);

        var result = await client.SubmitReviewedAsync(new SubmitDto(
            PlanPath: planPath,
            SafetyOverrideApproved: true));

        var submit = await SubmitProtocol.TryReadAsync(result.SubmitFile);
        Assert.NotNull(submit);
        Assert.True(submit.SafetyOverrideApproved);
    }

    [Fact]
    public async Task SingleSubmission_CanRetryAfterTheReviewedFileIsGone()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var path = Path.Combine(host.ScratchFolder, "named-single.plan.json");
        var plan = CopyPlan("single", "file.bin", 16);
        await new JsonSyncPlanWriter().WriteAsync(plan, path);
        var request = new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid());

        var admissions = await Task.WhenAll(client.SubmitAsync(request), client.SubmitAsync(request));
        var first = admissions[0];
        Assert.Equal(first, admissions[1]);
        File.Delete(path);
        var id = new SubmissionIdentity(request.RequestId, false);
        var receipt = Path.Combine(host.JobsRoot, "_groups", id.AdmissionId, "group.json");
        File.Move(receipt, receipt + ".held");
        Directory.CreateDirectory(receipt);
        var unknown = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitAsync(request));
        Assert.False(SubmissionRejection.Confirmed(unknown, id));
        Directory.Delete(receipt);
        File.Move(receipt + ".held", receipt);
        var retry = await client.SubmitAsync(request);

        Assert.Equal(first, retry);
        Assert.Empty(await client.ListJobGroupsAsync());
        var rejected = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SubmitAsync(request with { JobName = "changed intent" }));
        Assert.Contains("request-content-changed", rejected.Message);
        Assert.Single(new FileSubmitQueue(host.SubmitFolder).ListPendingSubmitFiles());
    }

    [Fact]
    public async Task Submit_OverlappingIdenticalRequestsShareTheFirstRefusal()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var plan = CopyPlan("single", "file.bin", 16);
        var reader = new OneTimeRefusal(plan);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(admissionPlans: reader);
        var path = Path.Combine(host.ScratchFolder, "reviewed.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(plan, path);
        var request = new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid());
        var first = host.Admission.SubmitAsync(request, limit.Token);
        await reader.Reading.Task.WaitAsync(limit.Token);
        var second = host.Admission.SubmitAsync(request, limit.Token);
        using var cancel = new CancellationTokenSource();
        var cancelled = host.Admission.SubmitAsync(request, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        reader.Release.SetResult();
        var refusal = await Assert.ThrowsAsync<JobAdmissionException>(() => first);
        Assert.Equal(new SubmissionIdentity(request.RequestId, false).AdmissionId, refusal.RejectedAdmission);
        var repeated = await Assert.ThrowsAsync<JobAdmissionException>(() => second);
        Assert.Equal(refusal.RejectedAdmission, repeated.RejectedAdmission);
        Assert.Equal(1, reader.Attempts);
        Assert.Empty(new FileSubmitQueue(host.SubmitFolder).ListPendingSubmitFiles());
        var corrected = await host.Admission.SubmitAsync(request with { RequestId = Guid.NewGuid() }, limit.Token);
        Assert.Equal(corrected.SubmitFile, Assert.Single(new FileSubmitQueue(host.SubmitFolder).ListPendingSubmitFiles()));
    }

    // Only the first admission attempt encounters the temporary pre-commit refusal.
    private sealed class OneTimeRefusal(SyncPlan plan) : IAdmissionPlanReader
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Attempts;

        public async Task<SyncPlan> ReadForAdmissionAsync(string sourcePath, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref Attempts) > 1) return plan;
            Reading.SetResult();
            await Release.Task.WaitAsync(cancellationToken);
            throw new InvalidDataException("Review unavailable on the first attempt.");
        }
    }

    [Fact]
    public async Task SingleSubmission_ConcurrentDifferentContentCommitsOnlyOneRun()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var path = Path.Combine(host.ScratchFolder, "reviewed.plan.json");
        var plan = CopyPlan("single", "file.bin", 16);
        await new JsonSyncPlanWriter().WriteAsync(plan, path);
        var request = new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid());

        var attempts = new[] { client.SubmitAsync(request), client.SubmitAsync(request with { JobName = "different intent" }) };
        var failures = await Task.WhenAll(attempts.Select(attempt => Record.ExceptionAsync(() => attempt).AsTask()));

        var conflict = Assert.IsType<HttpRequestException>(Assert.Single(failures.OfType<Exception>()));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("request-content-changed", conflict.Message);
        var winner = await Assert.Single(attempts, attempt => attempt.IsCompletedSuccessfully);
        Assert.Equal(winner.SubmitFile, Assert.Single(new FileSubmitQueue(host.SubmitFolder).ListPendingSubmitFiles()));
    }

    [Fact]
    public async Task Configuration_PreservesSilenceAndUnrelatedSettingsAcrossRestart()
    {
        using var root = new TempDirectory();
        var path = Path.Combine(root.Root, "service.json");
        await File.WriteAllTextAsync(path, """{"role":"orchestrator","operatorGroup":"existing"}""");
        RuntimeConfigurationDto saved;
        await using (var first = await OrchestratorHttpHostFixture.StartAsync(retainedState: root))
        {
            using var client = new HttpOrchestratorControlClient(first.BaseAddress);
            var initial = await client.GetConfigurationAsync();
            Assert.True(initial.UserInterface.PlayCompletionSounds);
            saved = await client.UpdateConfigurationAsync(initial with
            {
                UserInterface = new() { PlayCompletionSounds = false },
                PlanSafety = initial.PlanSafety with { MinimumActionCountForNewExtensionWave = 101 },
                Waits = initial.Waits with { FileLockMinutes = 11 },
                RecoveryHours = 38,
                DestinationSpace = initial.DestinationSpace with { MinimumFreeBytes = 8388608 }
            });
            Assert.False(saved.UserInterface.PlayCompletionSounds);
        }
        Assert.Equal("existing", global::ServiceHostConfig.LoadIfExists(path)!.OperatorGroup);
        await using var reopened = await OrchestratorHttpHostFixture.StartAsync(retainedState: root);
        using var returning = new HttpOrchestratorControlClient(reopened.BaseAddress);
        var loaded = await returning.GetConfigurationAsync();
        Assert.False(loaded.UserInterface.PlayCompletionSounds);
        Assert.NotEqual(saved.Revision, loaded.Revision);
        Assert.Equal(saved with { Revision = loaded.Revision }, loaded);
        Assert.Equal(loaded, (await returning.GetHealthAsync()).Configuration);
    }

    [Fact]
    public async Task Configuration_UpdateChangesSuspiciousPlanThresholdsImmediately()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var configuration = await client.GetConfigurationAsync();
        Assert.Equal(50, configuration.PlanSafety.MinimumActionCountForNewExtensionWave);
        Assert.Equal(24, configuration.RecoveryHours);

        var updated = await client.UpdateConfigurationAsync(configuration with
        {
            RecoveryHours = 36,
            PlanSafety = configuration.PlanSafety with
            {
                MinimumActionCountForNewExtensionWave = 100
            }
        });

        Assert.Equal(100, updated.PlanSafety.MinimumActionCountForNewExtensionWave);
        Assert.Contains("minimumActionCountForNewExtensionWave", File.ReadAllText(host.ServiceConfigPath));

        var stale = await Assert.ThrowsAsync<HttpRequestException>(() => client.UpdateConfigurationAsync(
            configuration with { UserInterface = new UserInterfaceOptions { PlayCompletionSounds = false } }));
        Assert.Contains("configuration-changed", stale.Message);
        var persisted = await client.GetConfigurationAsync();
        Assert.Equal(updated.Revision, persisted.Revision);
        Assert.Equal(100, persisted.PlanSafety.MinimumActionCountForNewExtensionWave);
        Assert.Equal(36, persisted.RecoveryHours);
        Assert.Contains("\"recoveryHours\": 36", File.ReadAllText(host.ServiceConfigPath));
        Assert.Equal(36, global::ServiceHostConfig.LoadIfExists(host.ServiceConfigPath)!.RecoveryHours);
        Assert.True(persisted.UserInterface.PlayCompletionSounds);

        var planPath = Path.Combine(host.JobsRoot, "new-extension-under-custom-threshold.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(SuspiciousNewExtensionPlan(), planPath);

        var original = await new JsonSyncPlanReader().ReadAsync(planPath);
        var findings = new SuspiciousBatchPlanSafetyGuard().Assess(original);
        Assert.True(findings.IsBlocked);
        var reviewed = new SubmitDto(planPath, true, PlanRevision: PlanRevision.Compute(original),
            SafetyAssessmentRevision: PlanRevision.ComputeSafetyAssessment(findings), RequestId: Guid.NewGuid());
        var changed = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitAsync(reviewed));
        Assert.True(SubmissionRejection.Confirmed(changed, new(reviewed.RequestId, false)));
        Assert.Contains("safety-assessment-changed", changed.Message);
        Assert.Empty(new FileSubmitQueue(host.SubmitFolder).ListPendingSubmitFiles());

        var result = await client.SubmitReviewedAsync(new SubmitDto(
            PlanPath: planPath));

        Assert.True(File.Exists(result.SubmitFile));
        await client.UpdateConfigurationAsync(persisted with { RecoveryHours = 0 });
        Assert.Equal(36, (await SubmitProtocol.TryReadAsync(result.SubmitFile))!.RecoveryHours);
    }

    [Fact]
    public async Task SubmitGroup_WritesSubmitFilesAndReturnsAggregatedGroup()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var firstPlan = Path.Combine(host.JobsRoot, "pair-1.plan.json");
        var secondPlan = Path.Combine(host.JobsRoot, "pair-2.plan.json");
        await WritePlanAsync(firstPlan, "run-pair-1");
        await WritePlanAsync(secondPlan, "run-pair-2");

        var result = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(firstPlan, "photos", "Photos"),
            new SubmitGroupPlanDto(secondPlan, "docs", "Docs")
        ], Guid.NewGuid()));

        Assert.StartsWith("group-", result.GroupId);
        Assert.Equal(2, result.Children.Count);
        Assert.All(result.Children, child => Assert.True(File.Exists(child.SubmitFile)));
        Assert.DoesNotContain(result.Children, child => child.RunId is "run-pair-1" or "run-pair-2");
        Assert.Equal(2, result.Children.Select(child => child.RunId).Distinct(StringComparer.Ordinal).Count());

        var groups = await client.ListJobGroupsAsync();
        var group = Assert.Single(groups);
        Assert.Equal(result.GroupId, group.GroupId);
        Assert.Equal(JobStatus.Created, group.Status);
        Assert.Equal(["photos", "docs"], group.Children.Select(c => c.FolderPairId ?? "").ToArray());
    }

    [Fact]
    public async Task SubmitGroup_BlocksWhenAggregateDestinationSpaceExceedsVolume()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var storage = new SystemFileSystem();
        var available = storage.GetAvailableFreeSpace(host.JobsRoot) ?? throw new IOException("Test volume is unavailable.");
        // Other tests can release space between the initial sample and the service probe.
        var perPlanBytes = available - available / 3;
        var firstPlan = Path.Combine(host.JobsRoot, "space-pair-1.plan.json");
        var secondPlan = Path.Combine(host.JobsRoot, "space-pair-2.plan.json");
        await WriteCopyPlanAsync(firstPlan, "space-pair-1", Path.Combine(host.JobsRoot, "dest-a"), perPlanBytes);
        await WriteCopyPlanAsync(secondPlan, "space-pair-2", Path.Combine(host.JobsRoot, "dest-b"), perPlanBytes);

        var scheduler = new DestinationSpaceScheduler(storage);
        var reader = new JsonSyncPlanReader();
        Assert.True(scheduler.ScheduleEndpointBatches([await reader.ReadAsync(firstPlan)]).IsSafe);
        Assert.True(scheduler.ScheduleEndpointBatches([await reader.ReadAsync(secondPlan)]).IsSafe);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SubmitReviewedGroupAsync(new SubmitGroupDto(
            [
                new SubmitGroupPlanDto(firstPlan, "photos", "Photos"),
                new SubmitGroupPlanDto(secondPlan, "docs", "Docs")
            ], Guid.NewGuid())));

        Assert.Contains("destination-space", ex.Message);
        Assert.Empty(Directory.EnumerateFiles(host.SubmitFolder));
        Assert.Empty(await client.ListJobGroupsAsync());
    }

    [Fact]
    public async Task GetJobGroup_KnownGroup_IncludesAggregateExecutionProgress()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const long mib = 1024L * 1024L;
        var firstPlan = Path.Combine(host.JobsRoot, "progress-pair-1.plan.json");
        var secondPlan = Path.Combine(host.JobsRoot, "progress-pair-2.plan.json");
        await WritePlanAsync(firstPlan, "plan-pair-1");
        await WritePlanAsync(secondPlan, "plan-pair-2");
        var copiedAt = DateTimeOffset.UtcNow.AddSeconds(-2);

        var submit = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(firstPlan, "photos", "Photos"),
            new SubmitGroupPlanDto(secondPlan, "docs", "Docs")
        ], Guid.NewGuid()));

        var firstJob = await host.JobStore.CreateJobAsync(
            CopyPlan(submit.Children[0].RunId, "a.bin", 50 * mib),
            profileId: "backup",
            displayName: "Backup");
        await host.JobStore.UpdateStatusAsync(firstJob, JobStatus.Running);
        await AppendFinalizedCopyAsync(firstJob, copiedAt.AddSeconds(-5), copiedAt, 50 * mib);

        var secondJob = await host.JobStore.CreateJobAsync(
            CopyPlan(submit.Children[1].RunId, "b.bin", 100 * mib),
            profileId: "backup",
            displayName: "Backup");
        await host.JobStore.UpdateStatusAsync(secondJob, JobStatus.Running);
        await secondJob.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt.AddSeconds(-4),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Streaming source to destination-volume staging."
        });
        await secondJob.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt.AddSeconds(1),
            FromState = ActionState.CopyingToStaging,
            ToState = ActionState.CopyingToStaging,
            Message = "Copy progress: 25.0 MB of 100.0 MB staged.",
            Details = new Dictionary<string, string>
            {
                ["bytesCopied"] = (25 * mib).ToString(),
                ["totalBytes"] = (100 * mib).ToString()
            }
        });

        await firstJob.EventLog.FlushAsync();
        await secondJob.EventLog.FlushAsync();
        var defaultGroup = await client.GetJobGroupAsync(submit.GroupId);
        Assert.NotNull(defaultGroup);
        Assert.Null(defaultGroup!.ExecutionProgress);

        var group = await client.GetJobGroupAsync(
            submit.GroupId,
            includeExecutionProgress: true);

        Assert.NotNull(group?.ExecutionProgress);
        Assert.Equal(150 * mib, group!.ExecutionProgress!.TotalCopyBytes);
        Assert.Equal(75 * mib, group.ExecutionProgress.CopiedBytes);
        Assert.Equal(75 * mib, group.ExecutionProgress.RemainingCopyBytes);
        Assert.Equal(150 * mib, group.ExecutionProgress.TotalVerifyBytes);
        Assert.Equal(50 * mib, group.ExecutionProgress.VerifiedBytes);
        Assert.Equal(100 * mib, group.ExecutionProgress.RemainingVerifyBytes);
        Assert.True(group.ExecutionProgress.CurrentMegabytesPerSecond > 0);
        Assert.True(group.ExecutionProgress.OneMinuteAverageMegabytesPerSecond > 0);
        Assert.True(group.ExecutionProgress.OneMinuteVerifyMegabytesPerSecond > 0);
        Assert.True(group.ExecutionProgress.CautiousEtaSeconds > 0);
    }

    [Fact]
    public async Task GetJobGroup_QueuedChild_IncludesQueuedPlanBytesInExecutionProgress()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const long mib = 1024L * 1024L;
        var activePlan = Path.Combine(host.JobsRoot, "active-pair.plan.json");
        var queuedPlan = Path.Combine(host.JobsRoot, "queued-pair.plan.json");
        await WriteCopyPlanAsync(activePlan, "active-pair", Path.Combine(host.JobsRoot, "dest-a"), 50 * mib);
        await WriteCopyPlanAsync(queuedPlan, "queued-pair", Path.Combine(host.JobsRoot, "dest-b"), 100 * mib);
        var copiedAt = DateTimeOffset.UtcNow.AddSeconds(-2);

        var submit = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(activePlan, "photos", "Photos"),
            new SubmitGroupPlanDto(queuedPlan, "movies", "Movies")
        ], Guid.NewGuid()));

        var activeJob = await host.JobStore.CreateJobAsync(
            CopyPlan(submit.Children[0].RunId, "a.bin", 50 * mib),
            profileId: "backup",
            displayName: "Backup");
        await host.JobStore.UpdateStatusAsync(activeJob, JobStatus.Running);
        await activeJob.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt.AddSeconds(-4),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Streaming source to destination-volume staging."
        });
        await activeJob.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt,
            FromState = ActionState.CopyingToStaging,
            ToState = ActionState.CopyingToStaging,
            Message = "Copy progress: 25.0 MB of 50.0 MB staged.",
            Details = new Dictionary<string, string>
            {
                ["bytesCopied"] = (25 * mib).ToString(),
                ["totalBytes"] = (50 * mib).ToString()
            }
        });

        await activeJob.EventLog.FlushAsync();
        using var queuedPlanGuard = File.Open(Path.Combine(host.SubmitFolder,
            $"{submit.Children[1].RunId}.approved-plan.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var http = new HttpClient { BaseAddress = new Uri(host.BaseAddress) };
        var group = await http.GetFromJsonAsync<JobGroupSummaryDto>(
            $"job-groups/{submit.GroupId}?includeExecutionProgress=true");

        Assert.NotNull(group?.ExecutionProgress);
        Assert.Equal(150 * mib, group!.ExecutionProgress!.TotalCopyBytes);
        Assert.Equal(25 * mib, group.ExecutionProgress.CopiedBytes);
        Assert.Equal(125 * mib, group.ExecutionProgress.RemainingCopyBytes);
        Assert.Equal(150 * mib, group.ExecutionProgress.TotalVerifyBytes);
        Assert.Equal(0, group.ExecutionProgress.VerifiedBytes);
        Assert.Equal(150 * mib, group.ExecutionProgress.RemainingVerifyBytes);
    }

    [Fact]
    public async Task GetJobGroup_MaterializingChildDirectoryWithoutJobJson_TreatsChildAsCreated()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var planPath = Path.Combine(host.JobsRoot, "materializing-child.plan.json");
        await WritePlanAsync(planPath, "materializing-child-plan");
        var submit = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(planPath, "photos", "Photos")
        ], Guid.NewGuid()));
        Directory.CreateDirectory(Path.Combine(submit.GroupFolder, "pair-001"));

        var group = await client.GetJobGroupAsync(submit.GroupId);

        Assert.NotNull(group);
        var child = Assert.Single(group!.Children);
        Assert.Equal(JobStatus.Created, child.Status);
        Assert.Null(child.JobFolder);
    }

    [Fact]
    public async Task ListJobGroups_UsesChildMetadataWithoutReadingPlans()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var planPath = Path.Combine(host.JobsRoot, "metadata-only-child.plan.json");
        await WritePlanAsync(planPath, "metadata-only-child");

        var submit = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(planPath, "photos", "Photos")
        ], Guid.NewGuid()));

        var job = await host.JobStore.CreateJobAsync(
            CopyPlan(submit.Children[0].RunId, "a.bin", 1),
            profileId: "backup",
            displayName: "Backup");
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);
        File.Delete(Path.Combine(job.JobFolder, "plan.json"));

        var group = Assert.Single(await client.ListJobGroupsAsync());

        Assert.Equal(submit.GroupId, group.GroupId);
        var child = Assert.Single(group.Children);
        Assert.Equal(JobStatus.Running, child.Status);
        Assert.Equal(job.JobFolder, child.JobFolder);
    }

    [Fact]
    public async Task ListJobGroups_KnownGroup_OmitsExecutionProgressForFastHistoryLoad()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const long mib = 1024L * 1024L;
        var planPath = Path.Combine(host.JobsRoot, "list-progress-pair.plan.json");
        await WritePlanAsync(planPath, "list-progress-pair");
        var copiedAt = DateTimeOffset.UtcNow.AddSeconds(-2);

        var submit = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(planPath, "photos", "Photos")
        ], Guid.NewGuid()));

        var job = await host.JobStore.CreateJobAsync(
            CopyPlan(submit.Children[0].RunId, "a.bin", 50 * mib),
            profileId: "backup",
            displayName: "Backup");
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);
        await AppendCopyAsync(job, copiedAt.AddSeconds(-5), copiedAt, 50 * mib);

        var group = Assert.Single(await client.ListJobGroupsAsync());

        Assert.Equal(submit.GroupId, group.GroupId);
        Assert.Null(group.ExecutionProgress);
    }

    [Fact]
    public async Task GetJobReviewPlans_KnownRunId_ReturnsDurablePlan()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var job = await host.JobStore.CreateJobAsync(
            CopyPlan("run-review", "photo.jpg", 123),
            profileId: "backup",
            displayName: "Backup");
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Completed);

        var review = await client.GetReviewPlansAsync("run-review");

        Assert.NotNull(review);
        Assert.Equal("run-review", review!.RunId);
        Assert.Equal("Backup", review.DisplayName);
        Assert.Equal("backup", review.JobDefinitionName);
        var plan = Assert.Single(review.Plans);
        Assert.Equal("pair-1", plan.FolderPairId);
        Assert.Equal(Path.Combine(job.JobFolder, "plan.json"), plan.Plan.PlanPath);
        Assert.Equal("photo.jpg", Assert.Single(plan.Plan.Actions).RelativePath);
    }

    [Fact]
    public async Task GetJobGroupReviewPlans_ReturnsRetainedChildPlansBeforeChildrenAreClaimed()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var firstPlan = Path.Combine(host.JobsRoot, "review-pair-1.plan.json");
        var secondPlan = Path.Combine(host.JobsRoot, "review-pair-2.plan.json");
        await WriteCopyPlanAsync(firstPlan, "review-pair-1", Path.Combine(host.JobsRoot, "dest-a"), 10);
        await WriteCopyPlanAsync(secondPlan, "review-pair-2", Path.Combine(host.JobsRoot, "dest-b"), 20);

        var submit = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(firstPlan, "photos", "Photos"),
            new SubmitGroupPlanDto(secondPlan, "docs", "Docs")
        ], Guid.NewGuid()));
        Directory.CreateDirectory(Path.Combine(submit.GroupFolder, "pair-001"));

        var review = await client.GetReviewPlansAsync(submit.GroupId);

        Assert.NotNull(review);
        Assert.Equal(submit.GroupId, review!.RunId);
        Assert.Equal(["photos", "docs"], review.Plans.Select(p => p.FolderPairId ?? "").ToArray());
        Assert.Equal(["Photos", "Docs"], review.Plans.Select(p => p.FolderPairDisplayName).ToArray());
        Assert.Equal(submit.Children.Select(child => SubmitProtocol.ApprovedPlanPath(host.SubmitFolder, child.RunId)),
            review.Plans.Select(p => p.Plan.PlanPath));
        Assert.All(review.Plans, p => Assert.Single(p.Plan.Actions));
    }

    [Fact]
    public async Task PauseResumeAndCancelGroup_TargetsClaimedAndUnclaimedChildren()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var firstPlan = Path.Combine(host.JobsRoot, "control-pair-1.plan.json");
        var secondPlan = Path.Combine(host.JobsRoot, "control-pair-2.plan.json");
        await WritePlanAsync(firstPlan, "control-pair-1");
        await WritePlanAsync(secondPlan, "control-pair-2");

        var submit = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(firstPlan, "photos", "Photos"),
            new SubmitGroupPlanDto(secondPlan, "docs", "Docs")
        ], Guid.NewGuid()));
        var claimedRunId = submit.Children[0].RunId;
        var unclaimedRunId = submit.Children[1].RunId;
        var claimedJob = await host.JobStore.CreateJobAsync(
            CopyPlan(claimedRunId, "photo.jpg", 10),
            profileId: "backup",
            displayName: "Backup");
        await host.JobStore.UpdateStatusAsync(claimedJob, JobStatus.Running);
        Directory.CreateDirectory(Path.Combine(host.JobsRoot, unclaimedRunId));

        var pause = await client.PauseGroupAsync(submit.GroupId);
        Assert.True(pause.Paused);
        Assert.True(host.PauseController.IsPaused(claimedRunId));
        Assert.True(host.PauseController.IsPaused(unclaimedRunId));

        var resume = await client.ResumeGroupAsync(submit.GroupId);
        Assert.False(resume.Paused);
        Assert.False(host.PauseController.IsPaused(claimedRunId));
        Assert.False(host.PauseController.IsPaused(unclaimedRunId));

        var cancel = await client.CancelGroupAsync(submit.GroupId);
        Assert.True(cancel.CancelRequested);
        Assert.True(host.PauseController.IsCancelRequested(claimedRunId));
        Assert.True(host.PauseController.IsCancelRequested(unclaimedRunId));

        var supersededPause = await client.PauseGroupAsync(submit.GroupId);
        Assert.Equal("group-cancel-requested", supersededPause.Outcome);
        Assert.True(supersededPause.CancelRequested);
        Assert.False(supersededPause.Paused);
        Assert.All(supersededPause.EffectiveControls!, effect => Assert.Equal(JobControlMode.Cancel, effect.Mode));
    }

    [Fact]
    public async Task PauseResume_KnownRunId_TogglesPauseController()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var job = await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        });
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);

        var pauseResult = await client.PauseAsync("run-1");
        Assert.True(pauseResult.Paused);
        Assert.True(host.PauseController.IsPaused("run-1"));

        var resumeResult = await client.ResumeAsync("run-1");
        Assert.False(resumeResult.Paused);
        Assert.False(host.PauseController.IsPaused("run-1"));
    }

    [Fact]
    public async Task Pause_UnknownRunId_Returns404()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.PauseAsync("does-not-exist"));
    }

    [Fact]
    public async Task Cancel_UnknownRunId_Returns404()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.CancelAsync("does-not-exist"));
    }

    [Fact]
    public async Task GetJob_KnownRunId_RoundTripsStatus()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        // Seed: create a job through the JobStore (same path the orchestrator uses).
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-roundtrip",
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight
                }
            ]
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);

        var status = await client.GetJobAsync("run-roundtrip");

        Assert.NotNull(status);
        Assert.Equal(JobStatus.Running, status!.Status);
        Assert.Equal(1, status.TotalActions);
        Assert.Equal(1, status.Approved);
    }

    [Fact]
    public async Task GetJob_KnownRunId_ExposesFinalizingCount()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-finalizing",
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight
                }
            ]
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = DateTimeOffset.UtcNow,
            FromState = ActionState.DestinationVerifying,
            ToState = ActionState.Finalizing,
            Message = "Destination endpoint verified payload and finalized locally."
        });

        var status = await client.GetJobAsync("run-finalizing");

        Assert.NotNull(status);
        Assert.Equal(1, status!.Finalizing);
        Assert.Equal(0, status.Finalized);
    }

    [Fact]
    public async Task GetJob_KnownRunId_IncludesExecutionProgress()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const long bytes = 100L * 1024L * 1024L;
        var copiedAt = DateTimeOffset.UtcNow.AddSeconds(-2);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-progress",
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = bytes
                }
            ]
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt.AddSeconds(-10),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Streaming source to destination-volume staging."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt,
            FromState = ActionState.CopyingToStaging,
            ToState = ActionState.CopiedToStaging,
            Message = $"Staged {bytes} bytes; hash=abc.",
            Details = new Dictionary<string, string> { ["bytes"] = bytes.ToString() }
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt.AddSeconds(1),
            FromState = ActionState.CopiedToStaging,
            ToState = ActionState.DestinationVerifying,
            Message = "Awaiting endpoint result."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt.AddSeconds(2),
            FromState = ActionState.DestinationVerifying,
            ToState = ActionState.Finalized,
            Message = "Endpoint finalized."
        });

        await job.EventLog.FlushAsync();
        var status = await client.GetJobAsync("run-progress");

        Assert.NotNull(status?.ExecutionProgress);
        Assert.Equal(bytes, status!.ExecutionProgress!.TotalCopyBytes);
        Assert.Equal(bytes, status.ExecutionProgress.CopiedBytes);
        Assert.Equal(0, status.ExecutionProgress.RemainingCopyBytes);
        Assert.Equal(bytes, status.ExecutionProgress.TotalVerifyBytes);
        Assert.Equal(bytes, status.ExecutionProgress.VerifiedBytes);
        Assert.Equal(0, status.ExecutionProgress.RemainingVerifyBytes);
        Assert.True(status.ExecutionProgress.CurrentMegabytesPerSecond > 0);
        Assert.True(status.ExecutionProgress.OneMinuteAverageMegabytesPerSecond > 0);
        Assert.True(status.ExecutionProgress.OneMinuteVerifyMegabytesPerSecond > 0);
        Assert.Equal(0, status.ExecutionProgress.CautiousEtaSeconds);
    }

    [Fact]
    public async Task GetJob_PendingJobWithHistory_UsesHistoricalEtaSeed()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const long bytes = 100L * 1024L * 1024L;
        var plan = CopyPlan("run-history-progress", "history.bin", bytes);
        var historyStore = new JsonPerformanceHistoryStore(host.ProfilesFolder, new SystemClock());
        await historyStore.SaveObservationAsync(
            Observation(HistoryKey("backup", "photos", plan), copyBytes: bytes, copySeconds: 10, verifySeconds: 20),
            CancellationToken.None);
        var job = await host.JobStore.CreateJobAsync(
            plan,
            profileId: "backup",
            displayName: "Backup",
            folderPairId: "photos");
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);

        var status = await client.GetJobAsync("run-history-progress");

        Assert.NotNull(status?.ExecutionProgress);
        Assert.Equal("photos", status.FolderPairId);
        Assert.Equal(ProgressEstimateSource.Historical, status!.ExecutionProgress!.EtaEstimateSource);
        Assert.Equal(1, status.ExecutionProgress.HistoricalSampleCount);
        Assert.True(status.ExecutionProgress.CautiousEtaSeconds > 0);
        Assert.Equal(EstimateConfidence.Low, status.ExecutionProgress.EtaConfidence);
    }

    [Fact]
    public async Task GetJob_TwoWayHistoryOnlySeedsTheMatchingApprovedRoute()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const long bytes = 100L * 1024L * 1024L;
        var left = CopyPlan("history-left", "history.bin", bytes) with { SyncMode = SyncMode.TwoWay };
        var action = Assert.Single(left.Actions);
        left = left with { Actions = [action with { TwoWayReview = new(EndpointSide.Left, false, false, null, "left") }] };
        var right = left with
        {
            RunIdCandidate = "history-right",
            Actions = [action with { TwoWayReview = new(EndpointSide.Right, false, false, null, "right") }]
        };
        var rightKey = Assert.IsType<PerformanceHistoryKey>(PerformanceHistoryKeyBuilder.TryBuild(right, "backup", "photos"));
        var historyStore = new JsonPerformanceHistoryStore(host.ProfilesFolder, new SystemClock());
        await historyStore.SaveObservationAsync(Observation(rightKey, bytes, 10, 20), CancellationToken.None);
        var leftJob = await host.JobStore.CreateJobAsync(left, profileId: "backup", folderPairId: "photos");
        var rightJob = await host.JobStore.CreateJobAsync(right, profileId: "backup", folderPairId: "photos");
        var restartedStore = new FileSystemJobStore(host.JobsRoot, new SystemClock());
        Assert.Equal(rightKey, (await restartedStore.ReadProgressAsync(rightJob.RunId))?.HistoryKey);

        Assert.Equal(ProgressEstimateSource.None, (await client.GetJobAsync(leftJob.RunId))?.ExecutionProgress?.EtaEstimateSource);
        Assert.Equal(ProgressEstimateSource.Historical, (await client.GetJobAsync(rightJob.RunId))?.ExecutionProgress?.EtaEstimateSource);

        // Simulate the persisted history and checkpoint from before directional attribution.
        foreach (var path in new[] { Path.Combine(rightJob.JobFolder, "progress.json"),
                     Path.Combine(host.ProfilesFolder, "performance", "backup.performance.json") })
        {
            var json = await File.ReadAllTextAsync(path);
            Assert.Contains(rightKey.SyncDirection, json);
            await File.WriteAllTextAsync(path, json.Replace(rightKey.SyncDirection, nameof(SyncMode.TwoWay), StringComparison.Ordinal));
        }

        var legacy = rightKey with { SyncDirection = nameof(SyncMode.TwoWay) };
        Assert.NotNull(await historyStore.TryLoadAsync(legacy, CancellationToken.None));
        Assert.Equal(ProgressEstimateSource.None, (await client.GetJobAsync(rightJob.RunId))?.ExecutionProgress?.EtaEstimateSource);
    }

    [Fact]
    public async Task GetJob_CorruptHistory_DoesNotBlockExecutionProgress()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const long bytes = 100L * 1024L * 1024L;
        Directory.CreateDirectory(Path.Combine(host.ProfilesFolder, "performance"));
        await File.WriteAllTextAsync(Path.Combine(host.ProfilesFolder, "performance", "backup.performance.json"), "{ not-json");
        var job = await host.JobStore.CreateJobAsync(
            CopyPlan("run-corrupt-history", "history.bin", bytes),
            profileId: "backup",
            displayName: "Backup",
            folderPairId: "photos");
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);

        var status = await client.GetJobAsync("run-corrupt-history");

        Assert.NotNull(status?.ExecutionProgress);
        Assert.Equal(ProgressEstimateSource.None, status!.ExecutionProgress!.EtaEstimateSource);
        Assert.Null(status.ExecutionProgress.HistoricalSampleCount);
    }

    [Fact]
    public async Task GetJobGroup_QueuedChildWithHistory_UsesHistoricalEtaSeed()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const long bytes = 100L * 1024L * 1024L;
        var planPath = Path.Combine(host.JobsRoot, "history-queued.plan.json");
        var plan = CopyPlan("history-queued", "history.bin", bytes);
        await new JsonSyncPlanWriter().WriteAsync(plan, planPath);
        var historyStore = new JsonPerformanceHistoryStore(host.ProfilesFolder, new SystemClock());
        await historyStore.SaveObservationAsync(
            Observation(HistoryKey("backup", "photos", plan), copyBytes: bytes, copySeconds: 10, verifySeconds: 20),
            CancellationToken.None);
        var submit = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(planPath, "photos", "Photos", JobDefinitionName: "backup")
        ], Guid.NewGuid()));

        var group = await client.GetJobGroupAsync(
            submit.GroupId,
            includeExecutionProgress: true);

        Assert.NotNull(group?.ExecutionProgress);
        Assert.Equal(ProgressEstimateSource.Historical, group!.ExecutionProgress!.EtaEstimateSource);
        Assert.Equal(1, group.ExecutionProgress.HistoricalSampleCount);
        Assert.True(group.ExecutionProgress.CautiousEtaSeconds > 0);
        Assert.Equal(EstimateConfidence.Low, group.ExecutionProgress.EtaConfidence);
    }

    [Fact]
    public void DestinationCheckpointsFollowApprovedReceivers()
    {
        var plan = CopyPlan("receiver", "a.txt", 10) with { SyncMode = SyncMode.OneWayRightToLeft };
        Assert.Equal(plan.LeftRoot, Assert.Single(JobProgressCheckpoint.Initial(plan).DestinationRoots));
        var action = Assert.Single(plan.Actions);
        var mixed = plan with
        {
            SyncMode = SyncMode.TwoWay,
            Actions = [
                action with { TwoWayReview = new(EndpointSide.Left, false, false, null, "one") },
                action with { ActionId = "second", TwoWayReview = new(EndpointSide.Right, false, false, null, "two") }
            ]
        };
        Assert.Equal([plan.RightRoot, plan.LeftRoot], JobProgressCheckpoint.Initial(mixed).DestinationRoots);
        Assert.Empty(JobProgressCheckpoint.Initial(plan with
        {
            Actions = [action with { Approval = PlanActionApproval.Ignore }]
        }).DestinationRoots);
    }

    [Fact]
    public async Task GetJob_KnownRunId_IncludesDestinationFreeSpace()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-destination-space",
            LeftRoot = @"C:\L",
            RightRoot = host.EndpointJobRoots["aegis"],
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight
                }
            ]
        };
        await host.JobStore.CreateJobAsync(plan);

        var status = await client.GetJobAsync("run-destination-space");

        var freeSpace = Assert.Single(status!.DestinationFreeSpace!);
        Assert.False(string.IsNullOrWhiteSpace(freeSpace.Volume));
        Assert.True(freeSpace.AvailableFreeBytes > 0);
    }

    [Fact]
    public async Task GetEvents_IncludesPlanRelativePathAndProgressDetails()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-events",
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("folder/a.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight
                }
            ]
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = DateTimeOffset.UtcNow,
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Copying.",
            Details = new Dictionary<string, string>
            {
                ["bytesCopied"] = "25",
                ["totalBytes"] = "100"
            }
        });

        var events = await client.GetEventsAsync("run-events");

        var ev = Assert.Single(events);
        Assert.Equal("folder/a.bin", ev.RelativePath);
        Assert.Equal(25, ev.BytesProcessed);
        Assert.Equal(100, ev.TotalBytes);
    }

    [Fact]
    public async Task GetJobDefinition_KnownRunId_ReturnsRerunnableDefinition()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-definition",
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        };
        await host.JobStore.CreateJobAsync(plan, profileId: "photos", displayName: "Photos", folderPairId: "custom-pair");

        var definition = await client.GetJobDefinitionAsync("run-definition");

        Assert.NotNull(definition);
        Assert.Equal("Photos", definition!.DisplayName);
        Assert.Equal("photos", definition.JobDefinitionName);
        var pair = Assert.Single(definition.FolderPairs);
        Assert.Equal("custom-pair", pair.Id);
        Assert.Equal(ManagedEndpointRoles.LeftId, pair.LeftEndpointId);
        Assert.Equal("Unknown", pair.DeletePolicy);
        Assert.Equal(@"C:\L", pair.LeftPath);
        Assert.Equal(@"C:\R", pair.RightPath);
    }

    [Fact]
    public async Task Cancel_KnownRunId_RequestsCancelWithoutMarkingTerminal()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-to-cancel",
            LeftRoot = "L", RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);

        var result = await client.CancelAsync("run-to-cancel");

        Assert.True(result.CancelRequested);
        Assert.True(host.PauseController.IsCancelRequested("run-to-cancel"));

        var reloaded = await host.JobStore.LoadJobAsync("run-to-cancel");
        Assert.Equal(JobStatus.Running, reloaded.Metadata.Status);
    }

    [Fact]
    public async Task Cancel_TerminalRunId_Returns400_AndDoesNotSetCancelFlag()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-completed",
            LeftRoot = "L", RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Completed);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.CancelAsync("run-completed"));

        Assert.False(host.PauseController.IsCancelRequested("run-completed"));
    }

    private static Task WritePlanAsync(string path, string runId) =>
        new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = runId,
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        }, path);

    private static Task WriteCopyPlanAsync(
        string path,
        string runId,
        string rightRoot,
        long bytes) =>
        new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = runId,
            LeftRoot = @"C:\L",
            RightRoot = rightRoot,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("payload.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = bytes,
                    ExpectedLastModifiedUtc = DateTimeOffset.UtcNow
                }
            ]
        }, path);

    private static SyncPlan CopyPlan(string runId, string relativePath, long bytes) => new()
    {
        RunIdCandidate = runId,
        LeftRoot = @"C:\L",
        RightRoot = @"C:\R",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = DateTimeOffset.UtcNow,
        Actions =
        [
            new SyncAction
            {
                ActionId = "act-0001",
                RelativePath = RelativeFilePath.Parse(relativePath),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = bytes,
                ExpectedLastModifiedUtc = DateTimeOffset.UtcNow
            }
        ]
    };

    private static async Task AppendCopyAsync(
        JobHandle job,
        DateTimeOffset startedAt,
        DateTimeOffset copiedAt,
        long bytes)
    {
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = startedAt,
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Streaming source to destination-volume staging."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt,
            FromState = ActionState.CopyingToStaging,
            ToState = ActionState.CopiedToStaging,
            Message = $"Staged {bytes} bytes; hash=abc.",
            Details = new Dictionary<string, string> { ["bytes"] = bytes.ToString() }
        });
    }

    private static async Task AppendFinalizedCopyAsync(
        JobHandle job,
        DateTimeOffset startedAt,
        DateTimeOffset copiedAt,
        long bytes)
    {
        await AppendCopyAsync(job, startedAt, copiedAt, bytes);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt.AddSeconds(1),
            FromState = ActionState.CopiedToStaging,
            ToState = ActionState.DestinationVerifying,
            Message = "Awaiting endpoint result."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = copiedAt.AddSeconds(2),
            FromState = ActionState.DestinationVerifying,
            ToState = ActionState.Finalized,
            Message = "Endpoint finalized."
        });
    }

    private static PerformanceHistoryKey HistoryKey(
        string profileId,
        string folderPairId,
        SyncPlan plan) =>
        new(
            ProfileId: profileId,
            FolderPairId: folderPairId,
            SyncDirection: plan.SyncMode.ToString(),
            SourceEndpointId: "firebird",
            DestinationEndpointId: "aegis",
            SourceRootIdentity: plan.LeftRoot.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            DestinationRootIdentity: plan.RightRoot.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            HashAlgorithm: "SHA-256",
            TransferMode: JobExecutionDispatchProof.EndpointPreconditionedExecutorKind);

    private static PerformanceObservation Observation(
        PerformanceHistoryKey key,
        long copyBytes,
        double copySeconds,
        double verifySeconds) =>
        new(
            Key: key,
            RunId: "run-history",
            StartedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-10),
            CompletedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-5),
            CompletedFileActions: 5,
            FailedFileActions: 0,
            WasCancelled: false,
            CopyBytes: copyBytes,
            CopySeconds: copySeconds,
            VerifyBytes: copyBytes,
            VerifySeconds: verifySeconds,
            ActionOverheadSeconds: 2,
            FinalizationOverheadSeconds: 1,
            Description: new PerformanceHistoryDescription(key.SourceRootIdentity, key.DestinationRootIdentity));

    private static SyncPlan SuspiciousNewExtensionPlan() => new()
    {
        RunIdCandidate = "run-suspicious",
        LeftRoot = @"C:\L",
        RightRoot = @"C:\R",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = DateTimeOffset.UtcNow,
        Actions = Enumerable.Range(1, 50).Select(i => new SyncAction
        {
            ActionId = $"act-{i:0000}",
            RelativePath = RelativeFilePath.Parse($"photo-{i:0000}.jpg"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = 100,
            ExpectedLastModifiedUtc = DateTimeOffset.UtcNow
        }).ToArray()
    };
}
