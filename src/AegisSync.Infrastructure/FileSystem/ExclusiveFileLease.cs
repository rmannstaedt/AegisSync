namespace AegisSync.Infrastructure;

// Keeps the filesystem's exclusive open alive for as long as a worker owns the protected state.
internal static class ExclusiveFileLease
{
    public static async Task<IAsyncDisposable> EnterAsync(
        string path, TimeSpan retryDelay, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(retryDelay, cancellationToken);
            }
        }
    }
}
