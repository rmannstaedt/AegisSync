namespace AegisSync.Application;

public interface IMarkdownReportWriter
{
    string Render(RunReport report);
}

public interface IJsonReportWriter
{
    string Render(RunReport report);
}

public interface IDeepVerificationMarkdownReportWriter
{
    string Render(DeepVerificationReport report);
}

public interface IDeepVerificationJsonReportWriter
{
    string Render(DeepVerificationReport report);
}
