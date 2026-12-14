using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AegisSync.Infrastructure;

namespace AegisSync.Cli.Tests;

// Exercises the real command parser and transport serializer with a recording HTTP handler.
public sealed class MaintenanceCommandTests
{
    [Theory]
    [InlineData(0, 0, "Idle")]
    [InlineData(1, 2, "Busy")]
    public async Task CheckReportsCurrentActivityAndUsesTheLocalSelector(int jobs, int expectedCode, string state)
    {
        var result = await InvokeAsync("check --format json --orchestrator-url aegissync://localhost:9001",
            () => Ok(Sample(jobs)));
        Assert.Equal(expectedCode, result.Exit);
        Assert.Equal("aegissync://localhost:9001", result.Selector);
        Assert.Equal(["GET /maintenance/check"], result.Requests);
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal(state, json.RootElement.GetProperty("state").GetString());
        Assert.Equal(jobs, json.RootElement.GetProperty("activity").GetProperty("jobs").GetProperty("count").GetInt32());
        Assert.DoesNotContain("serviceCommandLine", result.Output);
    }

    [Fact]
    public async Task WaitReadsAgainUntilIdleAndPrintsOnlyTheFinalSnapshot()
    {
        var count = 0;
        var result = await InvokeAsync("check --wait-seconds 10", () => Ok(Sample(count++ == 0 ? 1 : 0)));
        Assert.Equal(0, result.Exit);
        Assert.Equal("aegissync://localhost:51428", result.Selector);
        Assert.Equal(2, result.Requests.Count);
        Assert.Contains("Orchestrator Idle", result.Output);
        Assert.DoesNotContain("Busy", result.Output);
    }

    [Fact]
    public async Task IncompleteSnapshotDoesNotReportIdle()
    {
        var result = await InvokeAsync("check", () => Ok(new { recoveryStatus = "complete" }));
        Assert.Equal(1, result.Exit);
        Assert.Empty(result.Output);
    }

    [Fact]
    public async Task PreviewRequestsOnlySelectedAreasAndMakesNoMutation()
    {
        var preview = new ClearAllDataPreviewDto(
            [new("Profiles", "profiles", "Profiles", "OwnedArtifactsOnly", "WouldDelete", true,
                [new("test.profile.json", "File")])], "revision");
        var result = await InvokeAsync("preview --target Profiles --target JobsRoot", () => Ok(preview));
        Assert.Equal(0, result.Exit);
        Assert.Equal(["GET /setup/data/preview?target=Profiles&target=JobsRoot"], result.Requests);
        Assert.Contains("test.profile.json", result.Output);
        Assert.Contains("Preview only", result.Output);
    }

    [Fact]
    public async Task BlockedPreviewDoesNotEchoTheServerResponse()
    {
        var result = await InvokeAsync("preview", () => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("sensitive diagnostic")
        });
        Assert.Equal(2, result.Exit);
        Assert.Contains("Preview blocked", result.Error);
        Assert.DoesNotContain("sensitive diagnostic", result.Error);
    }

    [Theory]
    [InlineData("check --orchestrator-url http://remote.example:9142")]
    [InlineData("check --format xml")]
    [InlineData("check --wait-seconds -1")]
    [InlineData("preview --target Files")]
    [InlineData("preview --target 0")]
    [InlineData("preview --target")]
    [InlineData("clear")]
    public async Task InvalidInputCannotReachTheService(string args)
    {
        var result = await InvokeAsync(args, () => throw new InvalidOperationException());
        Assert.NotEqual(0, result.Exit);
        Assert.Null(result.Selector);
        Assert.Empty(result.Requests);
    }

    private static MaintenanceCheck Sample(int jobs)
    {
        var now = DateTimeOffset.UtcNow;
        var loop = new SchedulerSample(4, 0, 0, now, 0);
        return new MaintenanceCheck
        {
            ObservedAtUtc = now, RecoveryStatus = "complete",
            EndpointReachability = new Dictionary<string, string> { ["firebird"] = "reachable", ["aegis"] = "reachable" },
            Scheduler = new(loop, loop),
            Activity = new(new(jobs, jobs == 0 ? [] : ["copy"]), new(0, []), new(0, []), 0)
        };
    }

    private static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };

    private static async Task<(int Exit, string Output, string Error, string? Selector, List<string> Requests)>
        InvokeAsync(string args, Func<HttpResponseMessage> respond)
    {
        var handler = new RecordingHandler(respond);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        string? selector = null;
        var command = MaintenanceCommand.Build(address =>
        {
            selector = address;
            return new HttpOrchestratorControlClient(http);
        });
        using var output = new StringWriter();
        using var error = new StringWriter();
        var (originalOutput, originalError) = (Console.Out, Console.Error);
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var exit = await command.Parse(args).InvokeAsync();
            return (exit, output.ToString(), error.ToString(), selector, handler.Requests);
        }
        finally
        {
            Console.SetOut(originalOutput);
            Console.SetError(originalError);
        }
    }

    // Captures method and scope for assertions that maintenance only reads the expected routes.
    private sealed class RecordingHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            return Task.FromResult(respond());
        }
    }
}
