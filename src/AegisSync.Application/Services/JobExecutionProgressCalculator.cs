namespace AegisSync.Application;

// Projects current execution counts, rates and timing from plan and event evidence.
public static class JobExecutionProgressCalculator
{
    private static readonly TimeSpan AverageWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CurrentSampleFreshness = TimeSpan.FromSeconds(15);
    private const double Megabyte = 1024d * 1024d;

    public static JobExecutionProgressDto FromPendingPlan(SyncPlan plan, PerformanceHistoryRecord? history = null)
    {
        var totalBytes = plan.Actions
            .Where(IsRunnableCopyAction)
            .Sum(a => a.ExpectedSizeBytes ?? 0L);
        var seed = PerformanceEstimateSeeder.Seed(
            new PerformanceEstimateInputs(
                RollingCopyBytesPerSecond: null,
                ObservedCopyBytesPerSecond: null,
                RollingVerifyBytesPerSecond: null,
                ObservedVerifyBytesPerSecond: null,
                ObservedActionOverheadSeconds: null),
            history);
        var etaSeconds = PendingEtaSeconds(totalBytes, plan.Actions.Count(IsRunnableCopyAction), seed);
        var etaRange = EtaRangeFor(etaSeconds, EstimateConfidence.Low);

        return new JobExecutionProgressDto(
            TotalCopyBytes: totalBytes,
            CopiedBytes: 0,
            RemainingCopyBytes: totalBytes,
            CurrentMegabytesPerSecond: null,
            OneMinuteAverageMegabytesPerSecond: null,
            CautiousEtaSeconds: etaSeconds,
            LastSampleAt: null,
            TotalVerifyBytes: totalBytes,
            VerifiedBytes: 0,
            RemainingVerifyBytes: totalBytes,
            EtaConfidence: etaSeconds is null ? EstimateConfidence.None : EstimateConfidence.Low,
            CautiousEtaLowerBoundSeconds: etaRange?.LowerSeconds,
            CautiousEtaUpperBoundSeconds: etaRange?.UpperSeconds,
            EtaEstimateSource: etaSeconds is null ? ProgressEstimateSource.None : seed.CombinedSource,
            HistoricalSampleCount: seed.HistoricalSampleCount,
            CautiousCopyEtaSeconds: PhaseEtaSeconds(totalBytes, seed.CopyBytesPerSecond, isStale: false),
            CautiousVerifyEtaSeconds: PhaseEtaSeconds(totalBytes, seed.VerifyBytesPerSecond, isStale: false));
    }

    public static async Task<JobExecutionProgressDto> CalculateAsync(
        JobHandle job,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        PerformanceHistoryRecord? history = null)
    {
        var currentStates = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        return await CalculateAsync(job, now, currentStates, cancellationToken, history);
    }

