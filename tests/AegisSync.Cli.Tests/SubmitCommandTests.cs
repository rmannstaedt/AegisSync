using AegisSync.Infrastructure;

namespace AegisSync.Cli.Tests;

// Verifies submit command behavior against its callers' expectations.
public sealed class SubmitCommandTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Submit_CreatesFreshRunIdForEachSubmission()
    {
        var command = SubmitCommand.Build(
            new FakePlanReader(EmptyPlan("plan-candidate")),
            new SuspiciousBatchPlanSafetyGuard());

        var exitCode = await command
            .Parse($"--plan plan.json --submit-folder \"{_dir.Root}\"")
            .InvokeAsync();

        Assert.Equal(0, exitCode);
        var submitPath = Assert.Single(Directory.GetFiles(_dir.Root, "*.submit.json"));
        var submit = await SubmitProtocol.TryReadAsync(submitPath);

        Assert.NotNull(submit);
        Assert.NotEqual("plan-candidate", submit!.RunId);
        Assert.Matches("^[a-f0-9]{32}$", submit.RunId);
        Assert.Equal(SubmitProtocol.ApprovedSchemaVersion, submit.SchemaVersion);
        Assert.Equal(SubmitProtocol.ApprovedPlanPath(_dir.Root, submit.RunId), submit.PlanPath);
        var sealedPlan = await new JsonSyncPlanReader().ReadAsync(submit.PlanPath);
        Assert.Equal(PlanRevision.Compute(EmptyPlan("plan-candidate")), submit.PlanRevision);
        Assert.Equal(submit.PlanRevision, PlanRevision.Compute(sealedPlan));
    }

    [Fact]
    public async Task Submit_TwoWayReviewDoesNotPublishAnUnboundQueueRequest()
    {
        var plan = EmptyPlan("two-way") with
        {
            SchemaVersion = SyncPlan.TwoWaySchemaVersion, SyncMode = SyncMode.TwoWay,
            TwoWayReview = new(Guid.NewGuid().ToString("N"), null, true, "roots", [])
        };
        var command = SubmitCommand.Build(new FakePlanReader(plan), new SuspiciousBatchPlanSafetyGuard());
        var exitCode = await command.Parse($"--plan plan.json --submit-folder \"{_dir.Root}\"").InvokeAsync();
        Assert.Equal(2, exitCode);
        Assert.Empty(Directory.GetFileSystemEntries(_dir.Root));
    }

    [Theory]
    [InlineData("timeout", false)]
    [InlineData("invalid", true)]
    [InlineData("missing", false)]
    [InlineData("wrong", true)]
    [InlineData("broken", true)]
    public async Task Submit_UnconfirmedRequestWritesItsExactIdOnlyToStandardError(string failure, bool provided)
    {
        var handler = new UncertainResponse(failure);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var command = SubmitCommand.Build(new FakePlanReader(EmptyPlan("draft")),
            new SuspiciousBatchPlanSafetyGuard(), _ => new HttpOrchestratorControlClient(http));
        var requestId = Guid.NewGuid();
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var args = "--plan plan.json --orchestrator-url aegissync://localhost:9001" +
                (provided ? $" --request-id {requestId:D}" : "");
            Assert.Equal(1, await command.Parse(args).InvokeAsync());
            Assert.Equal(1, handler.Attempts);
            Assert.Empty(output.ToString());
            var retryId = handler.Sent;
            Assert.Contains($"--request-id {retryId:D}", error.ToString());
            var retry = "--plan plan.json --orchestrator-url aegissync://localhost:9001" +
                $" --request-id {retryId:D}";
            Assert.Equal(0, await command.Parse(retry).InvokeAsync());
            Assert.Equal(retryId, handler.Sent);
            Assert.Contains(handler.CommittedRun!, output.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
        Assert.NotEqual(Guid.Empty, handler.Sent);
        if (provided) Assert.Equal(requestId, handler.Sent);
        Assert.Equal(2, handler.Attempts);
        Assert.Contains(handler.Sent.ToString("D"), error.ToString());
        Assert.Contains("--request-id", error.ToString());
    }

    // The request has left the caller. The reply does not establish a receipt.
    private sealed class UncertainResponse(string failure) : HttpMessageHandler
    {
        public Guid Sent { get; private set; }
        public int Attempts { get; private set; }
        public string? CommittedRun { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Attempts++;
            using var json = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Sent = json.RootElement.GetProperty("requestId").GetGuid();
            CommittedRun ??= new SubmissionIdentity(Sent, false).ChildRunId(0);
            if (Attempts > 1)
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = System.Net.Http.Json.JsonContent.Create(new SubmitResultDto(CommittedRun, "approved"))
                };
            if (failure == "timeout") throw new TaskCanceledException("Transport expired.");
            if (failure == "broken") throw new IOException("Reply was interrupted.");
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(failure switch
                {
                    "invalid" => "{",
                    "wrong" => """{"runId":"other","submitFile":"somewhere"}""",
                    _ => "{}"
                })
            };
        }
    }

    private static SyncPlan EmptyPlan(string runIdCandidate) => new()
    {
        RunIdCandidate = runIdCandidate,
        LeftRoot = @"C:\Left",
        RightRoot = @"D:\Right",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        Actions = []
    };

    // Provides a controllable plan reader so the test can exercise its caller in isolation.
    private sealed class FakePlanReader(SyncPlan plan) : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(plan);
    }

    // Allocates an isolated filesystem root and disposes the fixture after the test.
    private sealed class TempDirectory : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "AegisSyncCliTests",
            Path.GetRandomFileName());

        public TempDirectory() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
