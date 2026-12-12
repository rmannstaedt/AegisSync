namespace AegisSync.Infrastructure.Tests;

// Checks manifest publication and readback using actual JSONL files.
public sealed class JsonlManifestRoundTripTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly JsonlManifestWriter _writer = new();
    private readonly JsonlManifestReader _reader = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Writer_HeaderIsVisibleBeforeSessionDisposes()
    {
        var outPath = _dir.ManifestPath();
        var header = new ManifestHeader { RunId = "r", FolderPairId = "p", RootPath = @"C:\x" };

        await using var session = _writer.Open(outPath);

        await session.WriteHeaderAsync(header);

        Assert.True(new FileInfo(outPath).Length > 0);

        await using var stream = new FileStream(
            outPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        var line = await reader.ReadLineAsync();
        Assert.Contains("\"type\":\"header\"", line);
    }

    [Fact]
    public async Task RoundTrip_Header_PreservesAllFields()
    {
        var outPath = _dir.ManifestPath();
        var header = new ManifestHeader
        {
            RunId = "run-abc",
            FolderPairId = "pair-1",
            RootPath = @"C:\left",
            ScannedAt = new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero)
        };

        await using (var session = _writer.Open(outPath))
        {
            await session.WriteHeaderAsync(header);
            await session.WriteFooterAsync(new ManifestFooter());
        }

        var doc = await _reader.ReadAsync(outPath);
        Assert.Equal("1", doc.Header.SchemaVersion);
        Assert.Equal(header.RunId, doc.Header.RunId);
        Assert.Equal(header.FolderPairId, doc.Header.FolderPairId);
        Assert.Equal(header.RootPath, doc.Header.RootPath);
        Assert.Equal(header.ScannedAt, doc.Header.ScannedAt);
    }

    [Fact]
    public async Task RoundTrip_FileEntry_PreservesAllFields()
    {
        var outPath = _dir.ManifestPath();
        var header = new ManifestHeader { RunId = "r", FolderPairId = "p", RootPath = @"C:\x" };
        var entry = new ManifestFileEntry
        {
            RelativePath = RelativeFilePath.Parse("docs/readme.txt"),
            SizeBytes = 2048,
            LastModifiedUtc = new DateTimeOffset(2025, 1, 15, 8, 30, 0, TimeSpan.Zero),
            Checksum = "sha256:abc",
            ChecksumAlgorithm = "SHA-256",
            Status = FileStatus.Ok
        };

        await using (var session = _writer.Open(outPath))
        {
            await session.WriteHeaderAsync(header);
            await session.WriteFileEntryAsync(entry);
            await session.WriteFooterAsync(new ManifestFooter { TotalFiles = 1 });
        }

        var doc = await _reader.ReadAsync(outPath);
        var read = Assert.Single(doc.Entries);
        Assert.Equal(entry.RelativePath, read.RelativePath);
        Assert.Equal(entry.SizeBytes, read.SizeBytes);
        Assert.Equal(entry.LastModifiedUtc, read.LastModifiedUtc);
        Assert.Equal(entry.Checksum, read.Checksum);
        Assert.Equal(entry.ChecksumAlgorithm, read.ChecksumAlgorithm);
        Assert.Equal(FileStatus.Ok, read.Status);
    }

    [Fact]
    public async Task RoundTrip_FileEntry_NullChecksumFields_RoundTrip()
    {
        var outPath = _dir.ManifestPath();
        var header = new ManifestHeader { RunId = "r", FolderPairId = "p", RootPath = @"C:\x" };
        var entry = new ManifestFileEntry
        {
            RelativePath = RelativeFilePath.Parse("file.txt"),
            SizeBytes = 0,
            LastModifiedUtc = DateTimeOffset.UtcNow
        };

        await using (var session = _writer.Open(outPath))
        {
            await session.WriteHeaderAsync(header);
            await session.WriteFileEntryAsync(entry);
            await session.WriteFooterAsync(new ManifestFooter { TotalFiles = 1 });
        }

        var doc = await _reader.ReadAsync(outPath);
        var read = Assert.Single(doc.Entries);
        Assert.Null(read.Checksum);
        Assert.Null(read.ChecksumAlgorithm);
    }

    [Fact]
    public async Task RoundTrip_ErrorEntry_PreservesAllFields()
    {
        var outPath = _dir.ManifestPath();
        var header = new ManifestHeader { RunId = "r", FolderPairId = "p", RootPath = @"C:\x" };
        var error = new ManifestErrorEntry
        {
            RelativePath = RelativeFilePath.Parse("locked/file.db"),
            Error = "Access denied."
        };

        await using (var session = _writer.Open(outPath))
        {
            await session.WriteHeaderAsync(header);
            await session.WriteErrorEntryAsync(error);
            await session.WriteFooterAsync(new ManifestFooter { TotalErrors = 1 });
        }

        var doc = await _reader.ReadAsync(outPath);
        Assert.Empty(doc.Entries);
        var read = Assert.Single(doc.Errors);
        Assert.Equal(error.RelativePath, read.RelativePath);
        Assert.Equal(error.Error, read.Error);
    }

    [Fact]
    public async Task RoundTrip_Footer_PreservesAllFields()
    {
        var outPath = _dir.ManifestPath();
        var header = new ManifestHeader { RunId = "r", FolderPairId = "p", RootPath = @"C:\x" };
        var footer = new ManifestFooter
        {
            TotalFiles = 0,
            TotalErrors = 0,
            CompletedAt = new DateTimeOffset(2025, 6, 1, 13, 0, 0, TimeSpan.Zero)
        };

        await using (var session = _writer.Open(outPath))
        {
            await session.WriteHeaderAsync(header);
            await session.WriteFooterAsync(footer);
        }

        var doc = await _reader.ReadAsync(outPath);
        Assert.Equal(0, doc.Footer.TotalFiles);
        Assert.Equal(0, doc.Footer.TotalErrors);
        Assert.Equal(footer.CompletedAt, doc.Footer.CompletedAt);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Reader_RejectsMissingFooterOrInconsistentCounts(bool writeFooter, int totalFiles)
    {
        var path = _dir.ManifestPath();
        await using (var session = _writer.Open(path))
        {
            await session.WriteHeaderAsync(new ManifestHeader { RunId = "r", FolderPairId = "p", RootPath = @"C:\source" });
            if (writeFooter)
                await session.WriteFooterAsync(new ManifestFooter { TotalFiles = totalFiles });
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => _reader.ReadAsync(path));
    }

    [Fact]
    public async Task RoundTrip_MissingHeader_Throws()
    {
        var outPath = _dir.ManifestPath();
        await File.WriteAllTextAsync(outPath,
            """{"type":"footer","totalFiles":0,"totalErrors":0,"completedAt":"2025-01-01T00:00:00+00:00"}""" + "\n");

        await Assert.ThrowsAsync<InvalidDataException>(() => _reader.ReadAsync(outPath));
    }

    [Fact]
    public async Task Reader_NumericFileStatus_Throws()
    {
        var outPath = _dir.ManifestPath();
        await File.WriteAllTextAsync(
            outPath,
            """
            {"type":"header","schemaVersion":"1","runId":"r","folderPairId":"p","rootPath":"C:\\x","scannedAt":"2025-01-01T00:00:00+00:00"}
            {"type":"file","relativePath":"a.txt","sizeBytes":1,"lastModifiedUtc":"2025-01-01T00:00:00+00:00","status":"999"}
            {"type":"footer","totalFiles":1,"totalErrors":0,"completedAt":"2025-01-01T00:00:00+00:00"}
            """ + "\n");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => _reader.ReadAsync(outPath));
        Assert.Contains("status", ex.Message);
    }

    [Fact]
    public async Task RoundTrip_MultipleEntriesMaintainOrder()
    {
        var outPath = _dir.ManifestPath();
        var header = new ManifestHeader { RunId = "r", FolderPairId = "p", RootPath = @"C:\x" };
        var e1 = new ManifestFileEntry { RelativePath = RelativeFilePath.Parse("a.txt"), SizeBytes = 1, LastModifiedUtc = DateTimeOffset.UtcNow };
        var e2 = new ManifestFileEntry { RelativePath = RelativeFilePath.Parse("b.txt"), SizeBytes = 2, LastModifiedUtc = DateTimeOffset.UtcNow };
        var e3 = new ManifestFileEntry { RelativePath = RelativeFilePath.Parse("c.txt"), SizeBytes = 3, LastModifiedUtc = DateTimeOffset.UtcNow };

        await using (var session = _writer.Open(outPath))
        {
            await session.WriteHeaderAsync(header);
            await session.WriteFileEntryAsync(e1);
            await session.WriteFileEntryAsync(e2);
            await session.WriteFileEntryAsync(e3);
            await session.WriteFooterAsync(new ManifestFooter { TotalFiles = 3 });
        }

        var doc = await _reader.ReadAsync(outPath);
        Assert.Equal(3, doc.Entries.Count);
        Assert.Equal("a.txt", doc.Entries[0].RelativePath.Value);
        Assert.Equal("b.txt", doc.Entries[1].RelativePath.Value);
        Assert.Equal("c.txt", doc.Entries[2].RelativePath.Value);
    }
}
