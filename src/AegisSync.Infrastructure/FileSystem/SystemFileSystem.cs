using System.Security.Cryptography;

namespace AegisSync.Infrastructure;

public sealed class SystemFileSystem : IFileSystem
{
    private const int BufferSize = 1024 * 1024;

    public bool FileExists(string absolutePath) => File.Exists(absolutePath);

    public bool DirectoryExists(string absolutePath) => Directory.Exists(absolutePath);

    public FileMetadataSnapshot? TryGetMetadata(string absolutePath)
    {
        var info = new FileInfo(absolutePath);
        if (!info.Exists) return null;
        return new FileMetadataSnapshot(
            info.Length,
            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
    }

    public async Task<CopyOutcome> CopyWithHashAsync(
        string sourcePath,
        string destinationStagingPath,
        CancellationToken cancellationToken = default,
        IProgress<CopyProgress>? progress = null) =>
        await CopyCoreAsync(sourcePath, destinationStagingPath, hashContent: true, cancellationToken, progress);

    public async Task<CopyOutcome> CopyAsync(
        string sourcePath,
        string destinationStagingPath,
        CancellationToken cancellationToken = default,
        IProgress<CopyProgress>? progress = null) =>
        await CopyCoreAsync(sourcePath, destinationStagingPath, hashContent: false, cancellationToken, progress);

    private static async Task<CopyOutcome> CopyCoreAsync(
        string sourcePath,
        string destinationStagingPath,
        bool hashContent,
        CancellationToken cancellationToken,
        IProgress<CopyProgress>? progress)
    {
        // Capture pre-read metadata so we can detect source drift mid-copy (SR-FILE-003).
        var beforeInfo = new FileInfo(sourcePath);
        var beforeSize = beforeInfo.Length;
        var beforeMtime = beforeInfo.LastWriteTimeUtc;

        long totalWritten = 0;
        using var incremental = hashContent
            ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
            : null;

        await using (var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            BufferSize, useAsync: true))
        await using (var dest = new FileStream(
            destinationStagingPath, FileMode.Create, FileAccess.Write, FileShare.None,
            BufferSize, useAsync: true))
        {
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
            {
                await dest.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                incremental?.AppendData(buffer, 0, read);
                totalWritten += read;
                progress?.Report(new CopyProgress(totalWritten, beforeSize));
            }
            await dest.FlushAsync(cancellationToken);
        }

        var afterInfo = new FileInfo(sourcePath);
        if (afterInfo.Length != beforeSize || afterInfo.LastWriteTimeUtc != beforeMtime)
        {
            return new CopyOutcome(totalWritten, Hash: null, "SHA-256", FileStatus.Unstable);
        }

        if (!hashContent)
            return new CopyOutcome(totalWritten, Hash: null, "SHA-256", FileStatus.Ok);

        var digest = Convert.ToHexString(incremental!.GetHashAndReset()).ToLowerInvariant();
        return new CopyOutcome(totalWritten, digest, "SHA-256", FileStatus.Ok);
    }

    public void Move(string fromPath, string toPath, bool overwrite)
    {
        File.Move(fromPath, toPath, overwrite);
    }

    public void SetLastModifiedUtc(string absolutePath, DateTimeOffset lastModifiedUtc)
    {
        File.SetLastWriteTimeUtc(absolutePath, lastModifiedUtc.UtcDateTime);
    }

    public void Delete(string absolutePath)
    {
        if (File.Exists(absolutePath))
            File.Delete(absolutePath);
    }

    public void EnsureDirectoryFor(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    public void EnsureDirectory(string directoryPath)
    {
        if (!string.IsNullOrEmpty(directoryPath))
            Directory.CreateDirectory(directoryPath);
    }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern)
    {
        if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory, searchPattern);
    }

    public long? GetAvailableFreeSpace(string anyPathOnVolume)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(anyPathOnVolume));
            if (string.IsNullOrEmpty(root)) return null;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch
        {
            return null;
        }
    }
}
