namespace AegisSync.Infrastructure.Tests;

// Verifies file endpoint run preparation worker behavior against its callers' expectations.
public sealed class FileEndpointRunPreparationWorkerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 23, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _dir = new();
    private readonly JsonEndpointWorkArtifactStore _store = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task PrepareAsync_PublishesSignedPreparationWorkAndReadsEndpointResult()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var trust = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret");
        var paths = new EndpointPathNamespaces([new("AEGIS", @"H:\Right", @"D:\EndpointRight")]);
        var worker = BuildWorker(endpointRoot, trust, endpointPaths: paths);
        var observed = new TaskCompletionSource<EndpointWorkRequest>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = Task.Run(async () =>
        {
            var requestPath = await WaitForIncomingRequestAsync(endpointRoot, "prep-run-aegis-right-0001");
            var request = await _store.ReadRequestAsync(requestPath);
            observed.SetResult(request);

            var manifestPath = EndpointJobLayout.CompletedEndpointWorkManifestPath(
                endpointRoot,
                request.OperationId.Value);
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            await File.WriteAllTextAsync(manifestPath, "{}");
            await _store.WriteResultAsync(new EndpointWorkResult
            {
                OperationId = request.OperationId,
                EndpointId = request.EndpointId,
                Status = EndpointOperationStatus.Succeeded,
                CompletedAt = Now.AddSeconds(1),
                ManifestPath = @"E:\EndpointOnly\manifest.jsonl",
                FileCount = 1,
                ErrorCount = 0,
                TotalBytes = 12
            }, EndpointJobLayout.CompletedEndpointWorkResultPath(endpointRoot, request.OperationId.Value));
        });

        var result = await worker.PrepareAsync(Request());
        await endpoint;
        var request = await observed.Task;

        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        var manifest = Assert.Single(result.Manifests);
        Assert.Equal("pair-1", manifest.FolderPairId);
        Assert.Equal(@"D:\EndpointRight", request.RootPath);
        Assert.Equal(@"D:\EndpointRight", manifest.RootPath);
        Assert.Equal(@"H:\Right", manifest.ReviewedRootPath);
        Assert.Equal(EndpointJobLayout.CompletedEndpointWorkManifestPath(endpointRoot, request.OperationId.Value),
            manifest.ManifestPath);
        Assert.Equal(1, manifest.FileCount);
        Assert.Equal(12, manifest.TotalBytes);
        Assert.True(trust.Validate(request).IsAuthorized);
        Assert.True(request.AllowMissingAsEmpty);
        Assert.Equal(EndpointOperationKind.EnumerateAndHash, request.OperationKind);
    }

    [Fact]
    public async Task PrepareAsync_ReturnsEndpointUnavailableWhenRequestIsNotPickedUp()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var taskRoot = Path.Combine(_dir.Root, "tasks");
        var clock = new FakeClock(Now);
        const string taskId = "partial-prepare";
        var controls = new PreparationControlLedger(new FileSystemWizardTaskStore(taskRoot), clock);
        controls.Register(taskId, ManagedEndpointRoles.Left, EndpointOperationId.Parse("succeeded-pair"), default);
        var worker = BuildWorker(
            endpointRoot,
            new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret"),
            pickupTimeout: TimeSpan.FromMilliseconds(20),
            pollInterval: TimeSpan.FromMilliseconds(5),
            preparationControl: controls);

        var result = await worker.PrepareAsync(Request() with { WizardTaskId = taskId });

        Assert.Equal(EndpointOperationStatus.Failed, result.Status);
        Assert.Equal(EndpointFailureKind.EndpointUnavailable, result.Failure?.Kind);
        Assert.Empty(result.Manifests);
        Assert.False(controls.IsCancelling(taskId));
        controls.Complete(taskId);

        var reopened = new PreparationControlLedger(new FileSystemWizardTaskStore(taskRoot), clock);
        var abandoned = Assert.Single(Assert.Single(reopened.Pending()).Targets);
        Assert.Equal(ManagedEndpointRoles.RightId, abandoned.EndpointId);
        Assert.NotNull(abandoned.CancellationRequestedAt);
        Assert.True(reopened.HasPendingTargets(taskId));
        reopened.Acknowledge(taskId, abandoned);
        Assert.Empty(new PreparationControlLedger(new FileSystemWizardTaskStore(taskRoot), clock).Pending());
    }

    [Fact]
    public async Task PrepareAsync_RetriesUnreadableProgressAndMissingMarkerUntilResultArrives()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var worker = BuildWorker(endpointRoot,
            new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret"),
            pollInterval: TimeSpan.FromMilliseconds(5));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        const string operation = "prep-run-aegis-right-0001";
        var working = EndpointJobLayout.Working(endpointRoot);
        var marker = Path.Combine(working, EndpointJobLayout.EndpointWorkRequestFileName(operation));
        var progressPath = Path.Combine(working, EndpointJobLayout.EndpointWorkProgressFileName(operation));
        await _store.WriteProgressAsync(new EndpointWorkProgress
        {
            OperationId = EndpointOperationId.Parse(operation),
            EndpointId = EndpointIdentity.Parse("aegis"),
            Status = EndpointOperationStatus.Running,
            SequenceNumber = 1,
            UpdatedAt = Now
        }, progressPath, timeout.Token);
        Task<EndpointPreparationResult> preparing;
        EndpointWorkRequest request;
        using (File.Open(progressPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            preparing = worker.PrepareAsync(Request(), cancellationToken: timeout.Token);
            var incoming = await WaitForIncomingRequestAsync(endpointRoot, operation);
            request = await _store.ReadRequestAsync(incoming, timeout.Token);
            File.Move(incoming, marker);
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
            Assert.False(preparing.IsCompleted);
        }

        File.Delete(progressPath);
        File.Delete(marker);
        await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        Assert.False(preparing.IsCompleted);

        var manifest = EndpointJobLayout.CompletedEndpointWorkManifestPath(endpointRoot, request.OperationId.Value);
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        await File.WriteAllTextAsync(manifest, "{}", timeout.Token);
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = request.OperationId,
            EndpointId = request.EndpointId,
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now.AddSeconds(1),
            ManifestPath = manifest,
            FileCount = 1,
            ErrorCount = 0,
            TotalBytes = 12
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(endpointRoot, request.OperationId.Value), timeout.Token);

        Assert.Equal(EndpointOperationStatus.Succeeded, (await preparing).Status);
    }

    [Fact]
    public async Task PrepareAsync_RejectsTerminalResultForDifferentOperation()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var worker = BuildWorker(
            endpointRoot,
            new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret"),
            pickupTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(5));
        var endpoint = Task.Run(async () =>
        {
            var requestPath = await WaitForIncomingRequestAsync(endpointRoot, "prep-run-aegis-right-0001");
            var request = await _store.ReadRequestAsync(requestPath);
            await _store.WriteResultAsync(new EndpointWorkResult
            {
                OperationId = EndpointOperationId.Parse("different-prep-operation"),
                EndpointId = request.EndpointId,
                Status = EndpointOperationStatus.Succeeded,
                CompletedAt = Now.AddSeconds(1),
                ManifestPath = "manifest.jsonl",
                FileCount = 1,
                ErrorCount = 0,
                TotalBytes = 12
            }, EndpointJobLayout.CompletedEndpointWorkResultPath(endpointRoot, request.OperationId.Value));
        });

        var result = await worker.PrepareAsync(Request());
        await endpoint;

        Assert.Equal(EndpointOperationStatus.Failed, result.Status);
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, result.Failure?.Kind);
        Assert.Empty(result.Manifests);
    }

    [Fact]
    public async Task PrepareAsync_RejectsTerminalResultForDifferentEndpoint()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var worker = BuildWorker(
            endpointRoot,
            new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret"),
            pickupTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(5));
        var endpoint = Task.Run(async () =>
        {
            var requestPath = await WaitForIncomingRequestAsync(endpointRoot, "prep-run-aegis-right-0001");
            var request = await _store.ReadRequestAsync(requestPath);
            await _store.WriteResultAsync(new EndpointWorkResult
            {
                OperationId = request.OperationId,
                EndpointId = EndpointIdentity.Parse("firebird"),
                Status = EndpointOperationStatus.Succeeded,
                CompletedAt = Now.AddSeconds(1),
                ManifestPath = "manifest.jsonl",
                FileCount = 1,
                ErrorCount = 0,
                TotalBytes = 12
            }, EndpointJobLayout.CompletedEndpointWorkResultPath(endpointRoot, request.OperationId.Value));
        });

        var result = await worker.PrepareAsync(Request());
        await endpoint;

        Assert.Equal(EndpointOperationStatus.Failed, result.Status);
        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, result.Failure?.Kind);
        Assert.Empty(result.Manifests);
    }

    [Fact]
    public async Task PrepareAsync_PublishesAllRootPreparationWorkBeforeWaitingForResults()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var trust = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret");
        var worker = BuildWorker(
            endpointRoot,
            trust,
            pickupTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(5));
        var progress = new List<EndpointPreparationProgress>();
        var endpoint = Task.Run(async () =>
        {
            var hash1 = await ReadIncomingRequestAsync(endpointRoot, "prep-run-aegis-right-0001");
            Assert.Equal(EndpointOperationKind.EnumerateAndHash, hash1.OperationKind);

            var hash2 = await ReadIncomingRequestAsync(endpointRoot, "prep-run-aegis-right-0002");
            Assert.Equal(EndpointOperationKind.EnumerateAndHash, hash2.OperationKind);

            await WriteEndpointResultAsync(endpointRoot, hash1, fileCount: 4, totalBytes: 25_000);
            await WriteEndpointResultAsync(endpointRoot, hash2, fileCount: 205, totalBytes: 1_000);
        });

        var result = await worker.PrepareAsync(
            TwoRootRequest(),
            new RecordingProgress<EndpointPreparationProgress>(p => progress.Add(p)));
        await endpoint;

        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        Assert.Equal(2, result.Manifests.Count);
        Assert.Equal(209, result.Manifests.Sum(manifest => manifest.FileCount));
        Assert.Equal(26_000, result.Manifests.Sum(manifest => manifest.TotalBytes));
        var terminal = Assert.Single(progress, p => p.Status == EndpointOperationStatus.Succeeded);
        Assert.Equal(0, terminal.FilesHashed);
        Assert.Equal(0, terminal.BytesHashed);
        Assert.Null(terminal.BytesDiscovered);
    }

    [Fact]
    public async Task PrepareAsync_PreservesRootContextAndTrustForEachPublishedWorkItem()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var trust = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret");
        var worker = BuildWorker(
            endpointRoot,
            trust,
            pickupTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(5));
        var endpoint = Task.Run(async () =>
        {
            var first = await ReadIncomingRequestAsync(endpointRoot, "prep-run-aegis-right-0001");
            var second = await ReadIncomingRequestAsync(endpointRoot, "prep-run-aegis-right-0002");

            Assert.True(trust.Validate(first).IsAuthorized);
            Assert.True(trust.Validate(second).IsAuthorized);
            Assert.Equal("pair-large", first.FolderPairId);
            Assert.Equal(@"H:\Large", first.RootPath);
            Assert.True(first.AllowMissingAsEmpty);
            Assert.True(first.ComputeHash);
            Assert.Equal("pair-small", second.FolderPairId);
            Assert.Equal(@"H:\Small", second.RootPath);
            Assert.True(second.AllowMissingAsEmpty);
            Assert.Equal(["small.txt"], second.HashRelativePaths);

            await WriteEndpointResultAsync(endpointRoot, first, fileCount: 4, totalBytes: 25_000);
            await WriteEndpointResultAsync(endpointRoot, second, fileCount: 1, totalBytes: 1_000);
        });

        var result = await worker.PrepareAsync(TwoRootSelectiveHashRequest());
        await endpoint;

        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        Assert.Equal(["pair-large", "pair-small"], result.Manifests.Select(manifest => manifest.FolderPairId));
    }

    [Fact]
    public async Task PrepareAsync_DrainsAllEndpointActivityRows()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var trust = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret");
        var worker = BuildWorker(
            endpointRoot,
            trust,
            pickupTimeout: TimeSpan.FromSeconds(2),
            pollInterval: TimeSpan.FromMilliseconds(5));
        var progress = new List<EndpointPreparationProgress>();
        var endpoint = Task.Run(async () =>
        {
            var request = await ReadIncomingRequestAsync(endpointRoot, "prep-run-aegis-right-0001");
            var activityPath = Path.Combine(
                EndpointJobLayout.Working(endpointRoot),
                EndpointJobLayout.EndpointWorkActivityFileName(request.OperationId.Value));
            await _store.AppendActivityAsync(
            [
                Activity(request, 1, "a.txt", "Hashing"),
                Activity(request, 2, "a.txt", "Checked"),
                Activity(request, 3, "b.txt", "Hashing"),
                Activity(request, 4, "b.txt", "Checked")
            ], activityPath);
            await WriteEndpointResultAsync(endpointRoot, request, fileCount: 2, totalBytes: 12);
        });

        await worker.PrepareAsync(
            Request(),
            new RecordingProgress<EndpointPreparationProgress>(p => progress.Add(p)));
        await endpoint;

        var activity = progress
            .SelectMany(p => p.Activities ?? [])
            .Where(row => row.State == "Checked")
            .Select(row => row.RelativePath)
            .ToArray();
        Assert.Equal(["a.txt", "b.txt"], activity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadableSpoolCannotReceiveWorkUntilApproved(bool checking)
    {
        var root = Directory.CreateDirectory(Path.Combine(_dir.Root, "spool")).FullName;
        var availability = new EndpointSpoolAvailability();
        if (!checking)
            availability.Set(root, false);
        var worker = BuildWorker(root, new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret"),
            availability: availability);
        await Assert.ThrowsAsync<IOException>(() => worker.PrepareAsync(Request()));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Theory]
    [InlineData("firebird")]
    [InlineData("aegis")]
    public async Task ManagedObservationUsesTheSignedPickupStartAcrossPollsAndRecognizesOnlyItsOwnLiveQueue(string signer)
    {
        var clock = new FakeClock(Now);
        var root = Path.Combine(_dir.Root, "spool");
        var trust = new HmacEndpointWorkTrustService("orchestrator", signer, "k1", "shared-secret");
        var request = Request() with { ExecutionRunId = "run-1" };
        var worker = BuildWorker(root, trust, clock: clock);
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() => worker.PrepareAsync(request, cancellationToken: ct));
        clock.UtcNow = Now.AddMinutes(6);
        var journal = EndpointJobLayout.ActiveRun(root);
        var claim = new EndpointRunClaim("op-sibling", "orchestrator/run-1", "original", clock.UtcNow);
        await _store.WriteRunAsync(journal, new(1, "aegis", [claim]), ct);
        await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() => worker.PrepareAsync(request, cancellationToken: ct));

        clock.UtcNow = Now.AddMinutes(10);
        var restarted = BuildWorker(root, trust, clock: clock);
        var stale = await restarted.PrepareAsync(request, cancellationToken: ct);
        Assert.Equal(EndpointFailureKind.EndpointUnavailable, stale.Failure?.Kind);
        await _store.WriteRunAsync(journal, new(1, "aegis", [claim with
        {
            LastActive = clock.UtcNow, Launch = "orchestrator/run-2"
        }]), ct);
        var other = await restarted.PrepareAsync(request, cancellationToken: ct);
        Assert.Equal(EndpointFailureKind.EndpointUnavailable, other.Failure?.Kind);
        var file = Assert.Single(Directory.GetFiles(EndpointJobLayout.Incoming(root)));
        var sent = await _store.ReadRequestAsync(file, ct);
        await _store.WriteRequestAsync(sent with { RequestedAt = clock.UtcNow }, file, ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => restarted.PrepareAsync(request, cancellationToken: ct));
    }

    [Fact]
    public async Task ExecutionObservationYieldsAfterPickupAndReusesTheExistingOperation()
    {
        var root = Path.Combine(_dir.Root, "spool");
        var worker = BuildWorker(root, new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret"));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = Request() with { ExecutionRunId = "run-1" };
        await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() => worker.PrepareAsync(request, cancellationToken: limit.Token));
        var incoming = Assert.Single(Directory.GetFiles(EndpointJobLayout.Incoming(root)));
        var working = Directory.CreateDirectory(EndpointJobLayout.Working(root));
        File.Move(incoming, Path.Combine(working.FullName, Path.GetFileName(incoming)));
        await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() => worker.PrepareAsync(request, cancellationToken: limit.Token));
        Assert.False(File.Exists(incoming));
    }

    [Fact]
    public async Task FourOutstandingObservationsLeaveCapacityForAHealthyFifthRun()
    {
        var root = Path.Combine(_dir.Root, "spool");
        var worker = BuildWorker(root, new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret"));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var runs = Enumerable.Range(1, 5).Select(i => Request() with
        {
            OperationId = EndpointOperationId.Parse($"observation-{i}"), ExecutionRunId = $"run-{i}"
        }).ToArray();
        await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() => worker.PrepareAsync(runs[4], cancellationToken: limit.Token));
        var work = await _store.ReadRequestAsync(Assert.Single(Directory.GetFiles(EndpointJobLayout.Incoming(root))));
        await WriteEndpointResultAsync(root, work, 1, 10);
        await Parallel.ForEachAsync(runs, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = limit.Token },
            async (run, ct) =>
            {
                if (run == runs[4])
                    Assert.Equal(EndpointOperationStatus.Succeeded, (await worker.PrepareAsync(run, cancellationToken: ct)).Status);
                else
                    await Assert.ThrowsAsync<EndpointWorkStillRunningException>(() => worker.PrepareAsync(run, cancellationToken: ct));
            });
    }

    [Fact]
    public async Task FailureRetiresOnlyItsOwnRootWaitUntilTheOtherRootSettles()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = limit.Token;
        var jobs = Path.Combine(_dir.Root, "spool");
        var trust = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret");
        var reader = BuildWorker(jobs, trust, pollInterval: TimeSpan.FromMilliseconds(10));
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = new TaskCompletionSource<EndpointPreparationProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        var samples = new List<EndpointPreparationProgress>();
        var reading = reader.PrepareAsync(TwoRootRequest(), new RecordingProgress<EndpointPreparationProgress>(value =>
        {
            samples.Add(value);
            if (value.FileWait?.Contains("first") == true && value.FileWait.Contains("second"))
                both.TrySetResult();
            if (both.Task.IsCompleted && value.FileWait == "second")
                remaining.TrySetResult(value);
        }), ct);
        var one = await ReadIncomingRequestAsync(jobs, "prep-run-aegis-right-0001");
        var two = await ReadIncomingRequestAsync(jobs, "prep-run-aegis-right-0002");
        foreach (var work in new[] { one, two })
            await _store.WriteProgressAsync(new EndpointWorkProgress
            {
                OperationId = work.OperationId, EndpointId = work.EndpointId, SequenceNumber = 2,
                Status = EndpointOperationStatus.Running, UpdatedAt = Now, FileWait = work == one ? "first" : "second"
            }, Path.Combine(EndpointJobLayout.Working(jobs), EndpointJobLayout.EndpointWorkProgressFileName(work.OperationId.Value)), ct);
        await both.Task.WaitAsync(ct);
        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = one.OperationId, EndpointId = one.EndpointId, Status = EndpointOperationStatus.Rejected,
            CompletedAt = Now.AddSeconds(1), FailureKind = EndpointFailureKind.FileLocked, Message = "Expired."
        }, EndpointJobLayout.FailedEndpointWorkFailurePath(jobs, one.OperationId.Value), ct);
        var active = await remaining.Task.WaitAsync(ct);
        await WriteEndpointResultAsync(jobs, two, 1, 10);
        Assert.Equal(EndpointOperationStatus.Rejected, (await reading.WaitAsync(ct)).Status);
        Assert.Equal(EndpointOperationStatus.Running, active.Status);
        Assert.Equal(EndpointOperationStatus.Rejected, samples[^1].Status);
        Assert.Null(samples[^1].FileWait);
    }

    [Theory]
    [InlineData(EndpointOperationStatus.Succeeded)]
    [InlineData(EndpointOperationStatus.Cancelled)]
    [InlineData(EndpointOperationStatus.Rejected)]
    public async Task PreparationReaderFollowsRootWaitThroughClaimRecoveryAndSettlement(EndpointOperationStatus expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = limit.Token;
        var jobs = Path.Combine(_dir.Root, "spool");
        var data = Directory.CreateDirectory(Path.Combine(_dir.Root, "photos")).FullName;
        var clock = new FakeClock(Now);
        var fs = new SystemFileSystem();
        var hash = new StreamingSha256HashCalculator();
        var trust = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret");
        EndpointWorkService Start() => new(fs, hash,
            new ScanService(new FileSystemReader(), hash, new JsonlManifestWriter(), clock), _store, trust, clock);
        var reader = BuildWorker(jobs, trust, pollInterval: TimeSpan.FromMilliseconds(10), clock: clock);
        var request = Request() with
        {
            WizardTaskId = "prepare-task",
            Roots = [new("pair-1", data, "ignored", true, IncludeDirectories: true, TrackSyncRoot: true)]
        };
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var samples = new List<EndpointPreparationProgress>();
        var reading = reader.PrepareAsync(request, new RecordingProgress<EndpointPreparationProgress>(value =>
        {
            samples.Add(value);
            if (value.FileWait is null) return;
            if (value.UpdatedAt == Now) first.TrySetResult();
            else second.TrySetResult();
        }), ct);
        var incoming = await WaitForIncomingRequestAsync(jobs, "prep-run-aegis-right-0001");
        var work = await _store.ReadRequestAsync(incoming, ct);
        var policy = new BlockedRoot(data);
        var progressPath = Path.Combine(EndpointJobLayout.Working(jobs),
            EndpointJobLayout.EndpointWorkProgressFileName(work.OperationId.Value));
        Assert.Equal(EndpointOperationStatus.Running, (await Start().ProcessOneAsync(jobs, work.EndpointId, policy, ct))?.Status);
        await first.Task.WaitAsync(ct);
        var waiting = await _store.ReadProgressAsync(progressPath, ct);
        Assert.Contains(data, waiting.FileWait);

        // Simulate process loss immediately after the next claim move, before a new sample.
        File.Move(incoming, Path.Combine(EndpointJobLayout.Working(jobs), Path.GetFileName(incoming)));
        clock.UtcNow = Now.AddSeconds(12);
        var recovery = await new EndpointWorkRecoveryService(fs, _store, clock).RecoverAsync(jobs, work.EndpointId, ct);
        Assert.Equal(EndpointWorkRecoveryOutcome.RecoveredClaimedRequest, Assert.Single(recovery.Items).Outcome);
        var restarted = Start();
        Assert.Equal(EndpointOperationStatus.Running, (await restarted.ProcessOneAsync(jobs, work.EndpointId, policy, ct))?.Status);
        await second.Task.WaitAsync(ct);
        var retry = await _store.ReadProgressAsync(progressPath, ct);
        Assert.True(retry.SequenceNumber > waiting.SequenceNumber);
        Assert.Equal(waiting.FileWait, retry.FileWait);
        var checkpoint = await _store.ReadRunAsync(EndpointJobLayout.ActiveRun(jobs), ct);
        Assert.Equal(Now, Assert.Single(checkpoint!.Claims).RootWait?.Since);
        if (expected == EndpointOperationStatus.Cancelled)
        {
            var ticket = EndpointJobLayout.ControlTicket(work.OperationId, 1);
            var stop = trust.Sign(new EndpointWorkRequest
            {
                OperationId = ticket, EndpointId = work.EndpointId, OrchestratorId = work.OrchestratorId,
                RunId = work.RunId, RootPath = work.OperationId.Value, OperationKind = EndpointOperationKind.CancelOperation,
                ControlMode = JobControlMode.Cancel, ControlRevision = 1, RequestedAt = clock.UtcNow
            });
            await _store.WriteRequestAsync(stop, EndpointJobLayout.ControlRequestPath(jobs, work.OperationId.Value), ct);
        }
        else if (expected == EndpointOperationStatus.Rejected)
            clock.UtcNow = Now.AddMinutes(work.Waits.FileLockMinutes);
        else
            clock.UtcNow = Now.AddSeconds(18);

        Assert.Equal(expected, (await restarted.ProcessOneAsync(jobs, work.EndpointId,
            expected == EndpointOperationStatus.Succeeded ? new WindowsEndpointPathPolicy([data]) : policy, ct))?.Status);
        var result = await reading.WaitAsync(ct);
        Assert.Equal(expected, result.Status);
        Assert.Equal(2, policy.Checks);
        Assert.Null(samples[^1].FileWait);
        var final = await _store.ReadProgressAsync(progressPath, ct);
        Assert.True(final.SequenceNumber > retry.SequenceNumber);
        Assert.Null(final.FileWait);
        if (expected == EndpointOperationStatus.Rejected)
            Assert.Equal(EndpointFailureKind.FileLocked, result.Failure?.Kind);
        if (expected == EndpointOperationStatus.Cancelled)
            Assert.Equal(EndpointOperationStatus.Succeeded, (await _store.ReadResultAsync(
                EndpointJobLayout.CompletedEndpointWorkResultPath(jobs, EndpointJobLayout.ControlTicket(work.OperationId, 1).Value), ct)).Status);
    }

    private sealed class BlockedRoot(string path) : IPathAllowlist
    {
        public IReadOnlyList<string> AllowedRoots => [path];
        public bool RestrictedModeEnabled => true;
        public int Checks { get; private set; }
        public bool IsAllowed(string absolutePath)
        {
            Checks++;
            throw new FileBusyException(absolutePath, new IOException("Sharing violation."));
        }
    }

    private FileEndpointRunPreparationWorker BuildWorker(
        string endpointRoot,
        IEndpointWorkTrustService trust,
        TimeSpan? pickupTimeout = null,
        TimeSpan? pollInterval = null,
        EndpointPathNamespaces? endpointPaths = null,
        PreparationControlLedger? preparationControl = null,
        EndpointSpoolAvailability? availability = null, IClock? clock = null) =>
        new(
            EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["aegis"] = endpointRoot
            }),
            _store,
            trust,
            clock ?? new FakeClock(Now),
            OrchestratorIdentity.Parse("orchestrator"),
            pickupTimeout,
            pollInterval,
            preparationControl: preparationControl,
            endpointPaths: endpointPaths, availability: availability);

    private static EndpointRunPreparationRequest Request() =>
        new(
            EndpointOperationId.Parse("prep-run-aegis-right"),
            EndpointIdentity.Parse("aegis"),
            EndpointSide.Right,
            [
                new EndpointPreparationRoot(
                    "pair-1",
                    @"H:\Right",
                    "ignored-by-file-worker.manifest.jsonl",
                    AllowMissingAsEmpty: true)
            ],
            Hash: true);

    private static EndpointRunPreparationRequest TwoRootRequest() =>
        new(
            EndpointOperationId.Parse("prep-run-aegis-right"),
            EndpointIdentity.Parse("aegis"),
            EndpointSide.Right,
            [
                new EndpointPreparationRoot(
                    "pair-large",
                    @"H:\Large",
                    "ignored-large.manifest.jsonl",
                    AllowMissingAsEmpty: true),
                new EndpointPreparationRoot(
                    "pair-small",
                    @"H:\Small",
                    "ignored-small.manifest.jsonl",
                    AllowMissingAsEmpty: true)
            ],
            Hash: true);

    private static EndpointRunPreparationRequest TwoRootSelectiveHashRequest() =>
        new(
            EndpointOperationId.Parse("prep-run-aegis-right"),
            EndpointIdentity.Parse("aegis"),
            EndpointSide.Right,
            [
                new EndpointPreparationRoot(
                    "pair-large",
                    @"H:\Large",
                    "ignored-large.manifest.jsonl",
                    AllowMissingAsEmpty: true),
                new EndpointPreparationRoot(
                    "pair-small",
                    @"H:\Small",
                    "ignored-small.manifest.jsonl",
                    AllowMissingAsEmpty: true,
                    HashRelativePaths: ["small.txt"])
            ],
            Hash: true);

    private static async Task<string> WaitForIncomingRequestAsync(string endpointRoot, string operationId)
    {
        var path = Path.Combine(
            EndpointJobLayout.Incoming(endpointRoot),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!File.Exists(path))
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, timeout.Token);
        }

        return path;
    }

    private async Task<EndpointWorkRequest> ReadIncomingRequestAsync(string endpointRoot, string operationId)
    {
        var path = await WaitForIncomingRequestAsync(endpointRoot, operationId);
        return await _store.ReadRequestAsync(path);
    }

    private async Task WriteEndpointResultAsync(
        string endpointRoot,
        EndpointWorkRequest request,
        int fileCount,
        long totalBytes)
    {
        if (request.OperationKind == EndpointOperationKind.EnumerateAndHash)
        {
            var manifestPath = EndpointJobLayout.CompletedEndpointWorkManifestPath(
                endpointRoot,
                request.OperationId.Value);
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            await File.WriteAllTextAsync(manifestPath, "{}");
        }

        await _store.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = request.OperationId,
            EndpointId = request.EndpointId,
            Status = EndpointOperationStatus.Succeeded,
            CompletedAt = Now.AddSeconds(1),
            ManifestPath = request.OperationKind == EndpointOperationKind.EnumerateAndHash
                ? EndpointJobLayout.CompletedEndpointWorkManifestPath(endpointRoot, request.OperationId.Value)
                : null,
            FileCount = fileCount,
            ErrorCount = 0,
            TotalBytes = totalBytes
        }, EndpointJobLayout.CompletedEndpointWorkResultPath(endpointRoot, request.OperationId.Value));
    }

    private static EndpointWorkActivity Activity(
        EndpointWorkRequest request,
        long sequence,
        string relativePath,
        string state) =>
        new()
        {
            OperationId = request.OperationId,
            EndpointId = request.EndpointId,
            SequenceNumber = sequence,
            RelativePath = relativePath,
            State = state,
            Message = $"Endpoint-local deep verification {state.ToLowerInvariant()}.",
            Timestamp = Now.AddMilliseconds(sequence)
        };

    // Provides a controllable clock so the test can exercise its caller in isolation.
    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    // Records progress interactions so the test can assert what was sent.
    private sealed class RecordingProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
