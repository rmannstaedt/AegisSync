namespace AegisSync.Application.Tests;

public class EndpointJobLayoutTests
{
    [Theory]
    [InlineData("run-1")]
    [InlineData("act-0001")]
    [InlineData("20260519.001")]
    public void IsSafeSegment_KnownGoodIds_True(string value)
    {
        Assert.True(EndpointJobLayout.IsSafeSegment(value));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(@"..\escape")]
    [InlineData(@"C:\escape")]
    [InlineData("bad/name")]
    public void IsSafeSegment_PathLikeIds_False(string value)
    {
        Assert.False(EndpointJobLayout.IsSafeSegment(value));
    }

    [Fact]
    public void CompletedResultPath_UnsafeRunId_Throws()
    {
        Assert.Throws<InvalidDataException>(() =>
            EndpointJobLayout.CompletedResultPath(@"C:\Jobs", @"..\escape", "act-0001"));
    }

    [Fact]
    public void EndpointWorkFileNames_UseSafeOperationIdAndDoNotConflictWithReadyMarkers()
    {
        Assert.Equal("op-1.endpoint-work.json", EndpointJobLayout.EndpointWorkRequestFileName("op-1"));
        Assert.Equal("op-1.endpoint-progress.json", EndpointJobLayout.EndpointWorkProgressFileName("op-1"));
        Assert.Equal("op-1.endpoint-work.json.tmp", EndpointJobLayout.EndpointWorkRequestTempFileName("op-1"));
        Assert.NotEqual(
            EndpointJobLayout.MarkerFileName("run-1", "act-0001"),
            EndpointJobLayout.EndpointWorkRequestFileName("run-1.act-0001"));
    }

    [Fact]
    public void EndpointWorkPaths_UseOperationScopedTerminalFolders()
    {
        Assert.Equal(
            Path.Combine(@"C:\Jobs", "completed", "op-1", "result.json"),
            EndpointJobLayout.CompletedEndpointWorkResultPath(@"C:\Jobs", "op-1"));
        Assert.Equal(
            Path.Combine(@"C:\Jobs", "failed", "op-1", "failure.json"),
            EndpointJobLayout.FailedEndpointWorkFailurePath(@"C:\Jobs", "op-1"));
        Assert.Equal(
            Path.Combine(@"C:\Jobs", "abandoned", "op-1", "abandoned.json"),
            EndpointJobLayout.AbandonedEndpointWorkRecordPath(@"C:\Jobs", "op-1"));
    }
}
