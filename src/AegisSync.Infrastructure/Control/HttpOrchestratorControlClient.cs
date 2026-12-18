using System.Net.Http;
using System.Net.Http.Json;
using System.Diagnostics;

namespace AegisSync.Infrastructure;

// ADR-014: HTTP implementation of IOrchestratorControlClient.
// Talks to the orchestrator loopback HTTP host through the existing route surface.
public sealed class HttpOrchestratorControlClient : IOrchestratorControlClient, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    // Maintenance snapshots and admission receipts must be complete and unambiguous.
    private static readonly JsonSerializerOptions StrictJson = new(JsonOptions)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeProvider _time = TimeProvider.System;
    private static readonly TimeSpan ControlTimeout = FileBusyException.RecordLimit + TimeSpan.FromSeconds(30);
    private readonly Action<string>? _diagnosticsLog;

    public HttpOrchestratorControlClient(string baseAddress, Action<string>? diagnosticsLog = null,
        TimeProvider? timeProvider = null)
    {
        var address = new Uri(baseAddress.TrimEnd('/') + "/");
        _http = address.Scheme == "aegissync"
            ? OperatingSystem.IsWindows()
                ? WindowsLocalControlChannel.CreateClient(new Uri(WindowsLocalControlChannel.LocalAddress(baseAddress)).Port)
                : throw new PlatformNotSupportedException("Local Orchestrator control requires Windows.")
            : new HttpClient { BaseAddress = address };
        using var process = Process.GetCurrentProcess();
        _http.DefaultRequestHeaders.Add(ReviewDesktop.Header,
            $"{process.Id}/{process.StartTime.ToUniversalTime().Ticks}/{Guid.NewGuid():N}");
        _time = timeProvider ?? TimeProvider.System;
        _http.Timeout = Timeout.InfiniteTimeSpan;
        _ownsHttp = true;
        _diagnosticsLog = diagnosticsLog;
    }

    // For tests: supply a preconfigured HttpClient (e.g., from WebApplicationFactory.CreateClient()).
    public HttpOrchestratorControlClient(HttpClient http, Action<string>? diagnosticsLog = null)
    {
        _http = http;
        _ownsHttp = false;
        _diagnosticsLog = diagnosticsLog;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    public async Task<OrchestratorHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        var response = await GetAsync("health", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<OrchestratorHealth>(JsonOptions, cancellationToken))!;
    }

    public async Task<MaintenanceCheck> CheckMaintenanceAsync(CancellationToken cancellationToken = default)
    {
        using var response = await GetAsync("maintenance/check", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<MaintenanceCheck>(StrictJson, cancellationToken)
            ?? throw new InvalidDataException("Missing maintenance check.");
    }

    public async Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken cancellationToken = default)
    {
        var response = await GetAsync("jobs", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<JobSummaryDto[]>(JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<JobStatusDto?> GetJobAsync(string runId, CancellationToken cancellationToken = default)
    {
        var response = await GetAsync($"jobs/{Uri.EscapeDataString(runId)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<JobStatusDto>(JsonOptions, cancellationToken);
    }

    public async Task<JobRunDefinitionDto?> GetJobDefinitionAsync(
        string runId,
        CancellationToken cancellationToken = default)
    {
        var response = await GetAsync($"jobs/{Uri.EscapeDataString(runId)}/definition", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            response = await GetAsync($"job-groups/{Uri.EscapeDataString(runId)}/definition", cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        }
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<JobRunDefinitionDto>(JsonOptions, cancellationToken);
    }

    public async Task<IReadOnlyList<JobGroupSummaryDto>> ListJobGroupsAsync(CancellationToken cancellationToken = default)
    {
        var response = await GetAsync("job-groups", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<JobGroupSummaryDto[]>(JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<JobGroupSummaryDto?> GetJobGroupAsync(
        string groupId,
        CancellationToken cancellationToken = default,
        bool includeExecutionProgress = false)
    {
        var path = $"job-groups/{Uri.EscapeDataString(groupId)}";
        if (includeExecutionProgress)
            path += "?includeExecutionProgress=true";

        var response = await GetAsync(path, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<JobGroupSummaryDto>(JsonOptions, cancellationToken);
    }

    public async Task<JobReviewPlansDto?> GetReviewPlansAsync(
        string runId,
        CancellationToken cancellationToken = default)
    {
        var response = await GetAsync($"jobs/{Uri.EscapeDataString(runId)}/review-plans", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            response = await GetAsync($"job-groups/{Uri.EscapeDataString(runId)}/review-plans", cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        }

        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<JobReviewPlansDto>(JsonOptions, cancellationToken);
    }

    public async Task<IReadOnlyList<ActionEventDto>> GetEventsAsync(
        string runId, int since = 0, CancellationToken cancellationToken = default)
    {
        var path = $"jobs/{Uri.EscapeDataString(runId)}/events?since={since}";
        var response = await GetAsync(path, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ActionEventDto[]>(JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<ActionEventPageDto> GetEventPageAsync(
        string runId, long position, int limit, CancellationToken cancellationToken = default)
    {
        using var response = await GetAsync(
            $"jobs/{Uri.EscapeDataString(runId)}/event-page?position={position}&limit={limit}", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ActionEventPageDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<RunReport?> GetReportAsync(string runId, CancellationToken cancellationToken = default)
    {
        var response = await GetAsync($"jobs/{Uri.EscapeDataString(runId)}/report", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<RunReport>(JsonOptions, cancellationToken);
    }

    public Task DownloadRunMarkdownAsync(string runId, Stream destination, CancellationToken cancellationToken = default) =>
        DownloadMarkdownAsync($"jobs/{Uri.EscapeDataString(runId)}/report/markdown", destination, cancellationToken);

    public Task DownloadDeepVerificationMarkdownAsync(
        string taskId, Stream destination, CancellationToken cancellationToken = default) =>
        DownloadMarkdownAsync($"wizard/tasks/{Uri.EscapeDataString(taskId)}/report/markdown", destination, cancellationToken);

    private async Task DownloadMarkdownAsync(string path, Stream destination, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await SendAsync(request, ct, HttpCompletionOption.ResponseHeadersRead);
        await EnsureSuccessStatusCodeAsync(response, ct);
        await response.Content.CopyToAsync(destination, ct);
    }

    public async Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken cancellationToken = default)
    {
        using var response = await SubmitRequestAsync("jobs/submit", request, request.RequestId, cancellationToken);
        var identity = new SubmissionIdentity(request.RequestId, false);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken, identity);
        var receipt = await response.Content.ReadFromJsonAsync<SubmitResultDto>(StrictJson, cancellationToken);
        identity.RequireReceipt(receipt);
        return receipt!;
    }

    public async Task<SubmitGroupResultDto> SubmitGroupAsync(SubmitGroupDto request, CancellationToken cancellationToken = default)
    {
        using var response = await SubmitRequestAsync("job-groups/submit", request, request.RequestId, cancellationToken);
        var identity = new SubmissionIdentity(request.RequestId, true);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken, identity);
        var receipt = await response.Content.ReadFromJsonAsync<SubmitGroupResultDto>(StrictJson, cancellationToken);
        identity.RequireGroupReceipt(receipt, request.Plans.Count);
        return receipt!;
    }

    public Task<JobControlResult> CancelAsync(string runId, CancellationToken cancellationToken = default) =>
        PostControlAsync(runId, "cancel", cancellationToken);

    public Task<JobControlResult> PauseAsync(string runId, CancellationToken cancellationToken = default) =>
        PostControlAsync(runId, "pause", cancellationToken);

    public Task<JobControlResult> ResumeAsync(string runId, CancellationToken cancellationToken = default) =>
        PostControlAsync(runId, "resume", cancellationToken);

    public Task<JobControlResult> CancelGroupAsync(string groupId, CancellationToken cancellationToken = default) =>
        PostGroupControlAsync(groupId, "cancel", cancellationToken);

    public Task<JobControlResult> PauseGroupAsync(string groupId, CancellationToken cancellationToken = default) =>
        PostGroupControlAsync(groupId, "pause", cancellationToken);

    public Task<JobControlResult> ResumeGroupAsync(string groupId, CancellationToken cancellationToken = default) =>
        PostGroupControlAsync(groupId, "resume", cancellationToken);

    public async Task<RuntimeConfigurationDto> GetConfigurationAsync(CancellationToken cancellationToken = default)
    {
        var response = await GetAsync("configuration", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<RuntimeConfigurationDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<RuntimeConfigurationDto> UpdateConfigurationAsync(
        RuntimeConfigurationDto configuration,
        CancellationToken cancellationToken = default)
    {
        var response = await PutJsonAsync("configuration", configuration, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<RuntimeConfigurationDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<ClearAllDataPreviewDto> PreviewClearAllDataAsync(CancellationToken cancellationToken = default)
    {
        var response = await GetAsync(BuildSetupDataPath(preview: true, []), cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ClearAllDataPreviewDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<ClearAllDataPreviewDto> PreviewClearAllDataAsync(
        IReadOnlyList<string> targetKinds,
        CancellationToken cancellationToken = default)
    {
        var response = await GetAsync(BuildSetupDataPath(preview: true, targetKinds), cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ClearAllDataPreviewDto>(JsonOptions, cancellationToken))!;
    }

    public Task<ClearAllDataResultDto> ClearAllDataAsync(
        string previewRevision, CancellationToken cancellationToken = default) =>
        ClearAllDataAsync([], previewRevision, cancellationToken);

    public async Task<ClearAllDataResultDto> ClearAllDataAsync(
        IReadOnlyList<string> targetKinds,
        string previewRevision,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, BuildSetupDataPath(preview: false, targetKinds));
        request.Headers.Add(ClearAllDataPreviewDto.RevisionHeader, previewRevision);
        using var response = await SendAsync(request, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ClearAllDataResultDto>(JsonOptions, cancellationToken))!;
    }

    private static string BuildSetupDataPath(bool preview, IReadOnlyList<string> targetKinds)
    {
        var path = preview ? "setup/data/preview" : "setup/data";
        if (targetKinds.Count == 0)
            return path;

        var query = string.Join("&", targetKinds
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => $"target={Uri.EscapeDataString(k)}"));
        return string.IsNullOrWhiteSpace(query) ? path : $"{path}?{query}";
    }

    private async Task<JobControlResult> PostControlAsync(string runId, string verb, CancellationToken ct)
    {
        var response = await PostAsync($"jobs/{Uri.EscapeDataString(runId)}/{verb}", ct);
        await EnsureSuccessStatusCodeAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<JobControlResult>(JsonOptions, ct))!;
    }

    private async Task<JobControlResult> PostGroupControlAsync(string groupId, string verb, CancellationToken ct)
    {
        var response = await PostAsync($"job-groups/{Uri.EscapeDataString(groupId)}/{verb}", ct);
        await EnsureSuccessStatusCodeAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<JobControlResult>(JsonOptions, ct))!;
    }

    // ── Engine + profile endpoints ───────────────────────────────────────────

    public async Task<PlanResultDto> PlanAsync(PlanRequestDto request, CancellationToken cancellationToken = default)
    {
        var task = await StartPlanTaskAsync(request, cancellationToken);
        task = await WaitForTaskAsync(task.TaskId, cancellationToken);
        return task.PlanResult ?? throw new InvalidOperationException("Plan task completed without a plan result.");
    }

    public async Task<PreflightResultDto> PreflightAsync(PreflightRequestDto request, CancellationToken cancellationToken = default)
    {
        var task = await StartPreflightTaskAsync(request, cancellationToken);
        task = await WaitForTaskAsync(task.TaskId, cancellationToken);
        return task.PreflightResult ?? throw new InvalidOperationException("Preflight task completed without a preflight result.");
    }

    public async Task<RunPreparationResultDto> PrepareRunAsync(
        RunPreparationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var task = await StartRunPreparationTaskAsync(request, cancellationToken);
        task = await WaitForTaskAsync(task.TaskId, cancellationToken);
        return task.RunPreparationResult ??
            throw new InvalidOperationException("Run preparation task completed without a preparation result.");
    }

    public async Task<PreflightResultDto> CheckDestinationSpaceAsync(
        DestinationSpaceCheckRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await PostJsonAsync("plans/destination-space", request, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<PreflightResultDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<PlanResultDto> SavePlanApprovalsAsync(
        PlanApprovalRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await PostJsonAsync("plan/approvals", request, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<PlanResultDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<PlanResultDto> ChangeReviewDirectionsAsync(
        PlanApprovalRequestDto request, CancellationToken cancellationToken = default)
    {
        using var response = await PostJsonAsync("wizard/tasks/review-direction", request, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        var task = await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, CancellationToken.None)
            ?? throw new InvalidOperationException("Review edit returned no task.");
        try
        {
            var completed = await WaitForTaskAsync(task.TaskId, cancellationToken);
            return completed.PlanResult ?? throw new InvalidOperationException("Review edit completed without a plan.");
        }
        finally
        {
            if (cancellationToken.IsCancellationRequested)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await CancelWizardTaskAsync(task.TaskId, timeout.Token); }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { }
            }
        }
    }

    public async Task<WizardTaskDto> StartPlanTaskAsync(PlanRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await PostJsonAsync("wizard/tasks/plan", request, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartPreflightTaskAsync(PreflightRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await PostJsonAsync("wizard/tasks/preflight", request, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartRunPreparationTaskAsync(
        RunPreparationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await PostJsonAsync("wizard/tasks/run-preparation", request, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartDeepVerificationTaskAsync(
        DeepVerificationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await PostJsonAsync("wizard/tasks/deep-verification", request, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto?> GetWizardTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        var response = await GetAsync($"wizard/tasks/{Uri.EscapeDataString(taskId)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken);
    }

    public async Task<IReadOnlyList<WizardTaskDto>> ListWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        var response = await GetAsync("wizard/tasks", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto[]>(JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<WizardTaskDto> CancelWizardTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        var response = await PostAsync($"wizard/tasks/{Uri.EscapeDataString(taskId)}/cancel", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<int> ClearCompletedWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        var response = await DeleteAsync("wizard/tasks/completed", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<ClearWizardTasksResult>(JsonOptions, cancellationToken);
        return result?.Deleted ?? 0;
    }

    public async Task DiscardReviewAsync(CancellationToken cancellationToken = default)
    {
        using var response = await DeleteAsync("wizard/review", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
    }

    public async Task<int> ClearWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        var response = await DeleteAsync("wizard/tasks", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<ClearWizardTasksResult>(JsonOptions, cancellationToken);
        return result?.Deleted ?? 0;
    }

    private async Task<WizardTaskDto> WaitForTaskAsync(string taskId, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var task = await GetWizardTaskAsync(taskId, cancellationToken)
                ?? throw new InvalidOperationException($"Wizard task '{taskId}' was not found.");

            if (string.Equals(task.Status, "Succeeded", StringComparison.OrdinalIgnoreCase))
            {
                return task;
            }
            if (string.Equals(task.Status, "Failed", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(task.ErrorMessage ?? $"Wizard task '{taskId}' failed.");
            }
            if (string.Equals(task.Status, "Cancelled", StringComparison.OrdinalIgnoreCase))
            {
                throw new OperationCanceledException($"Wizard task '{taskId}' was cancelled.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);
        }
    }

    public async Task<IReadOnlyList<ProfileSummaryDto>> ListProfilesAsync(CancellationToken cancellationToken = default)
    {
        var response = await GetAsync("profiles", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ProfileSummaryDto[]>(JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<ProfileDto?> GetProfileAsync(string name, CancellationToken cancellationToken = default)
    {
        var response = await GetAsync($"profiles/{Uri.EscapeDataString(name)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ProfileDto>(JsonOptions, cancellationToken);
    }

    public async Task<SaveProfileResultDto> SaveProfileAsync(
        SaveProfileRequestDto request, CancellationToken cancellationToken = default)
    {
        using var response = await PostJsonAsync("profiles", request, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<SaveProfileResultDto>(JsonOptions, cancellationToken))!;
    }

    public async Task DeleteProfileAsync(
        string name, string? expectedRevision, CancellationToken cancellationToken = default)
    {
        var path = $"profiles/{Uri.EscapeDataString(name)}?expectedRevision={Uri.EscapeDataString(expectedRevision ?? "")}";
        using var response = await DeleteAsync(path, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
    }

    private Task<HttpResponseMessage> GetAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, path, content: null, cancellationToken);

    private Task<HttpResponseMessage> DeleteAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Delete, path, content: null, cancellationToken);

    private Task<HttpResponseMessage> PostAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, path, content: null, cancellationToken);

    private Task<HttpResponseMessage> PostJsonAsync<T>(
        string path,
        T request,
        CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, path, JsonContent.Create(request, options: JsonOptions), cancellationToken);

    private Task<HttpResponseMessage> PutJsonAsync<T>(
        string path,
        T request,
        CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Put, path, JsonContent.Create(request, options: JsonOptions), cancellationToken);

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        HttpContent? content,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        return await SendAsync(request, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, bool admission = false)
    {
        var method = request.Method;
        var path = request.RequestUri;
        using var limit = _ownsHttp && !admission ? new CancellationTokenSource(ControlTimeout, _time) : null;
        using var linked = limit is null ? null :
            CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        var elapsed = Stopwatch.StartNew();
        try
        {
            var response = await _http.SendAsync(request, completion, linked?.Token ?? cancellationToken);
            LogDiagnostic(
                $"[AegisSync.HTTP] {method.Method} {path} -> {(int)response.StatusCode} in {elapsed.ElapsedMilliseconds} ms");
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogDiagnostic(
                $"[AegisSync.HTTP] {method.Method} {path} cancelled in {elapsed.ElapsedMilliseconds} ms");
            throw;
        }
        catch (Exception ex)
        {
            LogDiagnostic(
                $"[AegisSync.HTTP] {method.Method} {path} failed after {elapsed.ElapsedMilliseconds} ms: {ex.GetType().Name}");
            throw;
        }
    }

    // Each locked record gets its own wait. Keep a single POST outstanding and
    // renew its transport deadline only on evidence of retries for this request.
    private async Task<HttpResponseMessage> SubmitRequestAsync<T>(string path, T body, Guid id, CancellationToken ct)
    {
        if (!_ownsHttp)
            return await PostJsonAsync(path, body, ct);

        var settings = await GetConfigurationAsync(ct);
        var minutes = Math.Max(WaitLimits.Defaults.JobRecordMinutes, settings.Waits.JobRecordMinutes);
        var interval = TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(30);
        if (interval.TotalMilliseconds > uint.MaxValue - 1)
            interval = ControlTimeout;

        using var request = new HttpRequestMessage(HttpMethod.Post, path)
            { Content = JsonContent.Create(body, options: JsonOptions) };
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = SendAsync(request, attempt.Token, admission: true);
        try
        {
            while (true)
            {
                try { return await pending.WaitAsync(interval, _time, ct); }
                catch (TimeoutException) when (!pending.IsCompleted)
                {
                    using var polling = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var check = IsRetryingAsync(path, id, polling.Token);
                    if (await Task.WhenAny(pending, check) == pending)
                    {
                        await polling.CancelAsync();
                        try { await check; }
                        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { }
                        return await pending;
                    }

                    if (!await check)
                    {
                        if (pending.IsCompleted) return await pending;
                        throw new TaskCanceledException("The Orchestrator stopped responding during submission.");
                    }
                }
            }
        }
        catch
        {
            await attempt.CancelAsync();
            try { (await pending).Dispose(); }
            catch (Exception) { /* Preserve the original cancellation or transport failure. */ }
            throw;
        }
    }

    private async Task<bool> IsRetryingAsync(string path, Guid id, CancellationToken ct)
    {
        using var response = await GetAsync($"{path}/{id:D}/waiting", ct);
        await EnsureSuccessStatusCodeAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<bool>(JsonOptions, ct);
    }

    private void LogDiagnostic(string message)
    {
        try
        {
            _diagnosticsLog?.Invoke(message);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[AegisSync.HTTP] Diagnostic sink failed: {ex.Message}");
        }
    }

    private static async Task EnsureSuccessStatusCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken,
        SubmissionIdentity? submission = null)
    {
        if (response.IsSuccessStatusCode)
            return;

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var detail = FormatErrorDetail(body);
        var reason = string.IsNullOrWhiteSpace(response.ReasonPhrase)
            ? response.StatusCode.ToString()
            : response.ReasonPhrase;
        var message = string.IsNullOrWhiteSpace(detail)
            ? $"HTTP {(int)response.StatusCode} ({reason})."
            : $"HTTP {(int)response.StatusCode} ({reason}): {detail}";

        var rejection = submission is { } id && response.StatusCode is
            System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.BadRequest
            ? ReadRejection(body, id) : null;
        throw new HttpRequestException(message, rejection, response.StatusCode);
    }

    private sealed record AdmissionError(string Error, string Detail, string RejectedAdmission);

    private static SubmissionRejection? ReadRejection(string body, SubmissionIdentity identity)
    {
        try
        {
            var refusal = JsonSerializer.Deserialize<AdmissionError>(body, StrictJson);
            if (refusal?.RejectedAdmission == identity.AdmissionId && !string.IsNullOrWhiteSpace(refusal.Error) &&
                !string.IsNullOrWhiteSpace(refusal.Detail) && refusal.Error is not ("request-content-changed" or "submit-write-failed"))
                return new(identity, refusal.Error, refusal.Detail);
        }
        catch (JsonException) { } // Malformed errors leave admission uncertain.
        return null;
    }

    private static string? FormatErrorDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return body.Trim();

            var parts = new List<string>();
            if (TryGetString(root, "error") is { } error)
                parts.Add(error);
            if (TryGetString(root, "detail") is { } detail)
                parts.Add(detail);
            if (TryGetString(root, "planPath") is { } planPath)
                parts.Add($"plan={planPath}");

            if ((root.TryGetProperty("findings", out var findings) || root.TryGetProperty("issues", out findings)) &&
                findings.ValueKind == JsonValueKind.Array)
            {
                foreach (var finding in findings.EnumerateArray())
                {
                    if (finding.ValueKind != JsonValueKind.Object)
                        continue;

                    var code = TryGetString(finding, "code");
                    var message = TryGetString(finding, "message");
                    if (code is not null && message is not null)
                        parts.Add($"{code}: {message}");
                    else if (message is not null)
                        parts.Add(message);
                    else if (code is not null)
                        parts.Add(code);
                }
            }

            return parts.Count == 0 ? body.Trim() : string.Join("; ", parts);
        }
        catch (JsonException)
        {
            return body.Trim();
        }
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = property.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    // Reports wizard task cleanup outcomes returned over local control.
    private sealed record ClearWizardTasksResult(int Deleted);
}
