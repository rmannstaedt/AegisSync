namespace AegisSync.Application.Tests;

// L1: an unhandled exception thrown after early state transitions must record an accurate
// FromState — not a hardcoded "Approved" — so the event log remains a faithful narrative.
public class ExecutorOuterCatchStateTests
{
    private static readonly DateTimeOffset Now = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // Makes file system calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingFileSystem : IFileSystem
    {
        private readonly FakeFileSystem _inner;
        private readonly Func<string, bool> _shouldThrow;
        public ThrowingFileSystem(FakeFileSystem inner, Func<string, bool> shouldThrowOnCopyTo)
        {
            _inner = inner;
            _shouldThrow = shouldThrowOnCopyTo;
        }
        public bool FileExists(string p) => _inner.FileExists(p);
        public bool DirectoryExists(string p) => _inner.DirectoryExists(p);
        public FileMetadataSnapshot? TryGetMetadata(string p) => _inner.TryGetMetadata(p);
        public Task<CopyOutcome> CopyWithHashAsync(
            string src,
            string dest,
            CancellationToken ct = default,
            IProgress<CopyProgress>? progress = null)
        {
            if (_shouldThrow(dest))
                throw new IOException("simulated mid-copy failure");
            return _inner.CopyWithHashAsync(src, dest, ct, progress);
        }
        public Task<CopyOutcome> CopyAsync(
            string src,
            string dest,
            CancellationToken ct = default,
            IProgress<CopyProgress>? progress = null)
        {
            if (_shouldThrow(dest))
                throw new IOException("simulated mid-copy failure");
            return _inner.CopyAsync(src, dest, ct, progress);
        }
        public void Move(string a, string b, bool o) => _inner.Move(a, b, o);
        public void SetLastModifiedUtc(string p, DateTimeOffset m) => _inner.SetLastModifiedUtc(p, m);
        public void Delete(string p) => _inner.Delete(p);
        public void EnsureDirectoryFor(string p) => _inner.EnsureDirectoryFor(p);
        public void EnsureDirectory(string p) => _inner.EnsureDirectory(p);
        public long? GetAvailableFreeSpace(string p) => _inner.GetAvailableFreeSpace(p);
        public IEnumerable<string> EnumerateFiles(string d, string s) => _inner.EnumerateFiles(d, s);
    }

    [Fact]
    public async Task LocalExecutor_OuterCatch_RecordsLastEmittedFromState()
    {
        var bytes = "hello"u8.ToArray();
        var inner = new FakeFileSystem();
        inner.AddDirectory(@"C:\Left");
        inner.AddDirectory(@"C:\Right");
        inner.AddFile(@"C:\Left\a.txt", bytes, Now);
        var fs = new ThrowingFileSystem(inner, dest => dest.EndsWith(".aegissync-part"));

        var log = new FakeActionEventLog();
        var plan = new SyncPlan
        {
            RunIdCandidate = "r",
            LeftRoot = @"C:\Left",
            RightRoot = @"C:\Right",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = Now,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.txt"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = bytes.Length,
                    ExpectedLastModifiedUtc = Now
                }
            ]
        };
        var job = new JobHandle
        {
            RunId = "r", JobFolder = @"C:\Jobs\r",
            Metadata = new JobMetadata { RunId = "r", CreatedAt = Now },
            Plan = plan, EventLog = log
        };

        await new LocalSyncExecutor(fs, new FakeHashCalculator(), new FakeClock(Now))
            .ExecuteAsync(job);

        // Expect a CopyingToStaging emission, followed by a Failed event whose FromState is
        // CopyingToStaging (last-emitted state), not Approved.
        var failedEvent = log.Events.Last(e => e.ToState == ActionState.Failed);
        Assert.Equal(ActionState.CopyingToStaging, failedEvent.FromState);
    }
}
