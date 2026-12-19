namespace AegisSync.Application;

// Identifies the terminal projection shared by the current-state file, both reports and
// the two-way settlement. Volatile estimates and report rendering are not execution proof.
internal static class CompletionEvidence
{
    internal static string Snapshot(JobHandle job, RunReport report, CancellationToken ct) =>
        ArtifactRevision.Compute("aegissync/completion/snapshot/1", writer =>
        {
            writer.Write(job.RunId);
            writer.Write(job.Metadata.RunId);
            writer.Write((int)job.Metadata.Owner);
            writer.Write(job.Metadata.RejectedBeforeDispatch);
            Optional(writer, job.Metadata.ExecutionDispatchProof?.ProofId);
            Optional(writer, job.Metadata.ExecutionDispatchProof?.PlanRevision);
            Optional(writer, job.Metadata.JobDefinitionId);
            Optional(writer, job.Metadata.FolderPairId);
            Optional(writer, job.Plan.RunIdCandidate);
            writer.Write(PlanRevision.Compute(job.Plan));
            writer.Write(report.RunId);
            writer.Write(report.SchemaVersion);
            writer.Write(report.Summary.Planned);
            writer.Write(report.Summary.Finalized);
            writer.Write(report.Summary.Skipped);
            writer.Write(report.Summary.Failed);
            writer.Write(report.Summary.VerificationFailed);
            Optional(writer, report.Topology?.CoordinatorRole);
            Optional(writer, report.Topology?.ExecutionModel);
            WriteEndpoints(writer, report.Topology?.SourceEndpointIds ?? []);
            WriteEndpoints(writer, report.Topology?.DestinationEndpointIds ?? []);
            writer.Write(report.Actions.Count);
            foreach (var row in report.Actions)
            {
                ct.ThrowIfCancellationRequested();
                if (row is null)
                    throw new InvalidDataException("A terminal report row is missing.");
                writer.Write(row.ActionId);
                writer.Write((int)row.FinalState);
                writer.Write(row.Timestamp?.UtcTicks ?? -1);
                Optional(writer, row.Message);
                Optional(writer, row.ExpectedChecksum);
                Optional(writer, row.ActualChecksum);
                Optional(writer, row.FailedPayloadPath);
                Optional(writer, row.MirrorHoldingPath);
                writer.Write(row.MirrorRetainedParent);
                writer.Write(row.TransferProof is not null);
                if (row.TransferProof is { } proof)
                {
                    writer.Write(proof.ActionId);
                    writer.Write(proof.ReceiverOperation);
                    writer.Write(proof.Algorithm);
                    writer.Write(proof.SourceChecksum);
                    writer.Write(proof.SizeBytes);
                }
                writer.Write(row.VerifiedCopyRoots is not null);
                if (row.VerifiedCopyRoots is { } roots)
                {
                    WriteRoot(writer, roots.Left);
                    WriteRoot(writer, roots.Right);
                }
            }
        });

    internal static async Task<bool> MatchesOneWayAsync(JobHandle job, RunReport report, CancellationToken ct)
    {
        var metadata = job.Metadata;
        if (!report.SyncMode.IsOneWay() || report.BaselineGeneration is not null ||
            metadata.PendingCompletion is not null || metadata.DisputedCompletion is not null ||
            metadata.RejectedBeforeDispatch || metadata.CompletionRevision is not { } revision ||
            report.CompletionRevision != revision || report.TerminalStatus != metadata.Status ||
            report.RunId != job.RunId || !HistoricalWriteScope.RowsMatch(report, job.Plan, ct))
            return false;

        var snapshot = Snapshot(job, report, ct);
        if (metadata.SettlementEvidence is { } stored)
        {
            var intent = new JobCompletion(revision, metadata.Status, report.GeneratedAt,
                null, report.BaselineFailure, report.UnverifiedReason, Summary: report.Summary);
            return metadata.CompletionSummary == report.Summary && Bind(intent, snapshot) == stored;
        }

        // Only legacy publications can rely on journal replay. Never downgrade a
        // mismatched revision to a different source of evidence.
        var replay = await ReportBuilder.ReplayPublishedAsync(job, report.GeneratedAt, ct);
        return Snapshot(job, replay, ct) == snapshot;
    }

    // The publication time is part of the original decision, independently
    // of the mutable job interval. Rebuild that decision from the published report.
    internal static bool MatchesSettlement(TwoWaySnapshotMetadata head, JobHandle job, RunReport report, CancellationToken ct)
    {
        if (head.SettlementEvidence is null || head.SnapshotRevision is null ||
            head.CompletionRevision is not { } revision || report.CompletionRevision != revision ||
            report.TerminalStatus != JobStatus.Completed || report.Summary != head.CompletionSummary ||
            job.Metadata.CompletionRevision != revision || job.Metadata.CompletionSummary != head.CompletionSummary)
            return false;
        var intent = SettlementDecision(job, report, ct);
        return intent.SnapshotRevision == head.SnapshotRevision && intent.EvidenceRevision == head.SettlementEvidence;
    }

    // Reconstruct the expected decision for comparison with independent stored
    // evidence. This projection alone cannot establish successful completion.
    internal static JobCompletion SettlementDecision(JobHandle job, RunReport report, CancellationToken ct)
    {
        if (report.CompletionRevision is not { } revision || report.TerminalStatus != JobStatus.Completed ||
            report.BaselineGeneration is null || report.RunId != job.RunId || report.SyncMode != SyncMode.TwoWay ||
            report.Actions is null || report.Summary is null)
            throw new InvalidDataException("A settled two-way report is required.");
        var snapshot = Snapshot(job, report, ct);
        var intent = new JobCompletion(revision, JobStatus.Completed, report.GeneratedAt,
            report.BaselineGeneration, report.BaselineFailure, report.UnverifiedReason,
            SnapshotRevision: snapshot, Summary: report.Summary);
        return intent with { EvidenceRevision = Bind(intent, snapshot) };
    }

    internal static string Bind(JobCompletion intent, string snapshot) =>
        ArtifactRevision.Compute("aegissync/completion/intent/1", writer =>
        {
            writer.Write(snapshot);
            writer.Write(intent.Revision.ToByteArray());
            writer.Write((int)intent.Status);
            writer.Write(intent.RecordedAt.UtcTicks);
            Optional(writer, intent.BaselineGeneration);
            Optional(writer, intent.BaselineFailure);
            Optional(writer, intent.UnverifiedReason);
            Optional(writer, intent.SupersedesRevision?.ToString("N"));
        });

    private static void Optional(BinaryWriter writer, string? value)
    {
        writer.Write(value is not null);
        if (value is not null)
            writer.Write(value);
    }

    private static void WriteEndpoints(BinaryWriter writer, IReadOnlyList<string> endpoints)
    {
        writer.Write(endpoints.Count);
        foreach (var id in endpoints)
            writer.Write(id);
    }

    private static void WriteRoot(BinaryWriter writer, ObservedSyncRoot? root)
    {
        // A report may omit both observations. Once a pair is present,
        // neither endpoint's identity may be missing from the projection.
        if (root is null || string.IsNullOrWhiteSpace(root.PhysicalPath) || string.IsNullOrWhiteSpace(root.VolumeIdentity))
            throw new InvalidDataException("The terminal copy evidence has an incomplete root observation.");
        writer.Write(root.PhysicalPath);
        writer.Write(root.VolumeIdentity);
        writer.Write(root.Present);
        Optional(writer, root.DirectoryIdentity);
    }
}
