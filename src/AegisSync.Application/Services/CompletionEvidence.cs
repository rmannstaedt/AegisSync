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

    private static void WriteRoot(BinaryWriter writer, ObservedSyncRoot root)
    {
        writer.Write(root.PhysicalPath);
        writer.Write(root.VolumeIdentity);
        writer.Write(root.Present);
        Optional(writer, root.DirectoryIdentity);
    }
}