    public static async Task<JobExecutionProgressDto> CalculateAsync(
        JobHandle job,
        DateTimeOffset now,
        IReadOnlyList<ActionCurrentState> currentStates,
        CancellationToken cancellationToken = default,
        PerformanceHistoryRecord? history = null)
    {
        var copyActions = job.Plan.Actions
            .Where(IsRunnableCopyAction)
            .ToDictionary(a => a.ActionId, StringComparer.Ordinal);

        var stateByActionId = currentStates.ToDictionary(s => s.ActionId, StringComparer.Ordinal);

        var latestSamplesByActionId = new Dictionary<string, CopySample>(StringComparer.Ordinal);
        var latestVerificationSamplesByActionId = new Dictionary<string, CopySample>(StringComparer.Ordinal);
        var observedTotalsByActionId = new Dictionary<string, long>(StringComparer.Ordinal);
        var copiedBytesByActionId = new Dictionary<string, long>(StringComparer.Ordinal);
        var timingsByActionId = job.Plan.Actions.ToDictionary(
            a => a.ActionId,
            a => new ActionTiming(a),
            StringComparer.Ordinal);
        var segments = new List<CopySegment>();
        var verificationProgressSegments = new List<CopySegment>();
        DateTimeOffset? copyActivityStartedAt = null;
        DateTimeOffset? verificationActivityStartedAt = null;

        await foreach (var ev in job.EventLog.ReadAllAsync(cancellationToken))
        {
            copyActions.TryGetValue(ev.ActionId, out var copyAction);
            if (timingsByActionId.TryGetValue(ev.ActionId, out var timing))
                timing.Observe(ev, copyAction);

            if (copyAction is null)
                continue;

            if (ev.ToState == ActionState.DestinationVerifying)
            {
                verificationActivityStartedAt = verificationActivityStartedAt is null ||
                    ev.Timestamp < verificationActivityStartedAt
                    ? ev.Timestamp
                    : verificationActivityStartedAt;

                var sample = ReadVerificationProgressSample(ev);
                if (sample is not null)
                {
                    if (sample.TotalBytes is { } observedTotal && observedTotal > 0)
                        observedTotalsByActionId[ev.ActionId] = observedTotal;
                    AddSegmentFromLatestSample(
                        verificationProgressSegments,
                        latestVerificationSamplesByActionId,
                        ev.ActionId,
                        ev.Timestamp,
                        sample.BytesHashed);
                    latestVerificationSamplesByActionId[ev.ActionId] =
                        new CopySample(ev.Timestamp, sample.BytesHashed);
                    continue;
                }

                latestVerificationSamplesByActionId.TryAdd(ev.ActionId, new CopySample(ev.Timestamp, 0));
            }

            copyActivityStartedAt = copyActivityStartedAt is null || ev.Timestamp < copyActivityStartedAt
                ? ev.Timestamp
                : copyActivityStartedAt;

            if (ev.ToState == ActionState.CopyingToStaging)
            {
                var sample = ReadProgressSample(ev);
                if (sample is null)
                {
                    latestSamplesByActionId[ev.ActionId] = new CopySample(ev.Timestamp, 0);
                    continue;
                }

                if (sample.TotalBytes is { } observedTotal && observedTotal > 0)
                    observedTotalsByActionId[ev.ActionId] = observedTotal;
                AddSegmentFromLatestSample(segments, latestSamplesByActionId, ev.ActionId, ev.Timestamp, sample.BytesCopied);
                latestSamplesByActionId[ev.ActionId] = new CopySample(ev.Timestamp, sample.BytesCopied);
                continue;
            }

            if (ev.ToState != ActionState.CopiedToStaging)
                continue;

            var bytes = ReadCopiedBytes(ev, copyAction);
            if (bytes <= 0)
                continue;

            copiedBytesByActionId[ev.ActionId] = bytes;
            AddSegmentFromLatestSample(segments, latestSamplesByActionId, ev.ActionId, ev.Timestamp, bytes);
            latestSamplesByActionId[ev.ActionId] = new CopySample(ev.Timestamp, bytes);
        }

        var activeBytes = latestSamplesByActionId
            .Where(kv => !copiedBytesByActionId.ContainsKey(kv.Key) &&
                         stateByActionId.TryGetValue(kv.Key, out var state) &&
                         state.State == ActionState.CopyingToStaging)
            .Sum(kv => kv.Value.BytesCopied);
        var copiedBytes = copiedBytesByActionId.Values.Sum() + activeBytes;
        var remainingBytes = copyActions.Values.Sum(action =>
        {
            if (copiedBytesByActionId.ContainsKey(action.ActionId))
                return 0L;

            if (stateByActionId.TryGetValue(action.ActionId, out var state) &&
                ActionStates.IsTerminal(state.State))
            {
                return 0L;
            }

            var expectedBytes = action.ExpectedSizeBytes ??
                observedTotalsByActionId.GetValueOrDefault(action.ActionId);
            var activeCopied = latestSamplesByActionId.GetValueOrDefault(action.ActionId)?.BytesCopied ?? 0L;
            return Math.Max(0L, expectedBytes - activeCopied);
        });

        var totalBytes = copyActions.Values.Sum(action =>
            Math.Max(action.ExpectedSizeBytes ?? 0L, observedTotalsByActionId.GetValueOrDefault(action.ActionId)));
        totalBytes = Math.Max(totalBytes, copiedBytes + remainingBytes);
        var activeVerifiedBytes = latestVerificationSamplesByActionId
            .Where(kv => stateByActionId.TryGetValue(kv.Key, out var state) &&
                         state.State == ActionState.DestinationVerifying)
            .Sum(kv => kv.Value.BytesCopied);
        var verifiedBytes = copyActions.Values.Sum(action =>
            IsVerifiedTerminalState(stateByActionId.GetValueOrDefault(action.ActionId)?.State)
                ? PlannedOrObservedBytes(action, observedTotalsByActionId, copiedBytesByActionId)
                : 0L) + activeVerifiedBytes;
        var remainingVerifyBytes = copyActions.Values.Sum(action =>
        {
            if (stateByActionId.TryGetValue(action.ActionId, out var state) &&
                ActionStates.IsTerminal(state.State))
            {
                return 0L;
            }

            var expectedBytes = PlannedOrObservedBytes(action, observedTotalsByActionId, copiedBytesByActionId);
            var activeVerified = stateByActionId.TryGetValue(action.ActionId, out var current) &&
                current.State == ActionState.DestinationVerifying
                ? latestVerificationSamplesByActionId.GetValueOrDefault(action.ActionId)?.BytesCopied ?? 0L
                : 0L;
            return Math.Max(0L, expectedBytes - activeVerified);
        });
        var totalVerifyBytes = verifiedBytes + remainingVerifyBytes;
        var verificationSegments = BuildVerificationSegments(
            copyActions,
            observedTotalsByActionId,
            copiedBytesByActionId,
            timingsByActionId,
            latestVerificationSamplesByActionId,
            verificationProgressSegments);
        var latestCopySampleAt = segments.Count == 0 ? (DateTimeOffset?)null : segments.Max(s => s.EndedAt);
        var latestVerificationSampleAt = verificationSegments.Count == 0
            ? (DateTimeOffset?)null
            : verificationSegments.Max(s => s.EndedAt);
        var latestSampleAt = MaxDate(latestCopySampleAt, latestVerificationSampleAt);
        var isProgressStale = remainingBytes > 0 &&
            latestCopySampleAt is { } sampleAt &&
            now - sampleAt > CurrentSampleFreshness;
        var latest = LatestFreshSegment(segments, now);
        double? currentBytesPerSecond = latest is null
            ? null
            : latest.Bytes / latest.Duration.TotalSeconds;
        var latestVerification = LatestFreshSegment(verificationSegments, now);
        double? currentVerifyBytesPerSecond = latestVerification is null
            ? null
            : latestVerification.Bytes / latestVerification.Duration.TotalSeconds;
        var average = OneMinuteAverageBytesPerSecond(segments, now, copyActivityStartedAt);
        var verifyAverage = OneMinuteAverageBytesPerSecond(
            verificationSegments,
            now,
            verificationActivityStartedAt ?? (verificationSegments.Count == 0 ? null : verificationSegments.Min(s => s.StartedAt)));
        var observedCopyBytesPerSecond = AverageBytesPerSecond(segments);
        var observedVerifyBytesPerSecond = AverageBytesPerSecond(verificationSegments);
        var observedActionOverheadSeconds = AverageActionOverheadSeconds(timingsByActionId.Values);
        var seed = PerformanceEstimateSeeder.Seed(
            new PerformanceEstimateInputs(
                average?.BytesPerSecond,
                observedCopyBytesPerSecond,
                verifyAverage?.BytesPerSecond,
                observedVerifyBytesPerSecond,
                observedActionOverheadSeconds > 0 ? observedActionOverheadSeconds : null),
            history);
        var remainingActions = currentStates.Count(s => !ActionStates.IsTerminal(s.State));
        var structuredEtaSeconds = StructuredEtaSeconds(
            remainingBytes,
            remainingVerifyBytes,
            remainingActions,
            seed.CopyBytesPerSecond,
            seed.VerifyBytesPerSecond,
            seed.ActionOverheadSeconds ?? 0,
            isProgressStale);
        var copyEtaSeconds = PhaseEtaSeconds(remainingBytes, seed.CopyBytesPerSecond, isProgressStale);
        var verifyEtaSeconds = PhaseEtaSeconds(remainingVerifyBytes, seed.VerifyBytesPerSecond, isStale: false);
        var actionEtaSeconds = CautiousActionEtaSeconds(
            currentStates,
            now,
            job.Metadata.CreatedAt,
            isProgressStale && remainingBytes > 0);
        var etaSeconds = structuredEtaSeconds ?? actionEtaSeconds;
        if (structuredEtaSeconds is not null && actionEtaSeconds is not null)
            etaSeconds = Math.Max(structuredEtaSeconds.Value, actionEtaSeconds.Value);
        var etaConfidence = EstimateConfidenceFor(
            etaSeconds,
            remainingVerifyBytes,
            verificationSegments.Count,
            currentStates.Count(s => ActionStates.IsTerminal(s.State)));
        var etaRange = EtaRangeFor(etaSeconds, etaConfidence);

        return new JobExecutionProgressDto(
            TotalCopyBytes: totalBytes,
            CopiedBytes: copiedBytes,
            RemainingCopyBytes: remainingBytes,
            CurrentMegabytesPerSecond: ToMegabytesPerSecond(currentBytesPerSecond),
            OneMinuteAverageMegabytesPerSecond: ToMegabytesPerSecond(average?.BytesPerSecond),
            CautiousEtaSeconds: etaSeconds,
            LastSampleAt: latestSampleAt,
            IsProgressStale: isProgressStale,
            AverageWindowSeconds: average?.WindowSeconds,
            TotalVerifyBytes: totalVerifyBytes,
            VerifiedBytes: verifiedBytes,
            RemainingVerifyBytes: remainingVerifyBytes,
            CurrentVerifyMegabytesPerSecond: ToMegabytesPerSecond(currentVerifyBytesPerSecond),
            OneMinuteVerifyMegabytesPerSecond: ToMegabytesPerSecond(verifyAverage?.BytesPerSecond),
            EtaConfidence: etaConfidence,
            CautiousEtaLowerBoundSeconds: etaRange?.LowerSeconds,
            CautiousEtaUpperBoundSeconds: etaRange?.UpperSeconds,
            EtaEstimateSource: EstimateSourceFor(etaSeconds, structuredEtaSeconds, seed),
            HistoricalSampleCount: seed.HistoricalSampleCount,
            CautiousCopyEtaSeconds: copyEtaSeconds,
            CautiousVerifyEtaSeconds: verifyEtaSeconds);
    }

