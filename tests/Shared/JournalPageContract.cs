namespace AegisSync.Tests;

// Run exactly the same boundary assertions against the file journal and the desktop fixture.
internal static class JournalPageContract
{
    internal sealed record Page(string?[] Messages, long Next, bool More, bool Reset);

    public static async Task VerifyAsync(Func<long, int, Task<Page>> read, Func<Task> truncate)
    {
        var first = await read(0, 3);
        Assert.False(first.Reset);
        Assert.True(first.More);
        Assert.True(first.Next > 3);
        Assert.Equal(["sidecar æøå 0", "sidecar æøå 1", "sidecar æøå 2"], first.Messages);

        var rest = await read(first.Next, 4);
        Assert.False(rest.Reset);
        Assert.False(rest.More);
        Assert.True(rest.Next > first.Next);
        Assert.Equal(["sidecar æøå 3", "sidecar æøå 4", "sidecar æøå 5", "sidecar æøå 6"], rest.Messages);
        await CheckResetAsync(-1);
        await CheckResetAsync(first.Next + 1);
        await CheckResetAsync(long.MaxValue);
        await truncate();
        await CheckResetAsync(rest.Next);
        var empty = await read(0, 3);
        Assert.Empty(empty.Messages);
        Assert.False(empty.Reset);
        Assert.Equal(0, empty.Next);

        async Task CheckResetAsync(long cursor)
        {
            var result = await read(cursor, 3);
            Assert.True(result.Reset);
            Assert.False(result.More);
            Assert.Empty(result.Messages);
            Assert.Equal(0, result.Next);
        }
    }
}
