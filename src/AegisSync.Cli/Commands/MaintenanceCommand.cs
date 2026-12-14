using System.Text.Json;
using System.Text.Json.Serialization;

namespace AegisSync.Cli.Commands;

// Reads operational state through the authorized local pipe. Neither command can request a reset.
public static class MaintenanceCommand
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static Command Build(Func<string, HttpOrchestratorControlClient>? connect = null)
    {
        var command = new Command("maintenance", "Inspect Orchestrator activity and preview setup cleanup.");
        var address = new Option<string>("--orchestrator-url")
        {
            Description = "Local Orchestrator selector.",
            DefaultValueFactory = _ => "aegissync://localhost:51428",
            Recursive = true
        };
        var format = new Option<string>("--format")
        {
            Description = "Output format, text or json.",
            DefaultValueFactory = _ => "text",
            Recursive = true
        };
        command.Add(address);
        command.Add(format);
        var check = new Command("check", "Check service activity before maintenance.");
        var wait = new Option<int>("--wait-seconds")
        {
            Description = "Wait up to this many seconds for busy work to settle (0–3600)."
        };
        check.Add(wait);
        check.SetAction((ParseResult pr, CancellationToken ct) =>
        {
            var seconds = pr.GetValue(wait);
            if (seconds is < 0 or > 3600)
                return Task.FromResult(Error("--wait-seconds must be between 0 and 3600."));
            return RunAsync(pr, (client, json, token) => CheckAsync(client, seconds, json, token), ct);
        });
        command.Add(check);

        var preview = new Command("preview", "Show the entries in a setup cleanup preview without deleting anything.");
        var targets = new Option<string[]>("--target")
        {
            Arity = ArgumentArity.OneOrMore,
            Description = "Repeat to select areas. Default is all. Choices include " +
                string.Join(", ", Enum.GetNames<SetupDataResetTargetKind>()) + "."
        };
        preview.Add(targets);
        preview.SetAction((ParseResult pr, CancellationToken ct) =>
        {
            var selected = pr.GetValue(targets) ?? [];
            var valid = Enum.GetNames<SetupDataResetTargetKind>();
            if (selected.Any(value => !valid.Contains(value, StringComparer.OrdinalIgnoreCase)))
                return Task.FromResult(Error("Unknown --target. Choose from " + string.Join(", ", valid) + "."));
            return RunAsync(pr, async (client, json, token) =>
            {
                var result = await client.PreviewClearAllDataAsync(selected, token);
                if (result?.Paths is not { Count: > 0 } || string.IsNullOrWhiteSpace(result.Revision))
                    return Error("The service returned no matching cleanup preview.");
                if (json)
                    Console.WriteLine(JsonSerializer.Serialize(result, Json));
                else
                {
                    Console.WriteLine("Preview only. No data has been cleared.");
                    foreach (var path in result.Paths)
                    {
                        Console.WriteLine($"{path.Name} ({path.Status}, {path.CleanupMode})  {path.Path}");
                        foreach (var item in path.Entries)
                            Console.WriteLine($"  {item.Kind}  {item.Path}");
                    }
                }
                return 0;
            }, ct);
        });
        command.Add(preview);
        return command;

        async Task<int> RunAsync(ParseResult pr, Func<HttpOrchestratorControlClient, bool, CancellationToken, Task<int>> run,
            CancellationToken ct)
        {
            var output = pr.GetRequiredValue(format).ToLowerInvariant();
            if (output is not ("text" or "json"))
                return Error("--format must be text or json.");
            try
            {
                var local = WindowsLocalControlChannel.LocalAddress(pr.GetRequiredValue(address));
                using var client = connect?.Invoke(local) ?? new HttpOrchestratorControlClient(local);
                return await run(client, output == "json", ct);
            }
            catch (OperationCanceledException)
            {
                return Error(ct.IsCancellationRequested ? "Maintenance request cancelled." : "Maintenance request timed out.");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                return Error("Preview blocked. Check active work and the selected setup areas.", 2);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or
                JsonException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException)
            {
                return Error("Cannot read the local Orchestrator. Check the selector, operator access and matching build.");
            }
        }
    }

    private static async Task<int> CheckAsync(
        HttpOrchestratorControlClient client, int seconds, bool json, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds == 0 ? 10 : seconds));
        MaintenanceCheck? result = null;
        try
        {
            do
            {
                result = await client.CheckMaintenanceAsync(limit.Token);
                if (seconds == 0 || result.State != MaintenanceState.Busy)
                    break;
                await Task.Delay(TimeSpan.FromSeconds(2), limit.Token);
            } while (true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && limit.IsCancellationRequested && result is not null)
        {
            // Return the last observed busy state at the deadline.
        }

        if (json)
            Console.WriteLine(JsonSerializer.Serialize(result, Json));
        else
            Print(result);
        return result.State == MaintenanceState.Idle ? 0 : 2;
    }

    private static void Print(MaintenanceCheck result)
    {
        Console.WriteLine($"Orchestrator {result.State} at {result.ObservedAtUtc:O} · recovery {result.RecoveryStatus}");
        foreach (var spool in result.EndpointReachability.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"Spool {spool.Key}  {spool.Value}");
        PrintLoop("Submission files", result.Scheduler.Submissions);
        PrintLoop("Deferred runs", result.Scheduler.Observations);
        if (result.Activity is { } activity)
        {
            PrintActivity("Active jobs", activity.Jobs);
            PrintActivity("Active tasks", activity.WizardTasks);
            PrintActivity("Queued or claimed", activity.Accepted);
            Console.WriteLine($"Staged files awaiting a group receipt  {activity.AwaitingReceipt}");
        }
        else
            Console.WriteLine("Cannot verify job, task or submit records. Inspect them before maintenance.");
        Console.WriteLine("This snapshot does not block submissions. Verify endpoint workers on their hosts.");
    }

    private static void PrintLoop(string name, SchedulerSample loop) =>
        Console.WriteLine($"{name}  {loop.Candidates} candidates, {loop.Active}/{loop.Capacity} slots in use, " +
            $"last poll {loop.LastPollUtc?.ToString("O") ?? "pending"}, consecutive scan failures {loop.ConsecutiveScanFailures}");

    private static void PrintActivity(string label, ActivitySummary activity) =>
        Console.WriteLine($"{label}  {activity.Count}  {string.Join(", ", activity.Examples)}".TrimEnd());

    private static int Error(string message, int code = 1)
    {
        Console.Error.WriteLine(message);
        return code;
    }
}
