namespace AegisSync.Application;

public sealed record ProcessOutcome(
    EndpointOperationStatus Status,
    string? RunId,
    string? ActionId,
    string Message);
