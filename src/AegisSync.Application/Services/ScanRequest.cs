namespace AegisSync.Application;

public sealed record ScanRequest(
    string RootPath,
    string OutputPath,
    string FolderPairId = "",
    string RunId = "");