    private static double? PendingEtaSeconds(
        long totalBytes,
        int actionCount,
        PerformanceEstimateSeed seed)
    {
        if (seed.CombinedSource is not ProgressEstimateSource.Historical)
            return null;

        if (totalBytes <= 0)
            return 0;

        if (seed.CopyBytesPerSecond is not > 0 ||
            seed.VerifyBytesPerSecond is not > 0)
            return null;

        var seconds = totalBytes / seed.CopyBytesPerSecond.Value +
            totalBytes / seed.VerifyBytesPerSecond.Value;
        if (actionCount > 0 && seed.ActionOverheadSeconds is > 0)
            seconds += actionCount * seed.ActionOverheadSeconds.Value;
        return seconds;
    }

    private static ProgressEstimateSource EstimateSourceFor(
        double? etaSeconds,
        double? structuredEtaSeconds,
        PerformanceEstimateSeed seed)
    {
        if (etaSeconds is null)
            return ProgressEstimateSource.None;

        if (structuredEtaSeconds is null)
            return ProgressEstimateSource.Observed;

        return seed.CombinedSource;
    }

    private static bool IsRunnableCopyAction(SyncAction action) =>
        action is
        {
            Type: SyncActionType.CopyNew or SyncActionType.CopyOverwrite,
            Approval: not PlanActionApproval.Ignore
        };

