using System.Net.Http;
using System.Net.Http.Json;

namespace AegisSync.Infrastructure;

// Phase 8 (ADR-014): concrete HTTP implementation of IMasterControlClient.
// Talks to the master service's loopback HTTP host. ViewModels and Presentation.Tests should
// not reference this directly — they depend on IMasterControlClient.
public sealed class HttpMasterControlClient : IMasterControlClient, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public HttpMasterControlClient(string baseAddress)
    {
        _http = new HttpClient { BaseAddress = new Uri(baseAddress.TrimEnd('/') + "/") };
        _ownsHttp = true;
    }

    // For tests: supply a preconfigured HttpClient (e.g., from WebApplicationFactory.CreateClient()).
    public HttpMasterControlClient(HttpClient http)
    {
        _http = http;
        _ownsHttp = false;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    public async Task<MasterHealth> GetHealthAsync(CancellationToken cancellationToken = default) =>
        (await _http.GetFromJsonAsync<MasterHealth>("health", JsonOptions, cancellationToken))!;

    public async Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken cancellationToken = default) =>
        (await _http.GetFromJsonAsync<JobSummaryDto[]>("jobs", JsonOptions, cancellationToken)) ?? [];

    public async Task<JobStatusDto?> GetJobAsync(string runId, CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"jobs/{Uri.EscapeDataString(runId)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JobStatusDto>(JsonOptions, cancellationToken);
    }

    public async Task<IReadOnlyList<JobGroupSummaryDto>> ListJobGroupsAsync(CancellationToken cancellationToken = default) =>
        (await _http.GetFromJsonAsync<JobGroupSummaryDto[]>("job-groups", JsonOptions, cancellationToken)) ?? [];

    public async Task<JobGroupSummaryDto?> GetJobGroupAsync(string groupId, CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"job-groups/{Uri.EscapeDataString(groupId)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JobGroupSummaryDto>(JsonOptions, cancellationToken);
    }

    public async Task<IReadOnlyList<ActionEventDto>> GetEventsAsync(
        string runId, int since = 0, CancellationToken cancellationToken = default)
    {
        var path = $"jobs/{Uri.EscapeDataString(runId)}/events?since={since}";
        return (await _http.GetFromJsonAsync<ActionEventDto[]>(path, JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<RunReport?> GetReportAsync(string runId, CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"jobs/{Uri.EscapeDataString(runId)}/report", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RunReport>(JsonOptions, cancellationToken);
    }

    public async Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("jobs/submit", request, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SubmitResultDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<SubmitGroupResultDto> SubmitGroupAsync(SubmitGroupDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("job-groups/submit", request, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SubmitGroupResultDto>(JsonOptions, cancellationToken))!;
    }

    public Task<JobControlResult> CancelAsync(string runId, CancellationToken cancellationToken = default) =>
        PostControlAsync(runId, "cancel", cancellationToken);

    public Task<JobControlResult> PauseAsync(string runId, CancellationToken cancellationToken = default) =>
        PostControlAsync(runId, "pause", cancellationToken);

    public Task<JobControlResult> ResumeAsync(string runId, CancellationToken cancellationToken = default) =>
        PostControlAsync(runId, "resume", cancellationToken);

    private async Task<JobControlResult> PostControlAsync(string runId, string verb, CancellationToken ct)
    {
        var response = await _http.PostAsync($"jobs/{Uri.EscapeDataString(runId)}/{verb}", content: null, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JobControlResult>(JsonOptions, ct))!;
    }

    // ── Phase 8.1 engine + profile endpoints ─────────────────────────────────

    public async Task<ScanResultDto> ScanAsync(ScanRequestDto request, CancellationToken cancellationToken = default)
    {
        var task = await StartScanTaskAsync(request, cancellationToken);
        task = await WaitForTaskAsync(task.TaskId, cancellationToken);
        return task.ScanResult ?? throw new InvalidOperationException("Scan task completed without a scan result.");
    }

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

    public async Task<PlanResultDto> SavePlanApprovalsAsync(
        PlanApprovalRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("plan/approvals", request, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PlanResultDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartScanTaskAsync(ScanRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("wizard/tasks/scan", request, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartPlanTaskAsync(PlanRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("wizard/tasks/plan", request, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartPreflightTaskAsync(PreflightRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("wizard/tasks/preflight", request, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartDeepVerificationTaskAsync(
        DeepVerificationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("wizard/tasks/deep-verification", request, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto?> GetWizardTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"wizard/tasks/{Uri.EscapeDataString(taskId)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken);
    }

    public async Task<IReadOnlyList<WizardTaskDto>> ListWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync("wizard/tasks", cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto[]>(JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<WizardTaskDto> CancelWizardTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsync($"wizard/tasks/{Uri.EscapeDataString(taskId)}/cancel", content: null, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<int> ClearCompletedWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        var response = await _http.DeleteAsync("wizard/tasks/completed", cancellationToken);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<ClearWizardTasksResult>(JsonOptions, cancellationToken);
        return result?.Deleted ?? 0;
    }

    public async Task<int> ClearWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        var response = await _http.DeleteAsync("wizard/tasks", cancellationToken);
        response.EnsureSuccessStatusCode();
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
        var response = await _http.GetAsync("profiles", cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ProfileSummaryDto[]>(JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<ProfileDto?> GetProfileAsync(string name, CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"profiles/{Uri.EscapeDataString(name)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ProfileDto>(JsonOptions, cancellationToken);
    }

    public async Task SaveProfileAsync(SaveProfileRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("profiles", request, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private sealed record ClearWizardTasksResult(int Deleted);
}
