using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AegisSync.Infrastructure;

namespace AegisSync.Service.Tests;

// Phase 8.1: HTTP contract tests for the wizard-supporting engine endpoints.
public sealed class OrchestratorEngineHttpContractTests
{
    [Fact]
    public async Task WizardTask_SecondDesktopCannotDisruptScanOrSubmitOpenReviewAcrossServiceRestart()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var selector = Random.Shared.Next(20000, 64000);
        const string mode = "OneWayLeftToRight";
        var pairs = new[] { "one", "two" }.Select(id => new FolderPairDto(id, id, true,
            Path.Combine(root.Root, id + "-left"), Path.Combine(root.Root, id + "-right"), null, null,
            mode, "Fast", "ModifiedAndNewFilesOnly", "Delete", "LeaveUnresolved")).ToArray();
        foreach (var pair in pairs)
        {
            Directory.CreateDirectory(pair.LeftPath);
            Directory.CreateDirectory(pair.RightPath);
            await File.WriteAllTextAsync(Path.Combine(pair.LeftPath, "data.txt"), pair.Id, ct);
        }

        Task<OrchestratorHttpHostFixture> Open() => OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, endpointStartGate: start.Task, localControlSelector: selector,
            enablePreparationControls: true, retainedState: root);
        using var first = new HttpOrchestratorControlClient($"aegissync://localhost:{selector}");
        using var second = new HttpOrchestratorControlClient($"aegissync://localhost:{selector}");
        var request = new RunPreparationRequestDto("Both", pairs.Select(p => new RunPreparationFolderPairDto(
            p.Id, p.Id, true, p.LeftPath, p.RightPath, null, null, mode, "Fast")).ToArray(), JobDefinitionName: "both");
        SubmitGroupDto run;
        await using (var host = await Open())
        {
            await first.SaveProfileAsync(new("both", new ProfileDto("1", "both", "Both", pairs, [])), ct);
            var active = await first.StartRunPreparationTaskAsync(request, ct);
            try
            {
                while ((await first.GetWizardTaskAsync(active.TaskId, ct))?.Status == "Queued")
                    await Task.Delay(20, ct);
                Assert.Single(await second.ListWizardTasksAsync(ct));
                await Blocked(() => second.StartRunPreparationTaskAsync(request, ct));
                await Blocked(() => second.CancelWizardTaskAsync(active.TaskId, ct));
                await Blocked(() => second.ClearWizardTasksAsync(ct));
            }
            finally { start.TrySetResult(); }
            var completed = await WaitForWizardTaskAsync(first, active.TaskId);
            Assert.True(completed.Status == "Succeeded", completed.ErrorMessage);
            var plans = completed.RunPreparationResult!.PairResults;
            Assert.Equal(2, plans.Count);
            run = new(plans.Select(p => new SubmitGroupPlanDto(p.Plan!.PlanPath, p.FolderPairId,
                p.DisplayName, false, "both", "Both", p.Plan.PlanRevision)).ToArray(), Guid.NewGuid());
            await Blocked(() => second.StartRunPreparationTaskAsync(request, ct));
            await AssertOwnerRefusalAsync(host, () => second.SubmitGroupAsync(run, ct), new(run.RequestId, true), ct);
            Assert.Equal(0, await second.ClearCompletedWizardTasksAsync(ct));
            await second.DiscardReviewAsync(ct);
            Assert.All(run.Plans, p => Assert.True(File.Exists(p.PlanPath)));
        }

        var offline = await Record.ExceptionAsync(() => first.SubmitGroupAsync(run, ct));
        Assert.False(ct.IsCancellationRequested);
        Assert.True(offline is HttpRequestException or TimeoutException or OperationCanceledException,
            offline?.ToString() ?? "An unavailable Orchestrator cannot accept Run.");

        SubmitGroupResultDto receipt;
        await using (var restarted = await Open())
        {
            await Blocked(() => second.StartRunPreparationTaskAsync(request, ct));
            receipt = await first.SubmitGroupAsync(run, ct);
            Assert.Equal(2, receipt.Children.Count);
            Assert.Equal(receipt.GroupId, (await first.SubmitGroupAsync(run, ct)).GroupId);
            await first.DiscardReviewAsync(ct);
            await Blocked(() => second.StartRunPreparationTaskAsync(request, ct));
            Assert.True((await new FileSystemJobGroupStore(restarted.JobsRoot, new SystemClock())
                .FindAdmissionAsync(receipt.GroupId, ct))!.IsCommitted);
        }

        await using (var reopened = await Open())
        {
            var recovered = await first.SubmitGroupAsync(run, ct);
            Assert.Equal(receipt.GroupId, recovered.GroupId);
            Assert.Equal(receipt.Children.ToArray(), recovered.Children.ToArray());
            Assert.Single(await first.ListJobGroupsAsync(ct));
        }

        static async Task Blocked(Func<Task> action)
        {
            var ex = await Assert.ThrowsAsync<HttpRequestException>(action);
            Assert.Equal(System.Net.HttpStatusCode.Conflict, ex.StatusCode);
        }
    }

    [Fact]
    public async Task SingleReviewRefusalIdentifiesTheRequestAndLeavesItAvailableToTheOwner()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        var selector = Random.Shared.Next(20000, 64000);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            localControlSelector: selector, enablePreparationControls: true, retainedState: root);
        using var owner = new HttpOrchestratorControlClient($"aegissync://localhost:{selector}");
        using var other = new HttpOrchestratorControlClient($"aegissync://localhost:{selector}");
        var left = Directory.CreateDirectory(Path.Combine(root.Root, "left")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(root.Root, "right")).FullName;
        await File.WriteAllTextAsync(Path.Combine(left, "data.txt"), "review", ct);
        await SaveProfileAsync(owner, "saved", "Saved", left, right, compareMode: "Fast");
        var task = await owner.StartRunPreparationTaskAsync(new("Saved",
            [new("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Fast")],
            JobDefinitionName: "saved"), ct);
        var completed = await WaitForWizardTaskAsync(owner, task.TaskId);
        Assert.True(completed.Status == "Succeeded", completed.ErrorMessage);
        var plan = Assert.Single(completed.RunPreparationResult!.PairResults).Plan!;
        var run = new SubmitDto(plan.PlanPath, false, "saved", "Saved", "pair-1", plan.PlanRevision, null, Guid.NewGuid());
        var identity = new SubmissionIdentity(run.RequestId, false);
        await AssertOwnerRefusalAsync(host, () => other.SubmitAsync(run, ct), identity, ct);
        var accepted = await owner.SubmitAsync(run, ct);
        Assert.Equal(identity.ChildRunId(0), accepted.RunId);
        Assert.Equal(accepted.RunId, (await owner.SubmitAsync(run, ct)).RunId);
    }

    private static async Task AssertOwnerRefusalAsync(OrchestratorHttpHostFixture host, Func<Task> submit,
        SubmissionIdentity identity, CancellationToken ct)
    {
        var error = await Assert.ThrowsAsync<HttpRequestException>(submit);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, error.StatusCode);
        Assert.True(SubmissionRejection.Confirmed(error, identity), error.Message);
        Assert.Equal("job-not-ready", Assert.IsType<SubmissionRejection>(error.InnerException).Code);
        Assert.False(SubmissionRejection.Confirmed(error, new(identity.RequestId, !identity.IsGroup)));
        Assert.Null(await new FileSystemJobGroupStore(host.JobsRoot, new SystemClock())
            .FindAdmissionAsync(identity.AdmissionId, ct));
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "missing")]
    [InlineData(true, "omitted")]
    [InlineData(true, "null")]
    [InlineData(true, "duplicate")]
    [InlineData(true, "different")]
    [InlineData(false, null)]
    public async Task WizardTask_ExitedDesktopDiscardsOnlyItsOwnUnreferencedArtifacts(bool referenced, string? damage)
    {
        using var root = new TempDirectory();
        await using (var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true, retainedState: root))
            await CheckDiscardAsync(host, referenced, damage);

        if (referenced) return;
        await using var restarted = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, retainedState: root);
        using var third = new HttpOrchestratorControlClient(restarted.BaseAddress);
        var left = Path.GetFullPath(Path.Combine(restarted.JobsRoot, "..", "From"));
        var right = Path.GetFullPath(Path.Combine(restarted.JobsRoot, "..", "To"));
        var direct = await third.PlanAsync(new(Path.Combine(restarted.ScratchFolder, "from.manifest.jsonl"),
            Path.Combine(restarted.ScratchFolder, "to.manifest.jsonl"), "OneWayLeftToRight", "Checksum"));
        var afterRestart = Assert.Single((await third.PrepareRunAsync(new("draft",
            [new("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Fast")],
            JobDefinitionName: "draft"))).Plans);
        await SubmitProtocol.WriteAsync(new SubmitRequest
        {
            RunId = "direct-plan", PlanPath = direct.PlanPath, SubmittedAt = DateTimeOffset.UtcNow
        }, restarted.SubmitFolder);
        await third.DiscardReviewAsync();
        Assert.True(File.Exists(direct.PlanPath));
        Assert.False(File.Exists(afterRestart.PlanPath));
        var retained = Assert.Single(Directory.GetFiles(Path.Combine(restarted.ScratchFolder, "Tasks"),
            "unknown.txt", SearchOption.AllDirectories));
        Assert.Equal("preserve", await File.ReadAllTextAsync(retained));
        var standalone = Assert.Single(await third.ListWizardTasksAsync(),
            task => task.Kind == "Plan" && task.PlanResult?.PlanPath != direct.PlanPath);
        Assert.True(File.Exists(standalone.PlanResult!.PlanPath));
        Assert.Equal("keep", await File.ReadAllTextAsync(
            Path.Combine(restarted.ScratchFolder, "Tasks", standalone.TaskId, "user.txt")));
    }

    private static async Task CheckDiscardAsync(OrchestratorHttpHostFixture host, bool referenced, string? damage)
    {
        using var first = new HttpOrchestratorControlClient(host.BaseAddress);
        using var second = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "From")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "To")).FullName;
        await File.WriteAllTextAsync(Path.Combine(left, "file.txt"), "contents");
        const string name = "draft";
        await SaveProfileAsync(first, name, name, left, right, compareMode: "Fast");
        var request = new RunPreparationRequestDto(name,
            [new("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Fast")],
            JobDefinitionName: name);
        var plan = Assert.Single((await first.PrepareRunAsync(request)).Plans);
        var revised = await first.SavePlanApprovalsAsync(new(plan.PlanPath,
            [new(Assert.Single(plan.Actions).ActionId, "Ignore")], plan.PlanRevision));
        var sidecars = Directory.GetFiles(host.ScratchFolder, "*.review-inventory.json");
        Assert.Equal(2, sidecars.Length);
        var imports = Directory.GetFiles(host.ScratchFolder, "*.imported.manifest.jsonl");
        Assert.Equal(2, imports.Length);
        var unknown = Path.Combine(host.ScratchFolder, "unrelated.review-inventory.json");
        await File.WriteAllTextAsync(unknown, "keep");
        if (referenced)
            await SubmitProtocol.WriteAsync(new SubmitRequest { RunId = "pending",
                PlanPath = revised.PlanPath, SubmittedAt = DateTimeOffset.UtcNow }, host.SubmitFolder);

        if (damage is not null)
        {
            var marker = revised.PlanPath + ".aegis-review";
            var saved = await File.ReadAllTextAsync(marker);
            var fields = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
            if (damage == "missing") File.Delete(marker);
            else
            {
                if (damage == "omitted") Assert.True(fields.Remove("TaskId"));
                if (damage == "null") fields["TaskId"] = null;
                if (damage == "different") fields["TaskId"] = "wiz-other";
                await File.WriteAllTextAsync(marker, damage == "duplicate"
                    ? saved.Insert(1, "\"TaskId\":\"other\",") : fields.ToJsonString());
            }
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                first.SavePlanApprovalsAsync(new(revised.PlanPath, [], revised.PlanRevision)));
        }
        if (!referenced)
        {
            var queue = new FileSubmitQueue(host.SubmitFolder);
            var malformed = Path.Combine(host.SubmitFolder, "bad.submit.json");
            Directory.CreateDirectory(host.SubmitFolder);
            await File.WriteAllTextAsync(malformed, "{broken");
            Assert.Null(await queue.TryClaimAsync(malformed));
            Assert.NotNull(await queue.TryFailUnreadableClaimAsync(malformed, "Unreadable"));
            Assert.Empty(queue.ListReferencedPlanPaths());
        }

        var task = Assert.Single(await first.ListWizardTasksAsync());
        Assert.Null(task.Review);
        task = host.WizardTaskStore.Read(task.TaskId)!;
        var lease = task.Review!;
        // A reused process ID must never revive the previous owner's Review.
        host.WizardTaskStore.Save(task with { Review = lease with
            { Desktop = lease.Desktop with { StartedUtcTicks = lease.Desktop.StartedUtcTicks - 1 } } });
        if (referenced)
        {
            var claim = Assert.Single(Directory.GetFiles(host.SubmitFolder, "*.submit.json"));
            using var locked = File.Open(claim, FileMode.Open, FileAccess.Read, FileShare.None);
            var busy = await Assert.ThrowsAsync<HttpRequestException>(() => second.DiscardReviewAsync());
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, busy.StatusCode);
            Assert.All(sidecars.Concat(imports), path => Assert.True(File.Exists(path)));
            Assert.True(File.Exists(revised.PlanPath));
        }
        if (damage is not null)
        {
            var unknownOwner = await Assert.ThrowsAsync<HttpRequestException>(() => second.DiscardReviewAsync());
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, unknownOwner.StatusCode);
            Assert.All(sidecars.Concat(imports).Append(plan.PlanPath).Append(revised.PlanPath),
                path => Assert.True(File.Exists(path)));
            return;
        }
        await second.DiscardReviewAsync();
        Assert.Contains("Desktop exited", await File.ReadAllTextAsync(
            Path.Combine(host.ScratchFolder, "Tasks", "review-history.jsonl")));
        Assert.Equal(referenced, File.Exists(plan.PlanPath));
        Assert.Equal(referenced, File.Exists(revised.PlanPath));
        Assert.All(sidecars.Concat(imports), path => Assert.Equal(referenced, File.Exists(path)));
        Assert.Equal("keep", await File.ReadAllTextAsync(unknown));
        if (!referenced)
        {
            var fresh = Assert.Single((await second.PrepareRunAsync(request)).Plans);
            Assert.NotEqual(plan.PlanPath, fresh.PlanPath);
            var revisedAgain = await second.ChangeReviewDirectionsAsync(new(fresh.PlanPath, [], fresh.PlanRevision,
                [new("file.txt", false, nameof(TwoWayChoice.Skip))]));
            var child = Assert.Single(await second.ListWizardTasksAsync(), t => t.Kind == "ReviewDirectionChange");
            var unrelated = Path.Combine(host.ScratchFolder, "Tasks", child.TaskId, "unknown.txt");
            await File.WriteAllTextAsync(unrelated, "preserve");
            await second.DiscardReviewAsync();
            Assert.False(File.Exists(fresh.PlanPath));
            Assert.False(File.Exists(revisedAgain.PlanPath));
            await second.ClearCompletedWizardTasksAsync();
            Assert.Equal("preserve", await File.ReadAllTextAsync(unrelated));

            var from = await WriteManifestAsync(Path.Combine(host.ScratchFolder, "from.manifest.jsonl"),
                "L", ("track.txt", "contents"));
            var to = await WriteManifestAsync(Path.Combine(host.ScratchFolder, "to.manifest.jsonl"), "R");
            var pending = await second.StartPlanTaskAsync(new(from, to, "OneWayLeftToRight", "Checksum"));
            var standalone = await WaitForWizardTaskAsync(second, pending.TaskId);
            Assert.Equal("Succeeded", standalone.Status);
            var keep = Path.Combine(host.ScratchFolder, "Tasks", pending.TaskId, "user.txt");
            await File.WriteAllTextAsync(keep, "keep");
            await second.ClearCompletedWizardTasksAsync();
            Assert.NotNull(await second.GetWizardTaskAsync(pending.TaskId));
            Assert.True(File.Exists(standalone.PlanResult!.PlanPath));
            Assert.True(File.Exists(standalone.PlanResult.PlanPath + ".aegis-review"));
        }
    }

    [Fact]
    public async Task WizardTask_LegacyReviewNeedsExplicitDiscardAndNoLiveEndpointWork()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true);
        using var first = new HttpOrchestratorControlClient(host.BaseAddress);
        using var next = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "From")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "To")).FullName;
        await File.WriteAllTextAsync(Path.Combine(left, "file.txt"), "contents");
        await SaveProfileAsync(first, "old", "Old", left, right, compareMode: "Fast");
        var request = new RunPreparationRequestDto("Old",
            [new("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Fast")],
            JobDefinitionName: "old");
        var original = Assert.Single((await first.PrepareRunAsync(request)).Plans);
        var task = Assert.Single(await first.ListWizardTasksAsync());
        host.WizardTaskStore.Save(task with { Review = null });
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => next.StartRunPreparationTaskAsync(request));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, error.StatusCode);
        Assert.True(File.Exists(original.PlanPath));
        Assert.Equal(1, await next.ClearWizardTasksAsync());
        Assert.False(File.Exists(original.PlanPath));
        Assert.NotEqual(original.PlanPath, Assert.Single((await next.PrepareRunAsync(request)).Plans).PlanPath);
    }

    [Fact]
    public async Task WizardTask_RunPreparation_PreparesBothEndpointsAndReturnsPlan()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "PrepareLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "PrepareRight"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "new.txt"), "new file");
        await SaveProfileAsync(client, "prepare", "Prepare", left, right);

        var result = await client.PrepareRunAsync(new RunPreparationRequestDto(
            JobName: "Prepare",
            FolderPairs:
            [
                new RunPreparationFolderPairDto(
                    "pair-1",
                    "Pair 1",
                    IsEnabled: true,
                    left,
                    right,
                    LeftEndpointId: null,
                    RightEndpointId: null,
                    "OneWayLeftToRight",
                    "Checksum")
            ],
            JobDefinitionName: "prepare"));

        var plan = Assert.Single(result.Plans);
        Assert.True(File.Exists(plan.PlanPath));
        Assert.Equal(left, plan.LeftRoot);
        Assert.Equal(right, plan.RightRoot);
        Assert.Equal(1, plan.CopyNew);
        Assert.Equal("Succeeded", result.Snapshot.Status);
        Assert.Contains(result.Snapshot.Endpoints, e => e.EndpointId == "firebird" && e.Side == "Left");
        Assert.Contains(result.Snapshot.Endpoints, e => e.EndpointId == "aegis" && e.Side == "Right");
        Assert.NotEmpty(Directory.EnumerateFiles(host.ScratchFolder, "*.imported.manifest.jsonl"));
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight)]
    [InlineData(SyncMode.OneWayRightToLeft)]
    public async Task SubmitPreparedRun_WithOnlySkippedRemovals_PublishesWithoutEndpointDispatch(SyncMode direction)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock());
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "SkipLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "SkipRight"));
        var sourceRoot = direction.SourceSide() == EndpointSide.Left ? left : right;
        var destinationRoot = direction.DestinationSide() == EndpointSide.Right ? right : left;
        Directory.CreateDirectory(destinationRoot);
        Directory.CreateDirectory(sourceRoot);
        var destinationOnlyFile = Path.Combine(destinationRoot, "existing.txt");
        const string content = "Existing destination data";
        await File.WriteAllTextAsync(destinationOnlyFile, content, ct);
        var lastWrite = File.GetLastWriteTimeUtc(destinationOnlyFile);
        await SaveProfileAsync(client, "skip-removal", "Skip removal", left, right, direction: direction);

        var prepared = await client.PrepareRunAsync(new RunPreparationRequestDto(
            JobName: "Skip removal",
            FolderPairs: [new RunPreparationFolderPairDto(
                "pair-1", "Pair 1", true, left, right, null, null, direction.ToString(), "Checksum")],
            JobDefinitionName: "skip-removal"), ct);
        var plan = Assert.Single(prepared.Plans);
        Assert.Equal(0, plan.Skipped);
        Assert.Equal(0, plan.TotalCopyBytes);
        var removal = Assert.Single(plan.Actions);
        Assert.Equal("Delete", removal.Type);
        Assert.Equal(direction.SourceSide().MissingReason().ToString(), removal.Reason);
        var skipped = await client.SavePlanApprovalsAsync(new(plan.PlanPath,
            [new(removal.ActionId, "Ignore")], plan.PlanRevision), ct);
        var submitted = await client.SubmitAsync(new SubmitDto(skipped.PlanPath, true, "skip-removal", "Skip removal",
            "pair-1", skipped.PlanRevision, RequestId: Guid.NewGuid()), ct);
        while (!(await host.JobStore.ListJobsAsync(ct)).Any(job =>
            job.RunId == submitted.RunId && JobStatuses.IsTerminal(job.Status)))
            await Task.Delay(TimeSpan.FromMilliseconds(20), ct);

        var status = Assert.IsType<JobStatusDto>(await client.GetJobAsync(submitted.RunId, ct));
        Assert.Equal(JobStatus.Completed, status.Status);
        var report = Assert.IsType<RunReport>(await client.GetReportAsync(submitted.RunId, ct));
        Assert.Equal(JobStatus.Completed, report.TerminalStatus);
        Assert.Equal(1, report.Summary.Skipped);
        Assert.Equal(0, report.Summary.Finalized);
        Assert.Equal(0, report.Summary.Failed);
        var job = await host.JobStore.LoadJobAsync(submitted.RunId, ct);
        var proof = Assert.IsType<JobExecutionDispatchProof>(job.Metadata.ExecutionDispatchProof);
        Assert.Equal(PlanRevision.Compute(job.Plan), proof.PlanRevision);
        Assert.Null(proof.PathReservation);
        Assert.Empty(proof.VolumeReservations);
        Assert.Empty(proof.EndpointOperationIds);
        Assert.False(Directory.Exists(Path.Combine(job.JobFolder, "endpoint-dispatch")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(sourceRoot));
        Assert.Equal(content, await File.ReadAllTextAsync(destinationOnlyFile, ct));
        Assert.Equal(lastWrite, File.GetLastWriteTimeUtc(destinationOnlyFile));
    }

    [Fact]
    public async Task QueuedMirrorPreservesReceiptAndDistinguishesBusyFromChangedDefinition()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        // Leave the queue worker stopped so the first submission cannot finish between checks.
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: null, usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "MirrorLeft")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "MirrorRight")).FullName;
        await File.WriteAllTextAsync(Path.Combine(right, "extra.txt"), "reviewed", ct);
        await SaveProfileAsync(client, "mirror", "Mirror", left, right, compareMode: "Fast");
        var prepared = await client.PrepareRunAsync(new("Mirror",
            [new("pair-1", "Pair 1", true, left, right, null, null, nameof(SyncMode.OneWayLeftToRight), "Fast", "Delete")],
            JobDefinitionName: "mirror"), ct);
        var review = Assert.Single(prepared.Plans);
        var plan = await new JsonSyncPlanReader().ReadAsync(review.PlanPath, ct);
        var assessment = new SuspiciousBatchPlanSafetyGuard().Assess(plan);
        var approval = new SubmitDto(review.PlanPath, true, "mirror", "Mirror", "pair-1", review.PlanRevision,
            PlanRevision.ComputeSafetyAssessment(assessment), Guid.NewGuid());
        var submitted = await client.SubmitAsync(approval, ct);
        var busy = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SubmitAsync(approval with { RequestId = Guid.NewGuid() }, ct));
        Assert.Contains("job-active", busy.Message);

        var saved = Assert.IsType<ProfileDto>(await client.GetProfileAsync("mirror", ct));
        var reversed = saved with { FolderPairs = [saved.FolderPairs[0] with { SyncMode = nameof(SyncMode.OneWayRightToLeft) }] };
        await client.SaveProfileAsync(new("mirror", reversed, saved.Revision), ct);
        Assert.Equal(submitted.RunId, (await client.SubmitAsync(approval, ct)).RunId);
        var stale = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SubmitAsync(approval with { RequestId = Guid.NewGuid() }, ct));
        Assert.Contains("mirror-definition-changed", stale.Message);
        Assert.Equal(submitted.RunId, await host.Admission.FindIncumbentAsync(ct));
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight, false, false)]
    [InlineData(SyncMode.OneWayLeftToRight, true, false)]
    [InlineData(SyncMode.OneWayLeftToRight, false, true)]
    [InlineData(SyncMode.OneWayRightToLeft, false, false)]
    [InlineData(SyncMode.OneWayRightToLeft, true, false)]
    [InlineData(SyncMode.OneWayRightToLeft, false, true)]
    public async Task Mirror_RequiresReviewedRemovalsAndPreservesADestinationWithChangedMetadata(
        SyncMode direction, bool changeDestination, bool emptySource)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "MirrorLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "MirrorRight"));
        var sourceRoot = direction.SourceSide() == EndpointSide.Left ? left : right;
        var destinationRoot = direction.DestinationSide() == EndpointSide.Right ? right : left;
        Directory.CreateDirectory(sourceRoot);
        var extra = Directory.CreateDirectory(Path.Combine(destinationRoot, "extra", "nested")).FullName;
        var destination = Path.Combine(extra, $"AegisSync-Mirror-Test-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(destination, "reviewed", ct);
        var lastWrite = File.GetLastWriteTimeUtc(destination);
        if (!emptySource)
        {
            Directory.CreateDirectory(Path.Combine(sourceRoot, "empty-folder"));
            await File.WriteAllTextAsync(Path.Combine(sourceRoot, "copy.txt"), "authoritative", ct);
            await File.WriteAllTextAsync(Path.Combine(sourceRoot, "update.txt"), "updated", ct);
            await File.WriteAllTextAsync(Path.Combine(destinationRoot, "update.txt"), "old", ct);
        }
        await SaveProfileAsync(client, "mirror", "Mirror", left, right, "Ignore", direction, "Fast");

        var request = new RunPreparationRequestDto(
            "Mirror", [new("pair-1", "Pair 1", true, left, right, null, null, direction.ToString(), "Fast", "Delete")],
            JobDefinitionName: "mirror");
        var opposite = direction == SyncMode.OneWayLeftToRight ? SyncMode.OneWayRightToLeft : SyncMode.OneWayLeftToRight;
        var mismatch = await Assert.ThrowsAsync<HttpRequestException>(() => client.StartRunPreparationTaskAsync(
            request with { FolderPairs = [request.FolderPairs[0] with { SyncMode = opposite.ToString() }] }, ct));
        Assert.Contains("folder-pair-definition-mismatch", mismatch.Message);

        var preparation = await client.PrepareRunAsync(request, ct);
        var review = Assert.Single(preparation.Plans);
        Assert.Equal("Fast", review.CompareMode);
        Assert.Equal(0, review.Skipped);
        Assert.Equal(emptySource ? 0 : 1, review.CopyNew);
        Assert.Equal(emptySource ? 0 : 1, review.CopyOverwrite);
        Assert.Equal(direction.SourceSide().MissingReason().ToString(),
            Assert.Single(review.Actions, action => action.Type == "Delete").Reason);
        Assert.Equal(emptySource ? 0 : 1, review.Actions.Count(action => action.Type == "CreateDirectory"));
        Assert.Equal(2, review.Actions.Count(action => action.Type == "RemoveEmptyDirectory"));
        var plan = await new JsonSyncPlanReader().ReadAsync(review.PlanPath, ct);
        var assessment = new SuspiciousBatchPlanSafetyGuard().Assess(plan);
        Assert.Contains(assessment.Findings, finding => finding.Code == "MIRROR_REMOVALS" && finding.Count == 3);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SubmitReviewedAsync(new SubmitDto(review.PlanPath), ct));
        Assert.True(File.Exists(destination));
        if (changeDestination)
        {
            await File.WriteAllTextAsync(destination, direction == SyncMode.OneWayLeftToRight ? "replaced" : "different size", ct);
            File.SetLastWriteTimeUtc(destination, direction == SyncMode.OneWayLeftToRight ? lastWrite.AddMinutes(1) : lastWrite);
        }

        var approval = new SubmitDto(review.PlanPath, true, "mirror", "Mirror", "pair-1", review.PlanRevision,
            PlanRevision.ComputeSafetyAssessment(assessment), Guid.NewGuid());
        var wrongPair = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SubmitAsync(approval with { FolderPairId = "other" }, ct));
        Assert.Contains("mirror-definition-changed", wrongPair.Message);
        var submitted = await client.SubmitAsync(approval, ct);
        var saved = Assert.IsType<ProfileDto>(await client.GetProfileAsync("mirror", ct));
        var reversed = saved with { FolderPairs = [saved.FolderPairs[0] with { SyncMode = opposite.ToString() }] };
        await client.SaveProfileAsync(new("mirror", reversed, saved.Revision), ct);
        Assert.Equal(submitted.RunId, (await client.SubmitAsync(approval, ct)).RunId);
        var stale = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SubmitAsync(approval with { RequestId = Guid.NewGuid() }, ct));
        Assert.Contains("mirror-definition-changed", stale.Message);
        while (!(await host.JobStore.ListJobsAsync(ct)).Any(job =>
                   job.RunId == submitted.RunId && JobStatuses.IsTerminal(job.Status)))
            await Task.Delay(TimeSpan.FromMilliseconds(20), ct);

        var report = Assert.IsType<RunReport>(await client.GetReportAsync(submitted.RunId, ct));
        var job = await host.JobStore.LoadJobAsync(submitted.RunId, ct);
        var historical = Assert.IsType<JobRunDefinitionDto>(await client.GetJobDefinitionAsync(submitted.RunId, ct));
        Assert.Equal("Delete", Assert.Single(historical.FolderPairs).DeletePolicy);
        var dispatch = Assert.IsType<JobExecutionDispatchProof>(job.Metadata.ExecutionDispatchProof);
        Assert.Equal(direction.SourceSide(), dispatch.SourceSide);
        Assert.Equal(ManagedEndpointRoles.ForSide(direction.SourceSide()).Value, Assert.Single(report.Topology!.SourceEndpointIds));
        Assert.Equal(ManagedEndpointRoles.ForSide(direction.DestinationSide()).Value, Assert.Single(report.Topology.DestinationEndpointIds));
        var removal = Assert.Single(report.Actions, action => action.Type == SyncActionType.Delete);
        if (changeDestination)
        {
            Assert.Equal(JobStatus.Failed, report.TerminalStatus);
            var queue = new FileSubmitQueue(host.SubmitFolder);
            while (queue.HasPendingSubmission(submitted.RunId)) await Task.Delay(20, ct);
            Assert.False(queue.HasFailedSubmission(submitted.RunId));
            Assert.Null(await new FileSystemJobGroupStore(host.JobsRoot, new SystemClock()).ReadFailureAsync(submitted.RunId, ct));
            Assert.Contains("changed after review", removal.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(direction == SyncMode.OneWayLeftToRight ? "replaced" : "different size",
                await File.ReadAllTextAsync(destination, ct));
        }
        else
        {
            Assert.True(report.TerminalStatus == JobStatus.Completed,
                string.Join(Environment.NewLine, report.Actions.Select(action => action.Message)));
            Assert.Equal(ActionState.Finalized, removal.FinalState);
            Assert.True(removal.Message?.Contains("Recycle Bin", StringComparison.OrdinalIgnoreCase) == true, removal.Message);
            Assert.NotNull(removal.MirrorHoldingPath);
            Assert.StartsWith(Path.GetFullPath(Path.Combine(host.JobsRoot, "..",
                $"staging-{ManagedEndpointRoles.ForSide(direction.DestinationSide()).Value}")) + Path.DirectorySeparatorChar,
                removal.MirrorHoldingPath, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(destinationRoot, "extra")));
            TestContext.Current.TestOutputHelper?.WriteLine(
                removal.Message!.StartsWith("Moved to the Recycle Bin.", StringComparison.Ordinal)
                    ? "The Windows shell recycled the reviewed test file."
                    : "The Windows shell could not recycle the reviewed test file and permanent fallback completed.");
        }
        if (emptySource)
        {
            Assert.Empty(Directory.EnumerateFileSystemEntries(left));
            Assert.Empty(Directory.EnumerateFileSystemEntries(right));
        }
        else
        {
            Assert.Equal("authoritative", await File.ReadAllTextAsync(Path.Combine(sourceRoot, "copy.txt"), ct));
            Assert.Equal("authoritative", await File.ReadAllTextAsync(Path.Combine(destinationRoot, "copy.txt"), ct));
            Assert.Equal("updated", await File.ReadAllTextAsync(Path.Combine(sourceRoot, "update.txt"), ct));
            Assert.Equal("updated", await File.ReadAllTextAsync(Path.Combine(destinationRoot, "update.txt"), ct));
            Assert.True(Directory.Exists(Path.Combine(destinationRoot, "empty-folder")));
        }
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight)]
    [InlineData(SyncMode.OneWayRightToLeft)]
    public async Task MirrorDirectionOverridePreservesOtherDefaultsAndSkippedParents(SyncMode mode)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "OverrideLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "OverrideRight"));
        var source = mode.SourceSide() == EndpointSide.Left ? left : right;
        var receiver = mode.DestinationSide() == EndpointSide.Left ? left : right;
        Directory.CreateDirectory(Path.Combine(receiver, "keep"));
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(receiver, "remove.txt"), "default receiver extra", ct);
        await File.WriteAllTextAsync(Path.Combine(receiver, "reverse.txt"), "copy to the other side", ct);
        await File.WriteAllTextAsync(Path.Combine(receiver, "keep", "skip.txt"), "retain and keep its parent", ct);
        await File.WriteAllTextAsync(Path.Combine(source, "default.txt"), "default copy", ct);
        await SaveProfileAsync(client, "override-mirror", "Mirror", left, right, "Ignore", mode, "Fast");

        var prepared = await client.PrepareRunAsync(new("Mirror",
            [new("pair-1", "Pair 1", true, left, right, null, null, mode.ToString(), "Fast")],
            JobDefinitionName: "override-mirror"), ct);
        var initial = Assert.Single(prepared.Plans);
        Assert.Equal("Delete", Assert.Single(initial.Actions, item => item.RelativePath == "reverse.txt").Type);
        Assert.False(File.Exists(Path.Combine(source, "reverse.txt")));
        var copyBack = mode.SourceSide() == EndpointSide.Left ? nameof(TwoWayChoice.RightToLeft) : nameof(TwoWayChoice.LeftToRight);
        var skip = Assert.Single(initial.Actions, item => item.RelativePath == "keep/skip.txt");
        var revised = await client.SavePlanApprovalsAsync(new(initial.PlanPath,
            [new(skip.ActionId, "Ignore")], initial.PlanRevision), ct);
        Assert.NotEqual(initial.PlanPath, revised.PlanPath);
        var review = await client.ChangeReviewDirectionsAsync(new(revised.PlanPath, [], revised.PlanRevision,
            [new("reverse.txt", false, copyBack), new("keep/skip.txt", false, nameof(TwoWayChoice.Skip))]), ct);
        Assert.Equal("Fast", review.CompareMode);
        Assert.Equal("CopyNew", Assert.Single(review.Actions, item => item.RelativePath == "reverse.txt").Type);
        Assert.Single(await client.ListWizardTasksAsync(ct), task => task.Kind == "RunPreparation");
        var plan = await new JsonSyncPlanReader().ReadAsync(review.PlanPath, ct);
        Assert.Equal("remove.txt", Assert.Single(plan.Actions,
            action => action.Type == SyncActionType.Delete && action.Approval == PlanActionApproval.Process).RelativePath.Value);
        var safety = new SuspiciousBatchPlanSafetyGuard().Assess(plan);
        var submitted = await client.SubmitAsync(new SubmitDto(review.PlanPath, true, "override-mirror", "Mirror", "pair-1",
            review.PlanRevision, PlanRevision.ComputeSafetyAssessment(safety), Guid.NewGuid()), ct);
        while (!(await host.JobStore.ListJobsAsync(ct)).Any(job =>
                   job.RunId == submitted.RunId && JobStatuses.IsTerminal(job.Status)))
            await Task.Delay(TimeSpan.FromMilliseconds(20), ct);

        var report = Assert.IsType<RunReport>(await client.GetReportAsync(submitted.RunId, ct));
        Assert.True(report.TerminalStatus == JobStatus.Completed,
            string.Join(Environment.NewLine, report.Actions.Select(action => action.Message).Append(report.BaselineFailure)));
        Assert.False(File.Exists(Path.Combine(receiver, "remove.txt")));
        Assert.Equal("copy to the other side", await File.ReadAllTextAsync(Path.Combine(source, "reverse.txt"), ct));
        Assert.Equal("default copy", await File.ReadAllTextAsync(Path.Combine(receiver, "default.txt"), ct));
        Assert.Equal("retain and keep its parent", await File.ReadAllTextAsync(Path.Combine(receiver, "keep", "skip.txt"), ct));
        Assert.False(Directory.Exists(Path.Combine(source, "keep")));

        var store = new FileTwoWayBaselineStore(host.JobsRoot);
        var captured = await store.ReadReviewAsync(plan.TwoWayReview!.SnapshotId, ct);
        var settled = await store.ReadCurrentAsync(captured.Metadata.Binding, ct);
        Assert.NotNull(settled);
        Assert.Equal(report.BaselineGeneration, settled.Metadata.Id);
        var from = mode.SourceSide() == EndpointSide.Left ? settled.Left : settled.Right;
        var to = mode.SourceSide() == EndpointSide.Left ? settled.Right : settled.Left;
        Assert.Equal(["default.txt", "reverse.txt"], from.Entries.Select(e => e.RelativePath.Value).Order());
        Assert.Equal(["default.txt", "keep/skip.txt", "reverse.txt"], to.Entries.Select(e => e.RelativePath.Value).Order());
        Assert.Equal("keep", Assert.Single(to.Directories).Value);
        Assert.Empty(from.Directories);
        Assert.Equal(to.Entries.Count, to.Footer.TotalFiles);
        Assert.Equal(to.Directories.Count, to.Footer.TotalDirectories);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisputedCopyCannotAuthorizeDeletionAfterRestart(bool disputedRun)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = limit.Token;
        using var retained = new TempDirectory();
        var left = Path.Combine(retained.Root, "HistoryLeft");
        var right = Path.Combine(retained.Root, "HistoryRight");
        Directory.CreateDirectory(left);
        await File.WriteAllTextAsync(Path.Combine(left, "shared.txt"), "shared", ct);
        var request = new RunPreparationRequestDto("Review history",
            [new("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Checksum")],
            JobDefinitionName: "review-history");
        await using (var host = await StartAsync())
        {
            using var client = new HttpOrchestratorControlClient(host.BaseAddress);
            await SaveProfileAsync(client, "review-history", "Review history", left, right);
            var plan = Assert.Single((await client.PrepareRunAsync(request, ct)).Plans);
            var run = (await client.SubmitAsync(new SubmitDto(plan.PlanPath, false, "review-history",
                "Review history", "pair-1", plan.PlanRevision, null, Guid.NewGuid()), ct)).RunId;
            while (!(await host.JobStore.ListJobsAsync(ct)).Any(job => job.RunId == run && JobStatuses.IsTerminal(job.Status)))
                await Task.Delay(20, ct);
            var job = await host.JobStore.LoadJobAsync(run, ct);
            var report = Assert.IsType<RunReport>(await client.GetReportAsync(run, ct));
            Assert.Equal(JobStatus.Completed, report.TerminalStatus);
            var copy = Assert.Single(report.Actions);
            Assert.NotNull(copy.TransferProof);
            var status = disputedRun ? JobStatus.Unverified : JobStatus.Completed;
            await host.JobStore.UpdateStatusAsync(job, status, ct);
            await host.JobStore.WriteReportAsync(job, "report.json", report with
            {
                TerminalStatus = status, Actions = [disputedRun ? copy : copy with { TransferProof = null }]
            }, new JsonReportWriter(), ct);
            Assert.NotNull(await host.JobStore.ReadPublishedReportAsync(await host.JobStore.LoadJobAsync(run, ct), ct));
        }

        File.Move(Path.Combine(right, "shared.txt"), Path.Combine(retained.Root, "removed.txt"));
        await using var reopened = await StartAsync();
        using var returning = new HttpOrchestratorControlClient(reopened.BaseAddress);
        var initial = Assert.Single((await returning.PrepareRunAsync(request, ct)).Plans);
        var review = await returning.ChangeReviewDirectionsAsync(new(initial.PlanPath, [], initial.PlanRevision,
            [new(".", true, nameof(TwoWayChoice.TwoWay))]), ct);
        var action = Assert.Single(review.Actions, a => a.RelativePath == "shared.txt");
        Assert.True(action.NeedsResolution);

        Task<OrchestratorHttpHostFixture> StartAsync() => OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true,
            retainedState: retained);
    }

    [Theory]
    [InlineData("damaged")]
    [InlineData("missing")]
    [InlineData("jobDefinitionId")]
    [InlineData("folderPairId")]
    [InlineData("ignored")]
    [InlineData("removed")]
    [InlineData("backdated")]
    [InlineData("forward-dated")]
    [InlineData("missing-time-other-pair")]
    [InlineData("crossed-pair")]
    [InlineData("crossed-definition")]
    [InlineData("crossed-removed")]
    [InlineData("both-identities-replaced")]
    [InlineData("swapped-roots")]
    [InlineData("unrelated-roots")]
    [InlineData("different-job")]
    [InlineData("different-job-undated")]
    [InlineData("different-pair")]
    [InlineData("different-job-separate")]
    [InlineData("different-job-another-source")]
    [InlineData("different-job-other-files")]
    [InlineData("different-two-way-separate")]
    [InlineData("different-two-way-shared")]
    [InlineData("different-job-mapped")]
    [InlineData("different-job-mapped-undated")]
    [InlineData("different-job-mapped-disjoint")]
    [InlineData("different-job-mapped-outside")]
    [InlineData("same-job-mapped")]
    [InlineData("different-job-mapped-mirror")]
    [InlineData("source-only-mapping")]
    [InlineData("publication-only")]
    [InlineData("publication-summary")]
    [InlineData("null-leftRoot")]
    [InlineData("null-rightRoot")]
    [InlineData("volumeReservations")]
    [InlineData("endpointRoutes")]
    [InlineData("standalone")]
    [InlineData("standalone-overlap")]
    [InlineData("standalone-alias")]
    [InlineData("standalone-parent")]
    [InlineData("standalone-parent-substituted-sibling")]
    [InlineData("standalone-parent-substituted-equal")]
    [InlineData("standalone-substituted-sibling")]
    [InlineData("standalone-parent-report")]
    [InlineData("standalone-parent-saved-report")]
    [InlineData("standalone-parent-saved-gap")]
    [InlineData("standalone-opposite")]
    [InlineData("standalone-unmapped")]
    [InlineData("shifted-later")]
    [InlineData("shifted-earlier")]
    [InlineData("rejected")]
    public async Task IncompleteCopyHistoryRequiresChoicesOnlyForAffectedFiles(string gap)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var ct = limit.Token;
        const string alias = @"\\fixture\shared-alias";
        var nestedMapping = gap.Contains("job-mapped", StringComparison.Ordinal);
        using var mapped = gap is "standalone-alias" or "source-only-mapping" || nestedMapping ? new TempDirectory() : null;
        var namespaces = mapped is null ? EndpointPathNamespaces.Shared :
            gap == "source-only-mapping" ? new EndpointPathNamespaces([
                new(ManagedEndpointRoles.LeftId, mapped.Root, mapped.Root),
                new(ManagedEndpointRoles.LeftId, Path.Combine(mapped.Root, "HistoryLeft", "gone"),
                    Path.Combine(mapped.Root, "HistoryLeft", "edited"))]) : new EndpointPathNamespaces([
            new(ManagedEndpointRoles.RightId, mapped.Root, mapped.Root),
            new(ManagedEndpointRoles.RightId, nestedMapping ? Path.Combine(mapped.Root, "HistoryRight", "alias") : alias,
                Path.Combine(mapped.Root, gap == "different-job-mapped-outside" ? "Outside" : "HistoryRight"))]);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true,
            retainedState: mapped, endpointPaths: namespaces);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "HistoryLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "HistoryRight"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        const string definition = "gap";
        await SaveProfileAsync(client, definition, "History", left, right, compareMode: "Fast");
        var pair = new RunPreparationFolderPairDto("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Fast");
        var request = new RunPreparationRequestDto("History", [pair], JobDefinitionName: definition);
        var stamp = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        // In the shifted runs the original chronology itself is in doubt. Give
        // the unaffected file its own independent and intact copy evidence.
        await Put(left, "separate", "version A", stamp);
        if (gap is "shifted-later" or "shifted-earlier")
            await CopyAsync();
        foreach (var file in new[] { "gone", "edited" })
            await Put(left, file, "version A", stamp);
        var older = await CopyAsync();
        foreach (var file in new[] { "gone", "edited" })
            await Put(left, file, "second version B", stamp.AddMinutes(1));
        var newer = await CopyAsync();
        var jobFile = Path.Combine((await host.JobStore.LoadJobAsync(newer, ct)).JobFolder, "job.json");
        var saved = await File.ReadAllTextAsync(jobFile, ct);
        File.Delete(Path.Combine(left, "gone"));
        File.Delete(Path.Combine(left, "separate"));
        await Put(right, "gone", "version A", stamp);
        await Put(right, "edited", "version A", stamp);
        await Put(left, "edited", "third change", stamp.AddMinutes(2));
        var intact = await ReviewAsync();
        AssertConflicts(intact);
        var otherTwoWay = gap.StartsWith("different-two-way-", StringComparison.Ordinal);
        if (otherTwoWay)
        {
            // The reverse copy of "separate" targets a different left tree,
            // even when forward writes share the original right tree.
            var otherLeft = Directory.CreateDirectory(left + "-other").FullName;
            var otherRight = gap == "different-two-way-shared" ? right : Directory.CreateDirectory(right + "-other").FullName;
            await Put(otherLeft, "gone", "third version", stamp.AddMinutes(3));
            await Put(otherLeft, "edited", "third version", stamp.AddMinutes(3));
            await Put(otherRight, "separate", "version A", stamp);
            await SaveProfileAsync(client, "other-sync", "Other", otherLeft, otherRight, direction: SyncMode.TwoWay, compareMode: "Fast");
            var otherPair = new RunPreparationFolderPairDto("pair-1", "Pair 1", true, otherLeft, otherRight, null, null, "TwoWay", "Fast");
            var initial = Assert.Single((await client.PrepareRunAsync(new("Other", [otherPair], JobDefinitionName: "other-sync"), ct)).Plans);
            var chosen = await client.ChangeReviewDirectionsAsync(new(initial.PlanPath, [], initial.PlanRevision,
                [new("gone", false, nameof(TwoWayChoice.LeftToRight)),
                 new("edited", false, nameof(TwoWayChoice.LeftToRight)),
                 new("separate", false, nameof(TwoWayChoice.RightToLeft))]), ct);
            var submitted = await client.SubmitAsync(new SubmitDto(chosen.PlanPath, false, "other-sync", "Other",
                "pair-1", chosen.PlanRevision, null, Guid.NewGuid()), ct);
            while (!(await host.JobStore.ListJobsAsync(ct)).Any(job =>
                       job.RunId == submitted.RunId && JobStatuses.IsTerminal(job.Status)))
                await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
            Assert.Equal(JobStatus.Completed, (await host.JobStore.ReadMetadataAsync(submitted.RunId, ct)).Status);
            Assert.True(File.Exists(Path.Combine(otherLeft, "separate")));
            await Put(right, "gone", "version A", stamp);
            await Put(right, "edited", "version A", stamp);
        }
        // Direction changes reuse the existing inventories. They can still diagnose incomplete
        // history while the admission guard prevents a new scan, Refresh or Run.
        var frozen = Assert.Single((await client.PrepareRunAsync(request, ct)).Plans);
        Task<PlanResultDto> ReconsiderAsync() => client.ChangeReviewDirectionsAsync(new(frozen.PlanPath, [],
            frozen.PlanRevision, [new(".", true, nameof(TwoWayChoice.TwoWay))]), ct);

        if (gap == "source-only-mapping")
        {
            void CheckSource(PlanResultDto result)
            {
                AssertConflicts(result);
                Assert.Contains("history is incomplete", result.Actions.Single(row => row.RelativePath == "gone").Message,
                    StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("history is incomplete", result.Actions.Single(row => row.RelativePath == "edited").Message,
                    StringComparison.OrdinalIgnoreCase);
            }
            CheckSource(await ReconsiderAsync());
            var review = await ReviewAsync();
            CheckSource(review);
            CheckSource(await ReviewAsync(review));
            return;
        }

        if (otherTwoWay)
        {
            Action<PlanResultDto> check = gap == "different-two-way-shared" ? AssertIncomplete : AssertConflicts;
            check(await ReconsiderAsync());
            var review = await ReviewAsync();
            check(review);
            check(await ReviewAsync(review));
            return;
        }

        if (nestedMapping || gap.StartsWith("different-", StringComparison.Ordinal))
        {
            var second = await host.JobStore.LoadJobAsync(newer, ct);
            var fs = new SystemFileSystem();
            var other = second.Plan with
            {
                JobDefinitionId = gap is "different-pair" or "same-job-mapped" ? second.Plan.JobDefinitionId : "other-job",
                ReviewedFolderPairId = gap == "different-pair" ? "another-pair" : pair.Id,
                LeftRoot = gap == "different-job-another-source" ? Directory.CreateDirectory(left + "-other").FullName : left,
                RightRoot = gap == "different-job-separate" ? Directory.CreateDirectory(right + "-other").FullName : right,
                Actions = nestedMapping || gap == "different-job-other-files" ? second.Plan.Actions.Select(a => a with
                {
                    RelativePath = RelativeFilePath.Parse((nestedMapping ? "alias/" : "") +
                        (gap is "different-job-other-files" or "different-job-mapped-disjoint" ? "other/" : "") + a.RelativePath.Value)
                }).ToArray() : second.Plan.Actions
            };
            if (gap == "different-job-mapped-mirror")
            {
                other = other with
                {
                    ReviewedDeletePolicy = DeletePolicy.Delete, MetadataOnlyRemovals = true,
                    Actions = other.Actions.Select(a => a with
                    {
                        Type = SyncActionType.Delete, Reason = ActionReason.MissingLeft,
                        ExpectedSizeBytes = null, ExpectedLastModifiedUtc = null
                    }).ToArray()
                };
            }
            await new JsonSyncPlanWriter().WriteAsync(other, Path.Combine(second.JobFolder, "plan.json"), ct);
            var record = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
            record["jobDefinitionId"] = other.JobDefinitionId;
            record["folderPairId"] = other.ReviewedFolderPairId;
            if (gap is "different-job-undated" or "different-job-mapped-undated") Assert.True(record.Remove("lastUpdatedAt"));
            var dispatch = record["executionDispatchProof"]!;
            dispatch["planRevision"] = PlanRevision.Compute(other);
            dispatch["pathReservation"]!["SourceRoot"] = fs.ResolveStorageLocation(other.LeftRoot).CanonicalPath;
            dispatch["pathReservation"]!["DestinationRoot"] = fs.ResolveStorageLocation(other.RightRoot).CanonicalPath;
            await File.WriteAllTextAsync(jobFile, record.ToJsonString(), ct);
            Assert.Equal(PlanRevision.Compute(other), (await host.JobStore.ReadMetadataAsync(newer, ct)).ExecutionDispatchProof!.PlanRevision);
            var independent = gap is "different-job-separate" or "different-job-other-files" or "different-job-mapped-disjoint"
                or "different-job-mapped-mirror";
            void Check(PlanResultDto result)
            {
                if (gap == "different-job-mapped-outside") AssertUnknownScope(result);
                else if (!independent) AssertIncomplete(result);
                else
                {
                    Assert.Equal("Delete", result.Actions.Single(row => row.RelativePath == "gone").Type);
                    Assert.Equal("Delete", result.Actions.Single(row => row.RelativePath == "separate").Type);
                    Assert.Equal("CopyOverwrite", result.Actions.Single(row => row.RelativePath == "edited").Type);
                }
            }
            Check(await ReconsiderAsync());
            var review = await ReviewAsync();
            Check(review);
            Check(await ReviewAsync(review));
            return;
        }

        if (gap is "volumeReservations" or "endpointRoutes")
        {
            var first = await host.JobStore.LoadJobAsync(older, ct);
            var path = Path.Combine(first.JobFolder, "job.json");
            var record = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, ct))!;
            record["lastUpdatedAt"] = (await host.JobStore.ReadMetadataAsync(newer, ct)).CreatedAt;
            record["executionDispatchProof"]![gap] = System.Text.Json.Nodes.JsonNode.Parse("[null]");
            await File.WriteAllTextAsync(path, record.ToJsonString(), ct);
            AssertUnknownScope(await ReconsiderAsync());
            var review = await ReviewAsync();
            AssertUnknownScope(review);
            AssertUnknownScope(await ReviewAsync(review));
            return;
        }

        if (gap.StartsWith("standalone", StringComparison.Ordinal))
        {
            var first = await host.JobStore.LoadJobAsync(older, ct);
            var parent = gap.StartsWith("standalone-parent", StringComparison.Ordinal);
            var savedPair = gap.StartsWith("standalone-parent-saved", StringComparison.Ordinal);
            var standalone = first.Plan with
            {
                JobDefinitionId = savedPair ? first.Plan.JobDefinitionId : null,
                ReviewedFolderPairId = savedPair ? pair.Id : null, ReviewedDeletePolicy = null,
                RunIdCandidate = Guid.NewGuid().ToString("N"),
                LeftRoot = Directory.CreateDirectory(left + "-cli").FullName,
                RightRoot = gap switch
                {
                    "standalone-alias" => alias,
                    "standalone-overlap" => right,
                    "standalone-opposite" => left,
                    _ when parent => Path.GetDirectoryName(right)!,
                    _ => Directory.CreateDirectory(right + "-cli").FullName
                },
                Actions = parent ? first.Plan.Actions.Select(action => action with
                {
                    RelativePath = RelativeFilePath.Parse("HistoryRight/" + action.RelativePath.Value)
                }).ToArray() : first.Plan.Actions
            };
            if (gap == "standalone-alias")
            {
                Assert.Equal(namespaces.Revision, standalone.EndpointPathRevision);
                Assert.Equal(right, namespaces.Resolve(EndpointIdentity.Parse(ManagedEndpointRoles.RightId), alias));
            }
            var fs = new SystemFileSystem();
            var physical = gap switch
            {
                "standalone-alias" or "standalone-unmapped" => standalone.RightRoot,
                "standalone-parent-substituted-sibling" or "standalone-substituted-sibling" =>
                    fs.ResolveStorageLocation(Directory.CreateDirectory(right + "-sibling").FullName).CanonicalPath,
                "standalone-parent-substituted-equal" => fs.ResolveStorageLocation(right).CanonicalPath,
                _ => fs.ResolveStorageLocation(standalone.RightRoot).CanonicalPath
            };
            var proof = first.Metadata.ExecutionDispatchProof! with
            {
                ProofId = Guid.NewGuid().ToString("N"), CreatedAt = DateTimeOffset.UtcNow,
                PlanRevision = PlanRevision.Compute(standalone), EndpointOperationIds = [], EndpointRoutes = [],
                PathReservation = new(fs.ResolveStorageLocation(standalone.LeftRoot).CanonicalPath, physical)
            };
            var cli = await host.JobStore.CreateJobAsync(standalone, cancellationToken: ct, dispatchProof: proof,
                folderPairId: savedPair ? pair.Id : null);
            if (gap.EndsWith("-report", StringComparison.Ordinal))
            {
                var report = await new ReportBuilder(new SystemClock()).BuildAsync(cli, ct);
                var outcome = new JobCompletion(Guid.NewGuid(), JobStatus.Failed, report.GeneratedAt, Summary: report.Summary);
                await host.JobStore.WriteCompletionAsync(cli, outcome, null, ct);
                await host.JobStore.WriteReportAsync(cli, "report.json", report with
                {
                    TerminalStatus = outcome.Status, CompletionRevision = outcome.Revision
                }, new JsonReportWriter(), ct);
                await host.JobStore.WriteCompletionAsync(cli, outcome, JobActionFailureSummary.From(report.Summary), ct);
                Assert.NotNull(await host.JobStore.ReadPublishedReportAsync(await host.JobStore.LoadJobAsync(cli.RunId, ct), ct));
            }
            else
                await host.JobStore.UpdateStatusAsync(cli, JobStatus.Completed, ct);
            if (gap.EndsWith("-report", StringComparison.Ordinal) || gap == "standalone-parent-saved-gap")
            {
                var path = Path.Combine(cli.JobFolder, "job.json");
                var record = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, ct))!.AsObject();
                Assert.True(record.Remove(gap.EndsWith("-report", StringComparison.Ordinal) ? "executionDispatchProof" : "lastUpdatedAt"));
                await File.WriteAllTextAsync(path, record.ToJsonString(), ct);
            }
            Action<PlanResultDto> check = gap == "standalone" ? AssertConflicts : AssertUnknownScope;
            check(await ReconsiderAsync());
            var review = await ReviewAsync();
            check(review);
            check(await ReviewAsync(review));
            return;
        }

        if (gap is "publication-only" or "publication-summary" or "null-leftRoot" or "null-rightRoot")
        {
            var storedPlan = Path.Combine(Path.GetDirectoryName(jobFile)!, "plan.json");
            var status = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
            var doc = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(storedPlan, ct))!.AsObject();
            status["jobDefinitionId"] = "another-definition";
            doc["jobDefinitionId"] = "another-definition";
            var published = gap is "publication-only" or "publication-summary";
            if (published)
            {
                Assert.True(status.Remove("executionDispatchProof"));
                Assert.True(status.Remove("completionRevision"));
                if (gap == "publication-only")
                    Assert.True(status.Remove("completionSummary"));
            }
            else
                doc[gap["null-".Length..]] = null;
            await File.WriteAllTextAsync(jobFile, status.ToJsonString(), ct);
            await File.WriteAllTextAsync(storedPlan, doc.ToJsonString(), ct);

            Action<PlanResultDto> check = published ? AssertIncomplete : AssertUnknownScope;
            check(await ReconsiderAsync());
            var review = await ReviewAsync();
            check(review);
            check(await ReviewAsync(review));
            return;
        }

        if (gap is "crossed-pair" or "crossed-definition" or "crossed-removed" or "both-identities-replaced"
            or "swapped-roots" or "unrelated-roots")
        {
            var storedPlan = Path.Combine(Path.GetDirectoryName(jobFile)!, "plan.json");
            var status = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
            var doc = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(storedPlan, ct))!.AsObject();
            if (gap is "crossed-definition" or "both-identities-replaced")
            {
                status["folderPairId"] = "another-pair";
                doc["jobDefinitionId"] = "another-definition";
            }
            if (gap != "crossed-definition")
            {
                status["jobDefinitionId"] = "another-definition";
                doc["reviewedFolderPairId"] = "another-pair";
            }
            if (gap is "swapped-roots" or "unrelated-roots")
            {
                doc["jobDefinitionId"] = "another-definition";
                doc["reviewedFolderPairId"] = pair.Id;
                doc["leftRoot"] = gap == "swapped-roots" ? right : left + "-other";
                doc["rightRoot"] = gap == "swapped-roots" ? left : right + "-other";
            }
            if (gap == "crossed-removed")
                doc["actions"]!.AsArray().RemoveAt(0);
            await File.WriteAllTextAsync(jobFile, status.ToJsonString(), ct);
            await File.WriteAllTextAsync(storedPlan, doc.ToJsonString(), ct);

            Action<PlanResultDto> check = gap is "crossed-removed" or "swapped-roots" or "unrelated-roots"
                ? AssertUnknownScope : AssertIncomplete;
            check(await ReconsiderAsync());
            var review = await ReviewAsync();
            check(review);
            check(await ReviewAsync(review));
            return;
        }

        if (gap is "missing-time-other-pair" or "shifted-later" or "shifted-earlier")
        {
            var first = await host.JobStore.LoadJobAsync(older, ct);
            var second = await host.JobStore.ReadMetadataAsync(newer, ct);
            var file = gap == "shifted-later" ? Path.Combine(first.JobFolder, "job.json") : jobFile;
            var record = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(file, ct))!.AsObject();
            if (gap == "missing-time-other-pair")
            {
                Assert.True(record.Remove("lastUpdatedAt"));
                var storedPlan = Path.Combine(Path.GetDirectoryName(jobFile)!, "plan.json");
                var doc = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(storedPlan, ct))!;
                doc["reviewedFolderPairId"] = "another-pair";
                await File.WriteAllTextAsync(storedPlan, doc.ToJsonString(), ct);
            }
            else
            {
                var start = gap == "shifted-later" ? second.LastUpdatedAt!.Value.AddHours(1) : first.Metadata.CreatedAt.AddHours(-1);
                record["createdAt"] = start;
                record["lastUpdatedAt"] = start.AddMinutes(1);
            }
            await File.WriteAllTextAsync(file, record.ToJsonString(), ct);
            AssertIncomplete(await ReconsiderAsync());
            var review = await ReviewAsync();
            AssertIncomplete(review);
            AssertIncomplete(await ReviewAsync(review));
            return;
        }

        if (gap == "forward-dated")
        {
            var first = await host.JobStore.LoadJobAsync(older, ct);
            var firstPath = Path.Combine(first.JobFolder, "job.json");
            var record = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(firstPath, ct))!;
            record["lastUpdatedAt"] = (await host.JobStore.ReadMetadataAsync(newer, ct)).LastUpdatedAt!.Value.AddHours(1);
            await File.WriteAllTextAsync(firstPath, record.ToJsonString(), ct);
            AssertIncomplete(await ReconsiderAsync());
            var review = await ReviewAsync();
            AssertIncomplete(review);
            AssertIncomplete(await ReviewAsync(review));
            return;
        }

        if (gap == "rejected")
        {
            var first = await host.JobStore.LoadJobAsync(older, ct);
            var clock = new SystemClock();
            var probe = new OrchestratorDeferredCompletionTests.DeferredProbe();
            var service = new OrchestratorPlanSubmissionService(host.JobStore, new JsonSyncPlanReader(), probe,
                new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter(),
                new DestinationSpaceScheduler(new SystemFileSystem()), clock, host.SetupGate,
                new OrchestratorDeferredCompletionTests.RejectBeforeDispatch());
            var result = await service.ProcessAsync(new()
            {
                RunId = "refused-history", PlanPath = Path.Combine(first.JobFolder, "plan.json"),
                PlanRevision = PlanRevision.Compute(first.Plan), SubmittedAt = clock.UtcNow,
                FolderPairId = pair.Id, GroupId = "reviewed", JobDefinitionName = definition
            }, ct);
            Assert.Equal(JobStatus.Failed, result.TerminalStatus);
            Assert.Equal(0, probe.Attempts);
            var refused = await host.JobStore.ReadMetadataAsync("refused-history", ct);
            Assert.True(refused.RejectedBeforeDispatch);
            Assert.Null(refused.ExecutionDispatchProof);
            AssertConflicts(await ReviewAsync());

            var other = first.Plan with { JobDefinitionId = "refused-other" };
            var file = Path.Combine(host.JobsRoot, "..", "refused-other.plan.json");
            await new JsonSyncPlanWriter().WriteAsync(other, file, ct);
            var refusal = await service.ProcessAsync(new()
            {
                RunId = "refused-other-history", PlanPath = file,
                PlanRevision = PlanRevision.Compute(other), SubmittedAt = clock.UtcNow,
                FolderPairId = pair.Id, GroupId = "reviewed", JobDefinitionName = other.JobDefinitionId
            }, ct);
            Assert.Equal(JobStatus.Failed, refusal.TerminalStatus);
            Assert.Equal(0, probe.Attempts);
            Assert.True((await host.JobStore.ReadMetadataAsync("refused-other-history", ct)).RejectedBeforeDispatch);
            AssertConflicts(await ReconsiderAsync());
            var review = await ReviewAsync();
            AssertConflicts(review);
            AssertConflicts(await ReviewAsync(review));
            return;
        }

        if (gap is "ignored" or "removed" or "backdated")
        {
            if (gap == "backdated")
            {
                var record = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
                record["lastUpdatedAt"] = (await host.JobStore.ReadMetadataAsync(older, ct)).CreatedAt.AddSeconds(-1);
                await File.WriteAllTextAsync(jobFile, record.ToJsonString(), ct);
            }
            else
            {
                var storedPlan = Path.Combine(Path.GetDirectoryName(jobFile)!, "plan.json");
                var document = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(storedPlan, ct))!;
                var actions = document["actions"]!.AsArray();
                var gone = actions.Single(a => a!["relativePath"]!.GetValue<string>() == "gone")!;
                if (gap == "ignored") gone["approval"] = "Ignore";
                else Assert.True(actions.Remove(gone));
                await File.WriteAllTextAsync(storedPlan, document.ToJsonString(), ct);
            }

            Action<PlanResultDto> check = gap == "backdated" ? AssertIncomplete : AssertUnknownScope;
            check(await ReconsiderAsync());
            var review = await ReviewAsync();
            check(review);
            check(await ReviewAsync(review));
            return;
        }

        if (gap is "jobDefinitionId" or "folderPairId")
        {
            var changed = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
            changed[gap] = "different-but-valid";
            await File.WriteAllTextAsync(jobFile, changed.ToJsonString(), ct);
            AssertIncomplete(await ReconsiderAsync());
            var review = await ReviewAsync();
            AssertIncomplete(review);
            AssertIncomplete(await ReviewAsync(review));

            // A contradictory plan cannot exclude the pair identified by the job record either.
            await File.WriteAllTextAsync(jobFile, saved, ct);
            var storedPlan = Path.Combine(Path.GetDirectoryName(jobFile)!, "plan.json");
            var document = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(storedPlan, ct))!.AsObject();
            var property = gap == "folderPairId" ? "reviewedFolderPairId" : "jobDefinitionId";
            Assert.True(document.ContainsKey(property));
            document[property] = "different-but-valid";
            await File.WriteAllTextAsync(storedPlan, document.ToJsonString(), ct);
            AssertIncomplete(await ReviewAsync());
            return;
        }

        if (gap == "damaged")
        {
            foreach (var field in new[] { "jobDefinitionId", "folderPairId" })
            {
                var partial = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
                Assert.True(partial.Remove(field));
                await File.WriteAllTextAsync(jobFile, partial.ToJsonString(), ct);
                AssertConflicts(await ReviewAsync());
            }
        }
        if (gap == "damaged")
            await File.WriteAllTextAsync(jobFile, "{broken", ct);
        else
            File.Delete(jobFile);
        var blocked = await Assert.ThrowsAsync<HttpRequestException>(() => client.PrepareRunAsync(request, ct));
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        var safety = new SuspiciousBatchPlanSafetyGuard().Assess(await new JsonSyncPlanReader().ReadAsync(frozen.PlanPath, ct));
        var rejected = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitAsync(
            new(frozen.PlanPath, safety.IsBlocked, definition, "History", "pair-1", frozen.PlanRevision,
                safety.IsBlocked ? PlanRevision.ComputeSafetyAssessment(safety) : null, Guid.NewGuid()), ct));
        Assert.True(rejected.StatusCode == System.Net.HttpStatusCode.Conflict, rejected.Message);
        var incomplete = await ReconsiderAsync();
        AssertConflicts(incomplete);
        foreach (var row in incomplete.Actions.Where(row => row.RelativePath != "separate"))
            Assert.Contains("history", row.Message, StringComparison.OrdinalIgnoreCase);
        var revised = await client.ChangeReviewDirectionsAsync(new(incomplete.PlanPath, [], incomplete.PlanRevision,
            [new("gone", false, nameof(TwoWayChoice.RightToLeft))]), ct);
        Assert.Equal("CopyNew", revised.Actions.Single(row => row.RelativePath == "gone").Type);
        var refresh = await Assert.ThrowsAsync<HttpRequestException>(() => ReviewAsync(revised));
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, refresh.StatusCode);
        await File.WriteAllTextAsync(jobFile, saved, ct);
        var refreshed = await ReviewAsync(revised);
        Assert.Equal("CopyNew", refreshed.Actions.Single(row => row.RelativePath == "gone").Type);
        Assert.True(refreshed.Actions.Single(row => row.RelativePath == "edited").NeedsResolution);
        if (gap == "damaged")
            await File.WriteAllTextAsync(jobFile, "{broken", ct);
        else
            File.Delete(jobFile);
        var planFile = Path.Combine(Path.GetDirectoryName(jobFile)!, "plan.json");
        var planText = await File.ReadAllTextAsync(planFile, ct);
        var fewer = System.Text.Json.Nodes.JsonNode.Parse(planText)!;
        fewer["actions"]!.AsArray().RemoveAt(0);
        await File.WriteAllTextAsync(planFile, fewer.ToJsonString(), ct);
        AssertUnknownScope(await ReconsiderAsync());
        if (gap == "damaged")
        {
            foreach (var duplicate in new[] { "\"actions\":[]", "\"jobDefinitionId\":\"other\"" })
            {
                var ambiguous = planText.Insert(planText.LastIndexOf('}'), "," + duplicate);
                await File.WriteAllTextAsync(planFile, ambiguous, ct);
                AssertUnknownScope(await ReconsiderAsync());
            }
            await File.WriteAllTextAsync(planFile,
                planText.Replace("\"approval\":", "\"approval\":\"Skipped\",\"approval\":", StringComparison.Ordinal), ct);
        }
        else
        {
            var unsupported = System.Text.Json.Nodes.JsonNode.Parse(planText)!;
            unsupported["schemaVersion"] = "unknown";
            await File.WriteAllTextAsync(planFile, unsupported.ToJsonString(), ct);
            AssertUnknownScope(await ReconsiderAsync());
        }
        await File.WriteAllTextAsync(jobFile, saved, ct);
        AssertUnknownScope(await ReviewAsync());
        await File.WriteAllTextAsync(planFile, planText, ct);
        var repaired = await ReviewAsync(refreshed);
        Assert.Equal("CopyNew", repaired.Actions.Single(row => row.RelativePath == "gone").Type);
        Assert.DoesNotContain("history is incomplete", repaired.Actions.Single(row => row.RelativePath == "edited").Message,
            StringComparison.OrdinalIgnoreCase);
        AssertConflicts(await ReviewAsync());
        var original = (await host.JobStore.LoadJobAsync(older, ct)).Plan;
        var unrelated = await host.JobStore.CreateJobAsync(original with
        {
            RunIdCandidate = Guid.NewGuid().ToString("N"), JobDefinitionId = "other"
        }, cancellationToken: ct, folderPairId: "pair-1");
        await host.JobStore.UpdateStatusAsync(unrelated, JobStatus.Completed, ct);
        await File.WriteAllTextAsync(Path.Combine(unrelated.JobFolder, "job.json"), "{broken", ct);
        AssertConflicts(await ReconsiderAsync());
        await File.WriteAllTextAsync(Path.Combine(unrelated.JobFolder, "plan.json"), "{broken", ct);
        AssertUnknownScope(await ReconsiderAsync());

        static void AssertIncomplete(PlanResultDto plan)
        {
            AssertConflicts(plan);
            foreach (var row in plan.Actions.Where(row => row.RelativePath is "gone" or "edited"))
                Assert.Contains("history is incomplete", row.Message, StringComparison.OrdinalIgnoreCase);
        }

        static void AssertUnknownScope(PlanResultDto plan)
        {
            Assert.Equal(["edited", "gone", "separate"], plan.Actions.Select(row => row.RelativePath).Order(StringComparer.Ordinal));
            Assert.All(plan.Actions, row => Assert.True(row.NeedsResolution, row.RelativePath));
        }

        static void AssertConflicts(PlanResultDto plan)
        {
            Assert.True(plan.Actions.Single(row => row.RelativePath == "gone").NeedsResolution);
            Assert.True(plan.Actions.Single(row => row.RelativePath == "edited").NeedsResolution);
            Assert.Equal("Delete", plan.Actions.Single(row => row.RelativePath == "separate").Type);
        }

        async Task Put(string root, string file, string value, DateTime time)
        {
            await File.WriteAllTextAsync(Path.Combine(root, file), value, ct);
            File.SetLastWriteTimeUtc(Path.Combine(root, file), time);
        }

        async Task<string> CopyAsync()
        {
            var review = Assert.Single((await client.PrepareRunAsync(request, ct)).Plans);
            var submitted = await client.SubmitAsync(new SubmitDto(review.PlanPath, false, definition, "History", "pair-1",
                review.PlanRevision, null, Guid.NewGuid()), ct);
            while (!(await host.JobStore.ListJobsAsync(ct)).Any(job =>
                       job.RunId == submitted.RunId && JobStatuses.IsTerminal(job.Status)))
                await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
            Assert.Equal(JobStatus.Completed, (await host.JobStore.ReadMetadataAsync(submitted.RunId, ct)).Status);
            return submitted.RunId;
        }

        async Task<PlanResultDto> ReviewAsync(PlanResultDto? previous = null)
        {
            var response = await client.PrepareRunAsync(new("History",
                [pair with { DirectionChoices = previous is null ? [new(".", true, nameof(TwoWayChoice.TwoWay))] : [] }],
                definition, null, previous is null ? null : new Dictionary<string, PlanApprovalRequestDto>
                {
                    ["pair-1"] = new(previous.PlanPath, [], previous.PlanRevision)
                }), ct);
            Assert.Equal((0L, 0L), (response.Snapshot.ContentFilesHashed, response.Snapshot.ContentBytesHashed));
            return Assert.Single(response.Plans);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacedRootCannotAcquireCopyProofFromAnEditedReport(bool legacy)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = limit.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        using var data = new TempDirectory();
        var left = Directory.CreateDirectory(Path.Combine(data.Root, "left")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(data.Root, "right")).FullName;
        var source = Path.Combine(left, "tracked");
        var survivor = Path.Combine(right, "tracked");
        await File.WriteAllTextAsync(source, "verified", ct);
        await SaveProfileAsync(client, "saved", "Saved", left, right, compareMode: "Fast");
        var pair = new RunPreparationFolderPairDto("pair-1", "Pair 1", true, left, right, null, null,
            "OneWayLeftToRight", "Fast");
        var initial = Assert.Single((await client.PrepareRunAsync(new("Saved", [pair], "saved"), ct)).Plans);
        var submitted = await client.SubmitAsync(new SubmitDto(initial.PlanPath, false, "saved", "Saved",
            pair.Id, initial.PlanRevision, null, Guid.NewGuid()), ct);
        while (!(await host.JobStore.ListJobsAsync(ct)).Any(job =>
                   job.RunId == submitted.RunId && JobStatuses.IsTerminal(job.Status)))
            await Task.Delay(20, ct);
        var copied = await host.JobStore.LoadJobAsync(submitted.RunId, ct);
        Assert.Equal(JobStatus.Completed, copied.Metadata.Status);
        Assert.False(string.IsNullOrWhiteSpace(copied.Metadata.SettlementEvidence));
        var metadataPath = Path.Combine(copied.JobFolder, "job.json");
        var metadata = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(metadataPath, ct))!.AsObject();
        if (legacy)
        {
            Assert.True(metadata.Remove("settlementEvidence"));
            await File.WriteAllTextAsync(metadataPath, metadata.ToJsonString(), ct);
        }
        var reportPath = Path.Combine(copied.JobFolder, "reports", "report.json");
        var original = await File.ReadAllTextAsync(reportPath, ct);
        var report = System.Text.Json.Nodes.JsonNode.Parse(original)!;
        var action = report["actions"]![0]!;
        Directory.Move(left, left + "-original");
        Directory.CreateDirectory(left);
        var observed = new SystemFileSystem().ObserveSyncRoot(left);
        var root = action["verifiedCopyRoots"]!["left"]!;
        Assert.NotEqual(root["directoryIdentity"]!.GetValue<string>(), observed.DirectoryIdentity);
        root["directoryIdentity"] = observed.DirectoryIdentity;
        await File.WriteAllTextAsync(reportPath, report.ToJsonString(), ct);
        var disputed = await ReviewAsync();
        Assert.True(Assert.Single(disputed.Actions).NeedsResolution);
        Assert.True(Assert.Single((await ReviewAsync(disputed)).Actions).NeedsResolution);

        Directory.Delete(left);
        Directory.Move(left + "-original", left);
        File.Delete(source);
        await File.WriteAllTextAsync(reportPath, original, ct);
        var reviewed = await ReviewAsync();
        Assert.Equal("Delete", Assert.Single(reviewed.Actions).Type);
        var plan = await new JsonSyncPlanReader().ReadAsync(reviewed.PlanPath, ct);
        var safety = new SuspiciousBatchPlanSafetyGuard().Assess(plan);
        var jobCount = (await host.JobStore.ListJobsAsync(ct)).Count;
        // After Review only the report's folder identity changes. The real roots stay put.
        await AssertStaleAsync(report.ToJsonString());

        // Keep the observed roots and transfer digests intact. Changing just the
        // finalization time inside the original interval must invalidate the open Review.
        var changed = System.Text.Json.Nodes.JsonNode.Parse(original)!;
        var row = changed["actions"]![0]!;
        var time = row["timestamp"]!.GetValue<DateTimeOffset>();
        Assert.True(time > copied.Metadata.CreatedAt);
        row["timestamp"] = time.AddTicks(-1);
        await AssertStaleAsync(changed.ToJsonString());

        // A bad stored revision cannot fall back to a good journal. An older
        // job without a revision needs its entire journal, including the tail.
        await File.WriteAllTextAsync(reportPath, original, ct);
        if (legacy)
            await File.AppendAllTextAsync(Path.Combine(copied.JobFolder, "action-events.jsonl"), "{", ct);
        else
        {
            metadata["settlementEvidence"] = "disputed";
            await File.WriteAllTextAsync(metadataPath, metadata.ToJsonString(), ct);
        }
        Assert.True(Assert.Single((await ReviewAsync()).Actions).NeedsResolution);

        async Task AssertStaleAsync(string editedReport)
        {
            await File.WriteAllTextAsync(reportPath, editedReport, ct);
            var stale = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitAsync(new SubmitDto(
                reviewed.PlanPath, safety.IsBlocked, "saved", "Saved", pair.Id, reviewed.PlanRevision,
                safety.IsBlocked ? PlanRevision.ComputeSafetyAssessment(safety) : null, Guid.NewGuid()), ct));
            Assert.Contains("two-way-review-stale", stale.Message);
            Assert.Equal(jobCount, (await host.JobStore.ListJobsAsync(ct)).Count);
            Assert.Equal("verified", await File.ReadAllTextAsync(survivor, ct));
        }

        async Task<PlanResultDto> ReviewAsync(PlanResultDto? previous = null)
        {
            var result = await client.PrepareRunAsync(new("Saved",
                [pair with { DirectionChoices = previous is null ? [new(".", true, nameof(TwoWayChoice.TwoWay))] : [] }],
                "saved", null, previous is null ? null : new Dictionary<string, PlanApprovalRequestDto>
                {
                    [pair.Id] = new(previous.PlanPath, [], previous.PlanRevision)
                }), ct);
            Assert.Equal((0L, 0L), (result.Snapshot.ContentFilesHashed, result.Snapshot.ContentBytesHashed));
            return Assert.Single(result.Plans);
        }
    }

    [Theory]
    [InlineData("Fast")]
    [InlineData("Checksum")]
    public async Task OpenReviewCannotUseARevokedOneWayProof(string comparison)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = limit.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        using var data = new TempDirectory();
        var left = Directory.CreateDirectory(Path.Combine(data.Root, "left")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(data.Root, "right")).FullName;
        var survivor = Path.Combine(right, "tracked");
        var source = Path.Combine(left, "tracked");
        await File.WriteAllTextAsync(source, "verified", ct);
        await SaveProfileAsync(client, "saved", "Saved", left, right, compareMode: comparison);
        var pair = new RunPreparationFolderPairDto("pair-1", "Pair 1", true, left, right, null, null,
            "OneWayLeftToRight", comparison);
        var request = new RunPreparationRequestDto("Saved", [pair], JobDefinitionName: "saved");
        var copied = await RunAsync(Assert.Single((await client.PrepareRunAsync(request, ct)).Plans));
        var reportPath = Path.Combine(copied.JobFolder, "reports", "report.json");
        var originalReport = await File.ReadAllTextAsync(reportPath, ct);
        var published = Assert.IsType<RunReport>(await host.JobStore.ReadPublishedReportAsync(copied, ct));
        var row = Assert.Single(published.Actions);
        Assert.NotNull(row.TransferProof);
        File.Delete(source);

        var initial = Assert.Single((await client.PrepareRunAsync(request, ct)).Plans);
        var review = await client.ChangeReviewDirectionsAsync(new(initial.PlanPath, [], initial.PlanRevision,
            [new(".", true, nameof(TwoWayChoice.TwoWay))]), ct);
        Assert.Equal("Delete", Assert.Single(review.Actions).Type);
        var jobCount = (await host.JobStore.ListJobsAsync(ct)).Count;
        await host.JobStore.WriteReportAsync(copied, "report.json", published with
        {
            Actions = [row with { TransferProof = null }]
        }, new JsonReportWriter(), ct);
        var stale = await Assert.ThrowsAsync<HttpRequestException>(() => SubmitAsync(review));
        Assert.Contains("two-way-review-stale", stale.Message);
        Assert.Equal(jobCount, (await host.JobStore.ListJobsAsync(ct)).Count);
        Assert.Equal("verified", await File.ReadAllTextAsync(survivor, ct));

        // With identical proof restored, the original captured approval still applies.
        await File.WriteAllTextAsync(reportPath, originalReport, ct);
        var completed = await RunAsync(review);
        Assert.Equal(JobStatus.Completed, completed.Metadata.Status);
        Assert.False(File.Exists(survivor));

        async Task<SubmitResultDto> SubmitAsync(PlanResultDto plan)
        {
            var durable = await new JsonSyncPlanReader().ReadAsync(plan.PlanPath, ct);
            var safety = new SuspiciousBatchPlanSafetyGuard().Assess(durable);
            return await client.SubmitAsync(new SubmitDto(plan.PlanPath, safety.IsBlocked, "saved", "Saved",
                pair.Id, plan.PlanRevision, safety.IsBlocked ? PlanRevision.ComputeSafetyAssessment(safety) : null, Guid.NewGuid()), ct);
        }

        async Task<JobHandle> RunAsync(PlanResultDto plan)
        {
            var submitted = await SubmitAsync(plan);
            while (!(await host.JobStore.ListJobsAsync(ct)).Any(job =>
                       job.RunId == submitted.RunId && JobStatuses.IsTerminal(job.Status)))
                await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
            return await host.JobStore.LoadJobAsync(submitted.RunId, ct);
        }
    }

    [Fact]
    public async Task ReviewTwoWayUsesTheLatestVerifiedOneWayCopyForEachFile()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "HistoryLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "HistoryRight"));
        Directory.CreateDirectory(left);
        var files = new[] { "left.txt", "right.txt", "both.txt", "missing.txt", "missing-right.txt", "changed-survivor.txt" };
        foreach (var file in files)
            await File.WriteAllTextAsync(Path.Combine(left, file), "first shared version", ct);
        await SaveProfileAsync(client, "review-history", "Review history", left, right);

        var request = new RunPreparationRequestDto("Review history",
            [new("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Checksum")],
            JobDefinitionName: "review-history");
        var firstCopy = await SubmitAndWaitAsync(Assert.Single((await client.PrepareRunAsync(request, ct)).Plans));
        Assert.Null(firstCopy.BaselineGeneration);
        Assert.Equal(files.Length, firstCopy.Summary.Finalized);
        Assert.True(Directory.Exists(right));
        var fileSystem = new SystemFileSystem();
        var expectedRoots = new VerifiedCopyRoots(fileSystem.ObserveSyncRoot(left), fileSystem.ObserveSyncRoot(right));
        Assert.All(firstCopy.Actions, action => Assert.Equal(expectedRoots, action.VerifiedCopyRoots));

        var displaced = left + "-original";
        Directory.Move(left, displaced);
        Directory.CreateDirectory(left);
        var replacedRootReview = await ReviewTwoWayAsync();
        var replacedRootFiles = replacedRootReview.Actions.Where(action => !action.IsTwoWayDirectory).ToArray();
        Assert.Equal(files.Length, replacedRootFiles.Length);
        Assert.All(replacedRootFiles, action => Assert.True(action.NeedsResolution));
        Directory.Delete(left);
        Directory.Move(displaced, left);

        await File.WriteAllTextAsync(Path.Combine(left, "left.txt"), "second shared version is longer", ct);
        var secondCopy = await SubmitAndWaitAsync(Assert.Single((await client.PrepareRunAsync(request, ct)).Plans));
        Assert.Null(secondCopy.BaselineGeneration);
        Assert.Equal("left.txt", Assert.Single(secondCopy.Actions).RelativePath);
        var unrelated = await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = Guid.NewGuid().ToString("N"), JobDefinitionId = "different-definition",
            LeftRoot = left, RightRoot = right, SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum, GeneratedAt = DateTimeOffset.UtcNow, Actions = []
        }, cancellationToken: ct, folderPairId: "pair-1");
        await host.JobStore.UpdateStatusAsync(unrelated, JobStatus.Completed, ct);

        // The left file matches the older copy. The newest verified version is still on the right.
        await File.WriteAllTextAsync(Path.Combine(left, "left.txt"), "first shared version", ct);
        await File.WriteAllTextAsync(Path.Combine(right, "right.txt"), "right edited the original", ct);
        await File.WriteAllTextAsync(Path.Combine(left, "both.txt"), "left edited it", ct);
        await File.WriteAllTextAsync(Path.Combine(right, "both.txt"), "right edited it differently", ct);
        await File.WriteAllTextAsync(Path.Combine(left, "no-history.txt"), "no prior copy for this path", ct);
        await File.WriteAllTextAsync(Path.Combine(right, "no-history.txt"), "first shared version", ct);
        File.Delete(Path.Combine(left, "missing.txt"));
        File.Delete(Path.Combine(right, "missing-right.txt"));
        File.Delete(Path.Combine(left, "changed-survivor.txt"));
        var changedSurvivor = Path.Combine(right, "changed-survivor.txt");
        var verifiedWriteTime = File.GetLastWriteTimeUtc(changedSurvivor);
        await File.WriteAllTextAsync(changedSurvivor, "survivor was edited!", ct);
        File.SetLastWriteTimeUtc(changedSurvivor, verifiedWriteTime.AddMinutes(1));
        var review = await ReviewTwoWayAsync();
        AssertDirection("left.txt", EndpointSide.Left);
        AssertDirection("right.txt", EndpointSide.Right);
        Assert.True(review.Actions.Single(action => action.RelativePath == "both.txt").NeedsResolution);
        AssertRemoval("missing.txt", EndpointSide.Left);
        AssertRemoval("missing-right.txt", EndpointSide.Right);
        Assert.True(review.Actions.Single(action => action.RelativePath == "changed-survivor.txt").NeedsResolution);
        Assert.True(review.Actions.Single(action => action.RelativePath == "no-history.txt").NeedsResolution);
        Assert.Equal("second shared version is longer", await File.ReadAllTextAsync(Path.Combine(right, "left.txt"), ct));
        Assert.True(File.Exists(Path.Combine(right, "missing.txt")));

        // The persisted evidence also works when reopening Review for another choice and at admission.
        review = await client.ChangeReviewDirectionsAsync(new(review.PlanPath, [], review.PlanRevision,
            [new("both.txt", false, nameof(TwoWayChoice.LeftToRight)),
             new("missing-right.txt", false, nameof(TwoWayChoice.LeftToRight)),
             new("changed-survivor.txt", false, nameof(TwoWayChoice.RightToLeft)),
             new("no-history.txt", false, nameof(TwoWayChoice.LeftToRight))]), ct);
        AssertDirection("left.txt", EndpointSide.Left);
        AssertDirection("right.txt", EndpointSide.Right);
        AssertRemoval("missing.txt", EndpointSide.Left);
        Assert.DoesNotContain(review.Actions, action => action.NeedsResolution);
        var synced = await SubmitAndWaitAsync(review);
        Assert.NotNull(synced.BaselineGeneration);
        Assert.Equal("first shared version", await File.ReadAllTextAsync(Path.Combine(right, "left.txt"), ct));
        Assert.Equal("right edited the original", await File.ReadAllTextAsync(Path.Combine(left, "right.txt"), ct));
        Assert.False(File.Exists(Path.Combine(right, "missing.txt")));
        Assert.Equal("first shared version", await File.ReadAllTextAsync(Path.Combine(right, "missing-right.txt"), ct));
        Assert.Equal("survivor was edited!", await File.ReadAllTextAsync(Path.Combine(left, "changed-survivor.txt"), ct));

        async Task<PlanResultDto> ReviewTwoWayAsync()
        {
            var initial = Assert.Single((await client.PrepareRunAsync(request, ct)).Plans);
            return await client.ChangeReviewDirectionsAsync(new(initial.PlanPath, [], initial.PlanRevision,
                [new(".", true, nameof(TwoWayChoice.TwoWay))]), ct);
        }

        void AssertRemoval(string name, EndpointSide missingSide)
        {
            var action = Assert.Single(review.Actions, action => action.RelativePath == name);
            Assert.Equal(nameof(SyncActionType.Delete), action.Type);
            Assert.Equal(missingSide.ToString(), action.ReviewedSourceSide);
            Assert.False(action.NeedsResolution);
        }

        void AssertDirection(string name, EndpointSide side)
        {
            var action = Assert.Single(review.Actions, action => action.RelativePath == name);
            Assert.Equal(nameof(SyncActionType.CopyOverwrite), action.Type);
            Assert.Equal(side.ToString(), action.ReviewedSourceSide);
            Assert.Equal(nameof(TwoWayChoice.TwoWay), action.TwoWayChoice);
        }

        async Task<RunReport> SubmitAndWaitAsync(PlanResultDto planReview)
        {
            var plan = await new JsonSyncPlanReader().ReadAsync(planReview.PlanPath, ct);
            var safety = new SuspiciousBatchPlanSafetyGuard().Assess(plan);
            var submitted = await client.SubmitAsync(new SubmitDto(planReview.PlanPath, safety.IsBlocked, "review-history",
                "Review history", "pair-1", planReview.PlanRevision,
                safety.IsBlocked ? PlanRevision.ComputeSafetyAssessment(safety) : null, Guid.NewGuid()), ct);
            while (!(await host.JobStore.ListJobsAsync(ct)).Any(job =>
                       job.RunId == submitted.RunId && JobStatuses.IsTerminal(job.Status)))
                await Task.Delay(TimeSpan.FromMilliseconds(20), ct);

            var report = Assert.IsType<RunReport>(await client.GetReportAsync(submitted.RunId, ct));
            Assert.True(report.TerminalStatus == JobStatus.Completed,
                string.Join(Environment.NewLine, report.Actions.Select(action => action.Message).Append(report.BaselineFailure)));
            return report;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("content")]
    public async Task PreparationPublishesDeepWaitsUntilTheLastLockedCounterpartIsReleased(string contents)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock());
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "LockLeft")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "LockRight")).FullName;
        foreach (var root in new[] { left, right })
        {
            await File.WriteAllTextAsync(Path.Combine(root, "first.dat"), contents, ct);
            await File.WriteAllTextAsync(Path.Combine(root, "second.dat"), contents, ct);
        }
        await SaveProfileAsync(client, "deep-wait", "Deep wait", left, right);
        string id;
        using (File.Open(Path.Combine(left, "second.dat"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            using (File.Open(Path.Combine(left, "first.dat"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                id = (await client.StartRunPreparationTaskAsync(new RunPreparationRequestDto("Deep wait",
                    [new("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Checksum")],
                    JobDefinitionName: "deep-wait"), ct)).TaskId;
                await ExpectWaitAsync(true);
            }
            await ExpectWaitAsync(false);
        }
        var finished = await WaitForWizardTaskAsync(client, id);
        Assert.Equal("Succeeded", finished.Status);
        Assert.Null(finished.PreparationSnapshot?.FileWait);
        Assert.Empty(Assert.Single(finished.RunPreparationResult!.Plans).Actions);

        async Task ExpectWaitAsync(bool firstLocked)
        {
            while (true)
            {
                var task = Assert.IsType<WizardTaskDto>(await client.GetWizardTaskAsync(id, ct));
                Assert.True(task.Status is "Running" or "Queued", task.ErrorMessage ?? task.Status);
                if (task.PreparationSnapshot?.FileWait is { } wait &&
                    wait.Contains("second.dat", StringComparison.Ordinal) &&
                    wait.Contains("first.dat", StringComparison.Ordinal) == firstLocked)
                    return;
                await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
            }
        }
    }

    [Fact]
    public async Task WizardTask_RunPreparationTask_ReturnsPlansAndPairResultsAfterHttpRoundTrip()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "PrepareTaskLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "PrepareTaskRight"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "new.txt"), "new file");
        await SaveProfileAsync(client, "prepare-task", "Prepare task", left, right);

        var started = await client.StartRunPreparationTaskAsync(new RunPreparationRequestDto(
            JobName: "Prepare task",
            FolderPairs:
            [
                new RunPreparationFolderPairDto(
                    "pair-1",
                    "Pair 1",
                    IsEnabled: true,
                    left,
                    right,
                    LeftEndpointId: null,
                    RightEndpointId: null,
                    "OneWayLeftToRight",
                    "Checksum")
            ],
            JobDefinitionName: "prepare-task"));

        var completed = await WaitForWizardTaskAsync(client, started.TaskId);

        Assert.Equal("Succeeded", completed.Status);
        Assert.NotNull(completed.RunPreparationResult);
        var result = completed.RunPreparationResult!;
        Assert.True(result.Snapshot.Status == "Succeeded",
            $"Preparation ended as {result.Snapshot.Status}. " +
            string.Join(" ", result.Preflight.Issues.Select(issue => issue.Message)
                .Concat(result.PairResults.Select(pair => pair.FailureMessage))));
        var plan = Assert.Single(result.Plans);
        Assert.True(File.Exists(plan.PlanPath));
        var pairResult = Assert.Single(result.PairResults);
        Assert.Equal("pair-1", pairResult.FolderPairId);
        Assert.Equal("Planned", pairResult.Status);
        Assert.NotNull(pairResult.Plan);
    }

    [Fact]
    public async Task WizardTask_RestartRetriesLockedPreparationLedger()
    {
        using var root = new TempDirectory();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = limit.Token;
        const string id = "unsettled";
        const string operation = "prep-locked";
        string ledger;
        await using (var first = await OrchestratorHttpHostFixture.StartAsync(retainedState: root))
        {
            first.WizardTaskStore.Save(new WizardTaskDto(id, "RunPreparation", "Running",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, new("Preparing", 0, 0, 0, null),
                null, null, null, JobDefinitionName: "original"));
            var controls = Assert.IsAssignableFrom<IPreparationControlStore>(first.WizardTaskStore);
            controls.SavePreparationControls([new(id, null, [new("firebird", operation)])]);
            ledger = Path.Combine(first.ScratchFolder, "Tasks", "preparation-controls.json");
        }
        using var handle = File.Open(ledger, FileMode.Open, FileAccess.Read, FileShare.None);
        await using var restart = await OrchestratorHttpHostFixture.StartAsync(
            retainedState: root, orchestrationClock: new SystemClock(), enablePreparationControls: true);
        while (restart.RecoveryStatus.Snapshot.Status != "failed") await Task.Delay(20, ct);
        var controlPath = EndpointJobLayout.ControlRequestPath(restart.EndpointJobRoots["firebird"], operation);
        Assert.False(File.Exists(controlPath));
        using var client = new HttpOrchestratorControlClient(restart.BaseAddress);
        await client.ListJobsAsync(ct);
        handle.Dispose();
        while (restart.WizardTaskStore.Read(id)?.Status != "Cancelled") await Task.Delay(20, ct);
        Assert.True(File.Exists(controlPath));
        var store = Assert.IsAssignableFrom<IPreparationControlStore>(restart.WizardTaskStore);
        Assert.Empty(store.ReadPreparationControls());
    }

    [Fact]
    public async Task WizardTask_CommittedReviewCannotBeReusedBeforeReconciliation()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "From")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(host.JobsRoot, "..", "To")).FullName;
        await File.WriteAllTextAsync(Path.Combine(left, "file.txt"), "contents", ct);
        const string name = "draft";
        await SaveProfileAsync(client, name, name, left, right, compareMode: "Fast");
        var plan = Assert.Single((await client.PrepareRunAsync(new(name,
            [new("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Fast")],
            JobDefinitionName: name), ct)).Plans);
        var run = new SubmitDto(plan.PlanPath, false, name, name, "pair-1", plan.PlanRevision, null, Guid.NewGuid());
        var receipt = await client.SubmitAsync(run, ct);
        while (!(await host.JobStore.ListJobsAsync(ct)).Any(j => j.RunId == receipt.RunId && j.Status == JobStatus.Completed))
            await Task.Delay(20, ct);
        var task = Assert.Single(host.WizardTaskStore.Inspect(ct));
        Assert.NotNull(task.Review?.AdmissionId);
        // Replay the restart boundary after commit, before the background owner has saved closure.
        void RestoreBoundary() => host.WizardTaskStore.Save(task with { Review = task.Review! with { Closed = null } });
        RestoreBoundary();
        var duplicate = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SubmitAsync(run with { RequestId = Guid.NewGuid() }, ct));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, duplicate.StatusCode);
        RestoreBoundary();
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SavePlanApprovalsAsync(new(plan.PlanPath, [], plan.PlanRevision), ct));
        Assert.Equal(receipt, await client.SubmitAsync(run, ct));
        Assert.Single(await host.JobStore.ListJobsAsync(ct));
    }

    [Fact]
    public async Task WizardTask_BusyAtRestartCannotBeOmittedOrSuperseded()
    {
        using var root = new TempDirectory();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        const string id = "unsettled";
        string path;
        await using (var first = await OrchestratorHttpHostFixture.StartAsync(retainedState: root))
        {
            using var client = new HttpOrchestratorControlClient(first.BaseAddress);
            await SaveProfileAsync(client, "other", "Other", @"C:\Left", @"H:\Right");
            first.WizardTaskStore.Save(new WizardTaskDto(id, "RunPreparation", "Running",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, new("Preparing", 0, 0, 0, null),
                null, null, null, JobDefinitionName: "original"));
            path = Path.Combine(first.ScratchFolder, "Tasks", id, "task.json");
        }
        var original = await File.ReadAllTextAsync(path, ct);
        using var handle = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        await using var restart = await OrchestratorHttpHostFixture.StartAsync(
            retainedState: root, orchestrationClock: new SystemClock(), enablePreparationControls: true);
        using var second = new HttpOrchestratorControlClient(restart.BaseAddress);
        while (restart.RecoveryStatus.Snapshot.Status is "not-started" or "recovering")
            await Task.Delay(20, ct);
        Assert.Equal("failed", restart.RecoveryStatus.Snapshot.Status);
        async Task Unavailable(string code)
        {
            var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
                second.StartDeepVerificationTaskAsync(new("other"), ct));
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, error.StatusCode);
            Assert.Contains(code, error.Message);
            var list = await Assert.ThrowsAsync<HttpRequestException>(() => second.ListWizardTasksAsync(ct));
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, list.StatusCode);
            await using var gate = await restart.SetupGate.EnterAsync(ct);
        }
        await Unavailable("file-busy");
        handle.Dispose();
        await File.WriteAllTextAsync(path, "{", ct);
        await Unavailable("preparation-record-unavailable");
        File.Delete(path);
        await Unavailable("preparation-record-unavailable");
        await File.WriteAllTextAsync(path, original, ct);
        while (restart.RecoveryStatus.Snapshot.Status != "complete")
            await Task.Delay(30, ct);
        var recovered = Assert.Single(await second.ListWizardTasksAsync(ct));
        Assert.Equal(id, recovered.TaskId);
        Assert.Equal("Cancelled", recovered.Status);
    }

    [Fact]
    public async Task WizardTask_RunPreparation_RejectsStartWhileSameJobIsShuttingDown()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var saved = await SaveProfileAsync(client, "prepare", "Prepare", @"C:\Left", @"C:\Right");

        host.WizardTaskStore.Save(new WizardTaskDto(
            TaskId: "wiz-cancelling",
            Kind: "RunPreparation",
            Status: "Cancelling",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto("Cancelling...", 0, 0, 0, null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            JobDefinitionName: "prepare", JobDefinitionId: saved.DefinitionId));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.StartRunPreparationTaskAsync(
            new RunPreparationRequestDto(
                JobName: "Prepare",
                FolderPairs:
                [
                    new RunPreparationFolderPairDto(
                        "pair-1",
                        "Pair 1",
                        IsEnabled: true,
                        @"C:\Left",
                        @"C:\Right",
                        LeftEndpointId: null,
                        RightEndpointId: null,
                        "OneWayLeftToRight",
                        "Checksum")
                ],
                JobDefinitionName: "prepare")));

        Assert.Equal(System.Net.HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Contains("job-not-ready", ex.Message);
        Assert.Contains("shutting down", ex.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WizardTask_DeepVerification_WritesReportsAndResultPaths(bool storedFlag)
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "VerifyLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "VerifyRight"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "same.txt"), "same");
        await File.WriteAllTextAsync(Path.Combine(right, "same.txt"), "same");
        await File.WriteAllTextAsync(Path.Combine(left, "different.txt"), "left");
        await File.WriteAllTextAsync(Path.Combine(right, "different.txt"), "right");

        var saved = await client.SaveProfileAsync(new SaveProfileRequestDto(
            "verify-profile",
            new ProfileDto(
                SchemaVersion: "1",
                Id: "verify-profile",
                Name: "Verify Profile",
                FolderPairs:
                [
                    new FolderPairDto(
                        "pair-1", "Pair 1", true,
                        left, right,
                        null, null,
                        "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                        "Ignore", "LeaveUnresolved")
                ],
                Endpoints: [])));

        var profilePath = Path.Combine(host.ProfilesFolder, "verify-profile.profile.json");
        var persisted = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(profilePath))!;
        persisted["folderPairs"]![0]!["isEnabled"] = storedFlag;
        var original = persisted.ToJsonString();
        await File.WriteAllTextAsync(profilePath, original);

        var stale = await Assert.ThrowsAsync<HttpRequestException>(() => client.StartDeepVerificationTaskAsync(
            new DeepVerificationRequestDto("verify-profile", "deleted-definition")));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, stale.StatusCode);

        var started = await client.StartDeepVerificationTaskAsync(new DeepVerificationRequestDto("verify-profile", saved.DefinitionId));
        Assert.Equal("DeepVerification", started.Kind);
        Assert.Equal("verify-profile", started.JobDefinitionName);
        Assert.Equal(saved.DefinitionId, started.JobDefinitionId);

        var completed = await WaitForWizardTaskAsync(client, started.TaskId);

        Assert.True(
            string.Equals("Succeeded", completed.Status, StringComparison.Ordinal),
            completed.ErrorMessage ?? $"Task status was {completed.Status}.");
        Assert.Equal("verify-profile", completed.JobDefinitionName);
        Assert.Equal(saved.DefinitionId, completed.JobDefinitionId);
        Assert.NotNull(completed.DeepVerificationResult);
        Assert.Equal(1, completed.DeepVerificationResult!.Problems);
        Assert.Equal(1, completed.DeepVerificationResult.PairCount);
        Assert.Equal(1, completed.DeepVerificationResult.Mismatched);
        Assert.Equal(original, await File.ReadAllTextAsync(profilePath));
        Assert.Contains("different.txt", await File.ReadAllTextAsync(completed.DeepVerificationResult.JsonReportPath));
        Assert.Contains("different.txt", await File.ReadAllTextAsync(completed.DeepVerificationResult.MarkdownReportPath));
        Assert.True(File.Exists(completed.DeepVerificationResult.MarkdownReportPath));
        Assert.True(File.Exists(completed.DeepVerificationResult.JsonReportPath));
        Assert.StartsWith(host.DeepVerificationRoot, completed.DeepVerificationResult.OutputFolder, StringComparison.OrdinalIgnoreCase);
        using var downloaded = new MemoryStream();
        await client.DownloadDeepVerificationMarkdownAsync(started.TaskId, downloaded);
        Assert.Equal(await File.ReadAllTextAsync(completed.DeepVerificationResult.MarkdownReportPath),
            System.Text.Encoding.UTF8.GetString(downloaded.ToArray()).TrimStart('\ufeff'));

        File.Delete(completed.DeepVerificationResult.MarkdownReportPath);
        var missing = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.DownloadDeepVerificationMarkdownAsync(started.TaskId, downloaded));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WizardTask_CancellingWaitsForActiveEndpointHashToStop(bool deepVerification)
    {
        var hash = new CancellationGatedHashCalculator();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, enablePreparationControls: true, endpointHash: hash);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "CancelLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "CancelRight"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "same.txt"), "same", timeout.Token);
        await File.WriteAllTextAsync(Path.Combine(right, "same.txt"), "same", timeout.Token);
        await SaveProfileAsync(client, "cancel-profile", "Cancel profile", left, right);

        try
        {
            var started = deepVerification
                ? await client.StartDeepVerificationTaskAsync(new DeepVerificationRequestDto("cancel-profile"), timeout.Token)
                : await client.StartRunPreparationTaskAsync(new RunPreparationRequestDto(
                    JobName: "Cancel profile",
                    FolderPairs:
                    [
                        new RunPreparationFolderPairDto(
                            "pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Checksum")
                    ],
                    JobDefinitionName: "cancel-profile"), timeout.Token);

            await hash.Started.Task.WaitAsync(timeout.Token);
            Assert.Equal("Cancelling", (await client.CancelWizardTaskAsync(started.TaskId, timeout.Token)).Status);
            await hash.CancellationObserved.Task.WaitAsync(timeout.Token);
            Assert.Equal("Cancelling", (await client.GetWizardTaskAsync(started.TaskId, timeout.Token))?.Status);

            hash.AllowExit.TrySetResult();
            var completed = await WaitForWizardTaskAsync(client, started.TaskId);

            Assert.Equal("Cancelled", completed.Status);
            Assert.Null(completed.RunPreparationResult);
            Assert.Null(completed.DeepVerificationResult);
        }
        finally
        {
            hash.AllowExit.TrySetResult();
        }
    }

    [Fact]
    public async Task WizardTask_CancelStopsReachableEndpointWhilePeerReconnects()
    {
        var startEndpoints = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, endpointStartGate: startEndpoints.Task,
            startWithAegisUnavailable: true, enablePreparationControls: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "ReconnectLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "ReconnectRight"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await SaveProfileAsync(client, "reconnect-profile", "Reconnect profile", left, right);

        try
        {
            var started = await client.StartDeepVerificationTaskAsync(
                new DeepVerificationRequestDto("reconnect-profile"), token);
            var store = Assert.IsAssignableFrom<IPreparationControlStore>(host.WizardTaskStore);
            var firebirdRoot = host.EndpointJobRoots["firebird"];
            string sourceOperationId;
            while (true)
            {
                var operations = store.ReadPreparationControls().SingleOrDefault(task => task.TaskId == started.TaskId);
                if (operations is { Targets.Count: 2 })
                {
                    sourceOperationId = Assert.Single(operations.Targets, target => target.EndpointId == "firebird").OperationId;
                    var queued = Path.Combine(EndpointJobLayout.Incoming(firebirdRoot),
                        EndpointJobLayout.EndpointWorkRequestFileName(sourceOperationId));
                    if (File.Exists(queued))
                        break;
                }
                await Task.Delay(20, token);
            }

            Assert.Equal("Cancelling", (await client.CancelWizardTaskAsync(started.TaskId, token)).Status);
            var controlPath = EndpointJobLayout.ControlRequestPath(firebirdRoot, sourceOperationId);
            while (!File.Exists(controlPath))
                await Task.Delay(20, token);
            startEndpoints.TrySetResult();

            var stopped = EndpointJobLayout.CompletedEndpointWorkResultPath(firebirdRoot, sourceOperationId);
            while (!File.Exists(stopped))
                await Task.Delay(20, token);
            Assert.Equal(EndpointOperationStatus.Cancelled, (await new JsonEndpointWorkArtifactStore().ReadResultAsync(stopped, token)).Status);
            Assert.Equal("Cancelling", (await client.GetWizardTaskAsync(started.TaskId, token))?.Status);

            File.Delete(host.EndpointJobRoots["aegis"]);
            var completed = await WaitForWizardTaskAsync(client, started.TaskId);
            Assert.Equal("Cancelled", completed.Status);
        }
        finally
        {
            startEndpoints.TrySetResult();
        }
    }

    // Supplies cancellation gated hash calculator state for orchestrator engine HTTP contract.
    private sealed class CancellationGatedHashCalculator : IHashCalculator
    {
        public string AlgorithmName => "SHA-256";
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowExit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<HashOutcome> ComputeAsync(
            string absolutePath, CancellationToken cancellationToken = default, IProgress<HashProgress>? progress = null)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("The hash gate completed without cancellation.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CancellationObserved.TrySetResult();
                await AllowExit.Task;
                throw;
            }
        }
    }

    [Fact]
    public async Task WizardTask_ClearCompleted_RemovesTerminalRecordsOnly()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var leftManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "clear-left.manifest.jsonl"),
            "L",
            ("a.txt", "alpha"));
        var rightManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "clear-right.manifest.jsonl"),
            "R");

        var completed = await client.StartPlanTaskAsync(new PlanRequestDto(
            leftManifest,
            rightManifest,
            "OneWayLeftToRight",
            "Checksum"));
        completed = await WaitForWizardTaskAsync(client, completed.TaskId);
        Assert.True(
            string.Equals("Succeeded", completed.Status, StringComparison.Ordinal),
            completed.ErrorMessage ?? $"Task status was {completed.Status}.");
        Assert.NotNull(completed.PlanResult);
        Assert.True(File.Exists(completed.PlanResult!.PlanPath));

        var running = new WizardTaskDto(
            "manual-running",
            "RunPreparation",
            "Running",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            new WizardTaskProgressDto("Preparing run...", 0, 0, 0, null),
            null,
            null,
            null);
        var runningFolder = Path.Combine(host.ScratchFolder, "Tasks", running.TaskId);
        Directory.CreateDirectory(runningFolder);
        await File.WriteAllTextAsync(
            Path.Combine(runningFolder, "task.json"),
            JsonSerializer.Serialize(running, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            }));

        var deleted = await client.ClearCompletedWizardTasksAsync();

        Assert.True(deleted >= 1);
        Assert.Null(await client.GetWizardTaskAsync(completed.TaskId));
        Assert.NotNull(await client.GetWizardTaskAsync(running.TaskId));
        Assert.False(File.Exists(completed.PlanResult.PlanPath));
    }

    [Fact]
    public async Task WizardTask_ClearAll_RequiresSettlementBeforeClearingRecords()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var leftManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "clear-all-left.manifest.jsonl"),
            "L",
            ("a.txt", "alpha"));
        var rightManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "clear-all-right.manifest.jsonl"),
            "R");

        var completed = await client.StartPlanTaskAsync(new PlanRequestDto(
            leftManifest,
            rightManifest,
            "OneWayLeftToRight",
            "Checksum"));
        completed = await WaitForWizardTaskAsync(client, completed.TaskId);
        Assert.True(
            string.Equals("Succeeded", completed.Status, StringComparison.Ordinal),
            completed.ErrorMessage ?? $"Task status was {completed.Status}.");
        Assert.NotNull(completed.PlanResult);
        Assert.True(File.Exists(completed.PlanResult!.PlanPath));

        var manual = new WizardTaskDto(
            "manual-running",
            "RunPreparation",
            "Running",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            new WizardTaskProgressDto("Preparing run...", 0, 0, 0, null),
            null,
            null,
            null);
        var runningFolder = Path.Combine(host.ScratchFolder, "Tasks", manual.TaskId);
        Directory.CreateDirectory(runningFolder);
        await File.WriteAllTextAsync(
            Path.Combine(runningFolder, "task.json"),
            JsonSerializer.Serialize(manual, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            }));

        var blocked = await Assert.ThrowsAsync<HttpRequestException>(() => client.ClearWizardTasksAsync());
        Assert.Equal(System.Net.HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.True(File.Exists(completed.PlanResult.PlanPath));
        Assert.Equal("Running", (await client.GetWizardTaskAsync(manual.TaskId))!.Status);
        host.WizardTaskStore.Save(manual with { Status = "Cancelled", CompletedAt = DateTimeOffset.UtcNow });
        var deleted = await client.ClearWizardTasksAsync();

        Assert.True(deleted >= 2);
        Assert.Empty(await client.ListWizardTasksAsync());
        Assert.False(File.Exists(completed.PlanResult.PlanPath));
    }

    [Fact]
    public async Task WizardTask_ClearAll_PreservesUnknownLookalikesAndReferencedPlans()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var referencedPlan = Path.Combine(host.ScratchFolder, "referenced.plan.json");
        var orphanPlan = Path.Combine(host.ScratchFolder, "orphan.plan.json");
        var orphanManifest = Path.Combine(host.ScratchFolder, "orphan.manifest.jsonl");
        await File.WriteAllTextAsync(referencedPlan, "{}");
        await File.WriteAllTextAsync(orphanPlan, "{}");
        await File.WriteAllTextAsync(orphanManifest, "{}");
        await SubmitProtocol.WriteAsync(
            new SubmitRequest
            {
                RunId = "referenced-run",
                PlanPath = referencedPlan,
                SubmittedAt = DateTimeOffset.UtcNow
            },
            host.SubmitFolder);

        var deleted = await client.ClearWizardTasksAsync();

        Assert.Equal(0, deleted);
        Assert.True(File.Exists(referencedPlan));
        Assert.True(File.Exists(orphanPlan));
        Assert.True(File.Exists(orphanManifest));
    }

    [Fact]
    public async Task Plan_FromTwoManifests_ProducesExpectedActionCounts()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var leftManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "left.manifest.jsonl"),
            "Left",
            ("a.txt", "alpha"),
            ("b.txt", "beta"));
        var rightManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "right.manifest.jsonl"),
            "Right");

        var planResult = await client.PlanAsync(new PlanRequestDto(
            LeftManifestPath: leftManifest,
            RightManifestPath: rightManifest,
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum"));

        Assert.True(File.Exists(planResult.PlanPath));
        Assert.Equal(2, planResult.TotalActions);
        Assert.Equal(2, planResult.CopyNew);
        Assert.Equal(0, planResult.CopyOverwrite);
        Assert.Equal(2, planResult.Actions.Count);
    }

    [Fact]
    public async Task PlanApprovals_PersistsUserChoicesIntoPlanArtifact()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var leftManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "approval-left.manifest.jsonl"),
            "ApprovalLeft",
            ("a.txt", "alpha"));
        var rightManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "approval-right.manifest.jsonl"),
            "ApprovalRight");
        var plan = await client.PlanAsync(new PlanRequestDto(
            leftManifest, rightManifest, "OneWayLeftToRight", "Checksum"));

        var updated = await client.SavePlanApprovalsAsync(new PlanApprovalRequestDto(
            plan.PlanPath,
            [new PlanActionApprovalDto(plan.Actions[0].ActionId, "Ignore")],
            plan.PlanRevision));

        Assert.Equal("Ignore", Assert.Single(updated.Actions).Approval);
        Assert.NotEqual(plan.PlanPath, updated.PlanPath);
        Assert.NotEqual(plan.PlanRevision, updated.PlanRevision);
        var reloaded = await new JsonSyncPlanReader().ReadAsync(updated.PlanPath);
        Assert.Equal(PlanActionApproval.Ignore, Assert.Single(reloaded.Actions).Approval);
        var reviewed = await new JsonSyncPlanReader().ReadAsync(plan.PlanPath);
        Assert.Equal(PlanActionApproval.Process, Assert.Single(reviewed.Actions).Approval);
    }

    [Fact]
    public async Task Mirror_RetainedItemKeepsItsParents()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = Path.Combine(host.ScratchFolder, "mirror-left");
        var right = Path.Combine(host.ScratchFolder, "mirror-right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(Path.Combine(right, "extra", "nested"));
        var retained = Path.Combine(right, "extra", "nested", "keep.txt");
        await File.WriteAllTextAsync(retained, "keep the receiver's file", ct);
        await File.WriteAllTextAsync(Path.Combine(left, "copy.txt"), "copy from source", ct);
        await SaveProfileAsync(client, "mirror", "Mirror", left, right, "Delete");
        var preparation = await client.PrepareRunAsync(new("Mirror",
            [new("pair-1", "Pair 1", true, left, right, null, null, "OneWayLeftToRight", "Fast", "Delete")],
            JobDefinitionName: "mirror"), ct);
        var initial = Assert.Single(preparation.Plans);
        var removal = Assert.Single(initial.Actions, item => item.Type == "Delete");

        var changed = await client.SavePlanApprovalsAsync(
            new(initial.PlanPath, [new(removal.ActionId, "Ignore")], initial.PlanRevision), ct);
        var approved = await new JsonSyncPlanReader().ReadAsync(changed.PlanPath, ct);
        var safety = new SuspiciousBatchPlanSafetyGuard().Assess(approved);
        var run = await client.SubmitAsync(new SubmitDto(changed.PlanPath, true, "mirror", "Mirror", "pair-1",
            PlanRevision.Compute(approved), PlanRevision.ComputeSafetyAssessment(safety), Guid.NewGuid()), ct);
        while (!(await host.JobStore.ListJobsAsync(ct)).Any(job => job.RunId == run.RunId && JobStatuses.IsTerminal(job.Status)))
            await Task.Delay(TimeSpan.FromMilliseconds(20), ct);

        var report = Assert.IsType<RunReport>(await client.GetReportAsync(run.RunId, ct));
        Assert.Equal(JobStatus.Completed, report.TerminalStatus);
        var keptFile = Assert.Single(report.Actions, action => action.ActionId == removal.ActionId);
        Assert.Equal(SyncActionType.Delete, keptFile.Type);
        Assert.Equal(ActionState.Skipped, keptFile.FinalState);
        var folders = report.Actions.Where(action => action.Type == SyncActionType.RemoveEmptyDirectory).ToArray();
        Assert.Equal(2, folders.Length);
        Assert.All(folders, action => Assert.Equal(ActionState.Skipped, action.FinalState));
        Assert.Equal("keep the receiver's file", await File.ReadAllTextAsync(retained, ct));
        Assert.Equal("copy from source", await File.ReadAllTextAsync(Path.Combine(right, "copy.txt"), ct));
    }

    [Fact]
    public async Task PlanApprovals_RejectsChoicesAgainstAnOlderRevision()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var left = await WriteManifestAsync(Path.Combine(host.ScratchFolder, "left.manifest.jsonl"),
            "ApprovalLeft", ("a.txt", "alpha"));
        var right = await WriteManifestAsync(Path.Combine(host.ScratchFolder, "right.manifest.jsonl"), "ApprovalRight");
        var plan = await client.PlanAsync(new PlanRequestDto(left, right, "OneWayLeftToRight", "Checksum"));
        var reader = new JsonSyncPlanReader();
        var changed = (await reader.ReadAsync(plan.PlanPath)) with { RightRoot = @"C:\Other" };
        await new JsonSyncPlanWriter().WriteAsync(changed, plan.PlanPath);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.SavePlanApprovalsAsync(
            new PlanApprovalRequestDto(plan.PlanPath,
                [new PlanActionApprovalDto(plan.Actions[0].ActionId, "Ignore")], plan.PlanRevision)));

        Assert.Contains("plan-revision-changed", error.Message);
        Assert.Equal(PlanActionApproval.Process, Assert.Single((await reader.ReadAsync(plan.PlanPath)).Actions).Approval);
    }

    [Fact]
    public async Task DestinationSpaceCheck_UsesSubmittedApprovalsAcrossPlans()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var drive = new DriveInfo(Path.GetPathRoot(host.JobsRoot)!);
        // Keep a margin for other fixtures allocating and releasing files during the HTTP call.
        var available = drive.AvailableFreeSpace;
        var perPlanBytes = available - available / 3;
        var firstPlan = Path.Combine(host.JobsRoot, "space-check-1.plan.json");
        var secondPlan = Path.Combine(host.JobsRoot, "space-check-2.plan.json");
        await WriteCopyPlanAsync(firstPlan, "space-check-1", Path.Combine(host.JobsRoot, "dest-a"), perPlanBytes);
        await WriteCopyPlanAsync(secondPlan, "space-check-2", Path.Combine(host.JobsRoot, "dest-b"), perPlanBytes);

        var blocked = await client.CheckDestinationSpaceAsync(new DestinationSpaceCheckRequestDto(
        [
            new PlanApprovalRequestDto(firstPlan, [new PlanActionApprovalDto("act-0001", "Process")]),
            new PlanApprovalRequestDto(secondPlan, [new PlanActionApprovalDto("act-0001", "Process")])
        ]));

        Assert.Contains(blocked.Issues, i => i.Code == "PREFLIGHT_INSUFFICIENT_FREE_SPACE");

        var unblocked = await client.CheckDestinationSpaceAsync(new DestinationSpaceCheckRequestDto(
        [
            new PlanApprovalRequestDto(firstPlan, [new PlanActionApprovalDto("act-0001", "Ignore")]),
            new PlanApprovalRequestDto(secondPlan, [new PlanActionApprovalDto("act-0001", "Process")])
        ]));

        Assert.DoesNotContain(unblocked.Issues, i => string.Equals(i.Severity, "Error", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Preflight_WithoutProfile_ReturnsBadRequest()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.PreflightAsync(new PreflightRequestDto(
            ProfilePath: null,
            PlanPath: null)));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task WizardTask_RunPreparation_WithoutJobDefinition_ReturnsBadRequest()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.StartRunPreparationTaskAsync(
            new RunPreparationRequestDto(
                JobName: "One-shot raw pair",
                FolderPairs:
                [
                    new RunPreparationFolderPairDto(
                        "pair-1",
                        "Pair 1",
                        IsEnabled: true,
                        @"C:\Left",
                        @"C:\Right",
                        LeftEndpointId: null,
                        RightEndpointId: null,
                        "OneWayLeftToRight",
                        "Checksum")
                ],
                JobDefinitionName: null)));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task WizardTask_RunPreparation_WithPairRootsNotInJobDefinition_ReturnsBadRequest()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        await SaveProfileAsync(client, "saved-profile", "Saved Profile", @"C:\SavedLeft", @"C:\SavedRight");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.StartRunPreparationTaskAsync(
            new RunPreparationRequestDto(
                JobName: "Raw pair wearing a profile name",
                FolderPairs:
                [
                    new RunPreparationFolderPairDto(
                        "pair-1",
                        "Pair 1",
                        IsEnabled: true,
                        @"C:\OtherLeft",
                        @"C:\OtherRight",
                        LeftEndpointId: null,
                        RightEndpointId: null,
                        "OneWayLeftToRight",
                        "Checksum")
                ],
                JobDefinitionName: "saved-profile")));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task Profiles_SaveListGet_RoundTrips()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var dto = new ProfileDto(
            SchemaVersion: "1",
            Id: "my-id",
            Name: "My Profile",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "Pair 1", true,
                    @"C:\Source", @"H:\Dest",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);

        var saved = await client.SaveProfileAsync(new SaveProfileRequestDto("test-profile", dto));

        var list = await client.ListProfilesAsync();
        Assert.Contains(list, s => s.Name == "test-profile");

        var loaded = await client.GetProfileAsync("test-profile");
        Assert.NotNull(loaded);
        Assert.True(Guid.TryParse(saved.DefinitionId, out _));
        Assert.Equal(saved.DefinitionId, loaded!.Id);
        Assert.Single(loaded.FolderPairs);
        Assert.Equal(@"C:\Source", loaded.FolderPairs[0].LeftPath);

        var edited = await client.SaveProfileAsync(new SaveProfileRequestDto(
            "test-profile", dto with { Id = "changed-by-caller" }, loaded.Revision));
        Assert.Equal(saved.DefinitionId, edited.DefinitionId);
        await client.DeleteProfileAsync("test-profile", edited.Revision);

        var recreated = await client.SaveProfileAsync(new SaveProfileRequestDto("test-profile", dto));
        Assert.NotEqual(saved.DefinitionId, recreated.DefinitionId);
        Assert.Equal(recreated.DefinitionId, (await client.GetProfileAsync("test-profile"))?.Id);
    }

    [Fact]
    public async Task Profiles_UnsupportedVersionCannotCreateOrHideTheCurrentRevision()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var ct = TestContext.Current.CancellationToken;
        const string name = "version-test";
        var saved = await SaveProfileAsync(client, name, "Original", @"C:\Left", @"H:\Right");
        var profile = Assert.IsType<ProfileDto>(await client.GetProfileAsync(name, ct));
        var foreign = profile with { SchemaVersion = "51", Name = "Unusable" };
        foreach (var request in new[] { new SaveProfileRequestDto("other", foreign), new(name, foreign, saved.Revision) })
        {
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.SaveProfileAsync(request, ct));
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, error.StatusCode);
            Assert.Contains("PROFILE_SCHEMA_UNSUPPORTED", error.Message);
        }
        Assert.Null(await client.GetProfileAsync("other", ct));
        Assert.Equal(saved.Revision, Assert.Single(await client.ListProfilesAsync(ct)).Revision);
        var original = Assert.IsType<ProfileDto>(await client.GetProfileAsync(name, ct));
        Assert.Equal(saved.Revision, original.Revision);
        Assert.Equal("Original", original.Name);
        var updated = await client.SaveProfileAsync(new(name, original with { Name = "Supported" }, saved.Revision), ct);
        Assert.Equal(updated.Revision, (await client.GetProfileAsync(name, ct))?.Revision);
    }

    [Fact]
    public async Task Profiles_GetUnknown_ReturnsNull()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var loaded = await client.GetProfileAsync("never-saved-" + Guid.NewGuid().ToString("N"));
        Assert.Null(loaded);
    }

    [Fact]
    public async Task Profiles_Delete_RemovesSavedProfile()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var dto = new ProfileDto(
            SchemaVersion: "1",
            Id: "delete-me",
            Name: "Delete Me",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "Pair 1", true,
                    @"C:\Source", @"H:\Dest",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);

        var saved = await client.SaveProfileAsync(new SaveProfileRequestDto("delete-me", dto));
        await client.DeleteProfileAsync("delete-me", saved.Revision);

        Assert.Null(await client.GetProfileAsync("delete-me"));
        Assert.DoesNotContain(await client.ListProfilesAsync(), p => p.Name == "delete-me");
        Assert.False(File.Exists(Path.Combine(host.ProfilesFolder, "delete-me.profile.json")));
    }

    [Fact]
    public async Task Profiles_ConcurrentEditorsCannotOverwriteOrDeleteTheWinningRevision()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var first = new HttpOrchestratorControlClient(host.BaseAddress);
        using var second = new HttpOrchestratorControlClient(host.BaseAddress);
        const string name = "shared-job";
        await SaveProfileAsync(first, name, "Original", @"C:\Source", @"H:\Dest");
        var firstDraft = Assert.IsType<ProfileDto>(await first.GetProfileAsync(name));
        var secondDraft = Assert.IsType<ProfileDto>(await second.GetProfileAsync(name));
        Assert.NotEmpty(firstDraft.Revision!);
        Assert.Equal(firstDraft.Revision, secondDraft.Revision);

        var results = await Task.WhenAll(
            TrySaveAsync(first, firstDraft with { Name = "First edit" }),
            TrySaveAsync(second, secondDraft with { Name = "Second edit" }));
        var winner = Assert.Single(results.OfType<SaveProfileResultDto>());
        Assert.Single(results, result => result is null);

        var conflict = await Assert.ThrowsAsync<HttpRequestException>(
            () => second.DeleteProfileAsync(name, secondDraft.Revision));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, conflict.StatusCode);

        var current = Assert.IsType<ProfileDto>(await first.GetProfileAsync(name));
        Assert.Equal(winner.Revision, current.Revision);
        Assert.Contains(current.Name, new[] { "First edit", "Second edit" });
        Assert.Equal(current.Revision, Assert.Single(await first.ListProfilesAsync()).Revision);

        await second.DeleteProfileAsync(name, current.Revision);
        Assert.Null(await first.GetProfileAsync(name));
        var staleSave = await Assert.ThrowsAsync<HttpRequestException>(
            () => first.SaveProfileAsync(new(name, current, current.Revision)));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, staleSave.StatusCode);
        Assert.Null(await first.GetProfileAsync(name));

        static async Task<SaveProfileResultDto?> TrySaveAsync(HttpOrchestratorControlClient client, ProfileDto draft)
        {
            try { return await client.SaveProfileAsync(new(name, draft, draft.Revision)); }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict) { return null; }
        }
    }

    [Fact]
    public async Task Profiles_SaveInvalidProfile_Returns400()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var dto = new ProfileDto(
            SchemaVersion: "1",
            Id: "",
            Name: "Invalid",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "Pair 1", true,
                    @"C:\Same", @"C:\Same",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SaveProfileAsync(new SaveProfileRequestDto("invalid-profile", dto)));
    }

    [Fact]
    public async Task Profiles_SaveInvalidEnum_Returns400AndLeavesExistingProfileUnchanged()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var valid = new ProfileDto(
            SchemaVersion: "1",
            Id: "strict-profile",
            Name: "Strict Profile",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "Pair 1", true,
                    @"C:\Source", @"H:\Dest",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);
        await client.SaveProfileAsync(new SaveProfileRequestDto("strict-profile", valid));

        var invalid = valid with
        {
            FolderPairs =
            [
                valid.FolderPairs[0] with { CompareMode = "Checksumm" }
            ]
        };

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SaveProfileAsync(new SaveProfileRequestDto("strict-profile", invalid)));

        Assert.Contains("invalid-profile-value", ex.Message);
        Assert.Contains("profile.folderPairs[0].compareMode", ex.Message);
        Assert.Contains("Checksumm", ex.Message);

        var loaded = await client.GetProfileAsync("strict-profile");
        Assert.NotNull(loaded);
        Assert.Equal("Checksum", loaded!.FolderPairs[0].CompareMode);
        var fileText = await File.ReadAllTextAsync(Path.Combine(host.ProfilesFolder, "strict-profile.profile.json"));
        Assert.DoesNotContain("Checksumm", fileText);
    }

    [Fact]
    public async Task Setup_ClearAll_RemovesJobsProfilesAndRunData()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        await File.WriteAllTextAsync(Path.Combine(host.SubmitFolder, "abandoned.approved-plan.json"), "{}");
        var aegisJobsRoot = host.EndpointJobRoots["aegis"];
        Directory.CreateDirectory(Path.Combine(aegisJobsRoot, "incoming"));
        await File.WriteAllTextAsync(Path.Combine(aegisJobsRoot, "incoming", "job.endpoint-work.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(host.ProfilesFolder, "photos.profile.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(host.ScratchFolder, "left.manifest.jsonl"), "{}");
        await File.WriteAllTextAsync(Path.Combine(host.ScratchFolder, "plan.plan.json"), "{}");
        var deepRun = Path.Combine(host.DeepVerificationRoot, "deep-run");
        Directory.CreateDirectory(deepRun);
        await File.WriteAllTextAsync(Path.Combine(deepRun, "deep-verification.json"), "{}");

        var job = await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = "run-to-clear",
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        });
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Completed);

        var preview = await client.PreviewClearAllDataAsync();
        var result = await client.ClearAllDataAsync(preview.Revision);

        Assert.Contains(result.Paths, p => p.Name == "Jobs" && p.DeletedEntries > 0);
        Assert.Empty(Directory.EnumerateFiles(host.SubmitFolder));
        var journal = Path.Combine(host.SubmitFolder, ".aegissync-maintenance", "cleanup", $"{result.OperationId:N}.json");
        Assert.Contains("Completed", await File.ReadAllTextAsync(journal));
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.JobsRoot));
        Assert.Empty(Directory.EnumerateFiles(aegisJobsRoot, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.ProfilesFolder));
        Assert.Equal(["left.manifest.jsonl", "plan.plan.json"],
            Directory.EnumerateFileSystemEntries(host.ScratchFolder).Select(Path.GetFileName).Order().ToArray());
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.DeepVerificationRoot));
    }

    [Fact]
    public async Task Setup_ClearAllPreview_ReturnsConcreteEntriesWithoutDeleting()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var queued = Path.Combine(host.SubmitFolder, "abandoned.approved-plan.json");
        var profile = Path.Combine(host.ProfilesFolder, "photos.profile.json");
        var firebirdIncoming = Path.Combine(host.EndpointJobRoots["firebird"], "incoming", "source.endpoint-work.json");
        await File.WriteAllTextAsync(queued, "{}");
        await File.WriteAllTextAsync(profile, "{}");
        Directory.CreateDirectory(Path.GetDirectoryName(firebirdIncoming)!);
        await File.WriteAllTextAsync(firebirdIncoming, "{}");

        var preview = await client.PreviewClearAllDataAsync();

        var entries = preview.Paths.SelectMany(p => p.Entries).Select(e => e.Path).ToArray();
        Assert.Contains(queued, entries);
        Assert.Contains(profile, entries);
        Assert.Contains(firebirdIncoming, entries);
        Assert.Contains(preview.Paths, p => p.Name == "Endpoint work (firebird)" && p.Kind == "EndpointJobsRoot");
        Assert.Contains(preview.Paths, p => p.Name == "Endpoint work (aegis)" && p.Kind == "EndpointJobsRoot");
        Assert.True(File.Exists(queued));
        Assert.True(File.Exists(profile));
        Assert.True(File.Exists(firebirdIncoming));
    }

    [Fact]
    public async Task Setup_ClearSelected_RemovesOnlyRequestedResetAreas()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var queued = Path.Combine(host.SubmitFolder, "abandoned.approved-plan.json");
        var profile = Path.Combine(host.ProfilesFolder, "photos.profile.json");
        await File.WriteAllTextAsync(queued, "{}");
        await File.WriteAllTextAsync(profile, "{}");

        var preview = await client.PreviewClearAllDataAsync(["Profiles"]);

        var previewPath = Assert.Single(preview.Paths);
        Assert.Equal("Profiles", previewPath.Kind);
        Assert.Equal(profile, Assert.Single(previewPath.Entries).Path);
        Assert.True(File.Exists(queued));

        var result = await client.ClearAllDataAsync(["Profiles"], preview.Revision);

        Assert.Contains(result.Paths, p => p.Name == "Profiles" && p.DeletedEntries == 1);
        Assert.True(File.Exists(queued));
        Assert.False(File.Exists(profile));
    }

    [Fact]
    public async Task Setup_Clear_RejectsAnEditedDirectoryAndAReusedPreview()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var source = Path.Combine(host.JobsRoot, "source");
        var destination = Path.Combine(host.JobsRoot, "destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        var sourceFile = Path.Combine(source, "source.bin");
        var destinationFile = Path.Combine(destination, "destination.bin");
        await File.WriteAllTextAsync(sourceFile, "source");
        await File.WriteAllTextAsync(destinationFile, "destination");
        var job = await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = "completed-run",
            LeftRoot = source,
            RightRoot = destination,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        });
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Completed);
        var original = await client.PreviewClearAllDataAsync(["JobsRoot"]);
        var lateReport = Path.Combine(job.JobFolder, "reports", "late.md");
        await File.WriteAllTextAsync(lateReport, "new report inside a listed directory");

        var stale = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.ClearAllDataAsync(["JobsRoot"], original.Revision));

        Assert.Contains("stale-clear-preview", stale.Message);
        Assert.True(File.Exists(lateReport));
        Assert.True(File.Exists(Path.Combine(job.JobFolder, "job.json")));
        var current = await client.PreviewClearAllDataAsync(["JobsRoot"]);
        Assert.Equal(Assert.Single(original.Paths).Entries, Assert.Single(current.Paths).Entries);
        Assert.NotEqual(original.Revision, current.Revision);

        await client.ClearAllDataAsync(["JobsRoot"], current.Revision);
        var replay = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.ClearAllDataAsync(["JobsRoot"], current.Revision));

        Assert.Contains("stale-clear-preview", replay.Message);
        Assert.False(Directory.Exists(job.JobFolder));
        Assert.Equal("source", await File.ReadAllTextAsync(sourceFile));
        Assert.Equal("destination", await File.ReadAllTextAsync(destinationFile));
    }

    [Fact]
    public async Task Setup_Clear_AnAcceptedClaimPreventsDeletionBeforeJobCreation()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var path = Path.Combine(host.ScratchFolder, "approved.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = "draft-run",
            LeftRoot = Path.Combine(host.ProfilesFolder, "left"),
            RightRoot = Path.Combine(host.ProfilesFolder, "right"),
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        }, path);
        var preview = await client.PreviewClearAllDataAsync();
        var accepted = await client.SubmitReviewedAsync(new SubmitDto(path));
        var queue = new FileSubmitQueue(host.SubmitFolder, new FileSystemJobGroupStore(host.JobsRoot, new SystemClock()));
        Assert.Equal([accepted.RunId], await queue.ListAcceptedRunIdsAsync());
        var pendingPreview = await Assert.ThrowsAsync<HttpRequestException>(() => client.PreviewClearAllDataAsync());
        Assert.Contains("accepted-work-present", pendingPreview.Message);

        var gate = new FileSetupWorkGate(host.SubmitFolder);
        Task<ClearAllDataResultDto> clear;
        ClaimedSubmitRequest claim;
        await using (await gate.EnterAsync())
        {
            clear = client.ClearAllDataAsync(preview.Revision);
            claim = Assert.IsType<ClaimedSubmitRequest>(await queue.TryClaimAsync(accepted.SubmitFile));
        }

        var conflict = await Assert.ThrowsAsync<HttpRequestException>(() => clear);
        Assert.Contains("accepted-work-present", conflict.Message);
        Assert.Empty(await host.JobStore.ListJobsAsync());
        Assert.True(File.Exists(claim.ProcessingPath));
        Assert.True(File.Exists(claim.Request.PlanPath));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Setup_Clear_SerializesAdmissionBehindTheConfirmedDeletion()
    {
        var journal = new BlockingCleanupJournal();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(cleanupJournal: journal);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var path = Path.Combine(host.ScratchFolder, "approved.plan.json");
        var plan = new SyncPlan
        {
            RunIdCandidate = "draft-run",
            LeftRoot = Path.Combine(host.ProfilesFolder, "left"),
            RightRoot = Path.Combine(host.ProfilesFolder, "right"),
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        };
        await new JsonSyncPlanWriter().WriteAsync(plan, path);
        new FileReviewArtifacts(new(host.JobsRoot, host.ScratchFolder,
            EndpointJobRootMap.FromDictionary(host.EndpointJobRoots))).Register(path, null);
        var preview = await client.PreviewClearAllDataAsync(["WizardScratch"]);

        var clear = client.ClearAllDataAsync(["WizardScratch"], preview.Revision);
        Task<SubmitResultDto> submit;
        try
        {
            await journal.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            submit = client.SubmitAsync(new SubmitDto(path, PlanRevision: PlanRevision.Compute(plan), RequestId: Guid.NewGuid()));
            Assert.NotSame(submit, await Task.WhenAny(submit, Task.Delay(100)));
        }
        finally
        {
            journal.Release.TrySetResult();
        }

        await clear;
        var rejected = await Assert.ThrowsAsync<HttpRequestException>(() => submit);

        Assert.Contains("setup-changed", rejected.Message);
        Assert.False(File.Exists(path));
        Assert.Empty(new FileSubmitQueue(host.SubmitFolder).ListPendingSubmitFiles());
    }

    [Fact]
    public async Task Setup_Clear_RecordsPartialDeletionWhenAFileIsLocked()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var locked = Path.Combine(host.ProfilesFolder, "b.profile.json");
        var cleared = Path.Combine(host.ProfilesFolder, "longer-name.profile.json");
        await File.WriteAllTextAsync(locked, "locked");
        await File.WriteAllTextAsync(cleared, "clear this first");
        var preview = await client.PreviewClearAllDataAsync(["Profiles"]);
        await using var file = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read);

        var interrupted = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.ClearAllDataAsync(["Profiles"], preview.Revision));

        Assert.Contains("clear-interrupted", interrupted.Message);
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(cleared));
        var folder = Path.Combine(host.SubmitFolder, ".aegissync-maintenance", "cleanup");
        using var record = System.Text.Json.JsonDocument.Parse(
            await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(folder, "*.json"))));
        Assert.Equal("Interrupted", record.RootElement.GetProperty("State").GetString());
        var result = Assert.Single(record.RootElement.GetProperty("Results").EnumerateArray());
        Assert.Equal(1, result.GetProperty("DeletedEntries").GetInt32());
    }

    // Holds cleanup journal work at a controlled boundary so the test can observe the in-flight state.
    private sealed class BlockingCleanupJournal : ISetupDataCleanupJournal
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task SaveAsync(SetupDataCleanupAttempt attempt, CancellationToken cancellationToken = default)
        {
            if (attempt.State == SetupDataCleanupState.InProgress && attempt.Results.Count == 0)
            {
                Started.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
        }
    }

    [Fact]
    public async Task Setup_ClearAll_RejectsActiveJobs()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = "active-job",
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        });

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.ClearAllDataAsync("preview-before-work"));

        Assert.Contains("active-jobs-present", ex.Message);
        Assert.True(Directory.Exists(Path.Combine(host.JobsRoot, "active-job")));
    }

    [Fact]
    public async Task Setup_ClearAll_RejectsActiveWizardTasks()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        host.WizardTaskStore.Save(new WizardTaskDto(
            TaskId: "wiz-running",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto("Preparing run...", 0, 0, 0, null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.ClearAllDataAsync("preview-before-work"));

        Assert.Contains("active-wizard-tasks-present", ex.Message);
        Assert.NotNull(host.WizardTaskStore.Read("wiz-running"));
    }

    private static async Task<WizardTaskDto> WaitForWizardTaskAsync(
        HttpOrchestratorControlClient client,
        string taskId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var task = await client.GetWizardTaskAsync(taskId, timeout.Token);
            Assert.NotNull(task);
            if (task!.Status is "Succeeded" or "Failed" or "Cancelled")
                return task;
            await Task.Delay(100, timeout.Token);
        }
    }

    private static async Task<string> WriteManifestAsync(
        string path,
        string root,
        params (string RelativePath, string Contents)[] files)
    {
        await using var session = new JsonlManifestWriter().Open(path);
        await session.WriteHeaderAsync(new ManifestHeader
        {
            RunId = Guid.NewGuid().ToString("N"),
            FolderPairId = "pair-1",
            RootPath = root,
            ScannedAt = DateTimeOffset.UtcNow
        });

        foreach (var file in files)
        {
            var bytes = Encoding.UTF8.GetBytes(file.Contents);
            await session.WriteFileEntryAsync(new ManifestFileEntry
            {
                RelativePath = RelativeFilePath.Parse(file.RelativePath),
                SizeBytes = bytes.Length,
                LastModifiedUtc = DateTimeOffset.UtcNow,
                ChecksumAlgorithm = "SHA-256",
                Checksum = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
            });
        }

        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = files.Length,
            TotalErrors = 0,
            CompletedAt = DateTimeOffset.UtcNow
        });
        return path;
    }

    private static Task WriteCopyPlanAsync(
        string path,
        string runId,
        string rightRoot,
        long bytes) =>
        new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = runId,
            LeftRoot = @"C:\L",
            RightRoot = rightRoot,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("payload.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = bytes
                }
            ]
        }, path);

    private static Task<SaveProfileResultDto> SaveProfileAsync(
        HttpOrchestratorControlClient client,
        string name,
        string displayName,
        string left,
        string right,
        string deletePolicy = "Ignore",
        SyncMode direction = SyncMode.OneWayLeftToRight,
        string compareMode = "Checksum") =>
        client.SaveProfileAsync(new SaveProfileRequestDto(
            name,
            new ProfileDto(
                SchemaVersion: "1",
                Id: name,
                Name: displayName,
                FolderPairs:
                [
                    new FolderPairDto(
                        "pair-1", "Pair 1", true,
                        left, right,
                        null, null,
                        direction.ToString(), compareMode, "ModifiedAndNewFilesOnly",
                        deletePolicy, "LeaveUnresolved")
                ],
                Endpoints: [])));
}