    private static long ReadCopiedBytes(ActionEvent ev, SyncAction action)
    {
        if (ev.Details is not null &&
            ev.Details.TryGetValue("bytes", out var raw) &&
            long.TryParse(
                raw,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var bytes) &&
            bytes > 0)
        {
            return bytes;
        }

        return action.ExpectedSizeBytes ?? 0L;
    }

    private static ProgressSample? ReadProgressSample(ActionEvent ev)
    {
        if (ev.Details is null ||
            !ev.Details.TryGetValue("bytesCopied", out var rawBytes) ||
            !long.TryParse(
                rawBytes,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var bytesCopied) ||
            bytesCopied <= 0)
        {
            return null;
        }

        long? totalBytes = null;
        if (ev.Details.TryGetValue("totalBytes", out var rawTotal) &&
            long.TryParse(
                rawTotal,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsedTotal) &&
            parsedTotal > 0)
        {
            totalBytes = parsedTotal;
        }

        return new ProgressSample(bytesCopied, totalBytes);
    }

    private static HashProgress? ReadVerificationProgressSample(ActionEvent ev)
    {
        if (ev.Details is null ||
            !ev.Details.TryGetValue("verifyBytes", out var rawBytes) ||
            !long.TryParse(
                rawBytes,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var bytesHashed) ||
            bytesHashed <= 0)
        {
            return null;
        }

        long? totalBytes = null;
        if (ev.Details.TryGetValue("verifyTotalBytes", out var rawTotal) &&
            long.TryParse(
                rawTotal,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsedTotal) &&
            parsedTotal > 0)
        {
            totalBytes = parsedTotal;
        }

        return new HashProgress(bytesHashed, totalBytes);
    }

