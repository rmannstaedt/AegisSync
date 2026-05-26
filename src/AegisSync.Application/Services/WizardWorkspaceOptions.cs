namespace AegisSync.Application;

public sealed record WizardWorkspaceOptions(
    string JobsRoot,
    string ScratchFolder,
    string EndpointJobsFolder)
{
    public string ResolveScratchFolder() =>
        string.IsNullOrWhiteSpace(ScratchFolder)
            ? Path.Combine(JobsRoot, "WizardScratch")
            : ScratchFolder;

    public string TasksRoot => Path.Combine(ResolveScratchFolder(), "Tasks");
}
