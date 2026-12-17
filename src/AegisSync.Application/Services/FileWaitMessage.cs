namespace AegisSync.Application;

// Keep the original error and observation time for reporting after an operation has expired.
internal static class FileWaitMessage
{
    internal static string Describe(string endpoint, string path, DateTimeOffset since, Exception error, string? users)
    {
        var detail = error.GetBaseException().Message;
        var who = string.IsNullOrWhiteSpace(users) ? "Lock owner unknown." : $"Applications observed using the file: {users}.";
        return $"{endpoint} — '{path}' locked since {since:u}. {detail} {who}";
    }
}
