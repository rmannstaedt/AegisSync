namespace AegisSync.Presentation;

// Adjusts the presentation refresh interval according to observed activity.
public sealed class ProgressPollCadence
{
    private static readonly int[] Seconds = [2, 5, 10, 30];
    private int _unchanged;

    public TimeSpan Observe(bool changed)
    {
        _unchanged = changed ? 0 : Math.Min(_unchanged + 1, Seconds.Length - 1);
        return TimeSpan.FromSeconds(Seconds[_unchanged]);
    }
}
