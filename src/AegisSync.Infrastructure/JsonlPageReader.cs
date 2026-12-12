namespace AegisSync.Infrastructure;

// Reads complete records from a byte cursor without materializing an entire journal.
internal static class JsonlPageReader
{
    public static async Task<(IReadOnlyList<T> Rows, long NextPosition, bool HasMore, bool ResetRequired)> ReadAsync<T>(
        FileStream stream, long position, int limit, Func<ReadOnlyMemory<byte>, int, T?> read,
        CancellationToken cancellationToken) where T : class
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (position < 0 || position > stream.Length ||
            (position > 0 && !IsLineBoundary(stream, position)))
            return ([], 0, false, true);

        stream.Position = position;
        var buffer = new byte[8192];
        using var line = new MemoryStream();
        var rows = new List<T>();
        var consumed = position;
        var records = 0;
        int bytesRead;
        while ((bytesRead = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            var start = 0;
            while (start < bytesRead)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', start, bytesRead - start);
                var end = newline < 0 ? bytesRead : newline;
                line.Write(buffer, start, end - start);
                if (newline < 0)
                    break;

                consumed += line.Length + 1;
                records++;
                if (line.Length > 0 && line.GetBuffer()[0] != (byte)'\r' &&
                    read(line.GetBuffer().AsMemory(0, checked((int)line.Length)), records) is { } row)
                    rows.Add(row);

                if (records == limit)
                    return (rows, consumed, consumed < stream.Length, false);

                line.SetLength(0);
                start = newline + 1;
            }
        }

        // The cursor stays at the last complete newline if an append stopped partway through a row.
        return (rows, consumed, false, false);
    }

    private static bool IsLineBoundary(FileStream stream, long position)
    {
        stream.Position = position - 1;
        return stream.ReadByte() == '\n';
    }
}
