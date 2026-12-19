namespace AegisSync.Infrastructure.Tests;

// Checks profile round trips and rejection of invalid stored enum values.
public sealed class JsonProfileRepositoryTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task UnsupportedWritesPreserveLegacyProfileAndCurrentVersionRoundTrips()
    {
        var path = Path.Combine(_dir.Root, "legacy.profile.json");
        var repo = new JsonProfileRepository();
        var unknown = new SyncProfile { SchemaVersion = "5", Id = "unsupported" };
        await Assert.ThrowsAsync<NotSupportedException>(() => repo.WriteAsync(unknown, path));
        Assert.False(File.Exists(path));
        var original = ProfileJson("Fast").Replace("\"schemaVersion\": \"1\",", "", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, original);
        var loaded = await repo.ReadAsync(path);
        Assert.Equal("1", loaded.SchemaVersion);
        await Assert.ThrowsAsync<NotSupportedException>(() => repo.WriteAsync(unknown, path));
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        await repo.WriteAsync(loaded, path);
        Assert.Equal("1", (await repo.ReadAsync(path)).SchemaVersion);
        using var hold = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(path, (await Assert.ThrowsAsync<FileBusyException>(() => repo.ReadAsync(path))).FilePath);
    }

    [Fact]
    public async Task ReadAsync_InvalidEnumValue_ThrowsInsteadOfDefaulting()
    {
        var path = Path.Combine(_dir.Root, "bad.profile.json");
        await File.WriteAllTextAsync(path, ProfileJson(compareMode: "Checksumm"));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new JsonProfileRepository().ReadAsync(path));

        Assert.Contains("folderPairs[0].compareMode", ex.Message);
        Assert.Contains("Checksumm", ex.Message);
    }

    [Fact]
    public async Task ReadAsync_NumericEnumValue_ThrowsInsteadOfParsingUnderlyingValue()
    {
        var path = Path.Combine(_dir.Root, "bad-number.profile.json");
        await File.WriteAllTextAsync(path, ProfileJson(compareMode: "1"));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new JsonProfileRepository().ReadAsync(path));

        Assert.Contains("folderPairs[0].compareMode", ex.Message);
        Assert.Contains("'1'", ex.Message);
    }

    [Fact]
    public async Task ReadAsync_OneWayProfileDerivesReviewedRemovalsFromDirection()
    {
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(_dir.Root, "saved.profile.json");
        var original = ProfileJson(compareMode: "Fast");
        await File.WriteAllTextAsync(path, original, ct);

        var profile = await new JsonProfileRepository().ReadAsync(path, ct);
        Assert.Equal(DeletePolicy.Delete, Assert.Single(profile.FolderPairs).DeletePolicy);
        Assert.Equal(original, await File.ReadAllTextAsync(path, ct));
    }

    [Fact]
    public async Task WriteAsync_CancelledReplacementKeepsTheOriginalAndCleansUpTemporaryFile()
    {
        var path = Path.Combine(_dir.Root, "saved.profile.json");
        var original = ProfileJson(compareMode: "Fast");
        await File.WriteAllTextAsync(path, original);
        var repository = new JsonProfileRepository();
        var profile = await repository.ReadAsync(path);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => repository.WriteAsync(profile, path, cancellation.Token));

        Assert.Equal(original, await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.GetFiles(_dir.Root, "*.tmp"));
    }

    private static string ProfileJson(string compareMode) =>
        """
        {
          "schemaVersion": "1",
          "id": "profile-1",
          "name": "Profile 1",
          "folderPairs": [
            {
              "id": "pair-1",
              "displayName": "Pair 1",
              "isEnabled": true,
              "leftPath": "C:\\Source",
              "rightPath": "D:\\Dest",
              "leftEndpointId": null,
              "rightEndpointId": null,
              "syncMode": "OneWayLeftToRight",
              "compareMode": "__COMPARE_MODE__",
              "verificationMode": "ModifiedAndNewFilesOnly",
              "conflictPolicy": "LeaveUnresolved"
            }
          ],
          "endpoints": []
        }
        """.Replace("__COMPARE_MODE__", compareMode, StringComparison.Ordinal);
}
