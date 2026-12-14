namespace AegisSync.Application.Tests;

// Verifies endpoint manifest importer behavior against its callers' expectations.
public sealed class EndpointManifestImporterTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 6, 4, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ImportManifestAsync_WhenManifestRootDiffersFromEndpointManifestResult_FailsClosed()
    {
        var writer = new FakeManifestWriter();
        var importer = new EndpointManifestImporter(
            new FakeManifestReader(Document(rootPath: @"C:\wrong-root")),
            writer,
            new FakeFileSystem(),
            new WizardWorkspaceOptions(@"C:\Jobs", @"C:\Scratch", EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["aegis"] = @"C:\EndpointJobs" })),
            new FakeClock(Now));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            importer.ImportManifestAsync(Result(rootPath: @"C:\expected-root")));

        Assert.Contains("root", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(writer.WrittenHeader);
        Assert.Empty(writer.WrittenEntries);
        Assert.Null(writer.WrittenFooter);
    }

    [Fact]
    public async Task OrdinaryManifestRequiresApprovedStorageAndMatchingOperation()
    {
        var roots = EndpointJobRootMap.FromDictionary(new Dictionary<string, string> { ["firebird"] = @"C:\Spool" });
        var availability = new EndpointSpoolAvailability();
        var result = Result(@"C:\Left") with { OperationId = EndpointOperationId.Parse("other"),
            ManifestPath = EndpointJobLayout.CompletedEndpointWorkManifestPath(@"C:\Spool", "other") };
        var writer = new FakeManifestWriter();
        var importer = new EndpointManifestImporter(new FakeManifestReader(Document(result.RootPath)), writer,
            new FakeFileSystem(), new WizardWorkspaceOptions(@"C:\Jobs", @"C:\Scratch", roots), new FakeClock(Now), availability);
        await Assert.ThrowsAsync<IOException>(() => importer.ImportManifestAsync(result));
        availability.Set(@"C:\Spool", true);
        await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportManifestAsync(result));
        Assert.Null(writer.WrittenHeader);
    }

    private static EndpointManifestResult Result(string rootPath) => new(
        EndpointOperationId.Parse("op-prep-1"),
        EndpointIdentity.Parse("firebird"),
        EndpointSide.Left,
        FolderPairId: "pair-1",
        RootPath: rootPath,
        ManifestPath: "endpoint.manifest.jsonl",
        FileCount: 1,
        ErrorCount: 0,
        TotalBytes: 10,
        CompletedAt: Now);

    private static ManifestDocument Document(string rootPath) => new(
        new ManifestHeader
        {
            RunId = "op-prep-1",
            FolderPairId = "pair-1",
            RootPath = rootPath,
            ScannedAt = Now
        },
        [
            new ManifestFileEntry
            {
                RelativePath = RelativeFilePath.Parse("a.txt"),
                SizeBytes = 10,
                LastModifiedUtc = Now,
                Checksum = "abc",
                ChecksumAlgorithm = "SHA-256"
            }
        ],
        [],
        new ManifestFooter
        {
            TotalFiles = 1,
            TotalErrors = 0,
            CompletedAt = Now
        });
}
