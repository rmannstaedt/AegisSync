namespace AegisSync.Application;

// Supports bounded streaming to durable storage and text rendering for interactive callers.
public interface IRunReportWriter
{
    string Render(RunReport report);

    async Task WriteAsync(RunReport report, Stream output, CancellationToken ct)
    {
        await using var text = new StreamWriter(output, leaveOpen: true);
        await text.WriteAsync(Render(report).AsMemory(), ct);
        await text.FlushAsync(ct);
    }
}

// Renders a run report for human inspection.
public interface IMarkdownReportWriter : IRunReportWriter;

// Renders a run report for machine inspection and tooling.
public interface IJsonReportWriter : IRunReportWriter;

// Renders the verification coverage, differences and failures for human inspection.
public interface IDeepVerificationMarkdownReportWriter
{
    string Render(DeepVerificationReport report);
}

// Renders structured deep verification evidence for downstream tooling.
public interface IDeepVerificationJsonReportWriter
{
    string Render(DeepVerificationReport report);
}
