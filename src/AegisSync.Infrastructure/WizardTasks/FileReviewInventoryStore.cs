namespace AegisSync.Infrastructure;

public sealed class FileReviewInventoryStore(WizardWorkspaceOptions workspace, IReviewArtifacts? artifacts = null) : IReviewInventoryStore
{
    public async Task SaveAsync(string planPath, string revision, ReviewInventory inventory, CancellationToken cancellationToken)
    {
        var path = GetPath(planPath, revision);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
                await JsonSerializer.SerializeAsync(stream, inventory, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path);
            artifacts?.Register(path, artifacts.ReviewTask(planPath));
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public async Task<ReviewInventory?> ReadAsync(string planPath, string revision, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = File.OpenRead(GetPath(planPath, revision));
            return await JsonSerializer.DeserializeAsync<ReviewInventory>(stream, cancellationToken: cancellationToken)
                ?? throw new InvalidDataException("A Review inventory cannot be empty.");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private string GetPath(string planPath, string revision)
    {
        if (revision.Length != 64 || !revision.All(Uri.IsHexDigit))
            throw new InvalidDataException("A Review inventory requires a plan revision.");
        var scratch = Path.GetFullPath(workspace.ResolveScratchFolder());
        var plan = Path.GetFullPath(planPath);
        if (!string.Equals(Path.GetDirectoryName(plan), Path.TrimEndingDirectorySeparator(scratch), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(plan).EndsWith(".plan.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A Review inventory requires a plan from the Orchestrator workspace.");
        return Path.Combine(scratch, $"{Path.GetFileNameWithoutExtension(plan)}.{revision}.review-inventory.json");
    }
}