    private static void AddSegmentFromLatestSample(
        List<CopySegment> segments,
        Dictionary<string, CopySample> latestSamplesByActionId,
        string actionId,
        DateTimeOffset timestamp,
        long bytesCopied)
    {
        if (!latestSamplesByActionId.TryGetValue(actionId, out var previous) ||
            timestamp <= previous.Timestamp)
        {
            return;
        }

        var delta = bytesCopied - previous.BytesCopied;
        if (delta > 0)
            segments.Add(new CopySegment(previous.Timestamp, timestamp, delta));
    }

    private static bool IsVerifiedTerminalState(ActionState? state) =>
        state is ActionState.Finalized or ActionState.DestinationVerificationFailed;

    private static long PlannedOrObservedBytes(
        SyncAction action,
        IReadOnlyDictionary<string, long> observedTotalsByActionId,
        IReadOnlyDictionary<string, long> copiedBytesByActionId) =>
        Math.Max(
            Math.Max(action.ExpectedSizeBytes ?? 0L, observedTotalsByActionId.GetValueOrDefault(action.ActionId)),
            copiedBytesByActionId.GetValueOrDefault(action.ActionId));

    private static List<CopySegment> BuildVerificationSegments(
        IReadOnlyDictionary<string, SyncAction> copyActions,
        IReadOnlyDictionary<string, long> observedTotalsByActionId,
        IReadOnlyDictionary<string, long> copiedBytesByActionId,
        IReadOnlyDictionary<string, ActionTiming> timingsByActionId,
        IReadOnlyDictionary<string, CopySample> latestVerificationSamplesByActionId,
        IReadOnlyList<CopySegment> progressSegments)
    {
        var segments = new List<CopySegment>(progressSegments);
        foreach (var (actionId, action) in copyActions)
        {
            if (!timingsByActionId.TryGetValue(actionId, out var timing) ||
                timing.VerifyingAt is not { } verifyingAt ||
                timing.TerminalAt is not { } terminalAt ||
                !IsVerifiedTerminalState(timing.TerminalState) ||
                terminalAt <= verifyingAt)
            {
                continue;
            }

            var bytes = PlannedOrObservedBytes(action, observedTotalsByActionId, copiedBytesByActionId);
            var previous = latestVerificationSamplesByActionId.GetValueOrDefault(actionId);
            var segmentStart = previous?.Timestamp ?? verifyingAt;
            var previousBytes = previous?.BytesCopied ?? 0L;
            var remainingBytes = Math.Max(0L, bytes - previousBytes);
            if (remainingBytes > 0 && terminalAt > segmentStart)
                segments.Add(new CopySegment(segmentStart, terminalAt, remainingBytes));
            else if (previous is null && bytes > 0)
                segments.Add(new CopySegment(verifyingAt, terminalAt, bytes));
        }

        return segments;
    }

