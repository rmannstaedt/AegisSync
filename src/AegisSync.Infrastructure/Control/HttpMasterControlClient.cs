using System.Net.Http;
using System.Net.Http.Json;

namespace AegisSync.Infrastructure;

// Phase 8 (ADR-014): compatibility HTTP implementation of IMasterControlClient.
// Talks to the orchestrator loopback HTTP host through the existing route surface.
public class HttpMasterControlClient : IMasterControlClient, IDisposable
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
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<JobStatusDto>(JsonOptions, cancellationToken);
    }

    public async Task<JobRunDefinitionDto?> GetJobDefinitionAsync(
        string runId,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"jobs/{Uri.EscapeDataString(runId)}/definition", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            response = await _http.GetAsync($"job-groups/{Uri.EscapeDataString(runId)}/definition", cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        }
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<JobRunDefinitionDto>(JsonOptions, cancellationToken);
    }

    public async Task<IReadOnlyList<JobGroupSummaryDto>> ListJobGroupsAsync(CancellationToken cancellationToken = default) =>
        (await _http.GetFromJsonAsync<JobGroupSummaryDto[]>("job-groups", JsonOptions, cancellationToken)) ?? [];

    public async Task<JobGroupSummaryDto?> GetJobGroupAsync(string groupId, CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"job-groups/{Uri.EscapeDataString(groupId)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<JobGroupSummaryDto>(JsonOptions, cancellationToken);
    }

    public async Task<JobReviewPlansDto?> GetReviewPlansAsync(
        string runId,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"jobs/{Uri.EscapeDataString(runId)}/review-plans", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            response = await _http.GetAsync($"job-groups/{Uri.EscapeDataString(runId)}/review-plans", cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        }

        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<JobReviewPlansDto>(JsonOptions, cancellationToken);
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
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<RunReport>(JsonOptions, cancellationToken);
    }

    public async Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("jobs/submit", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<SubmitResultDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<SubmitGroupResultDto> SubmitGroupAsync(SubmitGroupDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("job-groups/submit", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<SubmitGroupResultDto>(JsonOptions, cancellationToken))!;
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
        var response = await _http.GetAsync("configuration", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<RuntimeConfigurationDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<RuntimeConfigurationDto> UpdateConfigurationAsync(
        RuntimeConfigurationDto configuration,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.PutAsJsonAsync("configuration", configuration, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<RuntimeConfigurationDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<ClearAllDataPreviewDto> PreviewClearAllDataAsync(CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync(BuildSetupDataPath(preview: true, []), cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ClearAllDataPreviewDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<ClearAllDataPreviewDto> PreviewClearAllDataAsync(
        IReadOnlyList<string> targetKinds,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync(BuildSetupDataPath(preview: true, targetKinds), cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ClearAllDataPreviewDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<ClearAllDataResultDto> ClearAllDataAsync(CancellationToken cancellationToken = default)
    {
        var response = await _http.DeleteAsync(BuildSetupDataPath(preview: false, []), cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ClearAllDataResultDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<ClearAllDataResultDto> ClearAllDataAsync(
        IReadOnlyList<string> targetKinds,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.DeleteAsync(BuildSetupDataPath(preview: false, targetKinds), cancellationToken);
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
        var response = await _http.PostAsync($"jobs/{Uri.EscapeDataString(runId)}/{verb}", content: null, ct);
        await EnsureSuccessStatusCodeAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<JobControlResult>(JsonOptions, ct))!;
    }

    private async Task<JobControlResult> PostGroupControlAsync(string groupId, string verb, CancellationToken ct)
    {
        var response = await _http.PostAsync($"job-groups/{Uri.EscapeDataString(groupId)}/{verb}", content: null, ct);
        await EnsureSuccessStatusCodeAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<JobControlResult>(JsonOptions, ct))!;
    }

    // ── Phase 8.1 engine + profile endpoints ─────────────────────────────────

    public async Task<ScanResultDto> ScanAsync(ScanRequestDto request, CancellationToken cancellationToken = default)
    {
        var task = await StartScanTaskAsync(request, cancellationToken);
        task = await WaitForTaskAsync(task.TaskId, cancellationToken);
        return task.ScanResult ?? throw new InvalidOperationException("Scan task completed without a scan result.");
    }

    public async Task<ScanEstimateDto> EstimateScanAsync(
        ScanEstimateRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("scan/estimate", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ScanEstimateDto>(JsonOptions, cancellationToken))!;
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
        var response = await _http.PostAsJsonAsync("plans/destination-space", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<PreflightResultDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<PlanResultDto> SavePlanApprovalsAsync(
        PlanApprovalRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("plan/approvals", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<PlanResultDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartScanTaskAsync(ScanRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("wizard/tasks/scan", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartPlanTaskAsync(PlanRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("wizard/tasks/plan", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartPreflightTaskAsync(PreflightRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("wizard/tasks/preflight", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartRunPreparationTaskAsync(
        RunPreparationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("wizard/tasks/run-preparation", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto> StartDeepVerificationTaskAsync(
        DeepVerificationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("wizard/tasks/deep-verification", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<WizardTaskDto?> GetWizardTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"wizard/tasks/{Uri.EscapeDataString(taskId)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken);
    }

    public async Task<IReadOnlyList<WizardTaskDto>> ListWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync("wizard/tasks", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto[]>(JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<WizardTaskDto> CancelWizardTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsync($"wizard/tasks/{Uri.EscapeDataString(taskId)}/cancel", content: null, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WizardTaskDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<int> ClearCompletedWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        var response = await _http.DeleteAsync("wizard/tasks/completed", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<ClearWizardTasksResult>(JsonOptions, cancellationToken);
        return result?.Deleted ?? 0;
    }

    public async Task<int> ClearWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        var response = await _http.DeleteAsync("wizard/tasks", cancellationToken);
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
        var response = await _http.GetAsync("profiles", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ProfileSummaryDto[]>(JsonOptions, cancellationToken)) ?? [];
    }

    public async Task<ProfileDto?> GetProfileAsync(string name, CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync($"profiles/{Uri.EscapeDataString(name)}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ProfileDto>(JsonOptions, cancellationToken);
    }

    public async Task SaveProfileAsync(SaveProfileRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync("profiles", request, JsonOptions, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
    }

    public async Task DeleteProfileAsync(string name, CancellationToken cancellationToken = default)
    {
        var response = await _http.DeleteAsync($"profiles/{Uri.EscapeDataString(name)}", cancellationToken);
        await EnsureSuccessStatusCodeAsync(response, cancellationToken);
    }

    private static async Task EnsureSuccessStatusCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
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

        throw new HttpRequestException(message, null, response.StatusCode);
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

            if (root.TryGetProperty("findings", out var findings) &&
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

    private sealed record ClearWizardTasksResult(int Deleted);
}

public sealed class HttpOrchestratorControlClient : HttpMasterControlClient, IOrchestratorControlClient
{
    public HttpOrchestratorControlClient(string baseAddress)
        : base(baseAddress)
    {
    }

    public HttpOrchestratorControlClient(HttpClient http)
        : base(http)
    {
    }
}
