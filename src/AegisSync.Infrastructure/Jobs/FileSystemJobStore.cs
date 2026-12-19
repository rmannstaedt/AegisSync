using System.Text.Json.Serialization;

namespace AegisSync.Infrastructure;

// Publishes and reloads job artifacts and arbitrates exclusive run writers on disk.
public sealed class FileSystemJobStore : IJobStore, IReservationInventory, IReviewHistoryStore
{
    internal const string UnpublishedJobsDirectory = ".aegissync-unpublished-jobs";
    private const string SupportedJobSchemaVersion = "2";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions ReportOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private readonly string _root;
    private readonly IClock _clock;
    private readonly JobOwner _owner;
    private readonly bool _underAdmissionGate;
    public IReservationInventory ReservationProbe => new FileSystemJobStore(_root, _clock, _owner, true);

    private FileSystemJobStore(string root, IClock clock, JobOwner owner, bool underAdmissionGate)
        : this(root, clock, owner) => _underAdmissionGate = underAdmissionGate;

    private readonly JsonSyncPlanWriter _planWriter = new();
    private readonly JsonSyncPlanReader _planReader = new();

    public FileSystemJobStore(string root, IClock clock, JobOwner owner = JobOwner.Orchestrator)
    {
        _root = root;
        _clock = clock;
        if (owner is not (JobOwner.Orchestrator or JobOwner.Diagnostic))
            throw new ArgumentOutOfRangeException(nameof(owner));
        _owner = owner;
    }

    public static string DefaultRoot =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync", "Jobs");

    public static string DefaultDiagnosticRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AegisSync", "DiagnosticJobs");

    public async Task<JobHandle> CreateJobAsync(
        SyncPlan plan,
        string? profileId = null,
        string? displayName = null,
        CancellationToken cancellationToken = default,
        string? folderPairId = null,
        JobExecutionDispatchProof? dispatchProof = null,
        JobRecoveryContext? recovery = null)
    {
        var runId = string.IsNullOrWhiteSpace(plan.RunIdCandidate)
            ? Guid.NewGuid().ToString("N")
            : plan.RunIdCandidate;
        dispatchProof?.Validate();
        if (dispatchProof is not null && dispatchProof.SourceSide != plan.SourceSide)
            throw new InvalidDataException("Dispatch direction does not match the reviewed plan.");
        cancellationToken.ThrowIfCancellationRequested();

        var jobFolder = JobFolder(runId);
        if (Directory.Exists(jobFolder))
            throw new IOException($"Job folder already exists for run id '{runId}'. Use recovery/resume instead of creating a new job with the same run id.");

        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            _root,
            SetupDataResetTargetKind.JobsRoot,
            _owner == JobOwner.Orchestrator ? "Orchestrator durable job root." : "CLI diagnostic job root.",
            _clock.UtcNow);
        var stagingFolder = Path.Combine(_root, UnpublishedJobsDirectory, $"{runId}.{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(stagingFolder, "logs"));
        Directory.CreateDirectory(Path.Combine(stagingFolder, "reports"));

        var metadata = new JobMetadata
        {
            RunId = runId,
            CreatedAt = _clock.UtcNow,
            ProfileId = profileId,
            JobDefinitionId = plan.JobDefinitionId,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            FolderPairId = string.IsNullOrWhiteSpace(folderPairId) ? null : folderPairId.Trim(),
            Status = JobStatus.Created,
            RecoveryHours = AutomaticRecovery.ValidateHours(recovery?.Hours ?? AutomaticRecovery.DefaultHours),
            Waits = (recovery?.Waits ?? WaitLimits.Defaults).Validate(),
            RejectedBeforeDispatch = recovery?.RejectedBeforeDispatch == true,
            InterruptedAt = recovery?.InterruptedAt,
            OrchestratorExecutionInterrupted = recovery?.InterruptedAt is not null,
            Owner = _owner,
            PlannedActions = plan.Actions.Count,
            LastUpdatedAt = _clock.UtcNow,
            ExecutionDispatchProof = dispatchProof
        };

        // Keep a claimed run either unmaterialized or fully recoverable with its dispatch proof.
        await _planWriter.WriteNewAsync(plan, Path.Combine(stagingFolder, "plan.json"), cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(stagingFolder, "action-events.jsonl"), "", cancellationToken);
        if (_owner == JobOwner.Orchestrator)
            await new ProgressStorage(stagingFolder).WriteAsync(JobProgressCheckpoint.Initial(plan) with
            {
                HistoryKey = PerformanceHistoryKeyBuilder.TryBuild(plan, profileId, folderPairId, dispatchProof?.ExecutorKind),
                UseAdaptiveEta = dispatchProof?.ExecutorKind == JobExecutionDispatchProof.EndpointPreconditionedExecutorKind
            }, cancellationToken);
        // Publish the immutable read budget together with the job. A locked job.json
        // cannot itself tell the reader how long to retry, particularly after restart.
        if (metadata.Waits.JobRecordMinutes != WaitLimits.Defaults.JobRecordMinutes)
            await WriteJsonAtomicallyAsync(Path.Combine(stagingFolder, "record-wait.json"),
                new RecordWait(runId, metadata.Waits.JobRecordMinutes), cancellationToken);
        await WriteJobJsonAsync(stagingFolder, metadata, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Directory.Move(stagingFolder, jobFolder);

        return new JobHandle
        {
            RunId = runId,
            JobFolder = jobFolder,
            Metadata = metadata,
            Plan = plan,
            EventLog = CreateJournal(jobFolder, plan, metadata)
        };
    }

    public Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default) =>
        LoadJobAsync(runId, forHistory: false, cancellationToken);

