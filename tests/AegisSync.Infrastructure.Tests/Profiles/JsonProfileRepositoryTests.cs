namespace AegisSync.Infrastructure.Tests;

public sealed class JsonProfileRepositoryTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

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
              "deletePolicy": "ReportOnly",
              "conflictPolicy": "LeaveUnresolved"
            }
          ],
          "endpoints": []
        }
        """.Replace("__COMPARE_MODE__", compareMode, StringComparison.Ordinal);
}
