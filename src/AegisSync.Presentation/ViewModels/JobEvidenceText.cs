namespace AegisSync.Presentation;

// Keeps the Jobs list, run history and live details consistent across refreshes.
internal static class JobEvidenceText
{
    internal const string Unverified = "Finished (unverified)";

    internal static string? Describe(JobStatus status, EndpointObservationDto? observation)
    {
        if (status == JobStatus.Unverified)
            return Unverified;
        if (JobStatuses.IsTerminal(status) || observation is null)
            return null;

        var verifying = observation.Verifying ? "Verifying..." : null;
        if (observation is not { Endpoint: { } endpoint, Elapsed: { } elapsed })
            return verifying;
        var wait = $"Waiting for {endpoint.ToUpperInvariant()} · {(long)elapsed.TotalMinutes} min";
        return verifying is null ? wait : $"{verifying} {wait}";
    }
}
