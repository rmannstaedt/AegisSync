using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using AegisSync.Service.Roles;

namespace AegisSync.Service.Http;

public sealed class WizardTaskManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly MasterServiceOptions _options;
    private readonly ScanService _scanService;
    private readonly IManifestReader _manifestReader;
    private readonly ISyncPlanWriter _planWriter;
    private readonly IProfileRepository _profileRepo;
    private readonly ISyncPlanReader _planReader;
    private readonly PreflightService _preflight;
    private readonly IClock _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, CancellationTokenSource> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cleared = new(StringComparer.OrdinalIgnoreCase);

    public WizardTaskManager(
        MasterServiceOptions options,
        ScanService scanService,
        IManifestReader manifestReader,
        ISyncPlanWriter planWriter,
        IProfileRepository profileRepo,
        ISyncPlanReader planReader,
        PreflightService preflight,
        IClock clock)
    {
        _options = options;
        _scanService = scanService;
        _manifestReader = manifestReader;
        _planWriter = planWriter;
        _profileRepo = profileRepo;
        _planReader = planReader;
        _preflight = preflight;
        _clock = clock;
    }

    public WizardTaskDto StartScan(ScanRequestDto request)
    {
        var task = NewTask("Scan", "Queued scan.");
        var cts = RegisterRunning(task.TaskId);
        _ = Task.Run(() => RunAsync(task.TaskId, cts, ct => RunScanAsync(task.TaskId, request, ct)));
        return task;
    }

    public WizardTaskDto StartPlan(PlanRequestDto request)
    {
        var task = NewTask("Plan", "Queued plan.");
        var cts = RegisterRunning(task.TaskId);
        _ = Task.Run(() => RunAsync(task.TaskId, cts, ct => RunPlanAsync(task.TaskId, request, ct)));
        return task;
    }

    public WizardTaskDto StartPreflight(PreflightRequestDto request)
    {
        var task = NewTask("Preflight", "Queued preflight.");
        var cts = RegisterRunning(task.TaskId);
        _ = Task.Run(() => RunAsync(task.TaskId, cts, ct => RunPreflightAsync(task.TaskId, request, ct)));
        return task;
    }

    public WizardTaskDto? Get(string taskId) => Read(taskId);

    public IReadOnlyList<WizardTaskDto> List()
    {
        if (!Directory.Exists(TasksRoot))
            return [];

        var tasks = new List<WizardTaskDto>();
        foreach (var file in Directory.EnumerateFiles(TasksRoot, "task.json", SearchOption.AllDirectories))
        {
            try
            {
                var task = JsonSerializer.Deserialize<WizardTaskDto>(File.ReadAllText(file), JsonOptions);
                if (task is not null)
                    tasks.Add(task);
            }
            catch
            {
                // Ignore malformed task records; the per-task endpoint will expose not-found/failed reads.
            }
        }

        return tasks
            .OrderByDescending(t => t.CreatedAt)
            .ToArray();
    }

    public int ClearTerminal()
    {
        if (!Directory.Exists(TasksRoot))
            return 0;

        var deleted = 0;
        foreach (var directory in Directory.EnumerateDirectories(TasksRoot))
        {
            var taskId = Path.GetFileName(directory);
            if (string.IsNullOrWhiteSpace(taskId))
                continue;

            lock (_gate)
            {
                if (_running.ContainsKey(taskId))
                    continue;
            }

            var task = Read(taskId);
            if (task is null || !IsTerminal(task.Status))
                continue;

            try
            {
                Directory.Delete(directory, recursive: true);
                deleted++;
            }
            catch
            {
                // Best effort cleanup; remaining records can be retried on the next pass.
            }
        }

        return deleted;
    }

    public int ClearAll()
    {
        List<CancellationTokenSource> running;
        lock (_gate)
        {
            running = _running.Values.ToList();
            foreach (var taskId in _running.Keys)
                _cleared.Add(taskId);
            _running.Clear();
        }

        foreach (var cts in running)
            cts.Cancel();

        if (!Directory.Exists(TasksRoot))
            return 0;

        var deleted = 0;
        foreach (var directory in Directory.EnumerateDirectories(TasksRoot))
        {
            var taskId = Path.GetFileName(directory);
            if (!string.IsNullOrWhiteSpace(taskId))
            {
                lock (_gate) _cleared.Add(taskId);
            }

            try
            {
                Directory.Delete(directory, recursive: true);
                deleted++;
            }
            catch
            {
                // Best effort cleanup; startup cleanup should never block service availability.
            }
        }

        return deleted;
    }

    public WizardTaskDto? Cancel(string taskId)
    {
        lock (_gate)
        {
            if (_running.TryGetValue(taskId, out var cts))
                cts.Cancel();
        }

        var task = Read(taskId);
        if (task is null)
            return null;

        if (task.Status is "Queued" or "Running")
            Save(task with { Status = "Cancelling", Progress = task.Progress with { Stage = "Cancelling..." } });
        return Read(taskId);
    }

    private WizardTaskDto NewTask(string kind, string stage)
    {
        Directory.CreateDirectory(TasksRoot);
        var now = _clock.UtcNow;
        var task = new WizardTaskDto(
            TaskId: $"wiz-{now:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}"[..37],
            Kind: kind,
            Status: "Queued",
            CreatedAt: now,
            StartedAt: null,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(stage, 0, 0, 0, null),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);
        Save(task);
        return task;
    }

    private CancellationTokenSource RegisterRunning(string taskId)
    {
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            _cleared.Remove(taskId);
            _running[taskId] = cts;
        }
        return cts;
    }

    private async Task RunAsync(
        string taskId,
        CancellationTokenSource cts,
        Func<CancellationToken, Task<WizardTaskDto>> run)
    {
        try
        {
            var current = Read(taskId);
            if (current is null)
                return;

            Save(current with
            {
                Status = "Running",
                StartedAt = _clock.UtcNow,
                Progress = current.Progress with { Stage = "Starting..." }
            });

            var completed = await run(cts.Token);
            Save(completed with
            {
                Status = "Succeeded",
                CompletedAt = _clock.UtcNow
            });
        }
        catch (OperationCanceledException)
        {
            var current = Read(taskId);
            if (current is not null)
            {
                Save(current with
                {
                    Status = "Cancelled",
                    CompletedAt = _clock.UtcNow,
                    Progress = current.Progress with { Stage = "Cancelled." }
                });
            }
        }
        catch (Exception ex)
        {
            var current = Read(taskId);
            if (current is not null)
            {
                Save(current with
                {
                    Status = "Failed",
                    CompletedAt = _clock.UtcNow,
                    ErrorMessage = ex.Message,
                    Progress = current.Progress with { Stage = "Failed." }
                });
            }
        }
        finally
        {
            lock (_gate) _running.Remove(taskId);
            cts.Dispose();
        }
    }

    private async Task<WizardTaskDto> RunScanAsync(string taskId, ScanRequestDto request, CancellationToken ct)
    {
        var scratch = ResolveScratchFolder();
        Directory.CreateDirectory(scratch);
        var ts = _clock.UtcNow.ToString("yyyyMMddTHHmmssfff");
        var manifestPath = Path.Combine(scratch, $"{ts}-{MakeSafeFileSegment(request.Folder)}.manifest.jsonl");

        Save(Read(taskId)! with { Progress = new WizardTaskProgressDto("Scanning...", 0, 0, 0, null) });
        if (!Directory.Exists(request.Folder) && request.AllowMissingAsEmpty)
        {
            await WriteEmptyManifestAsync(manifestPath, request.Folder, ct);
            var emptyTask = Read(taskId)!;
            return emptyTask with
            {
                Progress = new WizardTaskProgressDto(
                    "Scan complete: folder missing, treated as empty.", 0, 0, 0, null),
                ScanResult = new ScanResultDto(manifestPath, 0, 0, 0)
            };
        }

        var progress = new Progress<ScanProgress>(p =>
        {
            var current = Read(taskId);
            if (current is null) return;
            Save(current with
            {
                Progress = new WizardTaskProgressDto(
                    "Scanning...",
                    p.FilesProcessed,
                    p.ErrorCount,
                    p.BytesProcessed,
                    p.CurrentPath)
            });
        });

        await _scanService.ScanAsync(
            new ScanRequest(
                RootPath: request.Folder,
                OutputPath: manifestPath,
                ComputeHash: request.Hash),
            ct,
            progress);

        var (fileCount, errorCount, totalBytes) = await SummariseManifestAsync(manifestPath, ct);
        var task = Read(taskId)!;
        return task with
        {
            Progress = new WizardTaskProgressDto("Scan complete.", fileCount, errorCount, totalBytes, null),
            ScanResult = new ScanResultDto(manifestPath, fileCount, errorCount, totalBytes)
        };
    }

    private async Task WriteEmptyManifestAsync(string manifestPath, string rootPath, CancellationToken ct)
    {
        await using var session = new JsonlManifestWriter().Open(manifestPath);
        await session.WriteHeaderAsync(new ManifestHeader
        {
            RunId = Guid.NewGuid().ToString("N"),
            FolderPairId = "pair-1",
            RootPath = rootPath,
            ScannedAt = _clock.UtcNow
        }, ct);
        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = 0,
            TotalErrors = 0,
            CompletedAt = _clock.UtcNow
        }, ct);
    }

    private async Task<WizardTaskDto> RunPlanAsync(string taskId, PlanRequestDto request, CancellationToken ct)
    {
        Save(Read(taskId)! with { Progress = new WizardTaskProgressDto("Reading manifests...", 0, 0, 0, null) });

        var leftDoc = await _manifestReader.ReadAsync(request.LeftManifestPath, ct);
        var rightDoc = await _manifestReader.ReadAsync(request.RightManifestPath, ct);
        if (!Enum.TryParse<SyncMode>(request.SyncMode, ignoreCase: true, out var syncMode))
            throw new InvalidOperationException($"Unknown sync mode '{request.SyncMode}'.");
        if (syncMode is not (SyncMode.OneWayLeftToRight or SyncMode.VerifyOnly))
            throw new InvalidOperationException($"Sync mode '{syncMode}' is not implemented.");
        if (!Enum.TryParse<CompareMode>(request.CompareMode, ignoreCase: true, out var compareMode))
            throw new InvalidOperationException($"Unknown compare mode '{request.CompareMode}'.");

        Save(Read(taskId)! with { Progress = new WizardTaskProgressDto("Comparing manifests...", 0, 0, 0, null) });
        var diff = compareMode == CompareMode.Fast
            ? new FastComparer().Compare(leftDoc.Entries, rightDoc.Entries)
            : new ChecksumComparer().Compare(leftDoc.Entries, rightDoc.Entries);

        Save(Read(taskId)! with { Progress = new WizardTaskProgressDto("Building plan...", 0, 0, 0, null) });
        var plan = new OneWayLeftToRightPlanGenerator(_clock).Generate(
            diff, syncMode, leftDoc.Header.RootPath, rightDoc.Header.RootPath);

        var scratch = ResolveScratchFolder();
        Directory.CreateDirectory(scratch);
        var ts = _clock.UtcNow.ToString("yyyyMMddTHHmmssfff");
        var planPath = Path.Combine(scratch, $"{ts}-{plan.RunIdCandidate}.plan.json");
        await _planWriter.WriteAsync(plan, planPath, ct);

        var byType = plan.Actions.GroupBy(a => a.Type).ToDictionary(g => g.Key, g => g.Count());
        var totalCopyBytes = plan.Actions
            .Where(a => a.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite)
            .Sum(a => a.ExpectedSizeBytes ?? 0L);
        var result = new PlanResultDto(
            PlanPath: planPath,
            LeftRoot: plan.LeftRoot,
            RightRoot: plan.RightRoot,
            SyncMode: plan.SyncMode.ToString(),
            CompareMode: plan.CompareMode.ToString(),
            TotalActions: plan.Actions.Count,
            CopyNew: byType.GetValueOrDefault(SyncActionType.CopyNew),
            CopyOverwrite: byType.GetValueOrDefault(SyncActionType.CopyOverwrite),
            Verify: byType.GetValueOrDefault(SyncActionType.Verify),
            Report: byType.GetValueOrDefault(SyncActionType.Report),
            TotalCopyBytes: totalCopyBytes,
            Actions: plan.Actions.Select(a => new PlanActionDto(
                a.ActionId,
                a.RelativePath.Value,
                a.Type.ToString(),
                a.Reason.ToString(),
                a.ExpectedSizeBytes,
                a.Approval.ToString())).ToArray());

        return Read(taskId)! with
        {
            Progress = new WizardTaskProgressDto("Plan complete.", 0, 0, totalCopyBytes, null),
            PlanResult = result
        };
    }

    private async Task<WizardTaskDto> RunPreflightAsync(string taskId, PreflightRequestDto request, CancellationToken ct)
    {
        Save(Read(taskId)! with { Progress = new WizardTaskProgressDto("Running preflight...", 0, 0, 0, null) });
        SyncProfile profile;
        if (!string.IsNullOrWhiteSpace(request.ProfilePath))
        {
            profile = await _profileRepo.ReadAsync(request.ProfilePath, ct);
            if (!string.IsNullOrWhiteSpace(request.FolderPairId))
            {
                var pair = profile.FolderPairs.FirstOrDefault(p =>
                    string.Equals(p.Id, request.FolderPairId, StringComparison.Ordinal));
                if (pair is null)
                    throw new InvalidOperationException($"Folder pair '{request.FolderPairId}' was not found in the profile.");
                profile = new SyncProfile
                {
                    SchemaVersion = profile.SchemaVersion,
                    Id = profile.Id,
                    Name = profile.Name,
                    FolderPairs = [pair],
                    Endpoints = profile.Endpoints
                };
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.LeftPath) && !string.IsNullOrWhiteSpace(request.RightPath))
        {
            profile = new SyncProfile
            {
                Id = "wizard-adhoc",
                Name = "Wizard ad-hoc",
                FolderPairs =
                [
                    new FolderPair
                    {
                        Id = "pair-1",
                        DisplayName = "Pair 1",
                        IsEnabled = true,
                        LeftPath = request.LeftPath,
                        RightPath = request.RightPath,
                        SyncMode = SyncMode.OneWayLeftToRight,
                        CompareMode = CompareMode.Checksum
                    }
                ]
            };
        }
        else
        {
            throw new InvalidOperationException("Provide profilePath OR both leftPath and rightPath.");
        }

        SyncPlan? plan = null;
        if (!string.IsNullOrWhiteSpace(request.PlanPath))
            plan = await _planReader.ReadAsync(request.PlanPath, ct);

        var results = _preflight.Run(profile, _options.JobsRoot, plan, _options.EndpointJobsFolder);
        var dto = new PreflightResultDto(results.Select(r => new PreflightIssueDto(
            r.Severity.ToString(),
            r.Code,
            r.Message,
            r.Subject)).ToArray());

        return Read(taskId)! with
        {
            Progress = new WizardTaskProgressDto("Preflight complete.", 0, 0, 0, null),
            PreflightResult = dto
        };
    }

    private string TasksRoot => Path.Combine(ResolveScratchFolder(), "Tasks");

    private string ResolveScratchFolder() =>
        string.IsNullOrWhiteSpace(_options.ScratchFolder)
            ? Path.Combine(_options.JobsRoot, "WizardScratch")
            : _options.ScratchFolder;

    private string TaskPath(string taskId) => Path.Combine(TasksRoot, taskId, "task.json");

    private void Save(WizardTaskDto task)
    {
        lock (_gate)
        {
            if (_cleared.Contains(task.TaskId))
                return;

            var path = TaskPath(task.TaskId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(task, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
    }

    private WizardTaskDto? Read(string taskId)
    {
        lock (_gate)
        {
            var path = TaskPath(taskId);
            if (!File.Exists(path))
                return null;
            return JsonSerializer.Deserialize<WizardTaskDto>(File.ReadAllText(path), JsonOptions);
        }
    }

    private static bool IsTerminal(string status) =>
        status is "Succeeded" or "Failed" or "Cancelled";

    private static string MakeSafeFileSegment(string raw)
    {
        var stem = Path.GetFileName(raw.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(stem))
            stem = raw.Replace(':', '_').Replace('\\', '_').Replace('/', '_');
        foreach (var ch in Path.GetInvalidFileNameChars())
            stem = stem.Replace(ch, '_');
        return stem.Length > 32 ? stem[..32] : stem;
    }

    private static async Task<(int FileCount, int ErrorCount, long TotalBytes)> SummariseManifestAsync(
        string manifestPath, CancellationToken ct)
    {
        var fileCount = 0;
        var errorCount = 0;
        var totalBytes = 0L;

        using var reader = new StreamReader(manifestPath);
        string? line;
        while ((line = await reader.ReadLineAsync(ct)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var typeEl)) continue;
                var typeName = typeEl.GetString();
                if (typeName == "file")
                {
                    fileCount++;
                    if (root.TryGetProperty("sizeBytes", out var sz) && sz.ValueKind == JsonValueKind.Number)
                        totalBytes += sz.GetInt64();
                }
                else if (typeName == "error")
                {
                    errorCount++;
                }
            }
            catch { /* skip malformed lines */ }
        }
        return (fileCount, errorCount, totalBytes);
    }
}
