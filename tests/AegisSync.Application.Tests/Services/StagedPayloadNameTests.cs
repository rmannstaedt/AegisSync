namespace AegisSync.Application.Tests;

// Checks that generated staging names stay safe and distinguishable from ordinary files.
public class StagedPayloadNameTests
{
    [Fact]
    public void Generate_AlwaysEndsWithReservedSuffix()
    {
        // SR-STAGE-003: the reserved suffix is mandatory.
        var name = StagedPayloadName.Generate("run-1", "act-0001",
            RelativeFilePath.Parse("sub/file.ext"));
        Assert.EndsWith(StagedPayloadName.Suffix, name);
    }

    [Fact]
    public void Generate_NeverContainsPathSeparators()
    {
        // Result must be a flat filename so it lives directly inside incoming/.
        var name = StagedPayloadName.Generate("run-1", "act-0001",
            RelativeFilePath.Parse("deep/sub/file.ext"));
        Assert.DoesNotContain("/", name);
        Assert.DoesNotContain("\\", name);
    }

    [Fact]
    public void Generate_StripsInvalidCharacters()
    {
        // The "real" implementation must sanitize anything that's not legal in NTFS filenames.
        // The relative path itself can't contain those, but runId/actionId aren't constrained.
        var name = StagedPayloadName.Generate("run:1*", "act?0001",
            RelativeFilePath.Parse("file.txt"));
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            Assert.DoesNotContain(ch, name);
        }
    }

    [Fact]
    public void Generate_RequiresNonEmptyRunIdAndActionId()
    {
        Assert.Throws<ArgumentException>(() =>
            StagedPayloadName.Generate("", "act", RelativeFilePath.Parse("x.txt")));
        Assert.Throws<ArgumentException>(() =>
            StagedPayloadName.Generate("run", "", RelativeFilePath.Parse("x.txt")));
    }

    [Fact]
    public void HasReservedSuffix_OnlyTrueForReservedSuffix()
    {
        Assert.True(StagedPayloadName.HasReservedSuffix("anything.aegissync-part"));
        Assert.False(StagedPayloadName.HasReservedSuffix("anything.part"));
        Assert.False(StagedPayloadName.HasReservedSuffix("aegissync-part"));
    }

    [Fact]
    public void DeepNamesLeaveRoomForBackupAndKeepDistinctActions()
    {
        var path = RelativeFilePath.Parse(string.Join("/", Enumerable.Repeat(new string('歌', 51), 5)) + "/song");
        var name = StagedPayloadName.Generate("run", "a", path);
        Assert.True((name + ".aegissync-replaced").Length <= 255);
        Assert.EndsWith(StagedPayloadName.Suffix, name);
        Assert.Equal(name, StagedPayloadName.Generate("run", "a", path));
        Assert.NotEqual(name, StagedPayloadName.Generate("run", "b", path));
    }

    [Fact]
    public void Generate_NameContainsBothRunIdAndActionId()
    {
        var name = StagedPayloadName.Generate("run-1", "act-0001",
            RelativeFilePath.Parse("file.txt"));
        Assert.Contains("run-1", name);
        Assert.Contains("act-0001", name);
    }
}
