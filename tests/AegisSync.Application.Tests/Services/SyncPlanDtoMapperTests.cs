namespace AegisSync.Application.Tests;

// Verifies sync plan DTO mapper behavior against its callers' expectations.
public sealed class SyncPlanDtoMapperTests
{
    [Fact]
    public void ToDto_PreservesActionComparisonMetadata()
    {
        var leftModified = new DateTimeOffset(2025, 1, 15, 12, 30, 0, TimeSpan.Zero);
        var rightModified = new DateTimeOffset(2025, 1, 10, 8, 0, 0, TimeSpan.Zero);
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = "L",
            RightRoot = "R",
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("docs/manual.pdf"),
                    Type = SyncActionType.CopyOverwrite,
                    Reason = ActionReason.NewerLeft,
                    ExpectedSizeBytes = 100,
                    ExpectedLastModifiedUtc = leftModified,
                    ExpectedChecksum = "abc",
                    ExpectedChecksumAlgorithm = "SHA-256",
                    ExpectedDestinationSizeBytes = 200,
                    ExpectedDestinationLastModifiedUtc = rightModified,
                    ExpectedDestinationChecksum = "def",
                    ExpectedDestinationChecksumAlgorithm = "SHA-256"
                }
            ]
        };

        var dto = SyncPlanDtoMapper.ToDto(plan, "plan.json");
        var action = Assert.Single(dto.Actions);

        Assert.Equal(leftModified, action.ExpectedLastModifiedUtc);
        Assert.Equal("abc", action.ExpectedChecksum);
        Assert.Equal("SHA-256", action.ExpectedChecksumAlgorithm);
        Assert.Equal(rightModified, action.ExpectedDestinationLastModifiedUtc);
        Assert.Equal("def", action.ExpectedDestinationChecksum);
        Assert.Equal("SHA-256", action.ExpectedDestinationChecksumAlgorithm);
    }
}
