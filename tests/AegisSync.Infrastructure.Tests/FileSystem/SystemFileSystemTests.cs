using System.Security.Cryptography;
using System.Text;

namespace AegisSync.Infrastructure.Tests;

// Verifies system file system behavior against its callers' expectations.
public sealed class SystemFileSystemTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly SystemFileSystem _fs = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task StorageLocation_AliasUsesTheSameCapacityAndReservationIdentity()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var original = Directory.CreateDirectory(Path.Combine(_dir.Root, "volume-data"));
        var alias = Path.Combine(_dir.Root, "volume-alias");
        await CreateJunctionAsync(alias, original.FullName);
        try
        {
            var direct = _fs.ResolveStorageLocation(original.FullName);
            var indirect = _fs.ResolveStorageLocation(alias);

            Assert.Equal(direct.VolumeKey, indirect.VolumeKey, ignoreCase: true);
            Assert.Equal(direct.CanonicalPath, indirect.CanonicalPath, ignoreCase: true);
            Assert.True(_fs.GetAvailableFreeSpace(original.FullName) > 0);
            Assert.True(_fs.GetAvailableFreeSpace(Path.Combine(alias, "yet-to-be-created")) > 0);
        }
        finally
        {
            Directory.Delete(alias);
        }
    }

    [Fact]
    public async Task RestrictedIdentityAndTransferRecordsExposeTheActualLockedPath()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var path = _dir.CreateFile("held.txt", "locked");
        var policy = new WindowsEndpointPathPolicy([_dir.Root]);
        var store = new JsonEndpointWorkArtifactStore();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(path, Assert.Throws<FileBusyException>(() => _fs.TryGetFileIdentity(path)).FilePath);
            // Windows may allow read-attributes-only handles even under FileShare.None.
            Assert.Equal(path, Assert.Throws<FileBusyException>(() => policy.OpenPayload(path, false, 4096)).FilePath);
            var held = await Assert.ThrowsAsync<FileBusyException>(() => store.TryReadFinalizationIntentAsync(path, stop.Token));
            Assert.True(held.TransferRecord);
            Assert.Equal(path, held.FilePath);
            Assert.True((await Assert.ThrowsAsync<FileBusyException>(() =>
                store.TryReadSourceProofAsync(path, stop.Token))).TransferRecord);
            var source = _dir.CreateFile("source.txt", "source");
            Assert.Equal(path, (await Assert.ThrowsAsync<FileBusyException>(() =>
                _fs.CopyWithHashAsync(source, path, stop.Token))).FilePath);
        }
        Assert.True(policy.IsAllowed(path));
        Assert.False(policy.IsAllowed(Path.Combine(_dir.Root, "..", "unapproved")));
        Assert.Equal("locked", await File.ReadAllTextAsync(path, stop.Token));
    }

    [Fact]
    public void Exists_TrueForRealFile()
    {
        var path = _dir.CreateFile("a.txt", "hello");
        Assert.True(_fs.FileExists(path));
        Assert.False(_fs.FileExists(path + ".ghost"));
    }

    [Fact]
    public void TryGetMetadata_ReturnsSizeAndMtime()
    {
        var path = _dir.CreateFile("a.txt", "hello");
        var meta = _fs.TryGetMetadata(path);
        Assert.NotNull(meta);
        Assert.Equal(5, meta!.SizeBytes);
    }

    [Fact]
    public async Task CopyWithHashAsync_StableSource_ReturnsExpectedHash()
    {
        var bytes = Encoding.UTF8.GetBytes("hello-world");
        var src = _dir.CreateFile("src.bin", bytes);
        var dest = Path.Combine(_dir.Root, "dest.bin");

        var outcome = await _fs.CopyWithHashAsync(src, dest);

        Assert.Equal(FileStatus.Ok, outcome.Status);
        Assert.Equal(bytes.Length, outcome.SizeBytes);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            outcome.Hash);
        Assert.True(File.Exists(dest));
        Assert.Equal(bytes, File.ReadAllBytes(dest));
    }

    [Fact]
    public async Task CopyWithHashAsync_ReportsCumulativeProgress()
    {
        var bytes = new byte[(1024 * 1024) + 17];
        Random.Shared.NextBytes(bytes);
        var src = _dir.CreateFile("src-progress.bin", bytes);
        var dest = Path.Combine(_dir.Root, "dest-progress.bin");
        var samples = new List<CopyProgress>();

        await _fs.CopyWithHashAsync(src, dest, progress: new Progress<CopyProgress>(samples.Add));

        Assert.NotEmpty(samples);
        Assert.Equal(bytes.Length, samples[^1].BytesCopied);
        Assert.Equal(bytes.Length, samples[^1].TotalBytes);
        Assert.True(samples.Select(s => s.BytesCopied).SequenceEqual(samples.Select(s => s.BytesCopied).Order()));
    }

    [Fact]
    public void VerifiedRename_UsesTheSameFileIdentityAndProtectsReplacementTimestamp()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var src = _dir.CreateFile("staged.txt", "a");
        var dest = _dir.CreateFile("destination.txt", "b");
        var identity = Assert.IsType<FileObjectIdentity>(_fs.TryGetFileIdentity(src));
        _fs.MoveOnSameVolume(src, dest, overwrite: true, expectedIdentity: identity);
        Assert.Equal(identity, _fs.TryGetFileIdentity(dest));
        Assert.False(File.Exists(src));
        var time = DateTimeOffset.UtcNow.AddDays(-1);
        Assert.True(_fs.TrySetLastModifiedUtc(dest, identity, time));
        Assert.Equal(time, _fs.TryGetMetadata(dest)!.LastModifiedUtc);

        var replacement = _dir.CreateFile("replacement.txt", "c");
        _fs.MoveOnSameVolume(replacement, dest, overwrite: true);
        Assert.False(_fs.TrySetLastModifiedUtc(dest, identity, time));
        Assert.Equal("c", File.ReadAllText(dest));
    }

    [Fact]
    public void VerifiedReplacementPreservesBothFilesystemIdentities()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var stage = _dir.CreateFile("stage.txt", "verified");
        var destination = _dir.CreateFile("current.txt", "displaced");
        var backup = Path.Combine(_dir.Root, "preserved.txt");
        var verified = Assert.IsType<FileObjectIdentity>(_fs.TryGetFileIdentity(stage));
        var prior = Assert.IsType<FileObjectIdentity>(_fs.TryGetFileIdentity(destination));

        _fs.ReplaceWithBackup(stage, destination, backup,
            new(verified, _fs.TryGetMetadata(stage)!), new(prior, _fs.TryGetMetadata(destination)!));

        Assert.Equal(verified, _fs.TryGetFileIdentity(destination));
        Assert.Equal(prior, _fs.TryGetFileIdentity(backup));
        Assert.Equal("displaced", File.ReadAllText(backup));
        Assert.False(_fs.TryDeleteVerifiedFile(backup, verified));
        Assert.True(_fs.TryDeleteVerifiedFile(backup, prior));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerifiedReplacementPreservesFileIdentitiesOnLongWindowsPaths(bool restrictedMode)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var source = _dir.CreateFile(Path.Combine("Source", new string('a', 130), new string('b', 130), " track.txt"), "approved");
        var destination = _dir.CreateFile(Path.Combine("Mirror", new string('c', 130), new string('d', 130), " track.txt"), "prior");
        var stage = Path.Combine(_dir.Root, "Staging", new string('e', 130), new string('f', 130), "track.aegissync-part");
        var backup = stage + ".aegissync-replaced";
        Assert.True(source.Length >= 260);
        Assert.True(destination.Length >= 260);
        Assert.True(stage.Length >= 260);

        var policy = restrictedMode ? new WindowsEndpointPathPolicy([_dir.Root]) : null;
        var fileSystem = new SystemFileSystem(policy);
        var prior = Assert.IsType<FileObjectIdentity>(fileSystem.TryGetFileIdentity(destination));
        var copy = await fileSystem.CopyWithHashAsync(source, stage);
        Assert.Equal(FileStatus.Ok, copy.Status);
        var stagedHash = await new StreamingSha256HashCalculator(policy).ComputeAsync(stage);
        Assert.Equal(copy.Hash, stagedHash.Hash);
        Assert.Equal(FileStatus.Ok, stagedHash.Status);

        var verified = Assert.IsType<FileObjectIdentity>(fileSystem.TryGetFileIdentity(stage));
        fileSystem.ReplaceWithBackup(stage, destination, backup,
            new(verified, fileSystem.TryGetMetadata(stage)!), new(prior, fileSystem.TryGetMetadata(destination)!));

        Assert.Equal("approved", File.ReadAllText(destination));
        Assert.Equal("prior", File.ReadAllText(backup));
        Assert.Equal(verified, fileSystem.TryGetFileIdentity(destination));
        Assert.Equal(prior, fileSystem.TryGetFileIdentity(backup));
        var time = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        Assert.True(fileSystem.TrySetLastModifiedUtc(destination, verified, time));
        Assert.Equal(time, fileSystem.TryGetMetadata(destination)!.LastModifiedUtc);
        Assert.True(fileSystem.TryDeleteVerifiedFile(backup, prior));
        Assert.Equal("approved", File.ReadAllText(source));
    }

    [Fact]
    public async Task RestrictedPayloadChecksAllowedPathsAndPreservesAnOutOfRootHardLink()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var allowed = Path.Combine(_dir.Root, "allowed");
        Directory.CreateDirectory(allowed);
        var protectedFile = _dir.CreateFile("original.txt", "keep");
        var claimedStaging = Path.Combine(allowed, "staging", "file.txt");
        var source = Path.Combine(allowed, "source.txt");
        await File.WriteAllTextAsync(source, "payload");
        var policy = new WindowsEndpointPathPolicy([allowed]);
        var filesystem = new SystemFileSystem(policy);
        Assert.False(policy.IsAllowed(protectedFile));
        Assert.True(policy.IsAllowed(source));
        filesystem.EnsureEndpointPayloadDirectory(claimedStaging);
        await filesystem.CopyAsync(source, claimedStaging);
        Assert.Equal("payload", await File.ReadAllTextAsync(claimedStaging));

        File.Delete(claimedStaging);
        Assert.True(CreateHardLink(claimedStaging, protectedFile, IntPtr.Zero));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => filesystem.CopyAsync(source, claimedStaging));
        Assert.Equal("keep", await File.ReadAllTextAsync(protectedFile));
    }

    [Fact]
    public async Task RestrictedPathRejectsAnExistingJunctionBeforeCreatingChildren()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var allowed = Path.Combine(_dir.Root, "allowed");
        var outside = Path.Combine(_dir.Root, "outside");
        Directory.CreateDirectory(allowed);
        Directory.CreateDirectory(outside);
        var alias = Path.Combine(allowed, "alias");
        await CreateJunctionAsync(alias, outside);
        try
        {
            var policy = new WindowsEndpointPathPolicy([allowed]);
            var target = Path.Combine(alias, "new", "file.txt");
            Assert.False(policy.IsAllowed(target));
            Assert.Throws<UnauthorizedAccessException>(() => new SystemFileSystem(policy).EnsureEndpointPayloadDirectory(target));
            Assert.Throws<UnauthorizedAccessException>(() => new SystemFileSystem().EnsureEndpointPayloadDirectory(target));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally
        {
            Directory.Delete(alias);
        }
    }

    private static async Task CreateJunctionAsync(string alias, string target)
    {
        var launch = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        launch.ArgumentList.Add("-NoProfile");
        launch.ArgumentList.Add("-Command");
        launch.ArgumentList.Add("New-Item -ItemType Junction -Path $env:AEGISSYNC_TEST_JUNCTION -Target $env:AEGISSYNC_TEST_TARGET -ErrorAction Stop | Out-Null");
        launch.Environment["AEGISSYNC_TEST_JUNCTION"] = alias;
        launch.Environment["AEGISSYNC_TEST_TARGET"] = target;
        using var process = System.Diagnostics.Process.Start(launch)!;
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await process.StandardError.ReadToEndAsync());
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string target, IntPtr security);

    [Fact]
    public void Move_RenamesAtomicallyAndOverwriteFlagControlsConflict()
    {
        var src = _dir.CreateFile("src.txt", "a");
        var dest = Path.Combine(_dir.Root, "dest.txt");

        _fs.Move(src, dest, overwrite: false);
        Assert.True(File.Exists(dest));
        Assert.False(File.Exists(src));

        // Second move into existing destination without overwrite must fail.
        var src2 = _dir.CreateFile("src2.txt", "b");
        Assert.Throws<IOException>(() => _fs.Move(src2, dest, overwrite: false));

        // With overwrite=true, succeeds.
        var src3 = _dir.CreateFile("src3.txt", "c");
        _fs.Move(src3, dest, overwrite: true);
        Assert.Equal("c", File.ReadAllText(dest));
    }
}
