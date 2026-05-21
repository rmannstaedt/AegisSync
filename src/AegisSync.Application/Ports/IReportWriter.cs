namespace AegisSync.Application;

public interface IMarkdownReportWriter
{
    string Render(RunReport report);
}

public interface IJsonReportWriter
{
    string Render(RunReport report);
}
