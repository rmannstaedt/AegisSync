namespace AegisSync.Infrastructure.Tests;

// The log stores access deadlines. Damage may block comparison but cannot waive a wait.
public sealed class ScanLockJournalTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly JsonEndpointWorkArtifactStore _store = new();
    private string Journal => Path.Combine(_dir.Root, "op.scan-locks.json");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task LegacyAndIncrementalDeadlinesSurviveRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var held = new EndpointFileLock("first", DateTimeOffset.UtcNow.AddMinutes(-11), "held");
        await _store.SaveLocksAsync(Journal, [held], ct);
        var log = _store.OpenScanLocks(Journal, "signed");
        Assert.Equal(held, Assert.Single(await log.ReadAsync(ct)));
        await log.AppendAsync(new("second", held.Since.AddMinutes(2), "second held"), ct);
        var resumed = _store.OpenScanLocks(Journal, "signed");
        Assert.Equal(2, (await resumed.ReadAsync(ct)).Length);
        await resumed.AppendAsync(new("second"), ct);
        var remaining = await _store.OpenScanLocks(Journal, "signed").ReadAsync(ct);
        Assert.Equal(held, Assert.Single(remaining));
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("missing log")]
    [InlineData("missing head")]
    [InlineData("truncated")]
    [InlineData("extra")]
    [InlineData("changed")]
    public async Task DamagedOrForeignJournalCannotHideAnExpiredWait(string fault)
    {
        var ct = TestContext.Current.CancellationToken;
        var log = _store.OpenScanLocks(Journal, "signed");
        Assert.Empty(await log.ReadAsync(ct));
        await log.AppendAsync(new("first", DateTimeOffset.UtcNow.AddDays(-1), "held"), ct);
        var path = Path.ChangeExtension(Journal, "jsonl");
        switch (fault)
        {
            case "missing log": File.Move(path, path + ".away"); break;
            case "missing head": File.Move(Journal, Journal + ".away"); break;
            case "truncated":
                using (var stream = File.OpenWrite(path))
                    stream.SetLength(stream.Length - 1);
                break;
            case "extra": await File.AppendAllTextAsync(path, "{}\n", ct); break;
            case "changed":
                var original = await File.ReadAllTextAsync(path, ct);
                await File.WriteAllTextAsync(path, original.Replace("first", "other"), ct);
                break;
        }
        var reopened = _store.OpenScanLocks(Journal, fault == "revision" ? "another" : "signed");
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.ReadAsync(ct));
    }

    [Fact]
    public async Task SerializedJournalCostIsLinearIncludingPublicationHeaders()
    {
        var ct = TestContext.Current.CancellationToken;
        var log = _store.OpenScanLocks(Journal, "signed");
        Assert.Empty(await log.ReadAsync(ct));
        var count = Environment.GetEnvironmentVariable("AEGISSYNC_WAIT_STRESS") == "1" ? 1_000 : 16;
        long cost = 0;
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < count; index++)
        {
            await log.AppendAsync(new($"entry-{index:D5}.bin", now, new string('x', 120)), ct);
            cost += new FileInfo(Journal).Length;
        }
        for (var index = 0; index < count; index++)
        {
            await log.AppendAsync(new($"entry-{index:D5}.bin"), ct);
            cost += new FileInfo(Journal).Length;
        }
        cost += new FileInfo(Path.ChangeExtension(Journal, "jsonl")).Length;
        TestContext.Current.TestOutputHelper?.WriteLine($"COST disk changes={2 * count} bytes={cost}");
        Assert.InRange(cost, 1, count * 1_250L);
        Assert.Empty(await _store.OpenScanLocks(Journal, "signed").ReadAsync(ct));
    }
}
