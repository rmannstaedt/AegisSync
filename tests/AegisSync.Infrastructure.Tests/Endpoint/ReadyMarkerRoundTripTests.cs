namespace AegisSync.Infrastructure.Tests;

public sealed class ReadyMarkerRoundTripTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly JsonReadyMarkerWriter _writer = new();
    private readonly JsonReadyMarkerReader _reader = new();

    public void Dispose() => _dir.Dispose();

    private static ReadyMarker Sample(string runId = "run-1", string actionId = "act-0001") => new()
    {
        RunId = runId,
        ActionId = actionId,
        Operation = ReadyMarkerOperation.CopyNew,
        RelativePath = RelativeFilePath.Parse("file.bin"),
        StagedPayloadPath = @"C:\.AegisSyncStaging\incoming\file.aegissync-part",
        FinalDestinationPath = @"C:\Dest\file.bin",
        ExpectedSizeBytes = 1024,
        ExpectedChecksum = "abc123",
        FinalizationMode = FinalizationMode.CreateNew,
        WrittenAt = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)
    };

    [Fact]
    public async Task Write_AtomicallyPublishesReadyJson_NoTempLeftBehind()
    {
        // SR-STAGE-006: write *.tmp first, then atomic rename to *.ready.json.
        var marker = Sample();
        var path = await _writer.WriteAsync(marker, _dir.Root);

        Assert.True(File.Exists(path), "Final marker should exist.");
        Assert.EndsWith(".ready.json", path);
        Assert.False(File.Exists(path + ".tmp"),
            "Temp file should have been atomically renamed and no longer exists.");
    }

    [Fact]
    public async Task Write_FilenameContainsRunIdAndActionId()
    {
        var marker = Sample("my-run", "my-action");
        var path = await _writer.WriteAsync(marker, _dir.Root);
        var name = Path.GetFileName(path);
        Assert.Contains("my-run", name);
        Assert.Contains("my-action", name);
        Assert.EndsWith(".ready.json", name);
    }

    [Fact]
    public async Task RoundTrip_AllFieldsPreserved()
    {
        var marker = Sample();
        var path = await _writer.WriteAsync(marker, _dir.Root);
        var read = await _reader.ReadAsync(path);

        Assert.Equal(marker.RunId, read.RunId);
        Assert.Equal(marker.ActionId, read.ActionId);
        Assert.Equal(marker.Operation, read.Operation);
        Assert.Equal(marker.RelativePath, read.RelativePath);
        Assert.Equal(marker.StagedPayloadPath, read.StagedPayloadPath);
        Assert.Equal(marker.FinalDestinationPath, read.FinalDestinationPath);
        Assert.Equal(marker.ExpectedSizeBytes, read.ExpectedSizeBytes);
        Assert.Equal(marker.ExpectedChecksum, read.ExpectedChecksum);
        Assert.Equal(marker.FinalizationMode, read.FinalizationMode);
    }

    [Fact]
    public async Task RoundTrip_SignedMarker_PreservesAndValidatesAuthorization()
    {
        var trust = new HmacReadyMarkerTrustService(
            masterId: "firebird",
            endpointId: "aegis",
            keyId: "k1",
            sharedSecret: "shared-test-secret");
        var marker = trust.Sign(Sample());

        var path = await _writer.WriteAsync(marker, _dir.Root);
        var read = await _reader.ReadAsync(path);

        Assert.NotNull(read.Authorization);
        Assert.Equal("firebird", read.Authorization!.MasterId);
        Assert.True(trust.Validate(read).IsAuthorized);
    }

    [Fact]
    public void HmacTrust_RejectsTamperedMarker()
    {
        var trust = new HmacReadyMarkerTrustService("firebird", "aegis", "k1", "shared-test-secret");
        var marker = trust.Sign(Sample()) with
        {
            FinalDestinationPath = @"C:\Other\file.bin"
        };

        var validation = trust.Validate(marker);

        Assert.False(validation.IsAuthorized);
        Assert.Contains("signature", validation.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Read_UnknownSchemaVersion_Throws()
    {
        var path = Path.Combine(_dir.Root, "bogus.ready.json");
        const string bogus = """
            {"schemaVersion":"99","runId":"r","actionId":"a","operation":"CopyNew",
             "relativePath":"f","stagedPayloadPath":"s","finalDestinationPath":"d",
             "expectedSizeBytes":0,"expectedChecksum":"","finalizationMode":"CreateNew"}
            """;
        await File.WriteAllTextAsync(path, bogus);
        await Assert.ThrowsAsync<NotSupportedException>(() => _reader.ReadAsync(path));
    }

    [Fact]
    public async Task Write_ContainsSchemaVersionField()
    {
        var marker = Sample();
        var path = await _writer.WriteAsync(marker, _dir.Root);
        var json = await File.ReadAllTextAsync(path);
        Assert.Contains("\"schemaVersion\"", json);
        Assert.Contains("\"1\"", json);
    }
}
