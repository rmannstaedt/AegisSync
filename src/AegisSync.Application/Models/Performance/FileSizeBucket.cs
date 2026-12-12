namespace AegisSync.Application;

// Groups similar file sizes for estimating stream and per-file costs.
public enum FileSizeBucket
{
    Tiny,
    Small,
    Large
}

// Classifies file sizes consistently between performance measurement and estimation.
public static class FileSizeBuckets
{
    public const long TinyUpperExclusiveBytes = 64L * 1024L;
    public const long LargeLowerInclusiveBytes = 32L * 1024L * 1024L;

    public static FileSizeBucket Classify(long bytes)
    {
        if (bytes < TinyUpperExclusiveBytes)
            return FileSizeBucket.Tiny;

        return bytes < LargeLowerInclusiveBytes
            ? FileSizeBucket.Small
            : FileSizeBucket.Large;
    }
}
