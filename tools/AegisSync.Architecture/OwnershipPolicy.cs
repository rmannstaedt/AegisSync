using static AegisSync.Architecture.LayerPolicy;

namespace AegisSync.Architecture;

// Direct dependencies that violate an explicit boundary regardless of workflow context.
internal static class OwnershipPolicy
{
    public static string? Violation(string project, string owner, string ns, string type, string? member, string? directOwner)
    {
        bool desktop = project == Desktop;
        bool ui = project == Presentation || desktop;
        bool comparison = project == Application && owner is "FastComparer" or "ChecksumComparer" or
            "ManifestComparison" or "TwoWayComparison" or "TwoWayPlanner" or "TwoWayReviewService" or
            "TwoWayInventory" or "OneWayPlanGenerator" or "OneWayReviewHistory";
        bool worker = project == Application && owner.StartsWith("Endpoint", StringComparison.Ordinal) &&
            directOwner != Application + ".EndpointCoordinatedStagedExecutor";

        // The queue verifies the revision of an existing staged plan. It cannot admit jobs.
        if (project == Infrastructure && directOwner == Infrastructure + ".FileSubmitQueue" &&
            ns == Application && type == "PlanExecutionAdmission" && member == "CheckRevision")
            return null;
        if (project == Presentation && directOwner == Presentation + ".RetainedRunObserver" &&
            ns == "System.Net.Http" && type == "HttpRequestException")
            return null;

        if (project is Domain or Application or Presentation &&
            (Under(ns, "System.Windows") || Under(ns, "Microsoft.Win32") ||
             Under(ns, "System.ServiceProcess") || Under(ns, "System.Net.Http") ||
             Under(ns, "System.IO.Pipes") || ns == "System.Diagnostics" && type == "Process" ||
             ns == "System.Runtime.InteropServices" && type is "DllImportAttribute" or "LibraryImportAttribute"))
            return "Platform and transport implementations belong in adapters";

        if (project == Domain && (Under(ns, "System.Text.Json") || Under(ns, "Newtonsoft.Json") ||
            Under(ns, "Microsoft.Extensions") || ns == "System" && type is "Environment" or "OperatingSystem" ||
            ns == "System.IO" && !type.EndsWith("Exception", StringComparison.Ordinal)))
            return "Domain must stay independent of host, storage and serialization";

        bool desktopStorage = desktop && DesktopAccess(directOwner, type, member);
        if ((project is Application or Presentation || desktop && !desktopStorage) &&
            ns == "System.IO" && type is "File" or "FileInfo" or "FileStream" or "Directory" or
                "DirectoryInfo" or "FileSystemInfo" or "FileSystemWatcher" or "DriveInfo" or "RandomAccess")
            return "Direct filesystem access belongs in an adapter";

        if (owner == "FastComparer" && (member is "Checksum" or "MatchContentProof" || type == "ChecksumComparer"))
            return "Fast comparison must ignore content proof";

        if ((ui || comparison) && (Under(ns, "System.Security.Cryptography") ||
            type is "IHashCalculator" or "StreamingSha256HashCalculator" or "IEndpointRunPreparationWorker" or
                "ScanService" or "DeepVerificationService" or "EndpointDeepVerificationService"))
            return "Comparison and UI consume evidence without reading payloads";

        if (ui && (type is "IFileSystem" or "IFileSystemReader" or "IMirrorFileSystem" or
            "IJobStore" or "IJobReader" or "IJobEventPageReader" or "IActiveJobInventory" or "IReservationSource" or "IReservationInventory" or
            "IJobRunStore" or "IJobExecutionStore" or "IJobSubmissionStore" or "IJobRecoveryStore" or "IJobProgressReader" or
            "IJobPublicationStore" or "IJobReportReader" or "IRunActivityCheckpoint" or "IEndpointItemEvidenceStore" or
            "IFinalizationIntentStore" or "IMirrorIntentStore" or "IEndpointLockJournal" or "IEndpointRunJournal" or
            "IEndpointWorkArtifactStore" or "IEndpointExecutionWorkClient" or
            "IStagedPlanExecutor" or "IEndpointPreconditionedStagedPlanExecutor" or "LocalSyncExecutor" or
            "EndpointWorkService" or "EndpointFinalization" or "EndpointMirrorWork" or
            "EndpointCoordinatedStagedExecutor" or "ResumableStagedExecutor" or "JobCompletionService" ||
            desktop && directOwner != Desktop + ".App" && Under(ns, Infrastructure)))
            return "The desktop controls runs through Application ports";

        if ((worker || project == Infrastructure || ui) && type is "FastComparer" or "ChecksumComparer" or
            "OneWayPlanGenerator" or "TwoWayPlanner" or "TwoWayReviewService" or "PlanExecutionAdmission" or
            "JobAdmissionService" or "OrchestratorPlanSubmissionService" or "OrchestratorJobRecoveryService")
            return "Sync decisions belong to Application planning and Orchestrator workflows";

        return null;
    }

    // Only the adapter operations used for settings, diagnostics and opening downloaded reports.
    private const string Services = Desktop + ".Services.";
    private static bool DesktopAccess(string? owner, string type, string? member) => owner switch
    {
        Services + "WpfFolderPicker" => type == "Directory" && member == "Exists",
        Services + "UiLayoutStore" => type == "File" && member is "Exists" or "ReadAllText" or "WriteAllText" ||
            type == "Directory" && member == "CreateDirectory",
        Services + "UiRuntimeLog+RuntimeLogFile" or Services + "WpfCrashLog" =>
            type == "Directory" && member == "CreateDirectory" ||
            type == "File" && member is "Exists" or "GetLastWriteTimeUtc" or "Delete" ||
            type == "FileStream" && member == "FileStream" ||
            owner == Services + "UiRuntimeLog+RuntimeLogFile" && (type == "Directory" && member == "EnumerateFiles" ||
                type == "FileInfo" && member is "FileInfo" or "Length"),
        Services + "WpfFileOpener" => type == "Directory" && member is "CreateTempSubdirectory" or "Exists" ||
            type == "DirectoryInfo" && member is "DirectoryInfo" or "Delete" ||
            type == "FileSystemInfo" && member == "FullName" ||
            type == "FileStream" && member == "FileStream" ||
            type == "File" && member is "Exists" or "Delete",
        _ => false
    };

    private static bool Under(string ns, string prefix) =>
        ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal);
}
