namespace AegisSync.Application;

// Renders a run report for human inspection.
public interface IMarkdownReportWriter
{
    string Render(RunReport report);
}

// Renders a run report for machine inspection and tooling.
public interface IJsonReportWriter
{
    string Render(RunReport report);
}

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