    private static CopySegment? LatestFreshSegment(IReadOnlyList<CopySegment> segments, DateTimeOffset now)
    {
        if (segments.Count == 0)
            return null;

        var latest = segments.MaxBy(s => s.EndedAt);
        if (latest is null || latest.Duration <= TimeSpan.Zero)
            return null;

        return now - latest.EndedAt <= CurrentSampleFreshness ? latest : null;
    }

    private static AverageRate? OneMinuteAverageBytesPerSecond(
        IReadOnlyList<CopySegment> segments,
        DateTimeOffset now,
        DateTimeOffset? copyActivityStartedAt)
    {
        if (segments.Count == 0 || copyActivityStartedAt is null)
            return null;

        var windowStart = copyActivityStartedAt.Value > now - AverageWindow
            ? copyActivityStartedAt.Value
            : now - AverageWindow;
        if (windowStart >= now)
            return null;

        var observedBytes = 0d;
        var observedSeconds = 0d;

        foreach (var segment in segments)
        {
            if (segment.Duration <= TimeSpan.Zero ||
                segment.EndedAt <= windowStart ||
                segment.StartedAt >= now)
            {
                continue;
            }

            var overlapStart = segment.StartedAt > windowStart ? segment.StartedAt : windowStart;
            var overlapEnd = segment.EndedAt < now ? segment.EndedAt : now;
            if (overlapEnd <= overlapStart)
                continue;

            var overlapRatio = (overlapEnd - overlapStart).TotalSeconds / segment.Duration.TotalSeconds;
            observedBytes += segment.Bytes * overlapRatio;
            observedSeconds += (overlapEnd - overlapStart).TotalSeconds;
        }

        if (observedBytes <= 0 || observedSeconds <= 0)
            return null;

        return new AverageRate(observedBytes / observedSeconds, observedSeconds);
    }

    private static double? AverageBytesPerSecond(IReadOnlyList<CopySegment> segments)
    {
        var bytes = segments.Sum(s => s.Bytes);
        var seconds = segments
            .Where(s => s.Duration > TimeSpan.Zero)
            .Sum(s => s.Duration.TotalSeconds);
        return bytes > 0 && seconds > 0 ? bytes / seconds : null;
    }

    private static double AverageActionOverheadSeconds(IEnumerable<ActionTiming> timings)
    {
        var samples = timings
            .Select(t => t.ActionOverheadSeconds)
            .Where(seconds => seconds is > 0)
            .Select(seconds => seconds!.Value)
            .ToArray();
        return samples.Length == 0 ? 0 : samples.Average();
    }