    private async Task<JobHandle> LoadJobAsync(string runId, bool forHistory, CancellationToken cancellationToken)
    {
        var jobFolder = JobFolder(runId);
        if (!MaintenanceRecords.Exists(jobFolder, directory: true))
            throw new DirectoryNotFoundException($"Job folder not found: {jobFolder}");

        var metadata = await ReadJobJsonAsync(jobFolder, cancellationToken);
        var plan = await _planReader.ReadAsync(Path.Combine(jobFolder, "plan.json"), cancellationToken, _underAdmissionGate,
            TimeSpan.FromMinutes(metadata.Waits.JobRecordMinutes));
        return new JobHandle
        {
            RunId = runId,
            JobFolder = jobFolder,
            Metadata = metadata,
            Plan = plan,
            // A historical journal used as proof cannot omit a damaged final line.
            EventLog = forHistory
                ? new JsonlActionEventLog(Path.Combine(jobFolder, "action-events.jsonl"), requireExisting: true)
                : CreateJournal(jobFolder, plan, metadata)
        };
    }

    public async Task<JobProgressCheckpoint?> ReadProgressAsync(string runId, CancellationToken cancellationToken = default)
    {
        var folder = JobFolder(runId);
        var checkpoint = await new ProgressStorage(folder).ReadAsync(cancellationToken);
        return checkpoint is null ? null : checkpoint with { JobFolder = folder };
    }

