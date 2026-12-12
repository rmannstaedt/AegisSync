namespace AegisSync.Application;

// Carries configuration values that wizard workspace uses at runtime.
public sealed record WizardWorkspaceOptions(
    string JobsRoot,
    string ScratchFolder,
    EndpointJobRootMap EndpointJobRoots,
    string? ProfilesFolder = null,
    string? DeepVerificationRoot = null)
{
    public string ResolveScratchFolder() =>
        string.IsNullOrWhiteSpace(ScratchFolder)
            ? Path.Combine(JobsRoot, "WizardScratch")
            : ScratchFolder;

    public string TasksRoot => Path.Combine(ResolveScratchFolder(), "Tasks");

    public string ResolveDeepVerificationRoot() =>
        string.IsNullOrWhiteSpace(DeepVerificationRoot)
            ? Path.Combine(JobsRoot, "DeepVerification")
            : DeepVerificationRoot;
}
