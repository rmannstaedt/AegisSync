using AegisSync.Application;
using AegisSync.Infrastructure;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies run preparation view model smoke behavior against its callers' expectations.
public sealed class RunPreparationViewModelSmokeTests
{
    [UiFact]
    public async Task CompareStep_RunPreparationAsync_PreparesSmokeJobThroughRealServices()
    {
        await using var harness = await AegisSyncProcessHarness.StartAsync();
        Directory.CreateDirectory(harness.Left);
        Directory.CreateDirectory(harness.Right);
        await File.WriteAllTextAsync(Path.Combine(harness.Left, "hello.txt"), "hello from ui");
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        await client.SaveProfileAsync(new SaveProfileRequestDto(
            "smoke-test-job",
            new ProfileDto(
                SchemaVersion: "1",
                Id: "smoke-test-job",
                Name: "Smoke test job",
                FolderPairs:
                [
                    new FolderPairDto(
                        "pair-1", "Pair 1", true,
                        harness.Left, harness.Right,
                        null, null,
                        "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                        "ReportOnly", "LeaveUnresolved")
                ],
                Endpoints: [])));
        var vm = new CompareStepViewModel(client);

        var result = await vm.RunPreparationAsync(new RunPreparationRequestDto(
            JobName: "Smoke test job",
            FolderPairs:
            [
                new RunPreparationFolderPairDto(
                    "pair-1",
                    "Pair 1",
                    IsEnabled: true,
                    harness.Left,
                    harness.Right,
                    LeftEndpointId: null,
                    RightEndpointId: null,
                    "OneWayLeftToRight",
                    "Checksum")
            ],
            JobDefinitionName: "smoke-test-job"));

        var plan = Assert.Single(result.Plans);
        Assert.Equal(1, plan.CopyNew);
        var pairResult = Assert.Single(result.PairResults);
        Assert.Equal("Planned", pairResult.Status);
    }
}
