namespace AegisSync.Infrastructure.Tests.Control;

// The caller can retire its ID only after reading an authoritative response for that exact admission.
public sealed class SubmissionReceiptTests
{
    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("wrong-group")]
    [InlineData("wrong-child")]
    [InlineData("duplicate-child")]
    [InlineData("reversed")]
    [InlineData("truncated")]
    public async Task RejectsIncompleteOrMismatchedSuccess(string failure)
    {
        var id = Guid.NewGuid();
        var key = new SubmissionIdentity(id, true);
        var children = new[] { new SubmitResultDto(key.ChildRunId(0), "first"), new SubmitResultDto(key.ChildRunId(1), "second") };
        var receipt = new SubmitGroupResultDto(failure == "wrong-group" ? "other" : key.AdmissionId, "group", failure switch
        {
            "wrong-child" => [children[0], new("unknown", "second")],
            "duplicate-child" => [children[0], children[0]],
            "reversed" => [children[1], children[0]],
            "truncated" => [children[0]],
            _ => children
        });
        var json = failure switch
        {
            "missing" => "{}",
            "null" => "null",
            _ => System.Text.Json.JsonSerializer.Serialize(receipt, System.Text.Json.JsonSerializerOptions.Web)
        };
        using var http = Respond(System.Net.HttpStatusCode.OK, json);
        using var client = new HttpOrchestratorControlClient(http);
        var error = await Record.ExceptionAsync(() => client.SubmitGroupAsync(
            new([new("one", "a", "A"), new("two", "b", "B")], id)));
        Assert.True(error is InvalidDataException or System.Text.Json.JsonException, error?.ToString() ?? failure);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("wrong-status")]
    [InlineData("truncated")]
    public async Task UncertainResponsesNeverAuthorizeANewRequest(string failure)
    {
        var id = new SubmissionIdentity(Guid.NewGuid(), false);
        var text = System.Text.Json.JsonSerializer.Serialize(new
        {
            error = "plan-revision-changed", detail = "Plan changed",
            rejectedAdmission = failure == "other" ? "other" : id.AdmissionId
        });
        text = failure switch
        {
            "duplicate" => text.Insert(1, "\"rejectedAdmission\":\"other\","),
            "missing" => "{}",
            "truncated" => text[..^1],
            _ => text
        };
        using var http = Respond(failure == "wrong-status" ? System.Net.HttpStatusCode.ServiceUnavailable
            : System.Net.HttpStatusCode.Conflict, text);
        using var client = new HttpOrchestratorControlClient(http);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SubmitAsync(new("plan", RequestId: id.RequestId)));
        Assert.False(SubmissionRejection.Confirmed(error, id));
    }

    private static HttpClient Respond(System.Net.HttpStatusCode code, string content) =>
        new(new Reply(code, content)) { BaseAddress = new Uri("http://localhost/") };

    // Supplies one controlled response without a live Orchestrator.
    private sealed class Reply(System.Net.HttpStatusCode code, string text) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(text) });
    }
}