    public async Task ObserveEndpointTimingAsync(
        string runId, EndpointWorkerTiming? copy, EndpointWorkerTiming? verify, CancellationToken cancellationToken)
    {
        var storage = new ProgressStorage(JobFolder(runId));
        try
        {
            var checkpoint = await storage.ReadAsync(cancellationToken);
            if (checkpoint is null)
                return;
            var updated = checkpoint.ObserveEndpointTiming(copy, verify, _clock.UtcNow);
            if (!ReferenceEquals(updated, checkpoint))
                await storage.WriteAsync(updated, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Timing is observational. A failed checkpoint write must not defer settlement.
        }
    }

    public Task<ActionEventPage> ReadEventPageAsync(
        string runId, long position, int limit, CancellationToken cancellationToken = default) =>
        new JsonlActionEventLog(Path.Combine(JobFolder(runId), "action-events.jsonl"))
            .ReadPageAsync(position, limit, cancellationToken);

    private static IActionEventLog CreateJournal(string jobFolder, SyncPlan plan, JobMetadata metadata)
    {
        var journal = new JsonlActionEventLog(Path.Combine(jobFolder, "action-events.jsonl"),
            requireExisting: metadata.PendingCompletion is not null);
        var executor = metadata.ExecutionDispatchProof?.ExecutorKind;
        return metadata.Owner == JobOwner.Orchestrator
            ? new ProgressTrackingActionEventLog(journal, plan, new ProgressStorage(jobFolder),
                executor == JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
                PerformanceHistoryKeyBuilder.TryBuild(plan, metadata.ProfileId, metadata.FolderPairId, executor))
            : journal;
    }

    // Stores the replaceable checkpoint used by status queries between full journal replays.
    private sealed class ProgressStorage(string folder) : IJobProgressCheckpointStore
    {
        private readonly string _path = Path.Combine(folder, "progress.json");

        public async Task<JobProgressCheckpoint?> ReadAsync(CancellationToken cancellationToken)
        {
            try
            {
                await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
                var checkpoint = await JsonSerializer.DeserializeAsync<JobProgressCheckpoint>(stream, Options, cancellationToken);
                return checkpoint is { Version: JobProgressCheckpoint.CurrentVersion, Position: >= 0,
                    Copy: not null, Verify: not null, DestinationRoots: not null, Counts.Length: var count } &&
                    count == Enum.GetValues<ActionState>().Length
                    ? checkpoint
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        public Task WriteAsync(JobProgressCheckpoint checkpoint, CancellationToken cancellationToken) =>
            WriteJsonAtomicallyAsync(_path, checkpoint, cancellationToken, telemetry: true);
    }

    public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
        EnumerateSummariesAsync(filter: null, ct: cancellationToken);

    public async Task<ReviewHistoryIndex> ReadReviewHistoryAsync(ReviewHistoryQuery query, CancellationToken cancellationToken)
    {
        var claims = new Dictionary<string, ReviewHistoryClaim?>();
        var jobs = await EnumerateSummariesAsync(null, ct: cancellationToken, claims: claims);
        var binding = query.Binding;
        var index = new ReviewHistoryIndex(query);
        foreach (var job in jobs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var claim = claims[job.JobFolder];
            if (claim?.RequiresCorroboration(binding) == true)
            {
                var evidence = await ReadHistoryGapAsync(job.JobFolder, claim, binding, cancellationToken);
                index.AddEvidence(evidence, job, cancellationToken);
                claims.Remove(job.JobFolder);
                continue;
            }

            try
            {
                // Leave all uncorroborated claims in the dictionary, including those
                // for which no complete summary could be read.
                if (job.LastUpdatedAt >= job.CreatedAt &&
                    await _planReader.MatchesHistoryAsync(Path.Combine(job.JobFolder, "plan.json"), job,
                        cancellationToken, _underAdmissionGate, () => ReadLimit(job.JobFolder)))
                {
                    index.AddSummary(job);
                    claims.Remove(job.JobFolder);
                }
            }
            catch (Exception ex) when (IsUnreadable(ex))
            {
                // A failed identity projection can never authorize use of this summary.
            }
        }
        foreach (var (directory, claim) in claims)
            index.AddEvidence(await ReadHistoryGapAsync(directory, claim, binding, cancellationToken), null, cancellationToken);
        return index;
    }

    private async Task<ReviewHistoryGap> ReadHistoryGapAsync(string directory, ReviewHistoryClaim? claim,
        TwoWayPairBinding binding, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var plan = await _planReader.ReadAsync(Path.Combine(directory, "plan.json"), ct, _underAdmissionGate,
                readLimit: () => ReadLimit(directory));
            if (!string.Equals(JobFolder(plan.RunIdCandidate), directory, StringComparison.OrdinalIgnoreCase))
                return new(null);
            var report = claim?.DispatchRevision is null ? await ReadScopeReportAsync(directory, ct) : null;
            if (claim is null && report is null && HasRecordedActivity(directory))
                return new(null);
            var needsMetadata = claim is { RejectedBeforeDispatch: true, HasDispatch: false } ||
                claim is { HasDispatch: true } && (plan.JobDefinitionId is null || plan.ReviewedFolderPairId is null ||
                    plan.LeftRoot != binding.LeftPath || plan.RightRoot != binding.RightPath);
            var metadata = needsMetadata ? await ReadJobJsonAsync(directory, ct) : null;
            return new(plan, claim, report, metadata,
                WindowsVolumeIdentityResolver.ComparableVolumePaths(metadata?.ExecutionDispatchProof, binding, EndpointSide.Left),
                WindowsVolumeIdentityResolver.ComparableVolumePaths(metadata?.ExecutionDispatchProof, binding, EndpointSide.Right));
        }
        catch (Exception ex) when (IsUnreadable(ex)) { return new(null); }
    }

    // An orphaned report is never exposed as a published outcome. The history
    // consumer may compare its rows with the plan solely to limit the scope of a gap.
    private static async Task<RunReport?> ReadScopeReportAsync(string directory, CancellationToken ct)
    {
        try
        {
            await using var stream = File.OpenRead(Path.Combine(directory, "reports", "report.json"));
            return await JsonSerializer.DeserializeAsync<RunReport>(stream, ReportOptions, ct);
        }
        catch (Exception ex) when (IsUnreadable(ex)) { return null; }
    }

    // A readable index entry does not guarantee that the full record or plan can be
    // decoded. Only the history port translates those failures into missing evidence.
    Task<JobMetadata> IReviewHistoryStore.ReadMetadataAsync(string runId, CancellationToken cancellationToken) =>
        ReadHistoryRecordAsync(() => ReadMetadataAsync(runId, cancellationToken));

    Task<JobHandle> IReviewHistoryStore.LoadJobAsync(string runId, CancellationToken cancellationToken) =>
        ReadHistoryRecordAsync(() => LoadJobAsync(runId, forHistory: true, cancellationToken));

    private static async Task<T> ReadHistoryRecordAsync<T>(Func<Task<T>> read)
    {
        try { return await read(); }
        catch (Exception ex) when (IsMalformed(ex))
        {
            throw new InvalidDataException("Review could not decode a historical record.", ex);
        }
    }

    private static bool IsUnreadable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException || IsMalformed(ex);

    private static bool IsMalformed(Exception ex) =>
        ex is NotSupportedException or JsonException or
            FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException;

    public Task<JobMetadata> ReadMetadataAsync(string runId, CancellationToken cancellationToken) =>
        ReadJobJsonAsync(JobFolder(runId), cancellationToken);

    public async Task CheckpointAsync(string runId, CancellationToken ct)
    {
        var folder = JobFolder(runId);
        var metadata = await ReadJobJsonAsync(folder, ct);
        if (metadata is { Owner: JobOwner.Orchestrator, Status: JobStatus.Running,
            PendingCompletion: null, OrchestratorExecutionInterrupted: false, InterruptedAt: null })
            await WriteJobJsonAsync(folder, metadata with { LastUpdatedAt = _clock.UtcNow }, ct);
    }

    public async Task RecordResumptionAsync(string runId, DateTimeOffset interruption, CancellationToken ct)
    {
        var folder = JobFolder(runId);
        var metadata = await ReadJobJsonAsync(folder, ct);
        if (metadata is not { Owner: JobOwner.Orchestrator, Status: JobStatus.Running, PendingCompletion: null } ||
            metadata.InterruptedAt != interruption)
            throw new InvalidDataException("A recovery checkpoint changed while resuming the job.");
        await WriteJobJsonAsync(folder, metadata with
        {
            OrchestratorExecutionInterrupted = false, InterruptedAt = null, LastUpdatedAt = _clock.UtcNow
        }, ct);
    }

    public async Task RecordOrchestratorInterruptionAsync(string runId, CancellationToken cancellationToken)
    {
        var folder = JobFolder(runId);
        var metadata = await ReadJobJsonAsync(folder, cancellationToken);
        if (metadata is { Owner: JobOwner.Orchestrator, Status: JobStatus.Created or JobStatus.Running, InterruptedAt: null })
            await WriteJobJsonAsync(folder, metadata with
            {
                OrchestratorExecutionInterrupted = true,
                InterruptedAt = metadata.Status == JobStatus.Created || metadata.OrchestratorExecutionInterrupted
                    ? metadata.CreatedAt : metadata.LastUpdatedAt ?? metadata.CreatedAt
            }, cancellationToken);
    }

    public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
        EnumerateSummariesAsync(filter: s => s.Owner == _owner && !JobStatuses.IsTerminal(s.Status), ct: cancellationToken);

    public Task<IReadOnlyList<JobSummary>> InspectReservationsAsync(DateTimeOffset observedAt, CancellationToken ct) =>
        EnumerateSummariesAsync(s => !JobStatuses.IsTerminal(s.Status) ||
            s.LastUpdatedAt is null || s.LastUpdatedAt >= observedAt, maintenance: true, ct);

    public Task<IReadOnlyList<JobSummary>> InspectActiveJobsAsync(CancellationToken cancellationToken) =>
        EnumerateSummariesAsync(s => !JobStatuses.IsTerminal(s.Status), maintenance: true, cancellationToken);

    public async Task<IAsyncDisposable?> TryAcquireRunWriterAsync(string runId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var jobFolder = JobFolder(runId);
        var path = Path.Combine(jobFolder, ".run-writer.lock");
        if (_owner == JobOwner.Diagnostic)
        {
            FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
                _root, SetupDataResetTargetKind.JobsRoot, "CLI diagnostic job root.", _clock.UtcNow);
            var writers = Path.Combine(_root, ".aegissync-diagnostic-writers");
            Directory.CreateDirectory(writers);
            path = Path.Combine(writers, runId + ".lock");
        }
        FileStream lease;
        try
        {
            lease = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        {
            return null;
        }

        try
        {
            // A new diagnostic acquires its lease before the job exists. Both owners
            // must preserve an existing journal once publication has started.
            if (MaintenanceRecords.Exists(jobFolder, directory: true))
            {
                var existing = await ReadJobJsonAsync(jobFolder, cancellationToken);
                if (existing.PendingCompletion is null && !JobStatuses.IsTerminal(existing.Status))
                    JsonlActionEventLog.DiscardIncompleteTail(Path.Combine(jobFolder, "action-events.jsonl"));
            }
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    // The same revision identifies a pending completion intent and its published terminal outcome.
    public async Task WriteCompletionAsync(
        JobHandle job,
        JobCompletion completion,
        JobActionFailureSummary? publishedOutcome,
        CancellationToken cancellationToken)
    {
        if (completion.Revision == Guid.Empty || !JobStatuses.IsTerminal(completion.Status))
            throw new ArgumentException("A completion revision requires a terminal outcome.", nameof(completion));

        var current = await ReadJobJsonAsync(job.JobFolder, cancellationToken);
        if (current.CompletionRevision == completion.Revision)
            return;
        // Compare against the exact current intent even on repeated retries. The
        // diagnostic points back to the first disputed decision throughout.
        var superseding = publishedOutcome is null && current.PendingCompletion is { } latest &&
            job.Metadata.PendingCompletion == latest && job.Metadata.DisputedCompletion == current.DisputedCompletion &&
            completion.SupersedesRevision == (current.DisputedCompletion ?? latest).Revision &&
            completion.Revision != latest.Revision && completion.Revision != completion.SupersedesRevision &&
            completion.Status == JobStatus.Unverified &&
            completion.BaselineGeneration is null && !string.IsNullOrWhiteSpace(completion.UnverifiedReason);
        if (JobStatuses.IsTerminal(current.Status) ||
            (current.PendingCompletion is { } pending && pending != completion && !superseding) ||
            (current.PendingCompletion is null && completion.SupersedesRevision is not null) ||
            (publishedOutcome is not null && current.PendingCompletion is null))
            throw new InvalidDataException($"Run '{job.RunId}' has a different completion revision.");

        var updated = publishedOutcome is null
            ? current with
            {
                PendingCompletion = completion,
                DisputedCompletion = current.DisputedCompletion ?? (superseding ? current.PendingCompletion : null)
            }
            : current with
            {
                Status = completion.Status,
                LastUpdatedAt = _clock.UtcNow,
                PendingCompletion = null,
                CompletionRevision = completion.Revision,
                SettlementEvidence = job.Plan.SyncMode.IsOneWay() || completion.BaselineGeneration is not null
                    ? completion.EvidenceRevision : null,
                CompletionSummary = completion.Summary,
                FailedActions = publishedOutcome.FailedActions,
                VerificationFailedActions = publishedOutcome.VerificationFailedActions
            };
        await WriteJobJsonAsync(job.JobFolder, updated, cancellationToken);
    }

    public async Task UpdateStatusAsync(
        JobHandle job,
        JobStatus status,
        CancellationToken cancellationToken = default)
    {
        var current = await ReadJobJsonAsync(job.JobFolder, cancellationToken);
        var updated = current with { Status = status, LastUpdatedAt = _clock.UtcNow };
        await WriteJobJsonAsync(job.JobFolder, updated, cancellationToken);
        // JobHandle.Metadata is init-only; callers that need the fresh value should reload.
        // We don't mutate the in-memory record on purpose — recovery and status callers
        // always read job.json directly.
    }

    public async Task UpdateStatusAsync(
        JobHandle job,
        JobStatus status,
        JobActionFailureSummary failureSummary,
        CancellationToken cancellationToken = default)
    {
        var current = await ReadJobJsonAsync(job.JobFolder, cancellationToken);
        var updated = current with
        {
            Status = status,
            LastUpdatedAt = _clock.UtcNow,
            FailedActions = Math.Max(0, failureSummary.FailedActions),
            VerificationFailedActions = Math.Max(0, failureSummary.VerificationFailedActions)
        };
        await WriteJobJsonAsync(job.JobFolder, updated, cancellationToken);
        // JobHandle.Metadata is init-only; callers that need the fresh value should reload.
    }

    public async Task UpdateExecutionDispatchProofAsync(
        JobHandle job,
        JobExecutionDispatchProof proof,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        proof.Validate();

        var current = await ReadJobJsonAsync(job.JobFolder, cancellationToken);
        var updated = current with
        {
            ExecutionDispatchProof = proof,
            LastUpdatedAt = _clock.UtcNow
        };
        await WriteJobJsonAsync(job.JobFolder, updated, cancellationToken);
    }

    public Task WriteCurrentStateAsync(
        JobHandle job,
        IReadOnlyList<ActionCurrentState> states,
        CancellationToken cancellationToken = default) =>
        WriteCurrentStateAsync(job, states, null, cancellationToken);

    public async Task WriteCurrentStateAsync(
        JobHandle job, IReadOnlyList<ActionCurrentState> states, Guid? revision, CancellationToken cancellationToken)
    {
        var dto = new
        {
            schemaVersion = "1",
            runId = job.RunId,
            completionRevision = revision,
            generatedAt = _clock.UtcNow,
            actions = states.Select(s => new
            {
                actionId = s.ActionId,
                state = s.State.ToString(),
                lastTransitionAt = s.LastTransitionAt,
                lastMessage = s.LastMessage
            })
        };

        await WriteJsonAtomicallyAsync(
            Path.Combine(job.JobFolder, "current-state.json"),
            dto,
            cancellationToken);
    }

    public Task WriteReportAsync(JobHandle job, string reportFileName, RunReport report,
        IRunReportWriter writer, CancellationToken cancellationToken) =>
        WriteAtomicallyAsync(Path.Combine(job.JobFolder, "reports", reportFileName), async tempPath =>
        {
            await using var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, useAsync: true);
            await writer.WriteAsync(report, stream, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            stream.Flush(flushToDisk: true);
        }, cancellationToken);

    public Task WriteReportAsync(
        JobHandle job,
        string reportFileName,
        string content,
        CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(job.JobFolder, "reports", reportFileName);
        return WriteAtomicallyAsync(
            path,
            async tempPath =>
            {
                await using var stream = new FileStream(
                    tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
                await using var writer = new StreamWriter(stream, Encoding.UTF8, leaveOpen: true);
                await writer.WriteAsync(content.AsMemory(), cancellationToken);
                await writer.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            },
            cancellationToken);
    }

    public async Task<Stream?> OpenPublishedMarkdownAsync(string runId, CancellationToken cancellationToken)
    {
        var directory = JobFolder(runId);
        var job = await ReadJobJsonAsync(directory, cancellationToken);
        if (job.Owner != _owner || !JobStatuses.IsTerminal(job.Status) || job.CompletionRevision is not { } revision)
            return null;

        var stream = MarkdownReportFile.TryOpen(Path.Combine(directory, "reports", "report.md"));
        if (stream is null)
            return null;

        var matchingHeader = false;
        try
        {
            // Validate only the bounded header, then hand the same open stream to the HTTP response.
            var prefix = new byte[1024];
            var bytes = await stream.ReadAtLeastAsync(prefix, prefix.Length, false, cancellationToken);
            var lines = Encoding.UTF8.GetString(prefix, 0, bytes).Split('\n', StringSplitOptions.TrimEntries);
            if (!lines.Contains(MarkdownReportWriter.RunLine(runId), StringComparer.Ordinal) ||
                !lines.Contains(MarkdownReportWriter.RevisionLine(revision), StringComparer.Ordinal) ||
                !lines.Contains(MarkdownReportWriter.StatusLine(job.Status), StringComparer.Ordinal))
                return null;

            stream.Position = 0;
            matchingHeader = true;
            return stream;
        }
        finally
        {
            if (!matchingHeader)
                await stream.DisposeAsync();
        }
    }

    public async Task<RunReport?> ReadPublishedReportAsync(JobHandle job, CancellationToken cancellationToken)
    {
        if (job.Metadata.Owner != _owner || !JobStatuses.IsTerminal(job.Metadata.Status) ||
            job.Metadata.CompletionRevision is not { } revision)
            return null;

        var folder = JobFolder(job.RunId);
        await using var stream = File.OpenRead(Path.Combine(folder, "reports", "report.json"));
        try
        {
            var report = await JsonSerializer.DeserializeAsync<RunReport>(stream, ReportOptions, cancellationToken);
            return report is not null && (job.Metadata.CompletionSummary is null || job.Metadata.CompletionSummary == report.Summary) &&
                report.RunId == job.RunId && report.CompletionRevision == revision &&
                report.TerminalStatus == job.Metadata.Status ? report : null;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The published run report is invalid.", ex);
        }
    }

    private string JobFolder(string runId)
    {
        EndpointJobLayout.EnsureSafeSegment(runId);
        return _owner == JobOwner.Orchestrator && GroupedRunId.TryParse(runId, out var groupId, out var slot)
            ? Path.Combine(_root, FileSystemJobGroupStore.DirectoryName, groupId, slot)
            : Path.Combine(_root, runId);
    }

    private IEnumerable<string> EnumerateJobFolders(CancellationToken ct)
    {
        foreach (var folder in Directory.EnumerateDirectories(_root))
        {
            ct.ThrowIfCancellationRequested();
            if (_owner != JobOwner.Orchestrator ||
                !Path.GetFileName(folder).Equals(FileSystemJobGroupStore.DirectoryName, StringComparison.OrdinalIgnoreCase))
            {
                yield return folder;
                continue;
            }

            // Only descend into the two known levels. Recovery must also see a published
            // child if the group's receipt subsequently becomes unreadable.
            if (!MaintenanceRecords.Exists(folder, directory: true))
                continue;
            foreach (var group in Directory.EnumerateDirectories(folder, "group-*"))
            {
                ct.ThrowIfCancellationRequested();
                if (!MaintenanceRecords.Exists(group, directory: true))
                    continue;
                foreach (var pair in Directory.EnumerateDirectories(group, "pair-*"))
                    if (MaintenanceRecords.Exists(pair, directory: true))
                        yield return pair;
            }
        }
    }

    private async Task<IReadOnlyList<JobSummary>> EnumerateSummariesAsync(
        Func<JobSummary, bool>? filter, bool maintenance = false, CancellationToken ct = default,
        Dictionary<string, ReviewHistoryClaim?>? claims = null)
    {
        var summaries = new List<JobSummary>();
        var strict = maintenance || claims is not null;
        if (!(strict ? MaintenanceRecords.Exists(_root, directory: true) : Directory.Exists(_root)))
            return summaries;

        foreach (var jobFolder in EnumerateJobFolders(ct))
        {
            var jobJsonPath = Path.Combine(jobFolder, "job.json");
            ct.ThrowIfCancellationRequested();
            if (strict && !MaintenanceRecords.Exists(jobFolder, directory: true))
                throw new InvalidDataException("Job directory disappeared during maintenance inspection.");
            try
            {
                if (!File.Exists(jobJsonPath) && !(strict && MaintenanceRecords.Exists(jobJsonPath)) &&
                    !HasJournal(jobFolder))
                    continue;

                using var doc = await FileContention.RetryAsync(jobJsonPath, () =>
                {
                    if (strict && !MaintenanceRecords.Exists(jobJsonPath))
                        throw new FileNotFoundException("Missing job metadata.", jobJsonPath);
                    return Task.FromResult(ReadJobJsonDocument(jobJsonPath, strict));
                }, ct, () => HasJournal(jobFolder), _underAdmissionGate, readLimit: () => ReadLimit(jobFolder));
                var root = doc.RootElement;
                if (claims is not null)
                    claims[jobFolder] = ReadHistoryClaim(root, jobFolder);
                ValidateJobSchema(root);
                var runId = root.GetProperty("runId").GetString()!;
                if ((strict && ReadOwner(root) != _owner) ||
                    !string.Equals(JobFolder(runId), jobFolder, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Job identity or owner does not match the maintenance root.");
                var summary = ReadSummary(root, runId, jobFolder);
                if (claims is not null && (claims[jobFolder] is not { JobDefinitionId: not null, FolderPairId: not null } ||
                    !HasConsistentDispatchTime(root, summary.CreatedAt)))
                    continue;
                if (filter is null || filter(summary))
                    summaries.Add(summary);
            }
            catch (Exception ex) when (claims is not null && IsUnreadable(ex))
            {
                claims.TryAdd(jobFolder, null);
            }
            catch (Exception ex) when (maintenance && ex is JsonException or FormatException or InvalidOperationException
                or KeyNotFoundException or ArgumentException)
            {
                throw new InvalidDataException("Unreadable job metadata during maintenance inspection.", ex);
            }
            catch (FileNotFoundException ex) when (maintenance || HasJournal(jobFolder))
            {
                throw new InvalidDataException("Job journal has no metadata.", ex);
            }
            catch (FileBusyException) { throw; }
            catch when (!strict && !ct.IsCancellationRequested)
            {
                // Skip unreadable job folders.
            }
        }
        return summaries;
    }

    private static JobSummary ReadSummary(JsonElement root, string runId, string jobFolder)
    {
        var createdAt = root.GetProperty("createdAt").GetDateTimeOffset();
        var status = ReadRequiredJobStatus(root);
        var lastUpdatedAt = root.TryGetProperty("lastUpdatedAt", out var lu) && lu.ValueKind != JsonValueKind.Null
            ? lu.GetDateTimeOffset()
            : (DateTimeOffset?)null;
        var displayName = root.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String
            ? dn.GetString()
            : null;
        var profileId = root.TryGetProperty("profileId", out var pid) && pid.ValueKind == JsonValueKind.String
            ? pid.GetString()
            : null;
        var failedActions = ReadOptionalNonNegativeInt(root, "failedActions");
        var verificationFailedActions = ReadOptionalNonNegativeInt(root, "verificationFailedActions");
        return new JobSummary(
            runId,
            createdAt,
            jobFolder,
            status,
            lastUpdatedAt,
            displayName,
            profileId,
            failedActions,
            verificationFailedActions,
            ReadOwner(root),
            root.TryGetProperty("jobDefinitionId", out var definitionId) ? definitionId.GetString() : null,
            root.TryGetProperty("folderPairId", out var pairId) && pairId.ValueKind == JsonValueKind.String
                ? pairId.GetString() : null);
    }

    private static ReviewHistoryClaim ReadHistoryClaim(JsonElement root, string folder)
    {
        static string? Field(JsonElement record, string name) =>
            record.ValueKind == JsonValueKind.Object && record.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString() : null;

        bool Present(string name) => root.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

        root.TryGetProperty("executionDispatchProof", out var proof);
        var dispatched = Present("executionDispatchProof");
        var published = Present("completionRevision") || Present("completionSummary") || Present("pendingCompletion") ||
            Present("disputedCompletion") || Present("settlementEvidence") || !dispatched && HasRecordedActivity(folder);
        return new(Field(root, "jobDefinitionId"), Field(root, "folderPairId"), Field(proof, "planRevision"),
            dispatched, published,
            root.TryGetProperty("rejectedBeforeDispatch", out var rejected) && rejected.ValueKind == JsonValueKind.True);
    }

    // A damaged index can lose every reference to an actual publication. Only
    // an empty journal with no output artifacts permits the unpublished shortcut.
    private static bool HasRecordedActivity(string folder)
    {
        try
        {
            var journal = Path.Combine(folder, "action-events.jsonl");
            return HasOutputArtifacts(folder) || !MaintenanceRecords.Exists(journal) || new FileInfo(journal).Length != 0;
        }
        catch (Exception ex) when (IsUnreadable(ex)) { return true; }
    }

    private static bool HasOutputArtifacts(string folder) =>
        MaintenanceRecords.Exists(Path.Combine(folder, "current-state.json")) ||
        MaintenanceRecords.Exists(Path.Combine(folder, "reports", "report.json")) ||
        MaintenanceRecords.Exists(Path.Combine(folder, "reports", "report.md"));

    // Admission prepares the dispatch proof before creating the durable job.
    private static bool HasConsistentDispatchTime(JsonElement root, DateTimeOffset creation) =>
        !root.TryGetProperty("executionDispatchProof", out var proof) || proof.ValueKind == JsonValueKind.Null ||
        proof.GetProperty("createdAt").GetDateTimeOffset() <= creation;

    private static async Task WriteJobJsonAsync(string jobFolder, JobMetadata metadata, CancellationToken ct)
    {
        var dto = new
        {
            schemaVersion = metadata.SchemaVersion,
            runId = metadata.RunId,
            createdAt = metadata.CreatedAt,
            profileId = metadata.ProfileId,
            jobDefinitionId = metadata.JobDefinitionId,
            displayName = metadata.DisplayName,
            folderPairId = metadata.FolderPairId,
            status = metadata.Status.ToString(),
            owner = metadata.Owner.ToString(),
            lastUpdatedAt = metadata.LastUpdatedAt,
            failedActions = metadata.FailedActions,
            verificationFailedActions = metadata.VerificationFailedActions,
            plannedActions = metadata.PlannedActions,
            orchestratorExecutionInterrupted = metadata.OrchestratorExecutionInterrupted,
            interruptedAt = metadata.InterruptedAt,
            recoveryHours = metadata.RecoveryHours,
            waits = metadata.Waits,
            rejectedBeforeDispatch = metadata.RejectedBeforeDispatch,
            pendingCompletion = metadata.PendingCompletion,
            disputedCompletion = metadata.DisputedCompletion,
            completionRevision = metadata.CompletionRevision,
            settlementEvidence = metadata.SettlementEvidence,
            completionSummary = metadata.CompletionSummary,
            executionDispatchProof = metadata.ExecutionDispatchProof is null
                ? null
                : new
                {
                    proofId = metadata.ExecutionDispatchProof.ProofId,
                    createdAt = metadata.ExecutionDispatchProof.CreatedAt,
                    destinationSpaceProofSatisfied = metadata.ExecutionDispatchProof.DestinationSpaceProofSatisfied,
                    planSafetyProofSatisfied = metadata.ExecutionDispatchProof.PlanSafetyProofSatisfied,
                    executorKind = metadata.ExecutionDispatchProof.ExecutorKind,
                    planRevision = metadata.ExecutionDispatchProof.PlanRevision,
                    safetyAssessmentRevision = metadata.ExecutionDispatchProof.SafetyAssessmentRevision,
                    sourceSide = metadata.ExecutionDispatchProof.SourceSide.ToString(),
                    endpointOperationIds = metadata.ExecutionDispatchProof.EndpointOperationIds,
                    endpointRoutes = metadata.ExecutionDispatchProof.EndpointRoutes,
                    pathReservation = metadata.ExecutionDispatchProof.PathReservation,
                    volumeReservations = metadata.ExecutionDispatchProof.VolumeReservations
                }
        };
        await WriteJsonAtomicallyAsync(Path.Combine(jobFolder, "job.json"), dto, ct,
            recordLimit: TimeSpan.FromMinutes(metadata.Waits.JobRecordMinutes));
    }

    private static Task WriteJsonAtomicallyAsync(string path, object dto, CancellationToken ct, bool telemetry = false, TimeSpan? recordLimit = null) =>
        WriteAtomicallyAsync(path, async tempPath =>
        {
            await using var stream = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true);
            await JsonSerializer.SerializeAsync(stream, dto, Options, ct);
            await stream.FlushAsync(ct);
            stream.Flush(flushToDisk: true);
        }, ct, telemetry, recordLimit);

    private static async Task WriteAtomicallyAsync(
        string path,
        Func<string, Task> writeTempFileAsync,
        CancellationToken ct,
        bool telemetry = false, TimeSpan? recordLimit = null)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException($"Path has no directory: {path}");
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await writeTempFileAsync(tempPath);
            ct.ThrowIfCancellationRequested();

            // Optional samples retry on the next flush or background repair. A locked
            // display cache must not hold the run writer while reports are waiting.
            if (telemetry)
                FileContention.Publish(tempPath, path);
            else
                await FileContention.PublishAsync(tempPath, path, ct, recordLimit);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static bool HasJournal(string folder) =>
        MaintenanceRecords.Exists(Path.Combine(folder, "action-events.jsonl")) ||
        MaintenanceRecords.Exists(Path.Combine(folder, "plan.json")) || HasOutputArtifacts(folder);

    private static JsonDocument ReadJobJsonDocument(string path, bool maintenance)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        return JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = !maintenance });
    }

    private static async Task<JsonDocument> ReadJobJsonDocumentAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true);
        return await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowDuplicateProperties = false }, ct);
    }

    private sealed record RecordWait(string RunId, int Minutes);

    private TimeSpan ReadLimit(string folder)
    {
        var path = Path.Combine(folder, "record-wait.json");
        try
        {
            using var stream = File.OpenRead(path);
            var saved = JsonSerializer.Deserialize<RecordWait>(stream, Options);
            if (saved is null || saved.Minutes < 0 ||
                !string.Equals(JobFolder(saved.RunId), folder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid job record wait policy.");
            return TimeSpan.FromMinutes(saved.Minutes);
        }
        catch (FileNotFoundException) { return FileBusyException.RecordLimit; }
        catch (IOException ex) when (FileContention.IsLock(ex)) { throw new FileBusyException(path, ex); }
        catch (Exception ex) when (ex is JsonException or ArgumentException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("Unreadable job record wait policy.", ex);
        }
    }

    private async Task<JsonDocument> ReadKnownJobDocumentAsync(string path, string folder, CancellationToken ct)
    {
        try
        {
            return await FileContention.RetryAsync(path, () => ReadJobJsonDocumentAsync(path, ct), ct,
                () => HasJournal(folder), _underAdmissionGate, readLimit: () => ReadLimit(folder));
        }
        catch (FileNotFoundException ex) when (HasJournal(folder))
        {
            throw new InvalidDataException("Job journal has no metadata.", ex);
        }
    }

    private async Task<JobMetadata> ReadJobJsonAsync(string jobFolder, CancellationToken ct)
    {
        var path = Path.Combine(jobFolder, "job.json");
        using var doc = await ReadKnownJobDocumentAsync(path, jobFolder, ct);
        var root = doc.RootElement;
        ValidateJobSchema(root);
        if (!string.Equals(JobFolder(root.GetProperty("runId").GetString()!), jobFolder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Job metadata does not belong to this run folder.");
        return new JobMetadata
        {
            SchemaVersion = root.GetProperty("schemaVersion").GetString()!,
            RunId = root.GetProperty("runId").GetString()!,
            CreatedAt = root.GetProperty("createdAt").GetDateTimeOffset(),
            ProfileId = root.TryGetProperty("profileId", out var pid) && pid.ValueKind == JsonValueKind.String
                ? pid.GetString() : null,
            JobDefinitionId = root.TryGetProperty("jobDefinitionId", out var definitionId) ? definitionId.GetString() : null,
            DisplayName = root.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String
                ? dn.GetString() : null,
            FolderPairId = root.TryGetProperty("folderPairId", out var fpid) && fpid.ValueKind == JsonValueKind.String
                ? fpid.GetString() : null,
            Status = ReadRequiredJobStatus(root),
            Owner = ReadOwner(root),
            LastUpdatedAt = root.TryGetProperty("lastUpdatedAt", out var lu) && lu.ValueKind != JsonValueKind.Null
                ? lu.GetDateTimeOffset() : null,
            FailedActions = ReadOptionalNonNegativeInt(root, "failedActions"),
            VerificationFailedActions = ReadOptionalNonNegativeInt(root, "verificationFailedActions"),
            PlannedActions = ReadOptionalNonNegativeInt(root, "plannedActions"),
            OrchestratorExecutionInterrupted = root.TryGetProperty("orchestratorExecutionInterrupted", out var interrupted) &&
                                               interrupted.ValueKind == JsonValueKind.True,
            InterruptedAt = root.TryGetProperty("interruptedAt", out var interruptedAt) && interruptedAt.ValueKind != JsonValueKind.Null
                ? interruptedAt.GetDateTimeOffset() : null,
            Waits = root.TryGetProperty("waits", out var waits)
                ? (waits.Deserialize<WaitLimits>(Options) ?? throw new InvalidDataException("Missing wait limits.")).Validate()
                : WaitLimits.Defaults,
            RecoveryHours = root.TryGetProperty("recoveryHours", out var recoveryHours)
                ? AutomaticRecovery.ValidateHours(recoveryHours.GetInt32()) : AutomaticRecovery.DefaultHours,
            RejectedBeforeDispatch = root.TryGetProperty("rejectedBeforeDispatch", out var rejected) && rejected.GetBoolean(),
            ExecutionDispatchProof = ReadExecutionDispatchProof(root),
            PendingCompletion = root.TryGetProperty("pendingCompletion", out var pending) && pending.ValueKind != JsonValueKind.Null
                ? pending.Deserialize<JobCompletion>(Options) : null,
            DisputedCompletion = root.TryGetProperty("disputedCompletion", out var disputed) && disputed.ValueKind != JsonValueKind.Null
                ? disputed.Deserialize<JobCompletion>(Options) : null,
            CompletionRevision = root.TryGetProperty("completionRevision", out var revision) && revision.ValueKind != JsonValueKind.Null
                ? revision.GetGuid() : null,
            CompletionSummary = root.TryGetProperty("completionSummary", out var summary) && summary.ValueKind != JsonValueKind.Null
                ? summary.Deserialize<RunReportSummary>(Options) : null,
            SettlementEvidence = root.TryGetProperty("settlementEvidence", out var evidence) ? evidence.GetString() : null
        };
    }

    private static JobOwner ReadOwner(JsonElement root) =>
        root.TryGetProperty("owner", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() switch
            {
                nameof(JobOwner.Orchestrator) => JobOwner.Orchestrator,
                nameof(JobOwner.Diagnostic) => JobOwner.Diagnostic,
                _ => JobOwner.Unspecified
            }
            : JobOwner.Unspecified;

    private static int ReadOptionalNonNegativeInt(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property) ||
            property.ValueKind == JsonValueKind.Null)
            return 0;

        if (property.ValueKind != JsonValueKind.Number ||
            !property.TryGetInt32(out var value))
            return 0;

        return Math.Max(0, value);
    }

    private static void ValidateJobSchema(JsonElement root)
    {
        if (!root.TryGetProperty("schemaVersion", out var schema) ||
            schema.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("Job metadata is missing required 'schemaVersion'.");
        }

        var schemaVersion = schema.GetString();
        if (!string.Equals(schemaVersion, SupportedJobSchemaVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Job metadata schemaVersion '{schemaVersion}' is not supported.");
        }
    }

    private static JobStatus ReadRequiredJobStatus(JsonElement root)
    {
        if (!root.TryGetProperty("status", out var status) ||
            status.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("Job metadata is missing required 'status'.");
        }

        return StrictEnumParser.Parse<JobStatus>(status.GetString(), "status");
    }

    private static JobExecutionDispatchProof? ReadExecutionDispatchProof(JsonElement root)
    {
        if (!root.TryGetProperty("executionDispatchProof", out var proofElement) ||
            proofElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        var proof = new JobExecutionDispatchProof
        {
            ProofId = proofElement.GetProperty("proofId").GetString()!,
            CreatedAt = proofElement.GetProperty("createdAt").GetDateTimeOffset(),
            DestinationSpaceProofSatisfied = proofElement.GetProperty("destinationSpaceProofSatisfied").GetBoolean(),
            PlanSafetyProofSatisfied = proofElement.GetProperty("planSafetyProofSatisfied").GetBoolean(),
            ExecutorKind = proofElement.TryGetProperty("executorKind", out var kind) && kind.ValueKind == JsonValueKind.String
                ? kind.GetString()
                : null,
            PlanRevision = proofElement.TryGetProperty("planRevision", out var revision) ? revision.GetString() : null,
            SafetyAssessmentRevision = proofElement.TryGetProperty("safetyAssessmentRevision", out var assessment)
                ? assessment.GetString() : null,
            SourceSide = proofElement.TryGetProperty("sourceSide", out var sourceSide)
                ? StrictEnumParser.Parse<EndpointSide>(sourceSide.GetString(), "sourceSide")
                : EndpointSide.Left,
            EndpointOperationIds = ReadEndpointOperationIds(proofElement),
            EndpointRoutes = proofElement.TryGetProperty("endpointRoutes", out var routes)
                ? routes.Deserialize<JobEndpointOperation[]>(Options) ?? throw new InvalidDataException("Invalid endpoint routes.") : [],
            PathReservation = proofElement.TryGetProperty("pathReservation", out var paths)
                ? paths.Deserialize<JobPathReservation>(Options)
                : null,
            VolumeReservations = proofElement.TryGetProperty("volumeReservations", out var volumes)
                ? volumes.Deserialize<JobVolumeReservation[]>(Options) ?? throw new InvalidDataException("Invalid volume reservations.")
                : []
        };

        return proof.Validate();
    }

    private static IReadOnlyList<string> ReadEndpointOperationIds(JsonElement proofElement)
    {
        if (!proofElement.TryGetProperty("endpointOperationIds", out var ids) || ids.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Dispatch operation identifiers are missing or invalid.");
        return ids.EnumerateArray().Select(id => id.GetString()
            ?? throw new InvalidDataException("A dispatch operation identifier is missing.")).ToArray();
    }
}
