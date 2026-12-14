namespace AegisSync.Presentation;

// Organizes review actions by folder while retaining their plan identity.
internal static class PlanReviewTreeBuilder
{
    public static PlanReviewTreeFolderNode Build(
        PlanReviewTreeKey key,
        IEnumerable<PlanActionReviewViewModel> actions)
    {
        var root = new PlanReviewTreeFolderNode(key, "", 0);
        var nodes = new Dictionary<string, PlanReviewTreeFolderNode>(StringComparer.OrdinalIgnoreCase)
        {
            [""] = root
        };

        foreach (var action in actions.OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            if (action.IsDirectoryAction)
            {
                var folderPath = action.RelativePath == "." ? "" : NormalizeFolderPath(action.RelativePath);
                EnsureNode(key, nodes, folderPath).DirectoryAction = action;
            }
            else
            {
                var parentPath = NormalizeFolderPath(action.ParentPath);
                EnsureNode(key, nodes, parentPath).DirectActions.Add(action);
            }
        }

        return root;
    }

    private static PlanReviewTreeFolderNode EnsureNode(
        PlanReviewTreeKey key,
        IDictionary<string, PlanReviewTreeFolderNode> nodes,
        string relativeFolderPath)
    {
        if (nodes.TryGetValue(relativeFolderPath, out var existing))
            return existing;

        var parentPath = GetParentFolderPath(relativeFolderPath);
        var parent = EnsureNode(key, nodes, parentPath);
        var node = new PlanReviewTreeFolderNode(key, relativeFolderPath, parent.Depth + 1);
        nodes[relativeFolderPath] = node;
        parent.Children.Add(node);
        return node;
    }

    private static string NormalizeFolderPath(string folderPath) =>
        string.IsNullOrWhiteSpace(folderPath)
            ? ""
            : folderPath.Replace('\\', '/').Trim('/');

    private static string GetParentFolderPath(string relativeFolderPath)
    {
        var normalized = NormalizeFolderPath(relativeFolderPath);
        if (string.IsNullOrWhiteSpace(normalized))
            return "";

        var index = normalized.LastIndexOf('/');
        return index < 0 ? "" : normalized[..index];
    }
}

// Keys a folder node under its own review plan.
internal sealed record PlanReviewTreeKey(
    int PlanIndex,
    string PlanPath,
    string LeftRoot,
    string RightRoot,
    bool IsRightToLeft);

// Collects direct and descendant actions while building folder review rows.
internal sealed class PlanReviewTreeFolderNode
{
    public PlanReviewTreeFolderNode(PlanReviewTreeKey planKey, string relativeFolderPath, int depth)
    {
        PlanKey = planKey;
        RelativeFolderPath = relativeFolderPath;
        Depth = depth;
        FolderKey = $"{planKey.PlanIndex}|{relativeFolderPath}";
    }

    public PlanReviewTreeKey PlanKey { get; }
    public string RelativeFolderPath { get; }
    public int Depth { get; }
    public string FolderKey { get; }
    public PlanActionReviewViewModel? DirectoryAction { get; set; }
    public List<PlanReviewTreeFolderNode> Children { get; } = [];
    public List<PlanActionReviewViewModel> DirectActions { get; } = [];

    public IEnumerable<PlanActionReviewViewModel> AllActions()
    {
        if (DirectoryAction is { } directory)
            yield return directory;

        foreach (var action in DirectActions)
            yield return action;

        foreach (var child in Children)
        {
            foreach (var action in child.AllActions())
                yield return action;
        }
    }

    public int DescendantFolderCount()
    {
        var count = Children.Count;
        foreach (var child in Children)
            count += child.DescendantFolderCount();

        return count;
    }
}
