namespace AegisSync.Application;

// Reports how processing settled a claim or why it remains pending.
public sealed record ProcessOutcome(
    EndpointOperationStatus Status,
    string? RunId,
    string? ActionId,
    string Message);
