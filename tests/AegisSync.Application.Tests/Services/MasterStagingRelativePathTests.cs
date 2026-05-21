namespace AegisSync.Application.Tests;

public class MasterStagingRelativePathTests
{
    private const string DestRoot = @"C:\Dest";
    private const string EndpointJobs = @"C:\Dest\AegisSyncJobs";
    private static readonly DateTimeOffset Now = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static (MasterStagingService Service, FakeFileSystem Fs, FakeReadyMarkerReader Reader)
        Build(Action<FakeFileSystem>? seed = null)
    {
        var fs = new FakeFileSystem();
        seed?.Invoke(fs);
        var reader = new FakeReadyMarkerReader();
        var writer = new FakeReadyMarkerWriter(fs, reader);
        return (new MasterStagingService(fs, writer, new FakeClock(Now)), fs, reader);
    }

    [Fact]
    public async Task StageFileAsync_WithExplicitRelativePath_PreservesSubpath()
    {
        var bytes = "hello"u8.ToArray();
        var (service, fs, _) = Build(seed => seed.AddFile(@"C:\Left\sub\file.bin", bytes, Now));

        var outcome = await service.StageFileAsync(
            sourcePath: @"C:\Left\sub\file.bin",
            finalDestinationPath: @"C:\Dest\sub\file.bin",
            endpointJobsFolder: EndpointJobs,
            relativePath: RelativeFilePath.Parse("sub/file.bin"),
            runId: "run-x",
            actionId: "act-0001");

        Assert.Equal("sub/file.bin", outcome.Marker.RelativePath.Value);
    }

    [Fact]
    public async Task StageFileAsync_WithoutRelativePath_FallsBackToFilename()
    {
        // Backward-compatible behavior for the Phase 4 single-file CLI path.
        var bytes = "hello"u8.ToArray();
        var (service, fs, _) = Build(seed => seed.AddFile(@"C:\Left\file.bin", bytes, Now));

        var outcome = await service.StageFileAsync(
            sourcePath: @"C:\Left\file.bin",
            finalDestinationPath: @"C:\Dest\sub\file.bin",
            endpointJobsFolder: EndpointJobs,
            relativePath: null,
            runId: "run-x",
            actionId: "act-0001");

        Assert.Equal("file.bin", outcome.Marker.RelativePath.Value);
    }
}
