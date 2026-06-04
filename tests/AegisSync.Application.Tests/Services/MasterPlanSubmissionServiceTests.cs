namespace AegisSync.Application.Tests;

public sealed class MasterPlanSubmissionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 19, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ProcessAsync_MissingEndpointJobs_CreatesFailedJobArtifact()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest { RunId = "run-1", PlanPath = "plan.json" },
            configuredEndpointJobsFolder: "");

        Assert.False(result.Succeeded);
        Assert.Contains("endpoint-jobs", result.Message);
        Assert.NotNull(result.JobFolder);
        Assert.NotNull(store.CreatedJob);
        Assert.Equal([JobStatus.Failed], store.StatusTransitions);
        Assert.Contains("failure.md", store.Reports.Keys);
        Assert.Contains("endpoint-jobs", store.Reports["failure.md"]);
    }

    [Fact]
    public async Task ProcessAsync_ExecutesSubmittedPlan_AndWritesStateAndReports()
    {
        var plan = Plan();
        var store = new FakeJobStore();
        var executor = new FinalizingExecutor();
        var service = BuildService(store, new FakePlanReader(plan), executor);

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = plan.RunIdCandidate,
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.True(result.Succeeded);
        Assert.Equal(plan.RunIdCandidate, result.RunId);
        Assert.Equal(@"H:\AegisSyncJobs", executor.EndpointJobsFolder);
        Assert.NotNull(store.CreatedJob);
        Assert.Single(store.WrittenStates);
        Assert.Contains("report.md", store.Reports.Keys);
        Assert.Contains("report.json", store.Reports.Keys);
        Assert.Equal(1, result.Summary?.Finalized);
        Assert.Equal([JobStatus.Running, JobStatus.Completed], store.StatusTransitions);
    }

    [Fact]
    public async Task ProcessAsync_SafetySkippedAction_MarksJobFailed()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new SafetySkippedExecutor());

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-skip",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.Summary?.Skipped);
        Assert.Equal([JobStatus.Running, JobStatus.Failed], store.StatusTransitions);
    }

    [Fact]
    public async Task ProcessAsync_UserIgnoredAction_MarksJobCompleted()
    {
        var basePlan = Plan();
        var plan = basePlan with
        {
            Actions =
            [
                basePlan.Actions[0] with { Approval = PlanActionApproval.Ignore }
            ]
        };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new SafetySkippedExecutor());

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-ignore",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.Summary?.Skipped);
        Assert.Equal([JobStatus.Running, JobStatus.Completed], store.StatusTransitions);
    }

    [Fact]
    public async Task ProcessAsync_UsesSubmitRequestRunId_AsAuthoritativeJobId()
    {
        var plan = Plan() with { RunIdCandidate = "plan-run" };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "submit-run",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.True(result.Succeeded);
        Assert.Equal("submit-run", result.RunId);
        Assert.Equal("submit-run", store.CreatedJob?.Plan.RunIdCandidate);
    }

    [Fact]
    public async Task ProcessAsync_StoresNamedJobDefinitionMetadata()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "submit-run",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now,
                JobDefinitionName = "photos",
                JobName = "Photos"
            },
            configuredEndpointJobsFolder: "");

        Assert.True(result.Succeeded);
        Assert.Equal("photos", store.CreatedJob?.Metadata.ProfileId);
        Assert.Equal("Photos", store.CreatedJob?.Metadata.DisplayName);
    }

    [Fact]
    public async Task ProcessAsync_SuspiciousPlan_CreatesFailedJobArtifact()
    {
        var plan = Plan() with
        {
            Actions = Enumerable.Range(1, 20).Select(i => new SyncAction
            {
                ActionId = $"act-{i:0000}",
                RelativePath = RelativeFilePath.Parse($"file-{i}.txt"),
                Type = SyncActionType.CopyOverwrite,
                Reason = ActionReason.Different,
                ExpectedSizeBytes = 100
            }).ToArray()
        };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-suspicious",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.False(result.Succeeded);
        Assert.Contains("suspicious-batch", result.Message);
        Assert.NotNull(result.JobFolder);
        Assert.NotNull(store.CreatedJob);
        Assert.Equal([JobStatus.Failed], store.StatusTransitions);
        Assert.Contains("suspicious-batch", store.Reports["failure.md"]);
    }

    [Fact]
    public async Task ProcessAsync_InsufficientDestinationSpace_CreatesFailedJobArtifactBeforeExecution()
    {
        var plan = Plan() with
        {
            RightRoot = @"C:\right",
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("big.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.OnlyInLeft,
                    ExpectedSizeBytes = 10L * 1024 * 1024
                }
            ]
        };
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\right");
        fs.AvailableFreeSpaceByRoot[@"C:\"] = 5L * 1024 * 1024;
        var store = new FakeJobStore();
        var service = BuildService(
            store,
            new FakePlanReader(plan),
            new FinalizingExecutor(),
            new DestinationSpaceScheduler(fs));

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-space",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.False(result.Succeeded);
        Assert.Contains("Destination-space safety", result.Message);
        Assert.NotNull(result.JobFolder);
        Assert.NotNull(store.CreatedJob);
        Assert.Equal([JobStatus.Failed], store.StatusTransitions);
        Assert.Contains("Destination-space safety", store.Reports["failure.md"]);
    }

    [Fact]
    public async Task ProcessAsync_EndpointPreconditionedExecutorReceivesDispatchProofAfterSafetyGates()
    {
        var store = new FakeJobStore();
        var executor = new ProofRecordingExecutor();
        var service = BuildService(store, new FakePlanReader(Plan()), executor);

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-endpoint-proof",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.True(result.Succeeded);
        Assert.NotNull(executor.DispatchPreconditions);
        Assert.True(executor.DispatchPreconditions.DestinationSpaceProofSatisfied);
        Assert.True(executor.DispatchPreconditions.PlanSafetyProofSatisfied);
        Assert.Contains("run-endpoint-proof", executor.DispatchPreconditions.ProofId);
        Assert.False(executor.CalledWithoutProof);
    }

    [Fact]
    public async Task ProcessAsync_PersistsDispatchProofBeforeRunningAndExecution()
    {
        var operations = new List<string>();
        var store = new FakeJobStore(operations);
        var executor = new ProofRecordingExecutor(operations);
        var service = BuildService(store, new FakePlanReader(Plan()), executor);

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-durable-proof",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.True(result.Succeeded);
        var proof = Assert.Single(store.DispatchProofs);
        Assert.Equal("submission-run-durable-proof", proof.ProofId);
        Assert.Equal(Now, proof.CreatedAt);
        Assert.True(proof.DestinationSpaceProofSatisfied);
        Assert.True(proof.PlanSafetyProofSatisfied);
        Assert.True(operations.IndexOf("proof") < operations.IndexOf("status:Running"));
        Assert.True(operations.IndexOf("proof") < operations.IndexOf("execute-with-proof"));
    }

    [Fact]
    public async Task ProcessAsync_UnreadablePlan_FailsWithoutCreatingJobArtifact()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new ThrowingPlanReader("bad json"), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-bad-plan",
                PlanPath = "bad-plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.False(result.Succeeded);
        Assert.Null(result.JobFolder);
        Assert.Null(store.CreatedJob);
        Assert.Contains("Could not read submitted plan", result.Message);
    }

    [Fact]
    public async Task ProcessAsync_UnsafeRunId_FailsWithoutCreatingJobArtifact()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = @"..\escape",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: "");

        Assert.False(result.Succeeded);
        Assert.Null(result.JobFolder);
        Assert.Null(store.CreatedJob);
        Assert.Contains("unsafe", result.Message);
    }

    [Fact]
    public async Task ProcessAsync_SuspiciousPlanWithSafetyOverride_Executes()
    {
        var plan = Plan() with
        {
            Actions = Enumerable.Range(1, 20).Select(i => new SyncAction
            {
                ActionId = $"act-{i:0000}",
                RelativePath = RelativeFilePath.Parse($"file-{i}.txt"),
                Type = SyncActionType.CopyOverwrite,
                Reason = ActionReason.Different,
                ExpectedSizeBytes = 100
            }).ToArray()
        };
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(plan), new FinalizingExecutor());

        var result = await service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-reviewed",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now,
                SafetyOverrideApproved = true
            },
            configuredEndpointJobsFolder: "");

        Assert.True(result.Succeeded);
        Assert.NotNull(store.CreatedJob);
    }

    [Fact]
    public async Task ProcessAsync_UserCancellation_MarksJobCancelled()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(Plan()), new UserCancelExecutor());

        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-cancel",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: ""));

        Assert.Equal([JobStatus.Running, JobStatus.Cancelled], store.StatusTransitions);
        Assert.Single(store.WrittenStates);
        Assert.Contains("report.md", store.Reports.Keys);
        Assert.Contains("report.json", store.Reports.Keys);
    }

    [Fact]
    public async Task ProcessAsync_UserCancellation_WritesPartialStateAndReports()
    {
        var store = new FakeJobStore();
        var service = BuildService(store, new FakePlanReader(TwoActionPlan()), new PartiallyFinalizingCancelExecutor());

        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ProcessAsync(
            new MasterPlanSubmissionRequest
            {
                RunId = "run-cancel",
                PlanPath = "plan.json",
                EndpointJobsFolder = @"H:\AegisSyncJobs",
                SubmittedAt = Now
            },
            configuredEndpointJobsFolder: ""));

        Assert.Contains(store.WrittenStates, s => s.ActionId == "act-0001" && s.State == ActionState.Finalized);
        Assert.Contains(store.WrittenStates, s => s.ActionId == "act-0002" && s.State == ActionState.Approved);
        Assert.Contains("finalized=1", store.Reports["report.md"]);
        Assert.Contains("planned=2", store.Reports["report.json"]);
    }

    private static MasterPlanSubmissionService BuildService(
        FakeJobStore store,
        ISyncPlanReader planReader,
        IStagedPlanExecutor executor,
        DestinationSpaceScheduler? destinationSpaceScheduler = null) =>
        new(
            store,
            planReader,
            executor,
            new ReportBuilder(new FakeClock(Now)),
            new FakeMarkdownReportWriter(),
            new FakeJsonReportWriter(),
            destinationSpaceScheduler ?? new DestinationSpaceScheduler(new FakeFileSystem()));

    private static SyncPlan Plan() => new()
    {
        RunIdCandidate = "run-1",
        LeftRoot = @"C:\left",
        RightRoot = @"H:\right",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        Actions =
        [
            new SyncAction
            {
                ActionId = "act-0001",
                RelativePath = RelativeFilePath.Parse("file.txt"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.OnlyInLeft,
                ExpectedSizeBytes = 100
            }
        ]
    };

    private static SyncPlan TwoActionPlan() => Plan() with
    {
        Actions =
        [
            new SyncAction
            {
                ActionId = "act-0001",
                RelativePath = RelativeFilePath.Parse("done.txt"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.OnlyInLeft,
                ExpectedSizeBytes = 100
            },
            new SyncAction
            {
                ActionId = "act-0002",
                RelativePath = RelativeFilePath.Parse("not-started.txt"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.OnlyInLeft,
                ExpectedSizeBytes = 100
            }
        ]
    };

    private sealed class FakePlanReader(SyncPlan plan) : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(plan);
    }

    private sealed class ThrowingPlanReader(string message) : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string path, CancellationToken cancellationToken = default) =>
            throw new InvalidDataException(message);
    }

    private sealed class FinalizingExecutor : IStagedPlanExecutor
    {
        public string? EndpointJobsFolder { get; private set; }

        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            CancellationToken cancellationToken = default)
        {
            EndpointJobsFolder = endpointJobsFolder;
            foreach (var action in job.Plan.Actions)
            {
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = Now,
                    FromState = ActionState.Approved,
                    ToState = ActionState.Finalized,
                    Message = "Done."
                }, cancellationToken);
            }
        }
    }

    private sealed class UserCancelExecutor : IStagedPlanExecutor
    {
        public Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            CancellationToken cancellationToken = default) =>
            throw new OperationCanceledException("Cancelled via control channel.");
    }

    private sealed class ProofRecordingExecutor : IEndpointPreconditionedStagedPlanExecutor
    {
        private readonly List<string>? _operations;

        public ProofRecordingExecutor(List<string>? operations = null)
        {
            _operations = operations;
        }

        public EndpointExecutionDispatchPreconditions? DispatchPreconditions { get; private set; }
        public bool CalledWithoutProof { get; private set; }

        public Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            CancellationToken cancellationToken = default)
        {
            _operations?.Add("execute-without-proof");
            CalledWithoutProof = true;
            return Task.CompletedTask;
        }

        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            EndpointExecutionDispatchPreconditions dispatchPreconditions,
            CancellationToken cancellationToken = default)
        {
            _operations?.Add("execute-with-proof");
            DispatchPreconditions = dispatchPreconditions;
            foreach (var action in job.Plan.Actions)
            {
                await job.EventLog.AppendAsync(new ActionEvent
                {
                    ActionId = action.ActionId,
                    Timestamp = Now,
                    FromState = ActionState.Approved,
                    ToState = ActionState.Finalized,
                    Message = "Endpoint proof accepted."
                }, cancellationToken);
            }
        }
    }

    private sealed class SafetySkippedExecutor : IStagedPlanExecutor
    {
        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            CancellationToken cancellationToken = default)
        {
            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = "act-0001",
                Timestamp = Now,
                FromState = ActionState.Approved,
                ToState = ActionState.Skipped,
                Message = "Source drifted from plan."
            }, cancellationToken);
        }
    }

    private sealed class PartiallyFinalizingCancelExecutor : IStagedPlanExecutor
    {
        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            CancellationToken cancellationToken = default)
        {
            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = "act-0001",
                Timestamp = Now,
                FromState = ActionState.Approved,
                ToState = ActionState.Finalized,
                Message = "Done."
            }, cancellationToken);

            throw new OperationCanceledException("Cancelled via control channel.");
        }
    }

    private sealed class FakeMarkdownReportWriter : IMarkdownReportWriter
    {
        public string Render(RunReport report) =>
            $"planned={report.Summary.Planned}; finalized={report.Summary.Finalized}";
    }

    private sealed class FakeJsonReportWriter : IJsonReportWriter
    {
        public string Render(RunReport report) =>
            $"planned={report.Summary.Planned}; finalized={report.Summary.Finalized}";
    }

    private sealed class FakeJobStore : IJobStore
    {
        private readonly List<string>? _operations;

        public FakeJobStore(List<string>? operations = null)
        {
            _operations = operations;
        }

        public JobHandle? CreatedJob { get; private set; }
        public List<ActionCurrentState> WrittenStates { get; } = [];
        public Dictionary<string, string> Reports { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<JobStatus> StatusTransitions { get; } = [];
        public List<JobExecutionDispatchProof> DispatchProofs { get; } = [];

        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default)
        {
            _operations?.Add("create");
            var runId = string.IsNullOrWhiteSpace(plan.RunIdCandidate) ? "generated" : plan.RunIdCandidate;
            CreatedJob = new JobHandle
            {
                RunId = runId,
                JobFolder = Path.Combine("jobs", runId),
                Metadata = new JobMetadata
                {
                    RunId = runId,
                    CreatedAt = Now,
                    ProfileId = profileId,
                    DisplayName = displayName
                },
                Plan = plan,
                EventLog = new FakeActionEventLog()
            };
            return Task.FromResult(CreatedJob);
        }

        public Task UpdateExecutionDispatchProofAsync(
            JobHandle job,
            JobExecutionDispatchProof proof,
            CancellationToken cancellationToken = default)
        {
            _operations?.Add("proof");
            DispatchProofs.Add(proof);
            return Task.CompletedTask;
        }

        public Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default) =>
            Task.FromResult(CreatedJob ?? throw new DirectoryNotFoundException(runId));

        public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>(
                CreatedJob is null
                    ? []
                    : [new JobSummary(CreatedJob.RunId, CreatedJob.Metadata.CreatedAt, CreatedJob.JobFolder,
                        CreatedJob.Metadata.Status)]);

        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>(
                CreatedJob is null || JobStatuses.IsTerminal(CreatedJob.Metadata.Status)
                    ? []
                    : [new JobSummary(CreatedJob.RunId, CreatedJob.Metadata.CreatedAt, CreatedJob.JobFolder,
                        CreatedJob.Metadata.Status)]);

        public Task UpdateStatusAsync(JobHandle job, JobStatus status, CancellationToken cancellationToken = default)
        {
            _operations?.Add($"status:{status}");
            StatusTransitions.Add(status);
            return Task.CompletedTask;
        }

        public Task WriteCurrentStateAsync(
            JobHandle job,
            IReadOnlyList<ActionCurrentState> states,
            CancellationToken cancellationToken = default)
        {
            WrittenStates.AddRange(states);
            return Task.CompletedTask;
        }

        public Task WriteReportAsync(
            JobHandle job,
            string reportFileName,
            string content,
            CancellationToken cancellationToken = default)
        {
            Reports[reportFileName] = content;
            return Task.CompletedTask;
        }
    }
}
