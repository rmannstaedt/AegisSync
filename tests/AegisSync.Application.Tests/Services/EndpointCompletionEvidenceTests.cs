namespace AegisSync.Application.Tests;

// A receiver comparison is meaningful only with a full SHA-256 digest from a trusted source.
public sealed class EndpointCompletionEvidenceTests
{
    private const string Target = @"H:\Data\one.bin";
    private static readonly string Digest = new('a', 64);
    private static readonly string Other = new('b', 64);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DigestMustMatchTheOriginalApprovalOrSourceProof(bool approved)
    {
        string? plan = approved ? Digest : null;
        Assert.True(EndpointCompletionEvidence.MatchesChecksum(plan, Digest, Digest.ToUpperInvariant()));
        Assert.False(EndpointCompletionEvidence.MatchesChecksum(plan, Digest, Other));
        Assert.False(EndpointCompletionEvidence.MatchesChecksum(plan, null, Digest));
        Assert.False(EndpointCompletionEvidence.MatchesChecksum(plan, Digest, null));
        if (approved)
            Assert.False(EndpointCompletionEvidence.MatchesChecksum(plan, Other, Other));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("extra")]
    [InlineData("nonhex")]
    [InlineData("spaces")]
    public void MatchingMalformedValuesNeverProveACopy(string variant)
    {
        var malformed = variant switch
        {
            "short" => "abc",
            "extra" => Digest + "0",
            "nonhex" => Digest[1..] + "z",
            _ => Digest[1..] + " "
        };
        Assert.False(EndpointCompletionEvidence.MatchesChecksum(null, malformed, malformed));
        Assert.False(EndpointCompletionEvidence.MatchesChecksum(malformed, malformed, malformed));
    }

    [Theory]
    [InlineData("SHA-256", true)]
    [InlineData("sha-256", true)]
    [InlineData("SHA-512", false)]
    [InlineData("MD5", false)]
    [InlineData("", false)]
    public void ASharedAlgorithmNameMustIdentifySha256(string algorithm, bool valid)
    {
        Assert.Equal(valid, EndpointCompletionEvidence.MatchesDestination(Target, 3, Digest, algorithm,
            Target, 3, Digest, Digest, algorithm));
        Assert.False(EndpointCompletionEvidence.MatchesDestination(Target, 3, Digest, algorithm,
            Target, 4, Digest, Digest, algorithm));
        Assert.False(EndpointCompletionEvidence.MatchesDestination(Target, 3, Digest, algorithm,
            Target + ".other", 3, Digest, Digest, algorithm));
    }
}
