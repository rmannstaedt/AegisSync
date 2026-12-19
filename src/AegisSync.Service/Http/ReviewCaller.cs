namespace AegisSync.Service.Http;

// The local control channel authenticates access. This identity only separates desktop lifetimes.
internal static class ReviewCaller
{
    public static ReviewDesktop? Read(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue(ReviewDesktop.Header, out var value)) return null;
        var parts = value.ToString().Split('/');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var pid) || pid <= 0 ||
            !long.TryParse(parts[1], out var start) || start <= 0 ||
            !Guid.TryParseExact(parts[2], "N", out var id) || id == Guid.Empty)
            throw new BadHttpRequestException("Invalid desktop identity.");
        return new(pid, start, id);
    }
}
