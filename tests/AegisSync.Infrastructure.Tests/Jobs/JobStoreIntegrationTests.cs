namespace AegisSync.Infrastructure.Tests;

// Verifies job store integration behavior against its callers' expectations.
public sealed class JobStoreIntegrationTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task ReopeningJobStoragePreservesWriterExclusionAndCompletionRevision()
    {
        FileSystemJobStore Open() => new(_dir.Root, new SystemClock());
        var ct = TestContext.Current.CancellationToken;
        var job = await Open().CreateJobAsync(MakePlan("contract"), cancellationToken: ct);
        await Open().UpdateStatusAsync(job, JobStatus.Running, ct);
        await AegisSync.Tests.JobRecoveryContract.VerifyAsync(Open, job.RunId, async () =>
        {
            await using var file = File.OpenRead(Path.Combine(job.JobFolder, "current-state.json"));
            using var state = await System.Text.Json.JsonDocument.ParseAsync(file, cancellationToken: ct);
            return state.RootElement.GetProperty("completionRevision").GetGuid();
        });
    }

    private static SyncPlan MakePlan(string runIdCandidate) => new()
    {
        RunIdCandidate = runIdCandidate,
        LeftRoot = @"C:\Left",
        RightRoot = @"C:\Right",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero),
        Actions =
        [
            new SyncAction
            {
                ActionId = "act-0001",
                RelativePath = RelativeFilePath.Parse("a.txt"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight
            }
        ]
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MetadataAndReservationsSurviveBriefPublicationGaps(bool locked)
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("read-while-publishing"), cancellationToken: ct);
        var path = Path.Combine(job.JobFolder, "job.json");
        using var held = locked ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        if (!locked)
            File.Move(path, path + ".publishing");

        var read = store.ReadMetadataAsync(job.RunId, ct);
        var inspect = store.InspectReservationsAsync(DateTimeOffset.UtcNow, ct);
        if (locked)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            Assert.False(read.IsCompleted);
            Assert.False(inspect.IsCompleted);
        }
        held?.Dispose();
        if (!locked)
            File.Move(path + ".publishing", path);

        Assert.Equal(job.RunId, (await read).RunId);
        Assert.Equal(job.RunId, Assert.Single(await inspect).RunId);
    }

    [Fact]
    public async Task ContendedMetadataReadHonorsCancellationAndMissingJournalStillBlocks()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("locked-read"), cancellationToken: ct);
        var path = Path.Combine(job.JobFolder, "job.json");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var pending = store.ReadMetadataAsync(job.RunId, stop.Token);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        File.Move(path, path + ".lost");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.InspectReservationsAsync(DateTimeOffset.UtcNow, ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadMetadataAsync(job.RunId, ct));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => store.ReadMetadataAsync("unknown", ct));
    }

    [Fact]
    public async Task CreateJob_WritesExpectedFolderStructure()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-1"));

        Assert.True(Directory.Exists(job.JobFolder));
        Assert.True(File.Exists(Path.Combine(job.JobFolder, "job.json")));
        Assert.True(File.Exists(Path.Combine(job.JobFolder, "plan.json")));
        Assert.True(File.Exists(Path.Combine(job.JobFolder, "action-events.jsonl")));
        Assert.True(Directory.Exists(Path.Combine(job.JobFolder, "logs")));
        Assert.True(Directory.Exists(Path.Combine(job.JobFolder, "reports")));
    }

    [Fact]
    public async Task GroupedJobsRemainIndependentlyRecoverableUnderOneRootAfterRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var request = Guid.NewGuid();
        var launch = Directory.CreateDirectory(Path.Combine(_dir.Root, "_groups", $"group-{request:N}")).FullName;
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var first = await store.CreateJobAsync(MakePlan(GroupedRunId.Create(request, 0)), folderPairId: "photos");
        var second = await store.CreateJobAsync(MakePlan(GroupedRunId.Create(request, 1)), folderPairId: "archive");
        await store.UpdateStatusAsync(first, JobStatus.Completed, ct);
        await store.UpdateStatusAsync(second, JobStatus.Running, ct);
        Assert.Equal(Path.Combine(launch, "pair-001"), first.JobFolder);
        Assert.Equal(Path.Combine(launch, "pair-002"), second.JobFolder);
        Assert.False(Directory.Exists(Path.Combine(_dir.Root, second.RunId)));

        var reopened = new FileSystemJobStore(_dir.Root, new SystemClock());
        Assert.Equal(2, (await reopened.ListJobsAsync(ct)).Count);
        Assert.Equal(second.RunId, Assert.Single(await reopened.InspectActiveJobsAsync(ct)).RunId);
        Assert.Equal(second.RunId, Assert.Single(await reopened.ListNonTerminalJobsAsync(ct)).RunId);
        Assert.Equal(second.JobFolder, (await reopened.ReadProgressAsync(second.RunId, ct))?.JobFolder);
        Assert.Equal("archive", (await reopened.LoadJobAsync(second.RunId, ct)).Metadata.FolderPairId);
        await using var lease = await reopened.TryAcquireRunWriterAsync(second.RunId, ct);
        Assert.NotNull(lease);
        Assert.Null(await store.TryAcquireRunWriterAsync(second.RunId, ct));
        await reopened.RecordOrchestratorInterruptionAsync(second.RunId, ct);
        Assert.True((await store.ReadMetadataAsync(second.RunId, ct)).OrchestratorExecutionInterrupted);
        Assert.False((await store.ReadMetadataAsync(first.RunId, ct)).OrchestratorExecutionInterrupted);
    }

    [Fact]
    public async Task MetadataFromAnotherLaunchInTheSameSlotCannotBeUsed()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        async Task<JobHandle> CreateFirstPair()
        {
            var request = Guid.NewGuid();
            Directory.CreateDirectory(Path.Combine(_dir.Root, "_groups", $"group-{request:N}"));
            return await store.CreateJobAsync(MakePlan(GroupedRunId.Create(request, 0)));
        }

        var first = await CreateFirstPair();
        var second = await CreateFirstPair();
        File.Copy(Path.Combine(first.JobFolder, "job.json"), Path.Combine(second.JobFolder, "job.json"), overwrite: true);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadJobAsync(second.RunId));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.InspectActiveJobsAsync(CancellationToken.None));
        Assert.Equal(first.RunId, Assert.Single(await store.ListJobsAsync()).RunId);
    }

    [Fact]
    public async Task SharedRootRecoveryEnumerationExcludesDiagnosticAndUnspecifiedOwners()
    {
        var clock = new SystemClock();
        var service = new FileSystemJobStore(_dir.Root, clock);
        var diagnostic = new FileSystemJobStore(_dir.Root, clock, JobOwner.Diagnostic);
        await service.CreateJobAsync(MakePlan("service-owned"));
        await diagnostic.CreateJobAsync(MakePlan("diagnostic-owned"));
        var ambiguous = await service.CreateJobAsync(MakePlan("ambiguous"));
        var jsonPath = Path.Combine(ambiguous.JobFolder, "job.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(jsonPath))!.AsObject();
        json.Remove("owner");
        await File.WriteAllTextAsync(jsonPath, json.ToJsonString());

        Assert.Equal("service-owned", Assert.Single(await service.ListNonTerminalJobsAsync()).RunId);
        Assert.Equal(JobOwner.Diagnostic, (await service.LoadJobAsync("diagnostic-owned")).Metadata.Owner);
        Assert.Equal(JobOwner.Unspecified, (await service.ReadMetadataAsync("ambiguous", CancellationToken.None)).Owner);
        Assert.Equal(3, (await service.ListJobsAsync()).Count);
    }

    [Fact]
    public async Task RowPagesResumeAtABytePositionAcrossRestartAndRejectUnalignedPositions()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("paged-run"));
        for (var index = 0; index < 7; index++)
        {
            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = "act-0001", Timestamp = DateTimeOffset.UtcNow, FromState = ActionState.Approved,
                ToState = ActionState.Approved, Message = $"sidecar æøå {index}"
            });
        }
        await job.EventLog.FlushAsync();
        var first = await store.ReadEventPageAsync(job.RunId, 0, 3);
        Assert.Equal(3, first.Events.Count);
        Assert.True(first.HasMore);
        var restarted = new FileSystemJobStore(_dir.Root, new SystemClock());
        var rest = await restarted.ReadEventPageAsync(job.RunId, first.NextPosition, 4);
        Assert.Equal(4, rest.Events.Count);
        Assert.Equal("sidecar æøå 3", rest.Events[0].Message);
        Assert.Equal("a.txt", rest.Events[0].RelativePath);
        Assert.False(rest.HasMore);
        Assert.True((await restarted.ReadEventPageAsync(job.RunId, first.NextPosition + 1, 4)).ResetRequired);
        await AegisSync.Tests.JournalPageContract.VerifyAsync(async (position, limit) =>
        {
            var page = await restarted.ReadEventPageAsync(job.RunId, position, limit);
            return new(page.Events.Select(e => e.Message).ToArray(), page.NextPosition, page.HasMore, page.ResetRequired);
        }, () => File.WriteAllBytesAsync(Path.Combine(job.JobFolder, "action-events.jsonl"), []));
    }

    [Fact]
    public async Task RunWriter_ExcludesAnotherStoreAndRepairsATornJournalTail()
    {
        var first = new FileSystemJobStore(_dir.Root, new SystemClock());
        var second = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await first.CreateJobAsync(MakePlan("exclusive-run"));
        var journal = Path.Combine(job.JobFolder, "action-events.jsonl");
        await File.AppendAllTextAsync(journal, "{partial");

        await using (var lease = await first.TryAcquireRunWriterAsync(job.RunId, CancellationToken.None))
        {
            Assert.NotNull(lease);
            Assert.Null(await second.TryAcquireRunWriterAsync(job.RunId, CancellationToken.None));
            Assert.Empty(await File.ReadAllTextAsync(journal));
        }

        await using var recovered = await second.TryAcquireRunWriterAsync(job.RunId, CancellationToken.None);
        Assert.NotNull(recovered);
    }

    [Fact]
    public async Task CreateJob_PublishesThePlanAndDispatchProofTogether()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var plan = MakePlan("new-claim");
        var proof = new JobExecutionDispatchProof
        {
            ProofId = "submission-new-claim",
            CreatedAt = plan.GeneratedAt,
            DestinationSpaceProofSatisfied = true,
            PlanSafetyProofSatisfied = true,
            ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
            PlanRevision = PlanRevision.Compute(plan)
        };
        var staging = Path.Combine(_dir.Root, ".aegissync-unpublished-jobs");
        await File.WriteAllTextAsync(staging, "block the staging directory");

        await Assert.ThrowsAnyAsync<IOException>(() => store.CreateJobAsync(plan, dispatchProof: proof));
        Assert.Empty(await store.ListJobsAsync());

        File.Delete(staging);
        await store.CreateJobAsync(plan, dispatchProof: proof);
        var recovered = await new FileSystemJobStore(_dir.Root, new SystemClock()).LoadJobAsync("new-claim");

        Assert.Equal(JobStatus.Created, recovered.Metadata.Status);
        Assert.Equal(proof.PlanRevision, recovered.Metadata.ExecutionDispatchProof?.PlanRevision);
        Assert.Equal(proof.PlanRevision, PlanRevision.Compute(recovered.Plan));
    }

    [Fact]
    public async Task LoadJob_ReadsBackPlanAndMetadata()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var created = await store.CreateJobAsync(
            MakePlan("smoke-2"),
            profileId: "p1",
            displayName: "Photos",
            folderPairId: "pair-photos");

        var loaded = await store.LoadJobAsync("smoke-2");
        Assert.Equal("smoke-2", loaded.RunId);
        Assert.Equal("p1", loaded.Metadata.ProfileId);
        Assert.Equal("Photos", loaded.Metadata.DisplayName);
        Assert.Equal("pair-photos", loaded.Metadata.FolderPairId);
        Assert.Equal(created.Plan.Actions.Count, loaded.Plan.Actions.Count);
    }

    [Fact]
    public async Task ListJobs_ReturnsMetadataReadFromJobJson()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var created = await store.CreateJobAsync(MakePlan("summary-metadata"), profileId: "p1", displayName: "Photos");

        var summaries = await store.ListJobsAsync();

        var summary = Assert.Single(summaries);
        Assert.Equal(created.RunId, summary.RunId);
        Assert.Equal(created.Metadata.LastUpdatedAt, summary.LastUpdatedAt);
        Assert.Equal("Photos", summary.DisplayName);
        Assert.Equal("p1", summary.JobDefinitionName);
    }

    [Fact]
    public async Task ListJobs_ReturnsPersistedFailureSummary()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var created = await store.CreateJobAsync(MakePlan("summary-failures"), profileId: "p1", displayName: "Photos");

        await store.UpdateStatusAsync(created, JobStatus.Completed, new JobActionFailureSummary(2, 1));

        var summaries = await store.ListJobsAsync();

        var summary = Assert.Single(summaries);
        Assert.Equal(2, summary.FailedActions);
        Assert.Equal(1, summary.VerificationFailedActions);

        var loaded = await store.LoadJobAsync("summary-failures");
        Assert.Equal(2, loaded.Metadata.FailedActions);
        Assert.Equal(1, loaded.Metadata.VerificationFailedActions);
    }

    [Fact]
    public async Task LoadJob_NumericStatus_Throws()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var created = await store.CreateJobAsync(MakePlan("numeric-status"));
        var jobJsonPath = Path.Combine(created.JobFolder, "job.json");
        var json = await File.ReadAllTextAsync(jobJsonPath);
        await File.WriteAllTextAsync(jobJsonPath, json.Replace("\"status\": \"Created\"", "\"status\": \"999\""));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadJobAsync("numeric-status"));
        Assert.Contains("status", ex.Message);
    }

    [Theory]
    [InlineData("missing-schema", null, "schemaVersion")]
    [InlineData("old-schema", "1", "schemaVersion")]
    public async Task LoadJob_MissingOrUnsupportedSchema_Throws(
        string runId,
        string? schemaVersion,
        string expectedMessage)
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var created = await store.CreateJobAsync(MakePlan(runId));
        var jobJsonPath = Path.Combine(created.JobFolder, "job.json");
        var json = await File.ReadAllTextAsync(jobJsonPath);
        json = schemaVersion is null
            ? json.Replace("  \"schemaVersion\": \"2\",\r\n", "").Replace("  \"schemaVersion\": \"2\",\n", "")
            : json.Replace("\"schemaVersion\": \"2\"", $"\"schemaVersion\": \"{schemaVersion}\"");
        await File.WriteAllTextAsync(jobJsonPath, json);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadJobAsync(runId));
        Assert.Contains(expectedMessage, ex.Message);
    }

    [Fact]
    public async Task LoadJob_MissingStatus_Throws()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var created = await store.CreateJobAsync(MakePlan("missing-status"));
        var jobJsonPath = Path.Combine(created.JobFolder, "job.json");
        var json = await File.ReadAllTextAsync(jobJsonPath);
        json = json.Replace("  \"status\": \"Created\",\r\n", "").Replace("  \"status\": \"Created\",\n", "");
        await File.WriteAllTextAsync(jobJsonPath, json);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadJobAsync("missing-status"));
        Assert.Contains("status", ex.Message);
    }

    [Fact]
    public async Task ListNonTerminalJobs_IgnoresUnsupportedSchema()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var valid = await store.CreateJobAsync(MakePlan("valid-list-job"));
        var invalid = await store.CreateJobAsync(MakePlan("invalid-list-job"));
        var jobJsonPath = Path.Combine(invalid.JobFolder, "job.json");
        var json = await File.ReadAllTextAsync(jobJsonPath);
        await File.WriteAllTextAsync(jobJsonPath, json.Replace("\"schemaVersion\": \"2\"", "\"schemaVersion\": \"1\""));

        var summaries = await store.ListNonTerminalJobsAsync();

        Assert.Contains(summaries, summary => summary.RunId == valid.RunId);
        Assert.DoesNotContain(summaries, summary => summary.RunId == invalid.RunId);
    }

    [Fact]
    public async Task EventLog_AppendThenReadAll_PreservesOrder()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-3"));

        var t = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001", Timestamp = t,
            FromState = ActionState.Approved, ToState = ActionState.CopyingToStaging,
            Message = "first"
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001", Timestamp = t.AddSeconds(1),
            FromState = ActionState.CopyingToStaging, ToState = ActionState.Finalized,
            Message = "second"
        });

        var events = new List<ActionEvent>();
        await foreach (var e in job.EventLog.ReadAllAsync()) events.Add(e);

        Assert.Equal(2, events.Count);
        Assert.Equal("first", events[0].Message);
        Assert.Equal("second", events[1].Message);
        Assert.Equal(ActionState.Finalized, events[1].ToState);
    }

    [Fact]
    public async Task EventLog_ReadAll_AllowsConcurrentWriterAndIgnoresPartialTrailingLine()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-live-read"));
        var eventLogPath = Path.Combine(job.JobFolder, "action-events.jsonl");

        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "first"
        });

        await using var stream = new FileStream(
            eventLogPath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);
        var partial = System.Text.Encoding.UTF8.GetBytes("{\"actionId\"");
        await stream.WriteAsync(partial);
        await stream.FlushAsync();

        var events = new List<ActionEvent>();
        await foreach (var e in job.EventLog.ReadAllAsync()) events.Add(e);

        var ev = Assert.Single(events);
        Assert.Equal("act-0001", ev.ActionId);
        Assert.Equal(ActionState.CopyingToStaging, ev.ToState);
    }

    [Fact]
    public async Task EventLog_Append_AllowsConcurrentAppendHandle()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-concurrent-append"));
        var eventLogPath = Path.Combine(job.JobFolder, "action-events.jsonl");

        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "first"
        });

        await using var appendHandle = new FileStream(
            eventLogPath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);

        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0002",
            Timestamp = new DateTimeOffset(2025, 1, 1, 0, 0, 1, TimeSpan.Zero),
            FromState = ActionState.Approved,
            ToState = ActionState.CopiedToStaging,
            Message = "second"
        });

        var events = new List<ActionEvent>();
        await foreach (var e in job.EventLog.ReadAllAsync()) events.Add(e);

        Assert.Equal(["first", "second"], events.Select(e => e.Message));
    }

    [Fact]
    public async Task EventLog_ReadAll_ReportsMalformedMiddleLine()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-corrupt-log"));
        var eventLogPath = Path.Combine(job.JobFolder, "action-events.jsonl");

        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "first"
        });
        await File.AppendAllTextAsync(eventLogPath, "{\"actionId\"\n");
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0002",
            Timestamp = new DateTimeOffset(2025, 1, 1, 0, 0, 1, TimeSpan.Zero),
            FromState = ActionState.Approved,
            ToState = ActionState.Finalized,
            Message = "second"
        });

        var ex = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in job.EventLog.ReadAllAsync())
            {
            }
        });
        Assert.Contains("line 2", ex.Message);
        Assert.Contains("action-events.jsonl", ex.Message);
    }

    [Fact]
    public async Task EventLog_ReadAll_NumericState_Throws()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-numeric-log"));
        var eventLogPath = Path.Combine(job.JobFolder, "action-events.jsonl");
        await File.WriteAllTextAsync(
            eventLogPath,
            """
            {"schemaVersion":"1","actionId":"act-0001","timestamp":"2025-01-01T00:00:00+00:00","fromState":"Approved","toState":"999","message":"bad"}
            """ + "\n");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in job.EventLog.ReadAllAsync())
            {
            }
        });
        Assert.Contains("line 1", ex.Message);
        Assert.Contains("toState", ex.Message);
    }

    [Fact]
    public async Task WriteCurrentState_WritesValidJson()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-4"));

        await store.WriteCurrentStateAsync(job,
        [
            new ActionCurrentState { ActionId = "act-0001", State = ActionState.Finalized }
        ]);

        var path = Path.Combine(job.JobFolder, "current-state.json");
        Assert.True(File.Exists(path));
        var json = await File.ReadAllTextAsync(path);
        Assert.Contains("\"act-0001\"", json);
        Assert.Contains("\"Finalized\"", json);
    }

    [Fact]
    public async Task WriteCurrentState_CanReplaceJsonWhileReaderHasFileOpen()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-live-current-state"));
        var path = Path.Combine(job.JobFolder, "current-state.json");

        await store.WriteCurrentStateAsync(job,
        [
            new ActionCurrentState { ActionId = "act-0001", State = ActionState.CopyingToStaging }
        ]);

        await using var reader = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true);

        await store.WriteCurrentStateAsync(job,
        [
            new ActionCurrentState { ActionId = "act-0001", State = ActionState.Finalized }
        ]);

        var json = await File.ReadAllTextAsync(path);
        Assert.Contains("\"Finalized\"", json);
    }

    [Fact]
    public async Task UpdateStatus_CanReplaceJobJsonWhileStatusReaderHasFileOpen()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-live-metadata"));
        var jobJsonPath = Path.Combine(job.JobFolder, "job.json");

        await using var reader = new FileStream(
            jobJsonPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true);

        await store.UpdateStatusAsync(job, JobStatus.Running);

        var loaded = await store.LoadJobAsync("smoke-live-metadata");
        Assert.Equal(JobStatus.Running, loaded.Metadata.Status);
    }

    [Fact]
    public async Task UpdateExecutionDispatchProof_PersistsProofAndStatusUpdatesPreserveIt()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var job = await store.CreateJobAsync(MakePlan("smoke-dispatch-proof"));
        var proof = new JobExecutionDispatchProof
        {
            ProofId = "proof-smoke-dispatch",
            CreatedAt = new DateTimeOffset(2026, 6, 4, 12, 0, 0, TimeSpan.Zero),
            DestinationSpaceProofSatisfied = true,
            PlanSafetyProofSatisfied = true,
            ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
            EndpointOperationIds =
            [
                "smoke-dispatch-proof-copy-batch-source",
                "smoke-dispatch-proof-copy-batch-destination"
            ]
        };

        await store.UpdateExecutionDispatchProofAsync(job, proof);
        await store.UpdateStatusAsync(job, JobStatus.Running);

        var loaded = await store.LoadJobAsync("smoke-dispatch-proof");
        Assert.Equal(JobStatus.Running, loaded.Metadata.Status);
        Assert.NotNull(loaded.Metadata.ExecutionDispatchProof);
        Assert.Equal(proof.ProofId, loaded.Metadata.ExecutionDispatchProof.ProofId);
        Assert.Equal(proof.CreatedAt, loaded.Metadata.ExecutionDispatchProof.CreatedAt);
        Assert.Equal(proof.DestinationSpaceProofSatisfied, loaded.Metadata.ExecutionDispatchProof.DestinationSpaceProofSatisfied);
        Assert.Equal(proof.PlanSafetyProofSatisfied, loaded.Metadata.ExecutionDispatchProof.PlanSafetyProofSatisfied);
        Assert.Equal(proof.ExecutorKind, loaded.Metadata.ExecutionDispatchProof.ExecutorKind);
        Assert.Equal(proof.EndpointOperationIds, loaded.Metadata.ExecutionDispatchProof.EndpointOperationIds);
    }

    [Fact]
    public async Task CreateJob_UnsafeRunIdCandidate_Throws()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.CreateJobAsync(MakePlan(@"..\escape")));
    }

    [Fact]
    public async Task CreateJob_ExistingRunId_ThrowsInsteadOfMergingArtifacts()
    {
        var store = new FileSystemJobStore(_dir.Root, new SystemClock());
        var original = await store.CreateJobAsync(MakePlan("same-run"));
        await original.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = new DateTimeOffset(2026, 5, 26, 12, 0, 0, TimeSpan.Zero),
            FromState = ActionState.Approved,
            ToState = ActionState.Finalized,
            Message = "old run"
        });

        await Assert.ThrowsAsync<IOException>(() =>
            store.CreateJobAsync(MakePlan("same-run")));

        var events = new List<ActionEvent>();
        await foreach (var ev in original.EventLog.ReadAllAsync()) events.Add(ev);
        Assert.Single(events);
        Assert.Equal("old run", events[0].Message);
    }
}
