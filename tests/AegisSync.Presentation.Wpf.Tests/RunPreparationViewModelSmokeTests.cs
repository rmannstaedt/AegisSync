using AegisSync.Application;
using AegisSync.Infrastructure;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Tests;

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
