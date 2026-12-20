namespace AegisSync.Architecture;

// Shared by the compiler and solution inventory tests. Unknown production projects require a decision.
public static class LayerPolicy
{
    public const string Domain = "AegisSync.Domain";
    public const string Application = "AegisSync.Application";
    public const string Presentation = "AegisSync.Presentation";
    public const string Infrastructure = "AegisSync.Infrastructure";
    public const string Desktop = "AegisSync.Presentation.Wpf";

    public static bool Known(string project) => project is Domain or Application or Infrastructure or
        Presentation or Desktop or "AegisSync.Cli" or "AegisSync.Service" or
        "AegisSync.Service.Endpoint" or "AegisSync.Service.Endpoint.Aegis";

    public static bool Allows(string project, string dependency) => project switch
    {
        Domain => false,
        Application => dependency == Domain,
        Infrastructure or Presentation => dependency is Domain or Application,
        Desktop => dependency is Domain or Application or Presentation or Infrastructure,
        _ => Known(project) && dependency is Domain or Application or Infrastructure
    };
}
