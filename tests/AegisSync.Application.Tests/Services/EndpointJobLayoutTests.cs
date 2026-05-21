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
}
