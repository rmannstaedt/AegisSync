using System.IO;
using System.Text.Json;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Services;

public sealed class JsonJobDraftStore : IJobDraftStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _draftsFolder;

    public JsonJobDraftStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AegisSync",
            "Drafts"))
    {
    }

    public JsonJobDraftStore(string draftsFolder)
    {
        _draftsFolder = draftsFolder;
    }

    public async Task SaveAsync(JobDraftDto draft, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_draftsFolder);
        var path = DraftPath(draft.DraftId);
        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, draft, Options, cancellationToken);
    }

    public async Task<IReadOnlyList<JobDraftSummaryDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_draftsFolder))
            return [];

        var drafts = new List<JobDraftSummaryDto>();
        foreach (var path in Directory.EnumerateFiles(_draftsFolder, "*.draft.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var stream = File.OpenRead(path);
                var draft = await JsonSerializer.DeserializeAsync<JobDraftDto>(stream, Options, cancellationToken);
                if (draft is not null)
                    drafts.Add(ToSummary(draft));
            }
            catch (JsonException)
            {
                // Ignore malformed local draft files; the Drafts page remains usable.
            }
            catch (IOException)
            {
                // A concurrently-written draft can be picked up on the next refresh.
            }
        }

        return drafts
            .OrderByDescending(d => d.SavedAt)
            .ToArray();
    }

    public async Task<JobDraftDto?> LoadAsync(string draftId, CancellationToken cancellationToken = default)
    {
        var path = DraftPath(draftId);
        if (!File.Exists(path))
            return null;

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<JobDraftDto>(stream, Options, cancellationToken);
    }

    public Task DeleteAsync(string draftId, CancellationToken cancellationToken = default)
    {
        var path = DraftPath(draftId);
        if (File.Exists(path))
            File.Delete(path);

        return Task.CompletedTask;
    }

    public Task<int> ClearAllAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_draftsFolder))
            return Task.FromResult(0);

        var deleted = 0;
        foreach (var path in Directory.EnumerateFiles(_draftsFolder, "*.draft.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Delete(path);
            deleted++;
        }

        return Task.FromResult(deleted);
    }

    private string DraftPath(string draftId)
    {
        var fileName = string.Concat(draftId.Select(c =>
            char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-'));
        return Path.Combine(_draftsFolder, fileName + ".draft.json");
    }

    private static JobDraftSummaryDto ToSummary(JobDraftDto draft) =>
        new(
            draft.DraftId,
            draft.DisplayName,
            draft.SavedAt,
            draft.Plans.Count,
            draft.Plans.Sum(p => p.TotalActions),
            draft.EndpointJobsFolder);
}
