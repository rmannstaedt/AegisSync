namespace AegisSync.Infrastructure;

public sealed class JsonReportWriter : IJsonReportWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public string Render(RunReport report)
    {
        var dto = new
        {
            schemaVersion = report.SchemaVersion,
            runId = report.RunId,
            generatedAt = report.GeneratedAt,
            syncMode = report.SyncMode.ToString(),
            compareMode = report.CompareMode.ToString(),
            leftRoot = report.LeftRoot,
            rightRoot = report.RightRoot,
            summary = new
            {
                planned = report.Summary.Planned,
                finalized = report.Summary.Finalized,
                reported = report.Summary.Reported,
                skipped = report.Summary.Skipped,
                failed = report.Summary.Failed,
                verificationFailed = report.Summary.VerificationFailed,
                abandoned = report.Summary.Abandoned
            },
            actions = report.Actions.Select(a => new
            {
                actionId = a.ActionId,
                relativePath = a.RelativePath,
                type = a.Type.ToString(),
                reason = a.Reason.ToString(),
                approval = a.Approval.ToString(),
                finalState = a.FinalState.ToString(),
                message = a.Message,
                expectedChecksum = a.ExpectedChecksum,
                actualChecksum = a.ActualChecksum,
                failedPayloadPath = a.FailedPayloadPath,
                abandonReason = a.AbandonReason?.ToString()
            }).ToArray()
        };
        return JsonSerializer.Serialize(dto, Options);
    }
}
