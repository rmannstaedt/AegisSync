namespace AegisSync.Service.Http;

// Maps configuration queries and revision-aware updates to the runtime settings store.
public static class OrchestratorConfigurationEndpoints
{
    public static void MapAll(WebApplication app)
    {
        app.MapGet("/configuration", (RuntimeConfigurationStore configuration) =>
            Results.Ok(configuration.GetSnapshot()));

        app.MapPut("/configuration", (
            RuntimeConfigurationDto request,
            RuntimeConfigurationStore configuration,
            CancellationToken ct) =>
        {
            try
            {
                return configuration.Update(request, ct) is { } updated
                    ? Results.Ok(updated)
                    : Results.Conflict(new
                    {
                        error = "configuration-changed",
                        detail = "Configuration changed. Reload it before applying your changes."
                    });
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return Results.BadRequest(new
                {
                    error = "invalid-configuration",
                    field = ex.ParamName,
                    detail = ex.Message
                });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new
                {
                    error = "invalid-configuration",
                    detail = ex.Message
                });
            }
            catch (InvalidDataException ex)
            {
                return Results.Conflict(new
                {
                    error = "configuration-file-invalid",
                    detail = ex.Message
                });
            }
            catch (JsonException ex)
            {
                return Results.Conflict(new
                {
                    error = "configuration-file-invalid",
                    detail = ex.Message
                });
            }
            catch (IOException ex)
            {
                return Results.Conflict(new
                {
                    error = "configuration-write-failed",
                    detail = ex.Message
                });
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Conflict(new
                {
                    error = "configuration-write-denied",
                    detail = ex.Message
                });
            }
        });
    }
}
