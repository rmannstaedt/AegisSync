namespace AegisSync.Application;

// Projects per-action history and proof into the run report.
public sealed class ReportBuilder
{
    private readonly IClock _clock;

    public ReportBuilder(IClock clock) => _clock = clock;

    public async Task<RunReport> BuildAsync(JobHandle job, CancellationToken cancellationToken = default) =>
        (await BuildSnapshotAsync(job, cancellationToken)).Report;

    internal async Task<(IReadOnlyList<ActionCurrentState> States, RunReport Report)> BuildSnapshotAsync(
        JobHandle job, CancellationToken cancellationToken, PerformanceObservationBuilder.Accumulator? timing = null)
    {
        var rows = await ReadRowsAsync(job, cancellationToken, timing);
        return Project(job, rows, _clock.UtcNow, cancellationToken);
    }

    // Older one-way jobs did not retain the completion evidence. Recreate their
    // projection from the journal without publishing anything or sampling a new clock.
    internal static async Task<RunReport> ReplayPublishedAsync(JobHandle job, DateTimeOffset publishedAt, CancellationToken ct) =>
        Project(job, await ReadRowsAsync(job, ct, null), publishedAt, ct).Report;

    private static async Task<Dictionary<string, Row>> ReadRowsAsync(
        JobHandle job, CancellationToken cancellationToken, PerformanceObservationBuilder.Accumulator? timing)
    {
        var rows = EmptyRows(job, cancellationToken);

        // The current-state file and both reports must describe the same prefix of the journal.
        await foreach (var ev in job.EventLog.ReadAllAsync(cancellationToken))
        {
            timing?.Observe(ev);
            if (!CurrentStateReplay.IsReplayable(ev) || !rows.TryGetValue(ev.ActionId, out var row))
                continue;
            row.Observe(ev);
        }

        return rows;
    }

    internal (IReadOnlyList<ActionCurrentState> States, RunReport Report) WithoutJournal(JobHandle job, CancellationToken ct) =>
        Project(job, EmptyRows(job, ct), _clock.UtcNow, ct);

    private static Dictionary<string, Row> EmptyRows(JobHandle job, CancellationToken ct)
    {
        var rows = new Dictionary<string, Row>(job.Plan.Actions.Count, StringComparer.Ordinal);
        foreach (var action in job.Plan.Actions)
        {
            ct.ThrowIfCancellationRequested();
            rows.Add(action.ActionId, new Row());
        }
        return rows;
    }

    private static (IReadOnlyList<ActionCurrentState> States, RunReport Report) Project(
        JobHandle job, Dictionary<string, Row> rows, DateTimeOffset generatedAt, CancellationToken cancellationToken)
    {
        var states = new List<ActionCurrentState>(rows.Count);
        var entries = new List<ActionReportEntry>(rows.Count);
        foreach (var action in job.Plan.Actions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[action.ActionId];
            var current = new ActionCurrentState
            {
                ActionId = action.ActionId, State = row.State,
                LastMessage = row.Message, LastTransitionAt = row.Timestamp,
                TransferProof = row.State == ActionState.Finalized ? row.TransferProof : null
            };
            states.Add(current);
            entries.Add(new ActionReportEntry
            {
                ActionId = action.ActionId,
                Timestamp = row.Timestamp,
                RelativePath = action.RelativePath.Value,
                Type = action.Type,
                Reason = action.Reason,
                Approval = action.Approval,
                FinalState = current.State,
                SourceSide = action.TwoWayReview?.SourceSide,
                Message = current.LastMessage,
                ExpectedChecksum = action.Type == SyncActionType.Delete ? action.ExpectedDestinationChecksum :
                    action.ExpectedChecksum ?? row.Expected,
                ActualChecksum = row.Actual,
                TransferProof = current.TransferProof,
                VerifiedCopyRoots = current.State == ActionState.Finalized ? row.CopyRoots : null,
                FailedPayloadPath = row.FailedPath,
                MirrorHoldingPath = row.HoldingPath,
                MirrorRetainedParent = row.RetainedParent
            });
        }

        var summary = new RunReportSummary
        {
            Planned = job.Plan.Actions.Count,
            Finalized = entries.Count(e => e.FinalState == ActionState.Finalized),
            Skipped = entries.Count(e => e.FinalState == ActionState.Skipped),
            Failed = entries.Count(e => e.FinalState == ActionState.Failed),
            VerificationFailed = entries.Count(e => e.FinalState == ActionState.DestinationVerificationFailed)
        };

        return (states, new RunReport
        {
            RunId = job.Metadata.RunId,
            GeneratedAt = generatedAt,
            SyncMode = job.Plan.SyncMode,
            CompareMode = job.Plan.CompareMode,
            LeftRoot = job.Plan.LeftRoot,
            RightRoot = job.Plan.RightRoot,
            Summary = summary,
            Topology = new RunReportTopology
            {
                CoordinatorRole = job.Metadata.Owner == JobOwner.Diagnostic ? "CLI" : "Orchestrator",
                ExecutionModel = job.Metadata.Owner == JobOwner.Diagnostic ? "LocalDiagnostic" : "EndpointCoordinated",
                SourceEndpointIds = Endpoints(rows.Values.Select(row => row.Source)),
                DestinationEndpointIds = Endpoints(rows.Values.Select(row => row.Destination))
            },
            Actions = entries
        });
    }

    private static string[] Endpoints(IEnumerable<string?> names) => names.OfType<string>()
        .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    // Retain only fields that can reach the report, including proof from earlier transitions.
    private sealed class Row
    {
        public ActionState State { get; private set; } = ActionState.Approved;
        public DateTimeOffset? Timestamp { get; private set; }
        public string? Message { get; private set; }
        public string? Expected { get; private set; }
        public string? Actual { get; private set; }
        public string? FailedPath { get; private set; }
        public string? HoldingPath { get; private set; }
        public bool RetainedParent { get; private set; }
        public string? Source { get; private set; }
        public string? Destination { get; private set; }
        public VerifiedCopyRoots? CopyRoots { get; private set; }
        public TransferProof? TransferProof { get; private set; }

        public void Observe(ActionEvent ev)
        {
            State = ev.ToState;
            Timestamp = ev.Timestamp;
            Message = ev.Message;
            if (State == ActionState.Finalized)
            {
                CopyRoots = ev.Details is { } finalized ? VerifiedCopyRootDetails.Read(finalized) : null;
                TransferProof = EndpointCompletionEvidence.ReadFinalization(ev);
            }
            if (ev.Details is not { } details)
                return;
            foreach (var (key, value) in details)
            {
                switch (key)
                {
                    case "expectedHash": Expected = string.IsNullOrEmpty(value) ? null : value; break;
                    case "actualHash": Actual = string.IsNullOrEmpty(value) ? null : value; break;
                    case "failedPayloadPath": FailedPath = string.IsNullOrEmpty(value) ? null : value; break;
                    case "mirrorHoldingPath": HoldingPath = value; break;
                    case "mirrorRetainedParent": RetainedParent = true; break;
                    case "sourceEndpointId": Source = value; break;
                    case "destinationEndpointId": Destination = value; break;
                }
            }
        }
    }
}
