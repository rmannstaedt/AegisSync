using System.Text.Json;
using AegisSync.Service.Roles;

namespace AegisSync.Service.Tests;

// Verifies orchestrator deferred completion behavior against its callers' expectations.
public sealed class OrchestratorDeferredCompletionTests
{
    private sealed class RecoveryClock(DateTimeOffset now) : IClock
    {
        private long _ticks = now.UtcTicks;
        public DateTimeOffset UtcNow
        {
            get => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _ticks, value.UtcTicks);
        }
    }

    private sealed class DelayedVerification : IHashCalculator
    {
        private readonly StreamingSha256HashCalculator _hash = new();
        public string AlgorithmName => _hash.AlgorithmName;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<HashOutcome> ComputeAsync(string path, CancellationToken ct, IProgress<HashProgress>? progress)
        {
            Started.TrySetResult();
            await Finish.Task.WaitAsync(ct);
            return await _hash.ComputeAsync(path, ct, progress);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(24)]
    [InlineData(36)]
    public async Task DesktopDisconnectedFor160HoursSeesSuccessAfter122HourUninterruptedRun(int recoveryHours)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = limit.Token;
        var started = DateTimeOffset.UtcNow;
        var clock = new RecoveryClock(started);
        var verification = new DelayedVerification();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: clock, serviceClock: clock, endpointHash: verification);
        var (plan, destination) = await WritePlanAsync(host.JobsRoot, "unattended", ct);
        var waits = new WaitLimits(7, 0, recoveryHours == 0 ? 0 : 3, 8, 1);
        string run;
        using (var desktop = new HttpOrchestratorControlClient(host.BaseAddress))
        {
            var settings = await desktop.GetConfigurationAsync(ct);
            await desktop.UpdateConfigurationAsync(settings with { RecoveryHours = recoveryHours, Waits = waits }, ct);
            Assert.Equal(waits, (await desktop.GetConfigurationAsync(ct)).Waits);
            run = (await desktop.SubmitReviewedAsync(new SubmitDto(plan), ct)).RunId;
            var updated = await desktop.GetConfigurationAsync(ct);
            await desktop.UpdateConfigurationAsync(updated with { Waits = settings.Waits }, ct);
        }

        // The services stay alive. No client polls the run or sends a control ticket.
        await verification.Started.Task.WaitAsync(ct);
        clock.UtcNow = started.AddHours(122);
        verification.Finish.SetResult();
        await WaitForAsync(async () => JobStatuses.IsTerminal((await host.JobStore.ReadMetadataAsync(run, ct)).Status), ct);
        var finished = await host.JobStore.ReadMetadataAsync(run, ct);
        Assert.Equal(JobStatus.Completed, finished.Status);
        Assert.Null(finished.InterruptedAt);
        Assert.Equal(recoveryHours, finished.RecoveryHours);
        Assert.Equal(waits, finished.Waits);
        if (waits.JobRecordMinutes == 0)
        {
            var reopened = new FileSystemJobStore(host.JobsRoot, clock);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using (File.Open(Path.Combine(host.JobsRoot, run, "job.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await Assert.ThrowsAsync<FileBusyException>(() => host.JobStore.ReadMetadataAsync(run, timeout.Token));
                await Assert.ThrowsAsync<FileBusyException>(() => reopened.ListJobsAsync(timeout.Token));
            }
            Assert.Equal(JobStatus.Completed, (await reopened.ReadMetadataAsync(run, ct)).Status);
        }
        foreach (var id in finished.ExecutionDispatchProof!.EndpointOperationIds)
        {
            var signed = await new JsonEndpointWorkArtifactStore().ReadRequestAsync(
                Path.Combine(host.JobsRoot, run, "endpoint-dispatch", EndpointJobLayout.EndpointWorkRequestFileName(id)), ct);
            Assert.Equal(recoveryHours, signed.RecoveryHours);
            Assert.Equal(waits, signed.Waits);
        }
        Assert.Equal(clock.UtcNow, finished.LastUpdatedAt);
        Assert.Equal("Payload for unattended", await File.ReadAllTextAsync(destination, ct));

        clock.UtcNow = started.AddHours(160);
        using var returning = new HttpOrchestratorControlClient(host.BaseAddress);
        Assert.Equal(JobStatus.Completed, (await returning.GetJobAsync(run, ct))?.Status);
        Assert.Equal(JobStatus.Completed, Assert.Single(await returning.ListJobsAsync(ct)).Status);
        var report = Assert.IsType<RunReport>(await returning.GetReportAsync(run, ct));
        Assert.Equal(finished.CompletionRevision, report.CompletionRevision);
        Assert.Equal(JobStatus.Completed, report.TerminalStatus);
        await AssertReportAsync(host, run, finalized: 1, failed: 0, ct);
    }

    private static string Stage(JobHandle job, string action) => Path.Combine(job.JobFolder, "stage", action);

    private static async Task<FileEndpointExecutionWorkClient> RecordDispatchAsync(JobHandle job, IClock clock,
        JsonEndpointWorkArtifactStore artifacts, string sourceRoot, string destinationRoot, CancellationToken ct)
    {
        var roots = EndpointJobRootMap.FromDictionary(new Dictionary<string, string>
        {
            ["firebird"] = sourceRoot, ["aegis"] = destinationRoot
        });
        var signer = new HmacEndpointWorkTrustService("test-orchestrator", "firebird", "test-key", "fixture-shared-secret");
        var sender = EndpointCopyBatchOperations.SourceFor(job.RunId);
        var orchestrator = OrchestratorIdentity.Parse("test-orchestrator");
        foreach (var source in new[] { true, false })
        {
            var operation = source ? sender : EndpointCopyBatchOperations.DestinationFor(job.RunId);
            var request = new EndpointWorkRequest
            {
                OperationId = operation, EndpointId = source ? ManagedEndpointRoles.Left : ManagedEndpointRoles.Right,
                OrchestratorId = orchestrator, RunId = job.RunId, RequestedAt = job.Metadata.CreatedAt,
                RecoveryHours = job.Metadata.RecoveryHours,
                OperationKind = source ? EndpointOperationKind.SourceTransferBatch : EndpointOperationKind.DestinationVerifyFinalizeBatch,
                SourceEndpointId = ManagedEndpointRoles.Left, DestinationEndpointId = ManagedEndpointRoles.Right,
                Items = job.Plan.Actions.Where(a => a.Type == SyncActionType.CopyNew).Select(a => new EndpointWorkItem
                {
                    ActionId = a.ActionId, RelativePath = a.RelativePath.Value,
                    SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
                    SourcePath = source ? Path.Combine(job.Plan.LeftRoot, a.RelativePath.Value) : null,
                    DestinationPath = Path.Combine(job.Plan.RightRoot, a.RelativePath.Value),
                    StagedPayloadPath = Stage(job, a.ActionId), ExpectedSizeBytes = a.ExpectedSizeBytes,
                    ExpectedLastModifiedUtc = a.ExpectedLastModifiedUtc, FinalizationMode = FinalizationMode.CreateNew,
                    ExpectedChecksum = a.ExpectedChecksum,
                    SourceProofPath = source || a.ExpectedChecksum is not null ? null :
                        EndpointJobLayout.EndpointSourceProofPath(sourceRoot, sender.Value, a.ActionId)
                }).ToArray()
            };
            await artifacts.WriteRequestAsync(signer.Sign(request), Path.Combine(job.JobFolder, "endpoint-dispatch",
                EndpointJobLayout.EndpointWorkRequestFileName(operation.Value)), ct);
            if (!source)
                continue;
            foreach (var item in request.Items.Where(item => item.ExpectedChecksum is null))
                await artifacts.WriteSourceProofAsync(new EndpointSourceProof
                {
                    OperationId = sender, ActionId = item.ActionId, RunId = job.RunId, RelativePath = item.RelativePath,
                    SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
                    SourceEndpointId = ManagedEndpointRoles.Left, DestinationEndpointId = ManagedEndpointRoles.Right,
                    ExpectedSourceSizeBytes = 1, FinalSizeBytes = 1, FinalizationMode = FinalizationMode.CreateNew,
                    ExpectedSourceLastModifiedUtc = item.ExpectedLastModifiedUtc!.Value, CreatedAt = job.Metadata.CreatedAt,
                    StagedPayloadPath = item.StagedPayloadPath!, FinalDestinationPath = item.DestinationPath!,
                    Checksum = new string('a', 64), ChecksumAlgorithm = "SHA-256"
                }, EndpointJobLayout.EndpointSourceProofPath(sourceRoot, sender.Value, item.ActionId), ct);
        }
        return new FileEndpointExecutionWorkClient(roots, artifacts, signer, clock, orchestrator);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SilentQueuedRequestShowsElapsedWaitEvenWithoutProgress(bool twoWay)
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var clock = new RecoveryClock(now);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(serviceClock: clock);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const string run = "silent";
        var plan = new SyncPlan
        {
            RunIdCandidate = run, SyncMode = twoWay ? SyncMode.TwoWay : SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Fast, GeneratedAt = now, Actions = [],
            LeftRoot = Path.Combine(host.JobsRoot, "left"), RightRoot = Path.Combine(host.JobsRoot, "right")
        };
        var routes = twoWay ? TwoWayOperations.Routes(plan) :
            [new JobEndpointOperation(EndpointMirrorOperations.DestinationFor(run).Value, "aegis")];
        var job = await host.JobStore.CreateJobAsync(plan, cancellationToken: ct, dispatchProof: new JobExecutionDispatchProof
        {
            ProofId = run, CreatedAt = now, PlanRevision = PlanRevision.Compute(plan),
            DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
            EndpointOperationIds = routes.Select(r => r.OperationId).ToArray(), EndpointRoutes = twoWay ? routes : [],
            PathReservation = new(plan.LeftRoot, plan.RightRoot), VolumeReservations = [new("drive", 1)]
        });
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running, ct);
        var incoming = Directory.CreateDirectory(EndpointJobLayout.Incoming(host.EndpointJobRoots["aegis"])).FullName;
        var route = routes.First(r => r.EndpointId == "aegis");
        await File.WriteAllTextAsync(Path.Combine(incoming, EndpointJobLayout.EndpointWorkRequestFileName(route.OperationId)), "{}", ct);
        var recovery = new OrchestratorJobRecoveryService(host.JobStore, new DeferredProbe(), host.Reconciliation, clock,
            new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter());
        // The live executor owns the writer. Observing the queue must not require acquiring it.
        await using var writer = await host.JobStore.TryAcquireRunWriterAsync(run, ct);
        Assert.NotNull(writer);
        await recovery.CompleteDeferredJobsAsync([run], host.EndpointJobRoots.Values.ToArray(), ct);
        clock.UtcNow = now.AddSeconds(119);
        Assert.Null((await client.GetJobAsync(run, ct))!.EndpointObservation);
        clock.UtcNow = now.AddMinutes(3);
        var observed = (await client.GetJobAsync(run, ct))!.EndpointObservation;
        Assert.Equal("aegis", observed?.Endpoint);
        Assert.Equal(TimeSpan.FromMinutes(3), observed?.Elapsed);
        if (twoWay)
            return;

        await writer.DisposeAsync();
        File.Move(Path.Combine(incoming, EndpointJobLayout.EndpointWorkRequestFileName(route.OperationId)),
            Path.Combine(incoming, "retired.json"));
        await new JsonEndpointWorkArtifactStore().WriteResultAsync(new EndpointWorkResult
        {
            OperationId = EndpointOperationId.Parse(route.OperationId), EndpointId = ManagedEndpointRoles.Right,
            CompletedAt = clock.UtcNow, Status = EndpointOperationStatus.Succeeded, Items = []
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(host.EndpointJobRoots["aegis"], route.OperationId), ct);
        await recovery.CompleteDeferredJobsAsync([run], host.EndpointJobRoots.Values.ToArray(), ct);
        clock.UtcNow = now.AddMinutes(6);
        Assert.Null((await client.GetJobAsync(run, ct))!.EndpointObservation?.Endpoint);
    }

    [Theory]
    [InlineData("missing-row", 0)]
    [InlineData("wrong-digest", 24)]
    [InlineData("duplicate-row", 36)]
    [InlineData("wrong-stage", 24)]
    [InlineData("missing-checksum", 24)]
    [InlineData("wrong-type", 24)]
    [InlineData("broken-state", 24)]
    [InlineData("invalid-identifier", 24)]
    [InlineData("malformed-checksum", 24)]
    [InlineData("inconsistent-journal", 24)]
    [InlineData("failed-sender", 24)]
    [InlineData("rejected-sender", 24)]
    [InlineData("failed-sender-deep", 24)]
    [InlineData("rejected-sender-deep", 24)]
    [InlineData("legacy-intent", 24)]
    [InlineData("disputed-intent", 24)]
    [InlineData("missing-dispatch", 24)]
    [InlineData("empty-dispatch", 24)]
    public async Task QueuedWorkWaitsButStoppedWritersWithBadProofFinishUnverified(string gap, int hours)
    {
        var ct = TestContext.Current.CancellationToken;
        using var retained = new TempDirectory();
        var now = DateTimeOffset.UtcNow;
        var clock = new RecoveryClock(now);
        const string run = "unverified";
        var probe = new DeferredProbe();
        await using (var host = await OrchestratorHttpHostFixture.StartAsync(retainedState: retained, serviceClock: clock))
        {
            using var client = new HttpOrchestratorControlClient(host.BaseAddress);
            var store = host.JobStore;
            var artifacts = new JsonEndpointWorkArtifactStore();
            var source = EndpointCopyBatchOperations.SourceFor(run);
            var receiver = EndpointCopyBatchOperations.DestinationFor(run);
            var left = host.EndpointJobRoots["firebird"];
            var right = host.EndpointJobRoots["aegis"];
            var roots = new[] { left, right };
            var deep = gap.EndsWith("-deep", StringComparison.Ordinal);
            var digest = new string('a', 64);
            var plan = new SyncPlan
            {
                RunIdCandidate = run, SyncMode = SyncMode.OneWayLeftToRight, CompareMode = deep ? CompareMode.Checksum : CompareMode.Fast,
                LeftRoot = Path.Combine(retained.Root, "left"), RightRoot = Path.Combine(retained.Root, "right"),
                GeneratedAt = now, Actions = [new SyncAction
                {
                    ActionId = "act-0001", RelativePath = RelativeFilePath.Parse("one.bin"),
                    Type = SyncActionType.CopyNew, Reason = ActionReason.MissingRight,
                    ExpectedChecksum = deep ? digest : null, ExpectedChecksumAlgorithm = deep ? "SHA-256" : null,
                    ExpectedLastModifiedUtc = now, ExpectedSizeBytes = 1
                }]
            };
            var job = await store.CreateJobAsync(plan, cancellationToken: ct, recovery: new(hours), dispatchProof: new JobExecutionDispatchProof
            {
                ProofId = run, CreatedAt = now, PlanRevision = PlanRevision.Compute(plan),
                DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
                EndpointOperationIds = [source.Value, receiver.Value],
                PathReservation = new(plan.LeftRoot, plan.RightRoot), VolumeReservations = [new("drive", 1)]
            });
            await store.UpdateStatusAsync(job, JobStatus.Running, ct);
            var dispatches = await RecordDispatchAsync(job, clock, artifacts, left, right, ct);
            var recovery = new OrchestratorJobRecoveryService(store, probe, host.Reconciliation, clock,
                new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter(), operations: dispatches);
            var row = new EndpointWorkResultItem
            {
                ActionId = "act-0001", RelativePath = "one.bin", Status = EndpointOperationStatus.Succeeded,
                StagedPayloadPath = Stage(job, "act-0001"), DestinationPath = Path.Combine(plan.RightRoot, "one.bin"),
                ExpectedChecksum = digest, ActualChecksum = digest, ChecksumAlgorithm = "SHA-256",
                AttemptCount = 0, FinalSizeBytes = 1
            };
            var result = new EndpointWorkResult
            {
                OperationId = source, EndpointId = ManagedEndpointRoles.Left,
                Status = EndpointOperationStatus.Succeeded, CompletedAt = now, Items = [row]
            };
            if (gap.Contains("-sender", StringComparison.Ordinal))
                await artifacts.WriteResultAsync(result with
                {
                    Status = gap.StartsWith("failed", StringComparison.Ordinal) ? EndpointOperationStatus.Failed : EndpointOperationStatus.Rejected,
                    Items = []
                }, EndpointJobLayout.FailedEndpointWorkFailurePath(left, source.Value), ct);
            else
                await artifacts.WriteResultAsync(result, EndpointJobLayout.CompletedEndpointWorkResultPath(left, source.Value), ct);
            var name = EndpointJobLayout.EndpointWorkRequestFileName(receiver.Value);
            var request = await artifacts.ReadRequestAsync(Path.Combine(job.JobFolder, "endpoint-dispatch", name), ct);
            var queued = Path.Combine(EndpointJobLayout.Incoming(right), name);
            await artifacts.WriteRequestAsync(request, queued, ct);
            if (gap != "missing-row")
            {
                await recovery.CompleteDeferredJobsAsync([run], roots, ct);
                clock.UtcNow = now.AddMinutes(2).AddTicks(-1);
                Assert.Null((await client.GetJobAsync(run, ct))!.EndpointObservation);
                clock.UtcNow = now.AddMinutes(2);
                var wait = Assert.Single(await client.ListJobsAsync(ct)).EndpointObservation;
                Assert.Equal("aegis", wait?.Endpoint);
                Assert.Equal(TimeSpan.FromMinutes(2), wait?.Elapsed);
            }
            if (gap is "missing-checksum" or "wrong-type")
            {
                var proofPath = EndpointJobLayout.EndpointSourceProofPath(left, source.Value, row.ActionId);
                var proof = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(proofPath, ct))!.AsObject();
                if (gap == "missing-checksum")
                    Assert.True(proof.Remove("checksum"));
                else
                    proof["checksum"] = 42;
                await File.WriteAllTextAsync(proofPath, proof.ToJsonString(), ct);
            }
            if (gap == "broken-state")
            {
                Directory.CreateDirectory(EndpointJobLayout.Working(right));
                await File.WriteAllTextAsync(EndpointJobLayout.EndpointWorkItemStatePath(right, receiver.Value, row.ActionId),
                    """{"operationId":42}""", ct);
            }
            await artifacts.WriteResultAsync(result with
            {
                OperationId = receiver, EndpointId = ManagedEndpointRoles.Right,
                Items = gap switch
                {
                    "failed-sender" or "failed-sender-deep" or "rejected-sender" or "rejected-sender-deep" or "legacy-intent" or "disputed-intent" => [row],
                    "missing-row" or "broken-state" => [],
                    "missing-checksum" or "wrong-type" or "malformed-checksum" or "invalid-identifier" or "inconsistent-journal" => [row],
                    "duplicate-row" => [row, row],
                    "wrong-stage" => [row with { StagedPayloadPath = "unapproved" }],
                    _ => [row with { ExpectedChecksum = new string('b', 64), ActualChecksum = new string('b', 64) }]
                }
            }, EndpointJobLayout.CompletedEndpointWorkResultPath(right, receiver.Value), ct);
            if (gap is "malformed-checksum" or "invalid-identifier")
            {
                var path = EndpointJobLayout.CompletedEndpointWorkResultPath(right, receiver.Value);
                var document = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, ct))!;
                var item = document["items"]![0]!.AsObject();
                if (gap == "invalid-identifier")
                    Assert.True(item.Remove("actionId"));
                else
                    item["actualChecksum"] = 42;
                await File.WriteAllTextAsync(path, document.ToJsonString(), ct);
            }
            if (gap is "legacy-intent" or "missing-dispatch" or "empty-dispatch")
            {
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = row.ActionId, FromState = ActionState.Finalizing, ToState = ActionState.Finalized,
                    Timestamp = now
                }, ct);
                await job.EventLog.FlushAsync(ct);
                await store.WriteCompletionAsync(job, new(Guid.NewGuid(), JobStatus.Completed, now), null, ct);
                if (gap != "legacy-intent")
                {
                    var path = Path.Combine(job.JobFolder, "job.json");
                    var saved = await File.ReadAllTextAsync(path, ct);
                    var damaged = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
                    if (gap == "missing-dispatch")
                        Assert.True(damaged.Remove("executionDispatchProof"));
                    else
                        damaged["executionDispatchProof"]!["endpointOperationIds"] = new System.Text.Json.Nodes.JsonArray();
                    await File.WriteAllTextAsync(path, damaged.ToJsonString(), ct);
                    var held = Assert.Single((await recovery.CompleteDeferredJobsAsync([run], roots, ct)).Jobs);
                    Assert.Equal(RecoveryOutcome.Running, held.Outcome);
                    Assert.NotNull((await store.ReadMetadataAsync(run, ct)).PendingCompletion);
                    Assert.Single(await store.InspectActiveJobsAsync(ct));
                    Assert.Equal(0, probe.Attempts);
                    await File.WriteAllTextAsync(path, saved, ct);
                }
            }
            if (gap is "inconsistent-journal" or "disputed-intent")
            {
                var different = new string('b', 64);
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = row.ActionId, FromState = ActionState.Finalizing, ToState = ActionState.Finalized,
                    Timestamp = now, Details = new Dictionary<string, string>
                    {
                        ["destinationOperationId"] = receiver.Value, ["hashAlgorithm"] = "SHA-256", ["bytes"] = "1",
                        ["expectedHash"] = different, ["actualHash"] = different, ["verifiedSourceHash"] = different
                    }
                }, ct);
                await job.EventLog.FlushAsync(ct);
                if (gap == "disputed-intent")
                    await store.WriteCompletionAsync(job, new(Guid.NewGuid(), JobStatus.Completed, now), null, ct);
            }
            if (gap == "missing-row")
            {
                Directory.CreateDirectory(EndpointJobLayout.Working(right));
                var working = Path.Combine(EndpointJobLayout.Working(right), name);
                File.Move(queued, working);
                queued = working;
                await using var writer = await store.TryAcquireRunWriterAsync(run, ct);
                Assert.NotNull(writer);
                await recovery.CompleteDeferredJobsAsync([run], roots, ct);
                clock.UtcNow = clock.UtcNow.AddMinutes(2);
                Assert.Equal("aegis", (await client.GetJobAsync(run, ct))!.EndpointObservation?.Endpoint);
            }
            await recovery.CompleteDeferredJobsAsync([run], roots, ct);
            Assert.Equal(JobStatus.Running, (await store.ReadMetadataAsync(run, ct)).Status);
            var waiting = (await client.GetJobAsync(run, ct))!.EndpointObservation;
            Assert.Equal("aegis", waiting?.Endpoint);
            Assert.True(waiting?.Verifying);
            Assert.Single(await store.InspectActiveJobsAsync(ct));
            if (gap is "malformed-checksum" or "invalid-identifier")
            {
                Directory.CreateDirectory(EndpointJobLayout.Working(right));
                File.Move(queued, Path.Combine(EndpointJobLayout.Working(right), name));
                var endpoint = new EndpointWorkRecoveryService(new SystemFileSystem(), artifacts, clock);
                var recovered = await endpoint.RecoverAsync(right, ManagedEndpointRoles.Right, ct);
                Assert.Equal(EndpointWorkRecoveryOutcome.TerminalResultPreserved, Assert.Single(recovered.Items).Outcome);
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    artifacts.ReadResultAsync(EndpointJobLayout.CompletedEndpointWorkResultPath(right, receiver.Value), ct));
            }
            else
                File.Move(queued, Path.Combine(right, EndpointJobLayout.CompletedDir, name));
            var final = Assert.Single((await recovery.CompleteDeferredJobsAsync([run], roots, ct)).Jobs);
            Assert.Equal(RecoveryOutcome.Unverified, final.Outcome);
            if (gap is "legacy-intent" or "disputed-intent")
            {
                var published = await store.ReadMetadataAsync(run, ct);
                var original = Assert.IsType<JobCompletion>(published.DisputedCompletion);
                Assert.Equal(JobStatus.Completed, original.Status);
                Assert.NotEqual(original.Revision, published.CompletionRevision);
            }
            Assert.Empty(await store.InspectActiveJobsAsync(ct));
            Assert.Equal(JobStatus.Unverified, (await client.GetJobAsync(run, ct))!.Status);
            Assert.Equal(0, probe.Attempts);
        }

        await using var reopened = await OrchestratorHttpHostFixture.StartAsync(retainedState: retained, serviceClock: clock);
        using var returning = new HttpOrchestratorControlClient(reopened.BaseAddress);
        var summary = Assert.Single(await returning.ListJobsAsync(ct));
        Assert.Equal(JobStatus.Unverified, summary.Status);
        Assert.Null(summary.EndpointObservation);
        var report = Assert.IsType<RunReport>(await returning.GetReportAsync(run, ct));
        Assert.Equal(JobStatus.Unverified, report.TerminalStatus);
        Assert.NotEmpty(report.UnverifiedReason!);
        Assert.Null(report.BaselineGeneration);
        Assert.Equal(gap is "inconsistent-journal" or "legacy-intent" or "disputed-intent" or
            "missing-dispatch" or "empty-dispatch" ? 1 : 0, report.Summary.Finalized);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UndeliveredDestinationDoesNotAcquireAWaitTimer(bool offline)
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new RecoveryClock(DateTimeOffset.UtcNow);
        var availability = new EndpointSpoolAvailability();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(serviceClock: clock, observationAvailability: availability);
        availability.Set(host.EndpointJobRoots["firebird"], true);
        availability.Set(host.EndpointJobRoots["aegis"], !offline);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const string run = "prepared-destination";
        var plan = new SyncPlan
        {
            RunIdCandidate = run, SyncMode = SyncMode.OneWayLeftToRight, GeneratedAt = clock.UtcNow,
            CompareMode = CompareMode.Fast, LeftRoot = Path.Combine(host.JobsRoot, "left"),
            RightRoot = Path.Combine(host.JobsRoot, "right"), Actions = []
        };
        var source = EndpointCopyBatchOperations.SourceFor(run);
        var job = await host.JobStore.CreateJobAsync(plan, cancellationToken: ct, dispatchProof: new JobExecutionDispatchProof
        {
            ProofId = run, CreatedAt = clock.UtcNow, PlanRevision = PlanRevision.Compute(plan),
            DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
            EndpointOperationIds = [source.Value, EndpointCopyBatchOperations.DestinationFor(run).Value],
            PathReservation = new(plan.LeftRoot, plan.RightRoot), VolumeReservations = [new("drive", 1)]
        });
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running, ct);
        var artifacts = new JsonEndpointWorkArtifactStore();
        await artifacts.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = source, EndpointId = ManagedEndpointRoles.Left,
            Status = EndpointOperationStatus.Failed, CompletedAt = clock.UtcNow, Items = []
        }, EndpointJobLayout.FailedEndpointWorkFailurePath(host.EndpointJobRoots["firebird"], source.Value), ct);
        var recovery = new OrchestratorJobRecoveryService(host.JobStore, new DeferredProbe(), host.Reconciliation, clock,
            new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter());
        await recovery.CompleteDeferredJobsAsync([run], host.EndpointJobRoots.Values.ToArray(), ct);
        clock.UtcNow = clock.UtcNow.AddMinutes(3);
        Assert.Null((await client.GetJobAsync(run, ct))!.EndpointObservation?.Endpoint);
        availability.Set(host.EndpointJobRoots["aegis"], true);
        await recovery.CompleteDeferredJobsAsync([run], host.EndpointJobRoots.Values.ToArray(), ct);
        Assert.Null((await client.GetJobAsync(run, ct))!.EndpointObservation?.Endpoint);
    }

    private sealed class RejectBeforeDispatch : IPlanSafetyGuard
    {
        public PlanSafetyAssessment Assess(SyncPlan plan) =>
            new(true, [new("rejected", "Blocked by the safety guard.", 1, null)]);
    }

    private sealed class InterruptedReport : IJsonReportWriter
    {
        public string Render(RunReport report) => throw new IOException("Report publication interrupted.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedSubmissionFinishesAfterReportInterruption(bool secondInterruption)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = limit.Token;
        using var retained = new TempDirectory();
        const string run = "rejected";
        var clock = new SystemClock();
        var probe = new DeferredProbe();
        string destination;
        await using (var first = await OrchestratorHttpHostFixture.StartAsync(retainedState: retained))
        {
            string path;
            (path, destination) = await WritePlanAsync(first.JobsRoot, "blocked", ct);
            var reader = new JsonSyncPlanReader();
            var submission = new OrchestratorPlanSubmissionService(first.JobStore, reader, probe,
                new ReportBuilder(clock), new MarkdownReportWriter(), new InterruptedReport(),
                new DestinationSpaceScheduler(new SystemFileSystem()), clock, first.SetupGate, new RejectBeforeDispatch());
            var outcome = await submission.ProcessAsync(new()
            {
                RunId = run, PlanPath = path, SubmittedAt = clock.UtcNow,
                PlanRevision = PlanRevision.Compute(await reader.ReadAsync(path, ct))
            }, ct);
            Assert.True(outcome.IsDeferred, outcome.Message);
            var original = await first.JobStore.ReadMetadataAsync(run, ct);
            Assert.Null(original.ExecutionDispatchProof);
            Assert.Equal(JobStatus.Failed, original.PendingCompletion?.Status);
            Assert.Single(await first.JobStore.InspectActiveJobsAsync(ct));
        }

        await using var host = await OrchestratorHttpHostFixture.StartAsync(retainedState: retained);
        var recovery = new OrchestratorJobRecoveryService(host.JobStore, probe, host.Reconciliation, clock,
            new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter());
        var metadataPath = Path.Combine(host.JobsRoot, run, "job.json");
        var saved = await File.ReadAllTextAsync(metadataPath, ct);
        var damaged = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
        Assert.True(damaged.Remove("rejectedBeforeDispatch"));
        await File.WriteAllTextAsync(metadataPath, damaged.ToJsonString(), ct);
        var held = Assert.Single((await recovery.RecoverAsync("", host.EndpointJobRoots.Values.ToArray(), ct)).Jobs);
        Assert.Equal(RecoveryOutcome.Running, held.Outcome);
        Assert.Single(await host.JobStore.InspectActiveJobsAsync(ct));
        await File.WriteAllTextAsync(metadataPath, saved, ct);
        if (secondInterruption)
        {
            var journal = Path.Combine(host.JobsRoot, run, "action-events.jsonl");
            var savedJournal = await File.ReadAllTextAsync(journal, ct);
            await File.AppendAllTextAsync(journal, "{", ct);
            var interrupted = new OrchestratorJobRecoveryService(host.JobStore, probe, host.Reconciliation, clock,
                new ReportBuilder(clock), new MarkdownReportWriter(), new InterruptedReport());
            await interrupted.RecoverAsync("", host.EndpointJobRoots.Values.ToArray(), ct);
            var stale = await host.JobStore.LoadJobAsync(run, ct);
            var pending = stale.Metadata;
            Assert.Equal(JobStatus.Failed, pending.DisputedCompletion?.Status);
            Assert.Equal(JobStatus.Unverified, pending.PendingCompletion?.Status);
            Assert.Equal(pending.DisputedCompletion!.Revision, pending.PendingCompletion!.SupersedesRevision);
            var linked = await File.ReadAllTextAsync(metadataPath, ct);
            var unlinked = System.Text.Json.Nodes.JsonNode.Parse(linked)!.AsObject();
            Assert.True(unlinked.Remove("disputedCompletion"));
            await File.WriteAllTextAsync(metadataPath, unlinked.ToJsonString(), ct);
            var unknown = Assert.Single((await recovery.RecoverAsync("", host.EndpointJobRoots.Values.ToArray(), ct)).Jobs);
            Assert.Equal(RecoveryOutcome.Running, unknown.Outcome);
            await File.WriteAllTextAsync(metadataPath, linked, ct);

            // A restored journal changes the diagnostic snapshot. Interrupt publication
            // a second time and require the new diagnostic to retain the original rejection.
            await File.WriteAllTextAsync(journal, savedJournal, ct);
            await interrupted.RecoverAsync("", host.EndpointJobRoots.Values.ToArray(), ct);
            var replacement = await host.JobStore.ReadMetadataAsync(run, ct);
            Assert.Equal(pending.DisputedCompletion, replacement.DisputedCompletion);
            Assert.Equal(JobStatus.Unverified, replacement.PendingCompletion?.Status);
            Assert.NotEqual(pending.PendingCompletion.Revision, replacement.PendingCompletion!.Revision);
            Assert.Equal(pending.DisputedCompletion.Revision, replacement.PendingCompletion.SupersedesRevision);
            await Assert.ThrowsAsync<InvalidDataException>(() => host.JobStore.WriteCompletionAsync(stale,
                pending.PendingCompletion with { Revision = Guid.NewGuid() }, null, ct));
        }
        var result = Assert.Single((await recovery.RecoverAsync("", host.EndpointJobRoots.Values.ToArray(), ct)).Jobs);
        Assert.Equal(secondInterruption ? RecoveryOutcome.Unverified : RecoveryOutcome.ExecuteFailed, result.Outcome);
        var finished = await host.JobStore.ReadMetadataAsync(run, ct);
        Assert.Equal(secondInterruption ? JobStatus.Unverified : JobStatus.Failed, finished.Status);
        Assert.Null(finished.PendingCompletion);
        Assert.Empty(await host.JobStore.InspectActiveJobsAsync(ct));
        Assert.Equal(0, probe.Attempts);
        Assert.False(File.Exists(destination));
    }

    private sealed class DeferredProbe : IEndpointPreconditionedStagedPlanExecutor
    {
        public int Attempts { get; private set; }
        public Task ExecuteAsync(JobHandle job, string root, CancellationToken ct) =>
            throw new InvalidOperationException("The saved proof is required.");

        public Task ExecuteAsync(JobHandle job, string root, EndpointExecutionDispatchPreconditions proof, CancellationToken ct)
        {
            Attempts++;
            throw new EndpointWorkStillRunningException("Endpoint unavailable.");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconciledProgressSeparatesThreeOrchestratorInterruptions(bool replay)
    {
        var ct = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        var origin = DateTimeOffset.UtcNow;
        var clock = new RecoveryClock(origin);
        var store = new FileSystemJobStore(Path.Combine(temp.Root, "Jobs"), clock);
        var spool = Directory.CreateDirectory(Path.Combine(temp.Root, "spool")).FullName;
        var artifacts = new JsonEndpointWorkArtifactStore();
        const string run = "three-restores";
        var source = EndpointCopyBatchOperations.SourceFor(run);
        var plan = new SyncPlan
        {
            RunIdCandidate = run, SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Fast,
            LeftRoot = Path.Combine(temp.Root, "left"), RightRoot = Path.Combine(temp.Root, "right"),
            GeneratedAt = origin,
            Actions = Enumerable.Range(1, 3).Select(i => new SyncAction
            {
                ActionId = $"act-{i:0000}", RelativePath = RelativeFilePath.Parse($"{i}.bin"),
                Type = SyncActionType.CopyNew, Reason = ActionReason.MissingRight,
                ExpectedLastModifiedUtc = origin, ExpectedSizeBytes = 1
            }).ToArray()
        };
        var job = await store.CreateJobAsync(plan, cancellationToken: ct, dispatchProof: new JobExecutionDispatchProof
        {
            ProofId = run, CreatedAt = origin, PlanRevision = PlanRevision.Compute(plan),
            DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
            EndpointOperationIds = [source.Value, EndpointCopyBatchOperations.DestinationFor(run).Value],
            PathReservation = new(plan.LeftRoot, plan.RightRoot), VolumeReservations = [new("drive", 3)]
        });
        await store.UpdateStatusAsync(job, JobStatus.Running, ct);
        var dispatches = await RecordDispatchAsync(job, clock, artifacts, spool, spool, ct);
        var roots = EndpointJobRootMap.FromDictionary(new Dictionary<string, string>
        {
            ["firebird"] = spool, ["aegis"] = spool
        });
        var probe = new DeferredProbe();
        foreach (var action in plan.Actions)
        {
            await store.RecordOrchestratorInterruptionAsync(run, ct);
            Assert.Equal(clock.UtcNow, (await store.ReadMetadataAsync(run, ct)).InterruptedAt);
            clock.UtcNow = clock.UtcNow.AddHours(18);
            await artifacts.WriteItemStateAsync(new EndpointWorkItemState
            {
                OperationId = source, EndpointId = ManagedEndpointRoles.ForSide(EndpointSide.Left), RunId = run,
                ActionId = action.ActionId, RelativePath = action.RelativePath.Value,
                SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
                Status = EndpointWorkItemStatus.Succeeded, FinalSizeBytes = action.ExpectedSizeBytes,
                StagedPayloadPath = Stage(job, action.ActionId),
                SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(spool, source.Value, action.ActionId),
                FinalDestinationPath = Path.Combine(plan.RightRoot, action.RelativePath.Value), UpdatedAt = clock.UtcNow,
                PerformedAt = replay ? origin : clock.UtcNow,
                ActualChecksum = new string('a', 64), ChecksumAlgorithm = "SHA-256"
            }, EndpointJobLayout.EndpointWorkItemStatePath(spool, source.Value, action.ActionId), ct);
            var recovery = new OrchestratorJobRecoveryService(store, probe,
                new OrchestratorJobReconciliationService(artifacts, clock, roots, dispatches: dispatches), clock,
                new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter());
            var result = Assert.Single((await recovery.RecoverAsync(spool, ct)).Jobs);
            Assert.Equal(RecoveryOutcome.Running, result.Outcome);
            if (replay)
            {
                Assert.Equal(origin, (await store.ReadMetadataAsync(run, ct)).InterruptedAt);
                return;
            }
            Assert.Null((await store.ReadMetadataAsync(run, ct)).InterruptedAt);
        }
        Assert.Equal(3, probe.Attempts);
    }

    [Theory]
    [InlineData("mirror-disputed")]
    [InlineData("mirror-rowless")]
    [InlineData("mirror-two-way-rowless")]
    [InlineData("mirror-two-way-disputed")]
    [InlineData("disputed")]
    [InlineData("duplicate")]
    [InlineData("duplicate-settled")]
    [InlineData("failed-settled")]
    [InlineData("rejected-settled")]
    [InlineData("cancelled-settled")]
    [InlineData("succeeded-after-failure")]
    [InlineData("source-failed-settled")]
    [InlineData("source-failed-before-replay")]
    [InlineData("source-failed-destination-succeeded")]
    [InlineData("source-state-absent-batch")]
    [InlineData("source-state-offline-before")]
    [InlineData("source-state-offline-during")]
    [InlineData("source-state-settled")]
    [InlineData("source-state-receiver-result")]
    [InlineData("destination-state-settled")]
    [InlineData("failed-without-path")]
    [InlineData("different-path")]
    [InlineData("invalid-size")]
    public async Task RestartCannotDispatchAfterDisputedDestinationProof(string scenario) =>
        await CheckRestartAsync(scenario);

    [Fact]
    public async Task RestartCannotDispatchNewerLaunchAfterFreshProgress() =>
        await CheckRestartAsync("competing");

    [Theory]
    [InlineData("source-state-retryable")]
    [InlineData("source-state-superseded")]
    public async Task RestartKeepsRetryableAndSupersededStatesSeparateFromFailures(string scenario) =>
        await CheckRestartAsync(scenario);

    [Theory]
    [InlineData("future-copy")]
    [InlineData("future-mirror")]
    public async Task RestartDoesNotRenewDeadlineFromFutureWork(string evidence) =>
        await CheckRestartAsync(evidence);

    private static async Task CheckRestartAsync(string scenario)
    {
        var ct = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        var origin = DateTimeOffset.UtcNow;
        var clock = new RecoveryClock(origin);
        var jobs = new FileSystemJobStore(Path.Combine(temp.Root, "Jobs"), clock);
        var spool = Directory.CreateDirectory(Path.Combine(temp.Root, "spool")).FullName;
        var artifacts = new JsonEndpointWorkArtifactStore();
        const string run = "restart";
        var disconnect = scenario.StartsWith("source-state-offline-", StringComparison.Ordinal);
        var sourceSpool = disconnect ? Directory.CreateDirectory(Path.Combine(temp.Root, "source")).FullName : spool;
        var copy = EndpointCopyBatchOperations.DestinationFor(run);
        var mirror = EndpointMirrorOperations.DestinationFor(run);
        var endpoint = EndpointIdentity.Parse("aegis");
        var plan = new SyncPlan
        {
            RunIdCandidate = run, SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Fast,
            LeftRoot = Path.Combine(temp.Root, "left"), RightRoot = Path.Combine(temp.Root, "right"),
            JobDefinitionId = "reviewed", GeneratedAt = origin,
            Actions = [
                new SyncAction
                {
                    ActionId = "act-0001", RelativePath = RelativeFilePath.Parse("one.bin"),
                    Type = SyncActionType.CopyNew, Reason = ActionReason.MissingRight,
                    ExpectedLastModifiedUtc = origin, ExpectedSizeBytes = 1
                },
                new SyncAction
                {
                    ActionId = "act-0002", RelativePath = RelativeFilePath.Parse("empty"),
                    Type = SyncActionType.RemoveEmptyDirectory, Reason = ActionReason.MissingLeft
                }
            ]
        };
        var twoWay = scenario.StartsWith("mirror-two-way-", StringComparison.Ordinal);
        if (twoWay)
        {
            mirror = TwoWayOperations.DirectoryOrRemoval(run, EndpointSide.Left, create: true, onSource: false);
            plan = plan with
            {
                SyncMode = SyncMode.TwoWay, SchemaVersion = SyncPlan.TwoWaySchemaVersion,
                TwoWayReview = new(Guid.NewGuid().ToString("N"), null, true, "roots", []),
                Actions =
                [
                    plan.Actions[1] with
                    {
                        Type = SyncActionType.CreateDirectory, Reason = ActionReason.MissingRight,
                        TwoWayReview = new(EndpointSide.Left, false, true, null, "directory")
                    },
                    plan.Actions[0] with
                    {
                        RelativePath = RelativeFilePath.Parse("empty/one.bin"),
                        TwoWayReview = new(EndpointSide.Left, false, false, null, "file")
                    }
                ]
            };
        }
        var routes = twoWay ? TwoWayOperations.Routes(plan) : [];
        if (scenario == "competing")
        {
            var older = await jobs.CreateJobAsync(plan with { RunIdCandidate = "older" }, cancellationToken: ct);
            await jobs.UpdateStatusAsync(older, JobStatus.Running, ct);
            clock.UtcNow = origin.AddMinutes(1);
        }
        var job = await jobs.CreateJobAsync(plan, cancellationToken: ct, dispatchProof: new JobExecutionDispatchProof
        {
            ProofId = run, CreatedAt = origin, PlanRevision = PlanRevision.Compute(plan),
            DestinationSpaceProofSatisfied = true, PlanSafetyProofSatisfied = true,
            EndpointRoutes = routes,
            EndpointOperationIds = twoWay ? routes.Select(r => r.OperationId).ToArray() :
                [EndpointCopyBatchOperations.SourceFor(run).Value, copy.Value,
                EndpointMirrorOperations.SourceFor(run).Value, mirror.Value],
            PathReservation = new(plan.LeftRoot, plan.RightRoot), VolumeReservations = [new("drive", 1)]
        });
        await jobs.UpdateStatusAsync(job, JobStatus.Running, ct);
        var dispatches = await RecordDispatchAsync(job, clock, artifacts, sourceSpool, spool, ct);
        await jobs.RecordOrchestratorInterruptionAsync(run, ct);
        clock.UtcNow = origin.AddHours(18);
        var performed = scenario.StartsWith("future", StringComparison.Ordinal) ? origin.AddHours(30) : clock.UtcNow;
        var success = new EndpointWorkResult
        {
            OperationId = mirror, EndpointId = endpoint, Status = EndpointOperationStatus.Succeeded, CompletedAt = performed,
            Items = [new EndpointWorkResultItem
            {
                ActionId = "act-0002", RelativePath = "empty", Status = EndpointOperationStatus.Succeeded,
                DestinationPath = Path.Combine(plan.RightRoot, "empty"), PerformedAt = performed
            }]
        };
        if (scenario == "future-mirror" || scenario.StartsWith("mirror-", StringComparison.Ordinal))
        {
            await artifacts.WriteResultAsync(success, EndpointJobLayout.CompletedEndpointWorkResultPath(spool, mirror.Value), ct);
            var check = twoWay ? TwoWayOperations.DirectoryOrRemoval(run, EndpointSide.Left, create: true, onSource: true)
                : EndpointMirrorOperations.SourceFor(run);
            if (scenario == "future-mirror")
                await artifacts.WriteResultAsync(success with { OperationId = check, EndpointId = ManagedEndpointRoles.Left },
                    EndpointJobLayout.CompletedEndpointWorkResultPath(spool, check.Value), ct);
            else
            {
                await artifacts.WriteResultAsync(success with
                {
                    OperationId = check, EndpointId = ManagedEndpointRoles.Left, Status = EndpointOperationStatus.Failed,
                    Items = scenario.EndsWith("rowless", StringComparison.Ordinal) ? null :
                        [success.Items![0] with { Status = EndpointOperationStatus.Failed }]
                }, EndpointJobLayout.FailedEndpointWorkFailurePath(spool, check.Value), ct);
            }
        }
        else
        {
            await artifacts.WriteItemStateAsync(new EndpointWorkItemState
            {
                OperationId = copy, EndpointId = endpoint, RunId = run, ActionId = "act-0001", RelativePath = "one.bin",
                SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
                Status = EndpointWorkItemStatus.Succeeded, FinalSizeBytes = 1,
                StagedPayloadPath = Stage(job, "act-0001"),
                SourceProofPath = EndpointJobLayout.EndpointSourceProofPath(sourceSpool,
                    EndpointCopyBatchOperations.SourceFor(run).Value, "act-0001"),
                FinalDestinationPath = Path.Combine(plan.RightRoot, "one.bin"), UpdatedAt = performed,
                PerformedAt = performed, ExpectedChecksum = new string('a', 64),
                ActualChecksum = new string('a', 64), ChecksumAlgorithm = "SHA-256"
            }, EndpointJobLayout.EndpointWorkItemStatePath(spool, copy.Value, "act-0001"), ct);
            if (scenario == "disputed")
            {
                var result = success with { OperationId = copy, Items = null };
                await artifacts.WriteResultAsync(result, EndpointJobLayout.CompletedEndpointWorkResultPath(spool, copy.Value), ct);
                await artifacts.WriteResultAsync(result with { Status = EndpointOperationStatus.Failed },
                    EndpointJobLayout.FailedEndpointWorkFailurePath(spool, copy.Value), ct);
            }
            var finalized = scenario.EndsWith("-settled", StringComparison.Ordinal);
            var sourceFailure = scenario.StartsWith("source-failed-", StringComparison.Ordinal);
            var sourceState = scenario.StartsWith("source-state-", StringComparison.Ordinal);
            if (finalized || sourceFailure || sourceState || scenario is "duplicate" or "failed-without-path" or "different-path" or "invalid-size" or "succeeded-after-failure")
            {
                if (finalized || scenario == "succeeded-after-failure")
                {
                    await job.EventLog.AppendAsync(new ActionEvent
                    {
                        ActionId = "act-0001", FromState = ActionState.DestinationVerifying,
                        ToState = finalized ? ActionState.Finalized : ActionState.Failed, Timestamp = origin
                    }, ct);
                    await job.EventLog.FlushAsync(ct);
                }
                var row = new EndpointWorkResultItem
                {
                    ActionId = "act-0001", RelativePath = "one.bin", Status = EndpointOperationStatus.Succeeded,
                    StagedPayloadPath = Stage(job, "act-0001"),
                    DestinationPath = Path.Combine(plan.RightRoot, "one.bin"), PerformedAt = performed,
                    ExpectedChecksum = new string('a', 64), ActualChecksum = new string('a', 64),
                    ChecksumAlgorithm = "SHA-256", FinalSizeBytes = 1, AttemptCount = 1
                };
                var failed = row with { Status = EndpointOperationStatus.Failed };
                var operation = sourceFailure || sourceState ? EndpointCopyBatchOperations.SourceFor(run) : copy;
                if (scenario is "source-failed-destination-succeeded" or "source-state-receiver-result")
                    await artifacts.WriteResultAsync(success with { OperationId = copy, Items = [row] },
                        EndpointJobLayout.CompletedEndpointWorkResultPath(spool, copy.Value), ct);
                if (sourceState || scenario == "destination-state-settled")
                {
                    var statePath = EndpointJobLayout.EndpointWorkItemStatePath(sourceState ? sourceSpool : spool, operation.Value, row.ActionId);
                    await artifacts.WriteItemStateAsync(new EndpointWorkItemState
                    {
                        OperationId = operation, EndpointId = sourceState ? EndpointIdentity.Parse("firebird") : endpoint,
                        RunId = run, ActionId = row.ActionId, RelativePath = row.RelativePath,
                        SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
                        Status = EndpointWorkItemStatus.Failed, UpdatedAt = performed,
                        AttemptCount = scenario == "source-state-retryable" ? 1 : 3, FinalDestinationPath = row.DestinationPath
                    }, statePath, ct);
                    if (scenario == "source-state-superseded")
                        await artifacts.WriteResultAsync(success with
                        {
                            OperationId = operation, EndpointId = EndpointIdentity.Parse("firebird"), Items = [row]
                        }, EndpointJobLayout.CompletedEndpointWorkResultPath(spool, operation.Value), ct);
                }
                else
                {
                    var status = scenario switch
                    {
                        "different-path" or "invalid-size" or "succeeded-after-failure" => EndpointOperationStatus.Succeeded,
                        "rejected-settled" => EndpointOperationStatus.Rejected,
                        "cancelled-settled" => EndpointOperationStatus.Cancelled,
                        _ => EndpointOperationStatus.Failed
                    };
                    await artifacts.WriteResultAsync(success with
                    {
                        OperationId = operation, Status = status,
                        EndpointId = operation == copy ? endpoint : EndpointIdentity.Parse("firebird"),
                        Items = scenario switch
                        {
                            "duplicate" or "duplicate-settled" => [row, failed],
                            "failed-without-path" => [failed with { DestinationPath = null }],
                            "different-path" => [row with { RelativePath = "unexpected.bin" }],
                            "invalid-size" => [row with { FinalSizeBytes = 2 }],
                            _ => [row with { Status = status }]
                        }
                    }, status is EndpointOperationStatus.Succeeded or EndpointOperationStatus.Cancelled
                        ? EndpointJobLayout.CompletedEndpointWorkResultPath(spool, operation.Value)
                        : EndpointJobLayout.FailedEndpointWorkFailurePath(spool, operation.Value), ct);
                }
            }
        }
        var probe = new DeferredProbe();
        var availability = new EndpointSpoolAvailability();
        availability.Set(spool, true);
        availability.Set(sourceSpool, true);
        var roots = EndpointJobRootMap.FromDictionary(new Dictionary<string, string>
        {
            ["firebird"] = sourceSpool, ["aegis"] = spool
        });
        var observed = EndpointArtifactProbe.CreateStore(out var monitor);
        monitor.BeforeResultProbe = path =>
        {
            if (scenario == "source-state-offline-before" && path == EndpointJobLayout.FailedEndpointWorkFailurePath(spool, mirror.Value))
                availability.Set(sourceSpool, false);
        };
        monitor.UnavailableItem = path =>
        {
            if (scenario != "source-state-offline-during" || !path.StartsWith(sourceSpool, StringComparison.OrdinalIgnoreCase))
                return false;
            availability.Set(sourceSpool, false);
            return true;
        };
        var recovery = new OrchestratorJobRecoveryService(jobs, probe,
            new OrchestratorJobReconciliationService(observed, clock, roots, availability, dispatches: dispatches), clock,
            new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter());
        var resultForRun = Assert.Single((await recovery.RecoverAsync(spool, ct)).Jobs, j => j.RunId == run);
        Assert.Equal(RecoveryOutcome.Running, resultForRun.Outcome);
        if (scenario is "source-state-retryable" or "source-state-superseded")
        {
            Assert.Equal(1, probe.Attempts);
            Assert.Null((await jobs.ReadMetadataAsync(run, ct)).InterruptedAt);
            return;
        }
        if (scenario == "competing")
        {
            Assert.Equal(0, probe.Attempts);
            Assert.Contains("older", resultForRun.Message);
            return;
        }
        if (scenario is not ("future-copy" or "future-mirror"))
        {
            Assert.Equal(0, probe.Attempts);
            if (disconnect)
            {
                Assert.False(availability.CanAccess(sourceSpool));
                monitor.BeforeResultProbe = null;
                monitor.UnavailableItem = null;
                availability.Set(sourceSpool, true);
                var reconnected = Assert.Single((await recovery.RecoverAsync(spool, ct)).Jobs, j => j.RunId == run);
                Assert.Equal(RecoveryOutcome.Running, reconnected.Outcome);
                Assert.Contains("Conflicting", reconnected.Message);
                Assert.Equal(0, probe.Attempts);
            }
            else
                Assert.Contains("Conflicting", resultForRun.Message);
            var held = await jobs.LoadJobAsync(run, ct);
            Assert.Equal(origin, held.Metadata.InterruptedAt);
            Assert.Equal(scenario.EndsWith("-settled", StringComparison.Ordinal) ? 1 : 0,
                (await held.EventLog.ReadAllAsync(ct).ToListAsync(ct)).Count(e => e.ToState == ActionState.Finalized));
            return;
        }
        Assert.Equal(1, probe.Attempts);
        Assert.Equal(origin, (await jobs.ReadMetadataAsync(run, ct)).InterruptedAt);
        clock.UtcNow = origin.AddHours(25);
        await recovery.RecoverAsync(spool, ct);
        Assert.Equal(1, probe.Attempts);
    }

    [Fact]
    public async Task RecoveredCreatedJobRetainsItsDeadlineAfterDeferredDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tmp = new TempDirectory();
        var origin = DateTimeOffset.UtcNow;
        var clock = new RecoveryClock(origin);
        var jobs = Path.Combine(tmp.Root, "Jobs");
        var store = new FileSystemJobStore(jobs, clock);
        var probe = new DeferredProbe();
        var plan = new SyncPlan
        {
            RunIdCandidate = "queued", SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Fast,
            LeftRoot = Path.Combine(tmp.Root, "left"), RightRoot = Path.Combine(tmp.Root, "right"),
            GeneratedAt = origin, Actions = []
        };
        var job = await store.CreateJobAsync(plan, cancellationToken: ct, dispatchProof: new JobExecutionDispatchProof
        {
            ProofId = "queued", CreatedAt = origin, DestinationSpaceProofSatisfied = true,
            PlanSafetyProofSatisfied = true, PlanRevision = PlanRevision.Compute(plan)
        });
        var recovery = new OrchestratorJobRecoveryService(new FileSystemJobStore(jobs, clock), probe,
            new OrchestratorJobReconciliationService(new JsonEndpointWorkArtifactStore(), clock), clock,
            new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter());
        clock.UtcNow = origin.AddHours(24).AddTicks(-1);
        var first = Assert.Single((await recovery.RecoverAsync(tmp.Root, ct)).Jobs);
        Assert.Equal(RecoveryOutcome.Running, first.Outcome);
        Assert.Equal(1, probe.Attempts);
        clock.UtcNow = origin.AddHours(24);
        await store.CheckpointAsync(job.RunId, ct);
        await recovery.CompleteDeferredJobsAsync([job.RunId], [tmp.Root], ct);
        clock.UtcNow = origin.AddDays(2);
        await recovery.RecoverAsync(tmp.Root, ct);
        Assert.Equal(1, probe.Attempts);
        Assert.Equal(origin, (await store.ReadMetadataAsync(job.RunId, ct)).InterruptedAt);
    }

    [Theory]
    [InlineData(23)]
    [InlineData(24)]
    [InlineData(48)]
    public async Task OrphanedSubmissionKeepsOriginalDeadlineAcrossRestarts(int hours)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = limit.Token;
        using var retained = new TempDirectory();
        const string run = "orphan";
        var submitted = DateTimeOffset.UtcNow.AddHours(-22);
        await using (var first = await OrchestratorHttpHostFixture.StartAsync(retainedState: retained))
        {
            var (path, _) = await WritePlanAsync(first.JobsRoot, "orphan-files", ct);
            var plan = await new JsonSyncPlanReader().ReadAsync(path, ct);
            var queue = new FileSubmitQueue(first.SubmitFolder);
            await queue.StageAsync(plan, new OrchestratorPlanSubmissionRequest
            {
                RunId = run, PlanPath = path, SubmittedAt = submitted, PlanRevision = PlanRevision.Compute(plan)
            }, ct);
            var recovery = new OrchestratorStartupRecovery(queue, first.JobStore, new OrchestratorRecoveryStatus(),
                new FileSetupWorkGate(first.SubmitFolder));
            for (var attempt = 0; attempt < 2; attempt++)
            {
                Assert.NotNull(await queue.TryClaimAsync(queue.SubmitPath(run, false), ct));
                await recovery.RunAsync(ct);
            }
        }
        await using var restarted = await OrchestratorHttpHostFixture.StartAsync(
            orchestrationClock: new RecoveryClock(submitted.AddHours(hours)), retainedState: retained);
        var observed = new FileSubmitQueue(restarted.SubmitFolder);
        var incoming = Path.Combine(EndpointJobLayout.Incoming(restarted.EndpointJobRoots[ManagedEndpointRoles.LeftId]),
            EndpointJobLayout.EndpointWorkRequestFileName(EndpointCopyBatchOperations.SourceFor(run).Value));
        await WaitForAsync(() => Task.FromResult(observed.HasFailedSubmission(run) || File.Exists(incoming)), ct);
        Assert.Equal(hours >= 24, observed.HasFailedSubmission(run));
        Assert.Equal(hours < 24, File.Exists(incoming));
        if (hours < 24)
            Assert.Equal(submitted, (await restarted.JobStore.ReadMetadataAsync(run, ct)).InterruptedAt);
        else
            Assert.False(Directory.Exists(Path.Combine(restarted.JobsRoot, run)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExclusiveFileLockAllowsTheNextFileAndAppearsInJobStatus(bool sourceLock)
    {
        var repeat = Environment.GetEnvironmentVariable("AEGISSYNC_WAIT_STRESS") == "1";
        for (var i = 0; i < (repeat ? 14 : 1); i++)
            await CheckFileWaitAsync(sourceLock, grouped: i % 2 == 1, repeat ? 200 : 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task GroupKeepsLiveWaitWithoutCheckpoint(bool sourceLock) =>
        CheckFileWaitAsync(sourceLock, grouped: true, 1);

    private static async Task CheckFileWaitAsync(bool sourceLock, bool grouped, int polls)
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
        var group = grouped ? await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
            [new SubmitGroupPlanDto(path, "sharing", "Sharing")], Guid.NewGuid()), ct) : null;
        var runId = group is null
            ? (await client.SubmitAsync(new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid()), ct)).RunId
            : Assert.Single(group.Children).RunId;
        await WaitForAsync(() => Task.FromResult(host.EndpointJobRoots.Values.All(root =>
            Directory.Exists(EndpointJobLayout.Incoming(root)) &&
            Directory.EnumerateFiles(EndpointJobLayout.Incoming(root), "*.endpoint-work.json").Any())), ct);

        var heldPath = sourceLock ? Path.Combine(initial.LeftRoot, "payload.bin") : destination;
        using (File.Open(heldPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            gate.SetResult();
            await WaitForAsync(() => Task.FromResult(File.Exists(Path.Combine(initial.RightRoot, "next.bin"))), ct);
            await WaitForAsync(async () => (await client.GetJobAsync(runId, ct))?.ExecutionProgress?.FileWait
                ?.Contains("payload.bin", StringComparison.OrdinalIgnoreCase) == true, ct);
            for (var poll = 0; poll < polls; poll++)
                await AssertWaiting();
            var active = await client.GetJobAsync(runId, ct);
            Assert.Equal(JobStatus.Running, active?.Status);
            Assert.Equal(0, active?.Failed);
            Assert.Contains("temporarily locked", active?.ExecutionProgress?.FileWait);
            var job = await host.JobStore.LoadJobAsync(runId, ct);
            var progress = Path.Combine(job.JobFolder, "progress.json");
            // The producer replaces this optional sample while the payload is held.
            // Synchronize only the fault injection, never retry a status assertion.
            using (await AcquireCheckpointAsync())
                await AssertWaiting(unavailable: true);
            var moved = Path.Combine(job.JobFolder, "previous-progress.json");
            await WaitForAsync(() =>
            {
                ct.ThrowIfCancellationRequested();
                try { File.Move(progress, moved); return Task.FromResult(true); }
                catch (IOException ex) when (Replacing(ex)) { return Task.FromResult(false); }
            }, ct);
            await AssertWaiting();

            static bool Replacing(IOException ex) => ex is FileNotFoundException ||
                ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021);

            async Task<FileStream> AcquireCheckpointAsync()
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    try { return File.Open(progress, FileMode.Open, FileAccess.Read, FileShare.None); }
                    catch (IOException ex) when (Replacing(ex)) { await Task.Delay(20, ct); }
                }
            }

            async Task AssertWaiting(bool unavailable = false)
            {
                var waiting = Assert.IsType<JobStatusDto>(await client.GetJobAsync(runId, ct));
                Assert.Equal(JobStatus.Running, waiting.Status);
                Assert.Equal(0, waiting.Failed);
                Assert.Contains("payload.bin", waiting.ExecutionProgress?.FileWait);
                if (unavailable)
                    Assert.True(waiting.ExecutionProgress!.IsTelemetryUnavailable);
                if (group is not null)
                {
                    var status = await client.GetJobGroupAsync(group.GroupId, ct, includeExecutionProgress: true);
                    Assert.Contains("payload.bin", status?.ExecutionProgress?.FileWait);
                    if (unavailable)
                        Assert.True(status!.ExecutionProgress!.IsTelemetryUnavailable);
                    Assert.Equal(0, Assert.Single(status!.Children).FailedActions);
                }
            }
        }
        await WaitForAsync(async () => (await client.GetJobAsync(runId, ct))?.Status == JobStatus.Completed, ct);
        Assert.Null((await client.GetJobAsync(runId, ct))?.ExecutionProgress?.FileWait);
        if (group is not null)
            Assert.Null((await client.GetJobGroupAsync(group.GroupId, ct, includeExecutionProgress: true))?.ExecutionProgress?.FileWait);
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

        await WaitForAsync(async () => (await client.GetJobAsync(receipt.RunId, ct))?.Status is { } status && JobStatuses.IsTerminal(status), ct);
        Assert.Equal(JobStatus.Failed, (await client.GetJobAsync(receipt.RunId, ct))!.Status);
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
    public async Task CompetingLaunchesCannotBothCommitEvenForDisjointPaths()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var a = new HttpOrchestratorControlClient(host.BaseAddress);
        using var b = new HttpOrchestratorControlClient(host.BaseAddress);
        async Task<SubmitDto> Request(string name)
        {
            var (path, _) = await WritePlanAsync(host.JobsRoot, name, ct);
            var plan = await new JsonSyncPlanReader().ReadAsync(path, ct);
            return new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid());
        }
        var first = await Request("first");
        var second = await Request("second");
        var attempts = new[] { a.SubmitAsync(first, ct), b.SubmitAsync(second, ct) };
        await Assert.ThrowsAsync<HttpRequestException>(() => Task.WhenAll(attempts));
        var accepted = Assert.Single(attempts, task => task.IsCompletedSuccessfully);
        var rejection = Assert.Single(attempts, task => task.IsFaulted);
        Assert.Contains("job-active", rejection.Exception!.GetBaseException().Message);
        var retry = await a.SubmitAsync(accepted == attempts[0] ? first : second, ct);
        Assert.Equal((await accepted).RunId, retry.RunId);
        Assert.Single(new FileSubmitQueue(host.SubmitFolder).ListPendingSubmitFiles());
    }

    [Theory]
    [InlineData(EndpointOperationKind.SourceTransferBatch)]
    [InlineData(EndpointOperationKind.DestinationVerifyFinalizeBatch)]
    public async Task LostPublicationReplyKeepsReservationAcrossHostRestart(EndpointOperationKind interrupt)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        using var retained = new TempDirectory();
        var artifacts = EndpointArtifactProbe.CreateStore(out var probe);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.AfterPublication = request =>
        {
            if (request.OperationKind != interrupt) return;
            delivered.TrySetResult();
            throw new IOException("The endpoint accepted the file but the acknowledgement was lost.");
        };
        SubmitDto submission;
        string destination, run;
        await using (var first = await OrchestratorHttpHostFixture.StartAsync(
            orchestrationClock: new SystemClock(), artifacts: artifacts, retainedState: retained))
        {
            using var client = new HttpOrchestratorControlClient(first.BaseAddress);
            var pair = await WritePlanAsync(first.JobsRoot, "lost-reply", ct);
            destination = pair.Item2;
            var plan = await new JsonSyncPlanReader().ReadAsync(pair.Item1, ct);
            submission = new SubmitDto(pair.Item1, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid());
            run = (await client.SubmitAsync(submission, ct)).RunId;
            await delivered.Task.WaitAsync(ct);
            await WaitForAsync(() => Task.FromResult(File.Exists(ReportPath(first, run, "report.json"))), ct);
            Assert.Equal(JobStatus.Running, (await first.JobStore.ReadMetadataAsync(run, ct)).Status);
        }

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var restarted = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), endpointStartGate: gate.Task, retainedState: retained);
        using var second = new HttpOrchestratorControlClient(restarted.BaseAddress);
        var rejection = await Assert.ThrowsAsync<HttpRequestException>(() =>
            second.SubmitAsync(submission with { RequestId = Guid.NewGuid() }, ct));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, rejection.StatusCode);
        Assert.Equal(JobStatus.Running, (await restarted.JobStore.ReadMetadataAsync(run, ct)).Status);
        Assert.False(File.Exists(destination));
        gate.SetResult();
        await WaitForAsync(async () => (await second.GetJobAsync(run, ct))?.Status == JobStatus.Completed, ct);
        Assert.Equal("Payload for lost-reply", await File.ReadAllTextAsync(destination, ct));
        await AssertReportAsync(restarted, run, finalized: 1, failed: 0, ct);
    }

    [Fact]
    public async Task RestartSettlesFailedSourceWithoutDispatchingItsPreparedDestination()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        using var retained = new TempDirectory();
        string run, destination, blocked;
        await using (var first = await OrchestratorHttpHostFixture.StartAsync(
            orchestrationClock: new SystemClock(), retainedState: retained))
        {
            using var client = new HttpOrchestratorControlClient(first.BaseAddress);
            var pair = await WritePlanAsync(first.JobsRoot, "failed-source", ct);
            destination = pair.Item2;
            var plan = await new JsonSyncPlanReader().ReadAsync(pair.Item1, ct);
            blocked = EndpointJobLayout.Incoming(first.EndpointJobRoots[ManagedEndpointRoles.RightId]);
            await File.WriteAllTextAsync(blocked, "Destination spool unavailable", ct);
            run = (await client.SubmitAsync(new SubmitDto(pair.Item1, PlanRevision: PlanRevision.Compute(plan),
                RequestId: Guid.NewGuid()), ct)).RunId;
            var source = Path.Combine(EndpointJobLayout.Incoming(first.EndpointJobRoots[ManagedEndpointRoles.LeftId]),
                EndpointJobLayout.EndpointWorkRequestFileName(EndpointCopyBatchOperations.SourceFor(run).Value));
            await WaitForAsync(() => Task.FromResult(File.Exists(source) && File.Exists(ReportPath(first, run, "report.json"))), ct);
            await File.AppendAllTextAsync(Path.Combine(plan.LeftRoot, "payload.bin"), "changed after dispatch", ct);
        }

        File.Delete(blocked);
        // The source endpoint finishes while its Orchestrator is offline.
        await using (var endpoints = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, retainedState: retained))
        {
            var result = EndpointJobLayout.FailedEndpointWorkFailurePath(
                endpoints.EndpointJobRoots[ManagedEndpointRoles.LeftId], EndpointCopyBatchOperations.SourceFor(run).Value);
            await WaitForAsync(() => Task.FromResult(File.Exists(result)), ct);
        }
        await using var restarted = await OrchestratorHttpHostFixture.StartAsync(
            orchestrationClock: new SystemClock(), retainedState: retained);
        using var second = new HttpOrchestratorControlClient(restarted.BaseAddress);
        await WaitForAsync(async () => (await second.GetJobAsync(run, ct))?.Status == JobStatus.Failed, ct);
        await AssertReportAsync(restarted, run, finalized: 0, failed: 1, ct);
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(Path.Combine(blocked,
            EndpointJobLayout.EndpointWorkRequestFileName(EndpointCopyBatchOperations.DestinationFor(run).Value))));
        Assert.Empty(await restarted.JobStore.InspectActiveJobsAsync(ct));
        var (next, _) = await WritePlanAsync(restarted.JobsRoot, "next", ct);
        var accepted = await second.SubmitReviewedAsync(new SubmitDto(next), ct);
        Assert.NotEqual(run, accepted.RunId);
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
        var rejection = await Assert.ThrowsAsync<HttpRequestException>(SubmitAsync);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, rejection.StatusCode);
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
        using var retained = new TempDirectory();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var savedCheckpoints = new Dictionary<string, string>();
        var groupId = await CompleteGroupAsync(destinationChanged, savedCheckpoints, retained, ct);
        foreach (var (path, stale) in savedCheckpoints)
            await File.WriteAllTextAsync(path, stale, ct);
        await using var restarted = await OrchestratorHttpHostFixture.StartAsync(retainedState: retained);
        using var client = new HttpOrchestratorControlClient(restarted.BaseAddress);
        var group = Assert.IsType<JobGroupSummaryDto>(await client.GetJobGroupAsync(groupId, ct, includeExecutionProgress: true));
        Assert.Equal(destinationChanged ? JobStatus.Failed : JobStatus.Completed, group.Status);
        Assert.Equal(0L, group.ExecutionProgress?.RemainingCopyFiles ?? 0L);
        foreach (var child in group.Children)
        {
            await CheckPublishedCountsAsync(client, child.RunId, ct);
            var revision = (await restarted.JobStore.ReadMetadataAsync(child.RunId, ct)).CompletionRevision;
            Assert.NotNull(revision);
            await WaitForAsync(async () => (await restarted.JobStore.ReadProgressAsync(child.RunId, ct))?.CompletionRevision == revision, ct);
            await CheckPublishedCountsAsync(client, child.RunId, ct);
        }
    }

    private static async Task<string> CompleteGroupAsync(bool destinationChanged,
        Dictionary<string, string> savedCheckpoints, TempDirectory retained, CancellationToken ct)
    {
        var startEndpoints = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new AdvancingClock();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: clock, endpointStartGate: startEndpoints.Task, retainedState: retained);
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
            var path = Path.Combine(pendingJob.JobFolder, "progress.json");
            savedCheckpoints[path] = await File.ReadAllTextAsync(path, ct);
            Assert.Equal(JobStatus.Running, pendingJob.Metadata.Status);
            await AssertReportAsync(host, child.RunId, finalized: 0, failed: 0, ct);
        }

        // Deny replacement of the derived telemetry while allowing status reads.
        // Neither the reports nor the durable terminal decision may depend on its publication.
        using var firstCheckpoint = File.Open(savedCheckpoints.Keys.First(), FileMode.Open, FileAccess.Read, FileShare.Read);
        using var secondCheckpoint = File.Open(savedCheckpoints.Keys.Last(), FileMode.Open, FileAccess.Read, FileShare.Read);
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

        foreach (var child in submitted.Children)
        {
            var job = await host.JobStore.LoadJobAsync(child.RunId, ct);
            var path = Path.Combine(job.JobFolder, "progress.json");
            Assert.Equal(savedCheckpoints[path], await File.ReadAllTextAsync(path, ct));
            await CheckPublishedCountsAsync(client, child.RunId, ct);
        }

        var group = Assert.IsType<JobGroupSummaryDto>(
            await client.GetJobGroupAsync(submitted.GroupId, ct, includeExecutionProgress: true));
        Assert.Equal(destinationChanged ? JobStatus.Failed : JobStatus.Completed, group.Status);
        Assert.Equal(JobStatus.Completed, group.Children[0].Status);
        Assert.Equal(destinationChanged ? JobStatus.Failed : JobStatus.Completed, group.Children[1].Status);
        Assert.Equal(submitted.GroupFolder, group.GroupFolder);
        Assert.Equal(Path.Combine(group.GroupFolder, "pair-001"), group.Children[0].JobFolder);
        Assert.Equal(Path.Combine(group.GroupFolder, "pair-002"), group.Children[1].JobFolder);
        Assert.Equal(destinationChanged ? 1 : 0, group.Children[1].FailedActions);
        Assert.Equal(0L, group.ExecutionProgress?.RemainingCopyFiles ?? 0L);
        Assert.Equal(0L, group.ExecutionProgress?.RemainingVerifyFiles ?? 0L);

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
        return group.GroupId;
    }

    private static async Task CheckPublishedCountsAsync(HttpOrchestratorControlClient client, string runId, CancellationToken ct)
    {
        var detail = Assert.IsType<JobStatusDto>(await client.GetJobAsync(runId, ct));
        var summary = Assert.Single(await client.ListJobsAsync(ct), item => item.RunId == runId);
        var report = Assert.IsType<RunReport>(await client.GetReportAsync(runId, ct));
        Assert.Equal(report.Summary.Finalized, detail.Finalized);
        Assert.Equal(report.Summary.Failed, detail.Failed);
        Assert.Equal(summary.FailedActions, detail.Failed);
        Assert.Equal(0, detail.CopyingToStaging + detail.Finalizing + detail.DestinationVerifying);
        Assert.Null(detail.ExecutionProgress?.FileWait);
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
