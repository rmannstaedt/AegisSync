namespace AegisSync.Application.Tests;

public class EndpointMarkerIdParsingTests
{
    [Theory]
    [InlineData("run-abc.act-0001.ready.json", "run-abc", "act-0001")]
    [InlineData("ed7a8.act-0042.ready.json", "ed7a8", "act-0042")]
    [InlineData("a.b.c.d.ready.json", "a.b.c", "d")]   // last dot wins for actionId
    public void Parse_CanonicalMarkerName_SplitsRunAndAction(
        string fileName, string expectedRunId, string expectedActionId)
    {
        var (runId, actionId) = EndpointService.ParseRunAndActionId(fileName);
        Assert.Equal(expectedRunId, runId);
        Assert.Equal(expectedActionId, actionId);
    }

    [Theory]
    [InlineData("nothingready.json", "_unknown", "nothingready")]
    [InlineData("nodot.json", "_unknown", "nodot")]
    public void Parse_NonCanonicalName_FallsBackToUnknownRun(
        string fileName, string expectedRunId, string expectedActionId)
    {
        var (runId, actionId) = EndpointService.ParseRunAndActionId(fileName);
        Assert.Equal(expectedRunId, runId);
        Assert.Equal(expectedActionId, actionId);
    }
}
