namespace AegisSync.Infrastructure.Tests;

// Checks plan identity, action fields and version handling through JSON persistence.
public sealed class JsonSyncPlanRoundTripTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly JsonSyncPlanWriter _writer = new();
    private readonly JsonSyncPlanReader _reader = new();

    public void Dispose() => _dir.Dispose();

    private string PlanPath() => System.IO.Path.Combine(_dir.Root, "plan.json");

    [Fact]
    public async Task RoundTrip_EmptyPlan_PreservesMetadata()
    {
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = @"C:\Left",
            RightRoot = @"C:\Right",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero),
            Actions = []
        };
        var path = PlanPath();
        await _writer.WriteAsync(plan, path);

        var read = await _reader.ReadAsync(path);

        Assert.Equal(SyncPlan.CurrentSchemaVersion, read.SchemaVersion);
        Assert.Equal(plan.RunIdCandidate, read.RunIdCandidate);
        Assert.Equal(plan.LeftRoot, read.LeftRoot);
        Assert.Equal(plan.RightRoot, read.RightRoot);
        Assert.Equal(ManagedEndpointRoles.LeftId, read.LeftEndpointId);
        Assert.Equal(ManagedEndpointRoles.RightId, read.RightEndpointId);
        Assert.Equal(plan.SyncMode, read.SyncMode);
        Assert.Equal(plan.CompareMode, read.CompareMode);
        Assert.Equal(plan.GeneratedAt, read.GeneratedAt);
        Assert.Empty(read.Actions);
    }

    [Fact]
    public async Task ReadAsync_WithoutEndpointBinding_RejectsPlan()
    {
        var path = PlanPath();
        await File.WriteAllTextAsync(path, """{"schemaVersion":"2","rightEndpointId":"aegis"}""");

        await Assert.ThrowsAsync<InvalidDataException>(() => _reader.ReadAsync(path));
    }

    [Fact]
    public async Task ReadAsync_WithVerifyAction_RejectsPlan()
    {
        var path = PlanPath();
        await File.WriteAllTextAsync(path, """
            {
                "schemaVersion": "2",
                "runIdCandidate": "run-1",
                "leftRoot": "C:\\Left",
                "rightRoot": "C:\\Right",
                "leftEndpointId": "firebird",
                "rightEndpointId": "aegis",
                "syncMode": "VerifyOnly",
                "compareMode": "Checksum",
                "generatedAt": "2025-06-01T12:00:00Z",
                "actions": [
                    { "actionId": "act-0001", "relativePath": "a.txt", "type": "Verify", "reason": "Same", "approval": "Process" }
                ]
            }
            """);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => _reader.ReadAsync(path));
        Assert.Contains("'type'", error.Message);
        Assert.Contains("'Verify'", error.Message);
    }

    [Fact]
    public async Task RoundTrip_PlanWithActions_PreservesAllActionFields()
    {
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-2",
            LeftRoot = @"C:\Left",
            RightRoot = @"C:\Right",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Fast,
            GeneratedAt = new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero),
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.txt"),
                    Type = SyncActionType.CopyOverwrite,
                    Reason = ActionReason.NewerLeft,
                    Approval = PlanActionApproval.Ignore,
                    ExpectedSizeBytes = 1024,
                    ExpectedLastModifiedUtc = new DateTimeOffset(2025, 1, 15, 0, 0, 0, TimeSpan.Zero),
                    ExpectedChecksum = "abc123",
                    ExpectedChecksumAlgorithm = "SHA-256",
                    ExpectedDestinationSizeBytes = 2048,
                    ExpectedDestinationLastModifiedUtc = new DateTimeOffset(2025, 1, 10, 0, 0, 0, TimeSpan.Zero),
                    ExpectedDestinationChecksum = "def456",
                    ExpectedDestinationChecksumAlgorithm = "SHA-256",
                    Message = "Review message."
                },
                new SyncAction
                {
                    ActionId = "act-0002",
                    RelativePath = RelativeFilePath.Parse("sub/c.txt"),
                    Type = SyncActionType.Skip,
                    Reason = ActionReason.MissingLeft
                }
            ]
        };

        var path = PlanPath();
        await _writer.WriteAsync(plan, path);
        var read = await _reader.ReadAsync(path);

        Assert.Equal(2, read.Actions.Count);

        var a = read.Actions.Single(x => x.RelativePath.Value == "a.txt");
        Assert.Equal("act-0001", a.ActionId);
        Assert.Equal(SyncActionType.CopyOverwrite, a.Type);
        Assert.Equal(ActionReason.NewerLeft, a.Reason);
        Assert.Equal(PlanActionApproval.Ignore, a.Approval);
        Assert.Equal(1024, a.ExpectedSizeBytes);
        Assert.Equal(new DateTimeOffset(2025, 1, 15, 0, 0, 0, TimeSpan.Zero), a.ExpectedLastModifiedUtc);
        Assert.Equal("abc123", a.ExpectedChecksum);
        Assert.Equal("SHA-256", a.ExpectedChecksumAlgorithm);
        Assert.Equal(2048, a.ExpectedDestinationSizeBytes);
        Assert.Equal(new DateTimeOffset(2025, 1, 10, 0, 0, 0, TimeSpan.Zero), a.ExpectedDestinationLastModifiedUtc);
        Assert.Equal("def456", a.ExpectedDestinationChecksum);
        Assert.Equal("SHA-256", a.ExpectedDestinationChecksumAlgorithm);
        Assert.Equal("Review message.", a.Message);

        var c = read.Actions.Single(x => x.RelativePath.Value == "sub/c.txt");
        Assert.Equal(SyncActionType.Skip, c.Type);
        Assert.Equal(ActionReason.MissingLeft, c.Reason);
        Assert.Null(c.ExpectedSizeBytes);
        Assert.Null(c.ExpectedLastModifiedUtc);
        Assert.Null(c.ExpectedChecksum);
        Assert.Null(c.ExpectedChecksumAlgorithm);
        Assert.Null(c.ExpectedDestinationChecksum);
        Assert.Null(c.ExpectedDestinationChecksumAlgorithm);
        Assert.Null(c.Message);
    }

    [Fact]
    public async Task RoundTrip_PlanIncludesSchemaVersion()
    {
        var plan = new SyncPlan { RunIdCandidate = "r" };
        var path = PlanPath();
        await _writer.WriteAsync(plan, path);

        var json = await File.ReadAllTextAsync(path);
        Assert.Contains("\"schemaVersion\"", json);
        Assert.Contains($"\"{SyncPlan.CurrentSchemaVersion}\"", json);
    }

    [Fact]
    public async Task Writer_ReplacesPlanWhileExistingReaderAllowsDeleteSharing()
    {
        var path = PlanPath();
        await _writer.WriteAsync(new SyncPlan
        {
            RunIdCandidate = "old-plan",
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        }, path);

        await using var existingReader = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true);

        await _writer.WriteAsync(new SyncPlan
        {
            RunIdCandidate = "new-plan",
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        }, path);

        var read = await _reader.ReadAsync(path);

        Assert.Equal("new-plan", read.RunIdCandidate);
    }

    [Fact]
    public async Task Reader_UnknownSchemaVersion_Throws()
    {
        var path = PlanPath();
        const string bogus = """
            {
              "schemaVersion": "999",
              "runIdCandidate": "r",
              "leftRoot": "L",
              "rightRoot": "R",
              "syncMode": "OneWayLeftToRight",
              "compareMode": "Fast",
              "generatedAt": "2025-01-01T00:00:00+00:00",
              "actions": []
            }
            """;
        await File.WriteAllTextAsync(path, bogus);

        await Assert.ThrowsAsync<NotSupportedException>(() => _reader.ReadAsync(path));
    }

    [Fact]
    public async Task Reader_InvalidApproval_Throws()
    {
        var path = PlanPath();
        const string invalid = """
            {
              "schemaVersion": "2",
              "leftEndpointId": "firebird",
              "rightEndpointId": "aegis",
              "runIdCandidate": "r",
              "leftRoot": "L",
              "rightRoot": "R",
              "syncMode": "OneWayLeftToRight",
              "compareMode": "Fast",
              "generatedAt": "2025-01-01T00:00:00+00:00",
              "actions": [
                {
                  "actionId": "act-0001",
                  "relativePath": "a.txt",
                  "type": "CopyNew",
                  "reason": "MissingRight",
                  "approval": "Ignoree"
                }
              ]
            }
            """;
        await File.WriteAllTextAsync(path, invalid);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => _reader.ReadAsync(path));
        Assert.Contains("approval", ex.Message);
    }

    [Fact]
    public async Task Reader_LegacyReasonValues_AreMappedToCurrentReasons()
    {
        var path = PlanPath();
        const string legacy = """
            {
              "schemaVersion": "2",
              "leftEndpointId": "firebird",
              "rightEndpointId": "aegis",
              "runIdCandidate": "r",
              "leftRoot": "L",
              "rightRoot": "R",
              "syncMode": "OneWayLeftToRight",
              "compareMode": "Fast",
              "generatedAt": "2025-01-01T00:00:00+00:00",
              "actions": [
                {
                  "actionId": "act-0001",
                  "relativePath": "a.txt",
                  "type": "CopyNew",
                  "reason": "OnlyInLeft",
                  "approval": "Process"
                },
                {
                  "actionId": "act-0002",
                  "relativePath": "b.txt",
                  "type": "Skip",
                  "reason": "OnlyInRight",
                  "approval": "Ignore"
                },
                {
                  "actionId": "act-0003",
                  "relativePath": "c.txt",
                  "type": "CopyOverwrite",
                  "reason": "Different",
                  "approval": "Process",
                  "expectedSizeBytes": 10,
                  "expectedLastModifiedUtc": "2025-01-02T00:00:00+00:00",
                  "expectedDestinationSizeBytes": 10,
                  "expectedDestinationLastModifiedUtc": "2025-01-01T00:00:00+00:00"
                }
              ]
            }
            """;
        await File.WriteAllTextAsync(path, legacy);

        var read = await _reader.ReadAsync(path);

        Assert.Equal(ActionReason.MissingRight, read.Actions[0].Reason);
        Assert.Equal(ActionReason.MissingLeft, read.Actions[1].Reason);
        Assert.Equal(ActionReason.NewerLeft, read.Actions[2].Reason);
    }

    [Theory]
    [InlineData("syncMode")]
    [InlineData("compareMode")]
    [InlineData("type")]
    [InlineData("reason")]
    [InlineData("approval")]
    public async Task Reader_NumericEnumValues_Throw(string field)
    {
        var path = PlanPath();
        var syncMode = field == "syncMode" ? "999" : "OneWayLeftToRight";
        var compareMode = field == "compareMode" ? "999" : "Fast";
        var type = field == "type" ? "999" : "CopyNew";
        var reason = field == "reason" ? "999" : "MissingRight";
        var approval = field == "approval" ? "999" : "Process";
        var json = $$"""
            {
              "schemaVersion": "2",
              "leftEndpointId": "firebird",
              "rightEndpointId": "aegis",
              "runIdCandidate": "r",
              "leftRoot": "L",
              "rightRoot": "R",
              "syncMode": "{{syncMode}}",
              "compareMode": "{{compareMode}}",
              "generatedAt": "2025-01-01T00:00:00+00:00",
              "actions": [
                {
                  "actionId": "act-0001",
                  "relativePath": "a.txt",
                  "type": "{{type}}",
                  "reason": "{{reason}}",
                  "approval": "{{approval}}"
                }
              ]
            }
            """;
        await File.WriteAllTextAsync(path, json);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => _reader.ReadAsync(path));
        Assert.Contains(field, ex.Message);
    }

    [Fact]
    public async Task Reader_MissingApproval_Throws()
    {
        var path = PlanPath();
        const string missing = """
            {
              "schemaVersion": "2",
              "leftEndpointId": "firebird",
              "rightEndpointId": "aegis",
              "runIdCandidate": "r",
              "leftRoot": "L",
              "rightRoot": "R",
              "syncMode": "OneWayLeftToRight",
              "compareMode": "Fast",
              "generatedAt": "2025-01-01T00:00:00+00:00",
              "actions": [
                {
                  "actionId": "act-0001",
                  "relativePath": "a.txt",
                  "type": "CopyNew",
                  "reason": "MissingRight"
                }
              ]
            }
            """;
        await File.WriteAllTextAsync(path, missing);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => _reader.ReadAsync(path));
        Assert.Contains("approval", ex.Message);
    }

    [Fact]
    public async Task Writer_ProducesIndentedReadableJson()
    {
        var plan = new SyncPlan { RunIdCandidate = "r" };
        var path = PlanPath();
        await _writer.WriteAsync(plan, path);

        var json = await File.ReadAllTextAsync(path);
        Assert.Contains("\n", json); // indented JSON has newlines
    }
}
