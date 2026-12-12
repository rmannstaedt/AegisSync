namespace AegisSync.Infrastructure;

// Distinguishes temporarily unavailable endpoint artifacts from published results.
internal static class EndpointArtifactReader
{
    public static async Task<T?> ReadIfPresentAsync<T>(
        string path, Func<string, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
        where T : class
    {
        if (!File.Exists(path))
            return null;

        try
        {
            return await read(path, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A probe and the following open can straddle publication or recovery.
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