    private static double? StructuredEtaSeconds(
        long remainingBytes,
        long remainingVerifyBytes,
        int remainingActions,
        double? copyBytesPerSecond,
        double? verifyBytesPerSecond,
        double actionOverheadSeconds,
        bool isProgressStale)
    {
        var seconds = 0d;

        if (remainingBytes > 0)
        {
            if (isProgressStale || copyBytesPerSecond is not > 0)
                return null;
            seconds += remainingBytes / copyBytesPerSecond.Value;
        }

        if (remainingVerifyBytes > 0)
        {
            if (verifyBytesPerSecond is not > 0)
                return null;
            seconds += remainingVerifyBytes / verifyBytesPerSecond.Value;
        }

        if (remainingActions > 0 && actionOverheadSeconds > 0)
            seconds += remainingActions * actionOverheadSeconds;

        return seconds;
    }

    private static double? PhaseEtaSeconds(
        long remainingBytes,
        double? bytesPerSecond,
        bool isStale)
    {
        if (remainingBytes <= 0)
            return 0;
        if (isStale || bytesPerSecond is not > 0)
            return null;

        return remainingBytes / bytesPerSecond.Value;
    }

    private static double? CautiousActionEtaSeconds(
        IReadOnlyList<ActionCurrentState> currentStates,
        DateTimeOffset now,
        DateTimeOffset createdAt,
        bool copyProgressIsStale)
    {
        var remainingActions = currentStates.Count(s => !ActionStates.IsTerminal(s.State));
        if (remainingActions <= 0)
            return 0;

        if (copyProgressIsStale)
            return null;

        var terminalTransitionTimes = currentStates
            .Where(s => ActionStates.IsTerminal(s.State) && s.LastTransitionAt is not null)
            .Select(s => s.LastTransitionAt!.Value)
            .Where(t => t <= now)
            .OrderBy(t => t)
            .ToArray();
        if (terminalTransitionTimes.Length == 0)
            return null;

        var earliestObservedTransition = currentStates
            .Select(s => s.LastTransitionAt)
            .Where(t => t is not null && t <= now)
            .Select(t => t!.Value)
            .DefaultIfEmpty(createdAt)
            .Min();
        var effectiveStartedAt = createdAt <= now && createdAt < earliestObservedTransition
            ? createdAt
            : earliestObservedTransition;
        if (effectiveStartedAt >= now)
            effectiveStartedAt = terminalTransitionTimes[0];

        var lifetimeRate = RatePerSecond(terminalTransitionTimes.Length, now - effectiveStartedAt);
        var windowStart = effectiveStartedAt > now - AverageWindow
            ? effectiveStartedAt
            : now - AverageWindow;
        var recentCompletions = terminalTransitionTimes.Count(t => t >= windowStart);
        var recentRate = RatePerSecond(recentCompletions, now - windowStart);

        var cautiousRate = MinPositive(lifetimeRate, recentRate);
        return cautiousRate is > 0
            ? remainingActions / cautiousRate.Value
            : null;
    }

    private static double? RatePerSecond(int count, TimeSpan duration) =>
        count > 0 && duration > TimeSpan.Zero
            ? count / duration.TotalSeconds
            : null;

    private static double? MinPositive(params double?[] values)
    {
        var positives = values
            .Where(v => v is > 0)
            .Select(v => v!.Value)
            .ToArray();
        return positives.Length == 0 ? null : positives.Min();
    }

    private static DateTimeOffset? MaxDate(DateTimeOffset? first, DateTimeOffset? second) =>
        (first, second) switch
        {
            ({ } a, { } b) => a >= b ? a : b,
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => null
        };

    private static EstimateConfidence EstimateConfidenceFor(
        double? etaSeconds,
        long remainingVerifyBytes,
        int verificationSampleCount,
        int terminalActionCount)
    {
        if (etaSeconds is null)
            return EstimateConfidence.None;
        if (remainingVerifyBytes > 0 && verificationSampleCount < 5)
            return EstimateConfidence.Low;
        if (terminalActionCount < 5)
            return EstimateConfidence.Low;
        if (terminalActionCount >= 10 && verificationSampleCount >= 5)
            return EstimateConfidence.High;
        return EstimateConfidence.Medium;
    }

