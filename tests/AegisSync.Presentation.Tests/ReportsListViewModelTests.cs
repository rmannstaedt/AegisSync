namespace AegisSync.Presentation.Tests;

// Verifies reports list view model behavior against its callers' expectations.
public sealed class ReportsListViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Refresh_IncludesOnlyTerminalJobsThatHaveAReport()
    {
        var client = new FakeOrchestratorControlClient();
        client.Jobs.Add(new JobSummaryDto("run-1", Now, Now, JobStatus.Completed, "f1"));
        client.Jobs.Add(new JobSummaryDto("run-2", Now.AddMinutes(-1), Now, JobStatus.Running, "f2"));
        client.Jobs.Add(new JobSummaryDto("run-3", Now.AddMinutes(-2), Now, JobStatus.Cancelled, "f3"));

        client.ReportsByRun["run-1"] = MakeReport("run-1", finalized: 5, failed: 0);
        client.ReportsByRun["run-3"] = MakeReport("run-3", finalized: 0, failed: 0); // cancelled has report
        // No report for run-2 (still running)

        var vm = new ReportsListViewModel(client);
        await vm.RefreshAsync();

        Assert.Equal(["run-1", "run-3"], vm.Reports.Select(r => r.RunId).ToArray());
        Assert.Equal("Cancelled", vm.Reports[1].Outcome);
    }

    [Fact]
    public async Task OpenSelectedReport_DownloadsEvenWhenTheServicePathIsUnavailableAndSurfacesFailure()
    {
        var client = new FakeOrchestratorControlClient();
        var report = MakeReport("run-1", finalized: 1, failed: 0);
        var summary = new JobSummaryDto("run-1", Now, Now, JobStatus.Completed, @"X:\Private\run-1");
        var opener = new RecordingReportOpener();
        var vm = new ReportsListViewModel(client, opener) { SelectedReport = new ReportRowViewModel(summary, report) };

        await vm.OpenSelectedReportAsync();
        Assert.Contains("Report is unavailable", vm.ErrorMessage);
        Assert.Empty(opener.Opened);
        client.MarkdownReports[("run-1", false)] = "# Published report";

        await vm.OpenSelectedReportAsync();

        Assert.Null(vm.ErrorMessage);
        Assert.Equal(("report.md", "# Published report"), Assert.Single(opener.Opened));
    }

    [Fact]
    public async Task Refresh_ReportRowComputesOutcome()
    {
        var client = new FakeOrchestratorControlClient();
        client.Jobs.Add(new JobSummaryDto("ok", Now, Now, JobStatus.Completed, "f"));
        client.Jobs.Add(new JobSummaryDto("warn", Now.AddMinutes(-1), Now, JobStatus.Completed, "f"));
        client.Jobs.Add(new JobSummaryDto("fail", Now.AddMinutes(-2), Now, JobStatus.Completed, "f"));

        client.ReportsByRun["ok"] = MakeReport("ok", finalized: 3, failed: 0);
        client.ReportsByRun["warn"] = MakeReport("warn", finalized: 2, failed: 0, skipped: 1);
        client.ReportsByRun["fail"] = MakeReport("fail", finalized: 1, failed: 2);

        var vm = new ReportsListViewModel(client);
        await vm.RefreshAsync();

        var ok = vm.Reports.Single(r => r.RunId == "ok");
        var warn = vm.Reports.Single(r => r.RunId == "warn");
        var fail = vm.Reports.Single(r => r.RunId == "fail");

        Assert.Equal("Succeeded", ok.Outcome);
        Assert.Equal("Succeeded (with warnings)", warn.Outcome);
        Assert.Equal("Failed", fail.Outcome);
    }

    private static RunReport MakeReport(string runId, int finalized, int failed, int skipped = 0) => new()
    {
        RunId = runId,
        GeneratedAt = Now,
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        LeftRoot = "L",
        RightRoot = "R",
        Summary = new RunReportSummary
        {
            Planned = finalized + failed + skipped,
            Finalized = finalized,
            Skipped = skipped,
            Failed = failed,
            VerificationFailed = 0,
        }
    };
}

// Records the bytes that would reach the external viewer after a successful download.
internal sealed class RecordingReportOpener : IFileOpener
{
    public List<(string Name, string Markdown)> Opened { get; } = [];

    public async Task OpenDownloadedReportAsync(
        string fileName, Func<Stream, CancellationToken, Task> download, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await download(buffer, cancellationToken);
        Opened.Add((fileName, System.Text.Encoding.UTF8.GetString(buffer.ToArray())));
    }

    public List<string> Folders { get; } = [];
    public bool FolderAvailable { get; set; } = true;

    public bool RevealInFolder(string path)
    {
        Folders.Add(path);
        return FolderAvailable;
    }
}
