namespace AegisSync.Infrastructure.Tests.Control;

// Verifies HTTP orchestrator control client diagnostics behavior against its callers' expectations.
public sealed class HttpOrchestratorControlClientDiagnosticsTests
{
    [Fact]
    public async Task ListProfiles_WritesRequestTimingToDiagnosticSink()
    {
        var messages = new List<string>();
        using var http = new HttpClient(new RespondingHandler("[]"))
        {
            BaseAddress = new Uri("http://localhost/")
        };
        using var client = new HttpOrchestratorControlClient(http, messages.Add);

        await client.ListProfilesAsync();

        var message = Assert.Single(messages);
        Assert.Contains("GET profiles", message);
        Assert.Contains("200", message);
        Assert.Contains("ms", message);
    }

    // Supplies responding handler state for HTTP orchestrator control client diagnostics.
    private sealed class RespondingHandler(string responseBody) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, System.Text.Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }
}