    private static EtaRange? EtaRangeFor(double? etaSeconds, EstimateConfidence confidence)
    {
        if (etaSeconds is null || confidence == EstimateConfidence.None)
            return null;

        var value = Math.Max(0d, etaSeconds.Value);
        var (low, high) = confidence switch
        {
            EstimateConfidence.Low => (0.50d, 2.00d),
            EstimateConfidence.Medium => (0.75d, 1.50d),
            EstimateConfidence.High => (0.90d, 1.20d),
            _ => (1.00d, 1.00d)
        };

        return new EtaRange(value * low, value * high);
    }

    private static double? ToMegabytesPerSecond(double? bytesPerSecond) =>
        bytesPerSecond is { } value && value > 0 ? value / Megabyte : null;

    // Keeps copy sample information together while job execution progress calculator processes it.
    private sealed record CopySample(DateTimeOffset Timestamp, long BytesCopied);

    // Keeps progress sample information together while job execution progress calculator processes it.
    private sealed record ProgressSample(long BytesCopied, long? TotalBytes);

    // Keeps average rate information together while job execution progress calculator processes it.
    private sealed record AverageRate(double BytesPerSecond, double WindowSeconds);

    // Keeps copy segment information together while job execution progress calculator processes it.
    private sealed record CopySegment(DateTimeOffset StartedAt, DateTimeOffset EndedAt, long Bytes)
    {
        public TimeSpan Duration => EndedAt - StartedAt;
    }

    // Keeps ETA range information together while job execution progress calculator processes it.
    private sealed record EtaRange(double LowerSeconds, double UpperSeconds);

    // Keeps action timing information together while job execution progress calculator processes it.
    private sealed class ActionTiming
    {
        private readonly SyncAction _action;

        public ActionTiming(SyncAction action) => _action = action;

        public DateTimeOffset? StartedAt { get; private set; }
        public DateTimeOffset? CopyStartedAt { get; private set; }
        public DateTimeOffset? CopiedAt { get; private set; }
        public DateTimeOffset? VerifyingAt { get; private set; }
        public DateTimeOffset? TerminalAt { get; private set; }
        public ActionState? TerminalState { get; private set; }

        public double? ActionOverheadSeconds
        {
            get
            {
                if (StartedAt is not { } startedAt ||
                    TerminalAt is not { } terminalAt ||
                    terminalAt <= startedAt)
                {
                    return null;
                }

                var total = (terminalAt - startedAt).TotalSeconds;
                var copy = CopyStartedAt is { } copyStartedAt &&
                    CopiedAt is { } copiedAt &&
                    copiedAt > copyStartedAt
                    ? (copiedAt - copyStartedAt).TotalSeconds
                    : 0d;
                var verify = VerifyingAt is { } verifyingAt &&
                    terminalAt > verifyingAt
                    ? (terminalAt - verifyingAt).TotalSeconds
                    : 0d;
                return Math.Max(0d, total - copy - verify);
            }
        }

        public void Observe(ActionEvent ev, SyncAction? copyAction)
        {
            StartedAt = StartedAt is null || ev.Timestamp < StartedAt
                ? ev.Timestamp
                : StartedAt;

            if (copyAction is not null)
            {
                if (ev.ToState == ActionState.CopyingToStaging && CopyStartedAt is null)
                    CopyStartedAt = ev.Timestamp;
                if (ev.ToState == ActionState.CopiedToStaging)
                    CopiedAt = ev.Timestamp;
            }
            else if (_action.Type == SyncActionType.Report && ev.ToState == ActionState.Finalized)
            {
                StartedAt ??= ev.Timestamp;
            }

            if (ev.ToState == ActionState.DestinationVerifying && VerifyingAt is null)
                VerifyingAt = ev.Timestamp;

            if (ActionStates.IsTerminal(ev.ToState))
            {
                TerminalAt = ev.Timestamp;
                TerminalState = ev.ToState;
            }
        }
    }
}
