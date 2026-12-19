namespace AegisSync.Application;

// Binds exact plan content and safety findings to operator approval and durable admission.
public static class PlanRevision
{
    // The run ID is assigned at admission. It is not part of the reviewed work.
    public static string Compute(SyncPlan plan) => ArtifactRevision.Compute("aegissync/plan/2", writer =>
    {
        writer.Write(plan.SchemaVersion);
        writer.Write(plan.LeftRoot);
        writer.Write(plan.RightRoot);
        writer.Write(plan.LeftEndpointId);
        writer.Write(plan.RightEndpointId);
        WriteOptional(writer, plan.EndpointPathRevision);
        WriteOptional(writer, plan.JobDefinitionId);
        writer.Write((int)plan.SyncMode);
        writer.Write((int)plan.CompareMode);
        writer.Write(plan.GeneratedAt.UtcTicks);
        writer.Write(plan.Actions.Count);

        foreach (var action in plan.Actions)
        {
            writer.Write(action.ActionId);
            writer.Write(action.RelativePath.Value);
            writer.Write((int)action.Type);
            writer.Write((int)action.Reason);
            writer.Write((int)action.Approval);
            WriteOptional(writer, action.ExpectedSizeBytes);
            WriteOptional(writer, action.ExpectedLastModifiedUtc?.UtcTicks);
            WriteOptional(writer, action.ExpectedChecksum);
            WriteOptional(writer, action.ExpectedChecksumAlgorithm);
            WriteOptional(writer, action.ExpectedDestinationSizeBytes);
            WriteOptional(writer, action.ExpectedDestinationLastModifiedUtc?.UtcTicks);
            WriteOptional(writer, action.ExpectedDestinationChecksum);
            WriteOptional(writer, action.ExpectedDestinationChecksumAlgorithm);
            WriteOptional(writer, action.Message);
            if (action.TwoWayReview is { } reviewed)
            {
                WriteOptional(writer, reviewed.SourceSide?.ToString());
                writer.Write(reviewed.NeedsResolution);
                writer.Write(reviewed.IsDirectory);
                WriteOptional(writer, reviewed.Choice?.ToString());
                writer.Write(reviewed.ObservationRevision);
            }
        }

        if (plan.TwoWayReview is { } review)
        {
            writer.Write(review.SnapshotId);
            WriteOptional(writer, review.ExpectedGeneration);
            writer.Write(review.IsInitialComparison);
            writer.Write(review.RootRevision);
            writer.Write(review.Resolutions.Count);
            foreach (var resolution in review.Resolutions)
            {
                writer.Write(resolution.Path);
                writer.Write(resolution.IsFolder);
                writer.Write((int)resolution.Choice);
            }
            var retained = review.Resolutions.Where(resolution => resolution.RetainedChoice is not null).ToArray();
            if (retained.Length != 0)
            {
                writer.Write("skipped-direction/1");
                writer.Write(retained.Length);
                foreach (var resolution in retained)
                {
                    writer.Write(resolution.Path);
                    writer.Write(resolution.IsFolder);
                    writer.Write((int)resolution.RetainedChoice!.Value);
                }
            }
        }
        if (plan.ReviewedFolderPairId is not null || plan.ReviewedDeletePolicy is not null)
        {
            writer.Write("saved-pair/1");
            WriteOptional(writer, plan.ReviewedFolderPairId);
            WriteOptional(writer, plan.ReviewedDeletePolicy?.ToString());
        }
        if (plan.MetadataOnlyRemovals)
            writer.Write("metadata-only-removals/1");
    });

    public static string ComputeSafetyAssessment(PlanSafetyAssessment assessment) =>
        ArtifactRevision.Compute("aegissync/plan-safety/1", writer =>
        {
            writer.Write(assessment.IsBlocked);
            writer.Write(assessment.Findings.Count);
            foreach (var finding in assessment.Findings.OrderBy(finding => finding.Code, StringComparer.Ordinal))
            {
                // The message can contain numbers formatted using the operator's culture.
                writer.Write(finding.Code);
                writer.Write(finding.Count);
                WriteOptional(writer, finding.Bytes);
            }
        });

    public static string ComputeGroupAdmission(IReadOnlyList<SubmitGroupPlanDto> plans) =>
        ArtifactRevision.Compute("aegissync/group-admission/1", writer =>
        {
            writer.Write(plans.Count);
            foreach (var plan in plans)
            {
                WriteOptional(writer, plan.PlanRevision);
                WriteOptional(writer, plan.FolderPairId);
                WriteOptional(writer, plan.DisplayName);
                WriteOptional(writer, plan.JobDefinitionName);
                WriteOptional(writer, plan.JobName);
                writer.Write(plan.SafetyOverrideApproved);
                WriteOptional(writer, plan.SafetyAssessmentRevision);
            }
        });

    public static string GroupChildRunId(string groupId, int index) =>
        ArtifactRevision.Compute("aegissync/group-child/1", writer =>
        {
            writer.Write(groupId);
            writer.Write(index);
        })[..32].ToLowerInvariant();

    private static void WriteOptional(BinaryWriter writer, string? value)
    {
        writer.Write(value is not null);
        if (value is not null)
            writer.Write(value);
    }

    private static void WriteOptional(BinaryWriter writer, long? value)
    {
        writer.Write(value.HasValue);
        if (value is { } number)
            writer.Write(number);
    }
}
