using System.ComponentModel;

namespace AegisSync.Presentation;

// Defines the recognized kinds for sync plan row.
public enum SyncPlanRowKind
{
    File,
    FolderTreeHeader
}

// A row can represent a file, an explicit directory action, or a displayed folder subtree.
internal readonly record struct ReviewTarget(int PlanIndex, string Path, bool IsFolder)
{
    public static ReviewTarget Folder(int planIndex, string path) =>
        new(planIndex, string.IsNullOrEmpty(path) ? "." : path, true);

    public static ReviewTarget FromAction(PlanActionReviewViewModel action) =>
        new(action.PlanIndex, action.RelativePath, action.IsDirectoryAction);
}

// Projects sync plan into a row for WPF binding.
public abstract partial class SyncPlanRowViewModel : ObservableObject
{
    protected SyncPlanRowViewModel(PlanActionReviewViewModel? action = null)
    {
        Action = action;
        if (action is not null)
            action.PropertyChanged += OnActionPropertyChanged;
    }

    internal abstract ReviewTarget Target { get; }
    public abstract SyncPlanRowKind Kind { get; }

    public bool IsFile => Kind == SyncPlanRowKind.File;
    public bool IsFolderTreeHeader => Kind == SyncPlanRowKind.FolderTreeHeader;
    public bool IsStructuralRow => IsFolderTreeHeader;
    public virtual PlanActionReviewViewModel? Action { get; }
    public virtual string RelativePath => "";
    public virtual string FolderDisplayName => "";
    public virtual string FolderContextText => "";
    public virtual string GroupSummaryText => "";
    public virtual string TreePrefix => "";
    public virtual string TreeToggleGlyph => "";
    public virtual int Depth => 0;
    public int IndentWidth => Math.Max(0, Depth) * 28;
    public int ExpanderHitWidth => IndentWidth + 23;
    public virtual string FolderPathLabel => "";
    public virtual string ReviewFolderPathText => "";
    public virtual string ReviewRightFolderPathText => "";
    public virtual string FullReviewFolderPathText => "";
    public virtual string FullReviewRightFolderPathText => "";
    public virtual string ContainingFolderDisplayName => "";
    public virtual string HoverInfoText => "";
    public virtual bool IsRightToLeft => false;
    public virtual bool IsFolderMissingOnLeft => false;
    public virtual bool IsFolderMissingOnRight => false;
    public virtual bool ShowRightFolderCell => IsFolderMissingOnRight;
    public string LeftFolderPresenceText => IsFolderMissingOnLeft ? "<not present>" : FolderDisplayName;
    public virtual string RightFolderPresenceText => IsFolderMissingOnRight
        ? IsRightToLeft ? "<no reviewed items>" : "<not present>"
        : "";
    public virtual string RightFolderHoverInfoText => IsFolderMissingOnRight
        ? BuildMissingRightFolderHoverInfo()
        : HoverInfoText;
    public virtual string Type => "";
    public virtual string Reason => "";
    public virtual string FileKindLabel => "";
    public virtual string FileName => "";
    public virtual bool LeftFileExists => false;
    public virtual bool RightFileExists => false;
    public virtual string LeftFileName => "";
    public virtual string RightFileName => "";
    public virtual string LeftSubtext => "";
    public virtual string RightSubtext => "";
    public virtual string LeftSizeText => "";
    public virtual string RightSizeText => "";
    public virtual bool UseCompactPathRow => false;
    public virtual string ReasonLabel => "";
    public virtual string ReasonHoverInfoText => "";
    public virtual string StateLabel => Action?.StateLabel ?? "";
    public virtual string StateHoverInfoText => Action?.StateHoverInfoText ?? "";
    public virtual string OperationLabel => "";
    public virtual string OperationToolTip => "";
    public bool UsesTwoWayChevron => Action?.UsesTwoWayChevron == true;
    public virtual bool CanEditInclusion => Action?.AllowsSkip != false;
    public virtual bool HasExecutionState => Action?.HasExecutionState ?? false;
    public virtual ActionState? ExecutionState => Action?.ExecutionState;
    public virtual string ExecutionStateText => Action?.ExecutionStateText ?? "";
    public virtual string ExecutionStateTone => Action?.ExecutionStateTone ?? "";
    public virtual string ExecutionToolTip => Action?.ExecutionToolTip ?? "";
    public virtual bool ShowStateProgressBar => Action?.ShowStateProgressBar ?? false;
    public virtual double StateProgressPercent => Action?.StateProgressPercent ?? 0;

    public virtual bool IsIncluded
    {
        get => true;
        set { }
    }

    public virtual bool IsSkipped
    {
        get => false;
        set { }
    }

    internal void DetachActionNotifications()
    {
        if (Action is { } action)
            action.PropertyChanged -= OnActionPropertyChanged;
    }

    private void OnActionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlanActionReviewViewModel.ExecutionState)
            or nameof(PlanActionReviewViewModel.ExecutionMessage)
            or nameof(PlanActionReviewViewModel.ExecutionRelativePath)
            or nameof(PlanActionReviewViewModel.HasExecutionState)
            or nameof(PlanActionReviewViewModel.ExecutionStateText)
            or nameof(PlanActionReviewViewModel.ExecutionStateTone)
            or nameof(PlanActionReviewViewModel.ExecutionToolTip)
            or nameof(PlanActionReviewViewModel.ShowStateProgressBar)
            or nameof(PlanActionReviewViewModel.StateProgressPercent)
            or nameof(PlanActionReviewViewModel.StateLabel)
            or nameof(PlanActionReviewViewModel.StateHoverInfoText))
        {
            OnPropertyChanged(nameof(HasExecutionState));
            OnPropertyChanged(nameof(ExecutionState));
            OnPropertyChanged(nameof(ExecutionStateText));
            OnPropertyChanged(nameof(ExecutionStateTone));
            OnPropertyChanged(nameof(ExecutionToolTip));
            OnPropertyChanged(nameof(ShowStateProgressBar));
            OnPropertyChanged(nameof(StateProgressPercent));
            OnPropertyChanged(nameof(StateLabel));
            OnPropertyChanged(nameof(StateHoverInfoText));
            OnPropertyChanged(nameof(OperationToolTip));
            OnPropertyChanged(nameof(HoverInfoText));
        }
    }

    private string BuildMissingRightFolderHoverInfo()
    {
        var folderName = string.IsNullOrWhiteSpace(FolderDisplayName) ? "Folder" : FolderDisplayName;
        var source = string.IsNullOrWhiteSpace(FullReviewFolderPathText) ? "<unknown>" : FullReviewFolderPathText;
        var target = string.IsNullOrWhiteSpace(FullReviewRightFolderPathText) ? "<unknown>" : FullReviewRightFolderPathText;

        if (IsRightToLeft)
            return $"{folderName}{Environment.NewLine}No reviewed items in this folder are present on the right/source side.";

        return
            $"{folderName}{Environment.NewLine}" +
            "No matching folder or files were found on the right/destination side." +
            $"{Environment.NewLine}{Environment.NewLine}" +
            $"Source folder: {source}{Environment.NewLine}" +
            $"Target folder: {target}{Environment.NewLine}" +
            "Target status: not present" +
            $"{Environment.NewLine}{Environment.NewLine}" +
            "AegisSync will create the target folder if this run copies included files into it.";
    }
}

// Collects folder totals for callers that need an overview.
public sealed class FolderSummary
{
    public FolderSummary(
        IReadOnlyCollection<PlanActionReviewViewModel> directActions,
        IReadOnlyCollection<PlanActionReviewViewModel> allActions,
        int childFolderCount = 0)
    {
        DirectFiles = directActions.Count(action => !action.IsDirectoryAction);
        TotalFiles = allActions.Count(action => !action.IsDirectoryAction);
        TotalActions = allActions.Count;
        ChildFolders = childFolderCount;
        IncludedFiles = allActions.Count(a => a.IsIncluded && !a.IsDirectoryAction);
        SkippedFiles = allActions.Count(a => a.IsSkipped && !a.IsDirectoryAction);
        IncludedActions = allActions.Count(a => a.IsIncluded);
        SkippedActions = allActions.Count(a => a.IsSkipped);
        CopyNew = CountType(allActions, "CopyNew");
        CopyOverwrite = CountType(allActions, "CopyOverwrite");
        Verify = CountType(allActions, "Verify");
        HasUnresolvedChoices = allActions.Any(action => action.NeedsResolution);
        AllowsSkip = allActions.All(action => action.AllowsSkip);
        UsesLeftSide = allActions.Any(action => HasDirection(action, "Left"));
        UsesRightSide = allActions.Any(action => HasDirection(action, "Right"));
        IncludedBytes = allActions
            .Where(a => a.IsIncluded)
            .Sum(a => a.ExpectedSizeBytes ?? 0);
        HasRightSideEntries = allActions.Any(a => a.RightFileExists);

        static bool HasDirection(PlanActionReviewViewModel action, string side) =>
            action.IsIncluded && action.ReviewedSourceSide == side;
    }

    public int DirectFiles { get; }
    public bool AllowsSkip { get; }
    public int TotalFiles { get; }
    public int TotalActions { get; }
    public int IncludedActions { get; }
    public int SkippedActions { get; }
    public int ChildFolders { get; }
    public int IncludedFiles { get; }
    public int SkippedFiles { get; }
    public int CopyNew { get; }
    public int CopyOverwrite { get; }
    public int Verify { get; }
    public bool HasUnresolvedChoices { get; }
    public bool UsesLeftSide { get; }
    public bool UsesRightSide { get; }
    public long IncludedBytes { get; }
    public bool HasRightSideEntries { get; }

    public string ToDisplayText()
    {
        var childText = $" · {FormatCount(ChildFolders, "folder")}";
        var skippedText = SkippedFiles > 0 ? $" · {SkippedFiles:N0} skipped" : "";

        return $"{FormatCount(TotalFiles, "file")}{childText} · {FormatDisplayBytes(IncludedBytes)} · {IncludedFiles:N0} included{skippedText}";
    }

    public string ToDetailedText() =>
        $"{FormatCount(TotalFiles, "file")} · {DirectFiles:N0} direct · {FormatCount(ChildFolders, "folder")} · " +
        $"{IncludedFiles:N0} included · {SkippedFiles:N0} skipped · Copy new={CopyNew:N0} · " +
        $"Overwrite={CopyOverwrite:N0} · Verify={Verify:N0} · {FormatDisplayBytes(IncludedBytes)}";

    private static int CountType(IEnumerable<PlanActionReviewViewModel> actions, string type) =>
        actions.Count(a => string.Equals(a.Type, type, StringComparison.OrdinalIgnoreCase));

    private static string FormatCount(int count, string singular)
    {
        var noun = count == 1 ? singular : singular + "s";
        return $"{count:N0} {noun}";
    }

    private static string FormatDisplayBytes(long bytes)
    {
        const long KB = 1024;
        const long MB = 1024 * KB;
        const long GB = 1024 * MB;

        if (bytes >= GB) return $"{bytes / (double)GB:0.##} GB";
        if (bytes >= MB) return $"{bytes / (double)MB:0.##} MB";
        if (bytes >= KB) return $"{bytes / (double)KB:0.##} KB";
        return bytes == 0 ? "0 KB" : "<1 KB";
    }
}

// Projects folder tree header into a row for WPF binding.
public sealed class FolderTreeHeaderRowViewModel : SyncPlanRowViewModel
{
    public FolderTreeHeaderRowViewModel(
        string folderKey,
        string relativeFolderPath,
        string folderDisplayName,
        string folderContextText,
        string reviewFolderPathText,
        string reviewRightFolderPathText,
        string fullReviewFolderPathText,
        string fullReviewRightFolderPathText,
        int depth,
        bool isExpanded,
        FolderSummary summary,
        Action<string> toggleFolder,
        bool isRightToLeft = false,
        int planIndex = 0,
        bool isTwoWay = false,
        bool canExpand = true,
        PlanActionReviewViewModel? action = null) : base(action)
    {
        FolderKey = folderKey;
        RelativeFolderPath = relativeFolderPath;
        FolderDisplayName = folderDisplayName;
        FolderContextText = folderContextText;
        ReviewFolderPathText = reviewFolderPathText;
        ReviewRightFolderPathText = reviewRightFolderPathText;
        FullReviewFolderPathText = fullReviewFolderPathText;
        FullReviewRightFolderPathText = fullReviewRightFolderPathText;
        Depth = depth;
        IsExpanded = isExpanded && canExpand;
        CanExpand = canExpand;
        Summary = summary;
        IsRightToLeft = action?.IsRightToLeft ?? (isTwoWay ? summary.UsesRightSide && !summary.UsesLeftSide : isRightToLeft);
        PlanIndex = planIndex;
        IsTwoWay = isTwoWay;
        ToggleExpandedCommand = new RelayCommand(() => toggleFolder(FolderKey), () => CanExpand);
    }

    public override SyncPlanRowKind Kind => SyncPlanRowKind.FolderTreeHeader;
    internal override ReviewTarget Target => ReviewTarget.Folder(PlanIndex, RelativeFolderPath);
    public string FolderKey { get; }
    public string RelativeFolderPath { get; }
    public int PlanIndex { get; }
    public bool IsTwoWay { get; }
    public override bool CanEditInclusion => Summary.AllowsSkip;
    public override int Depth { get; }
    public bool CanExpand { get; }
    public bool IsExpanded { get; }
    public FolderSummary Summary { get; }
    public IRelayCommand ToggleExpandedCommand { get; }
    public override string RelativePath => RelativeFolderPath;
    public override string FolderDisplayName { get; }
    public override string FolderContextText { get; }
    public override string FolderPathLabel => FolderContextText;
    public override string ReviewFolderPathText { get; }
    public override string ReviewRightFolderPathText { get; }
    public override string FullReviewFolderPathText { get; }
    public override string FullReviewRightFolderPathText { get; }
    public override string GroupSummaryText => Summary.ToDisplayText();
    public override string ReasonLabel => GroupSummaryText;
    public override string Type => IsTwoWay && !Summary.HasUnresolvedChoices && Summary.UsesLeftSide && Summary.UsesRightSide
        ? "MixedDirection"
        : Action is { } action
        ? action.NeedsResolution ? nameof(SyncActionType.Conflict) : action.Type
        : IsTwoWay
        ? Summary.HasUnresolvedChoices ? nameof(SyncActionType.Conflict) : nameof(SyncActionType.CopyNew)
        : Summary.TotalActions > 0 && Summary.IncludedActions == 0
            ? nameof(SyncActionType.Skip) : nameof(SyncActionType.CopyNew);
    public override bool IsRightToLeft { get; }
    public override string OperationLabel => Action?.OperationLabel ?? "";
    public override string OperationToolTip => Type == "MixedDirection"
        ? "This folder contains actions in both directions. Open the action menu for the selected rows."
        : Action?.OperationToolTip ?? (IsTwoWay
        ? "Open the action menu to choose a direction for this folder's differences."
        : "Open the action menu for the planned items in this folder.");
    public override bool IsIncluded
    {
        get => Action?.IsIncluded ?? (Summary.TotalActions > 0 && Summary.IncludedActions == Summary.TotalActions);
        set { }
    }
    public override bool IsSkipped
    {
        get => Action?.IsSkipped ?? (Summary.TotalActions > 0 && Summary.SkippedActions == Summary.TotalActions);
        set { }
    }
    public override bool IsFolderMissingOnLeft => Action is { LeftFileExists: false };
    public override bool IsFolderMissingOnRight =>
        Action is { } action ? !action.RightFileExists : Summary.TotalActions > 0 && !Summary.HasRightSideEntries;
    public override bool ShowRightFolderCell => Action is not null || base.ShowRightFolderCell;
    public override string RightFolderPresenceText => Action is { RightFileExists: true }
        ? RelativeFolderPath.Length == 0 ? ReviewRightFolderPathText : FolderDisplayName
        : Action is not null ? "<not present>" : base.RightFolderPresenceText;
    public override string RightFolderHoverInfoText => Action is null ? base.RightFolderHoverInfoText : HoverInfoText;
    public override string TreePrefix => BuildTreePrefix(Depth);
    public override string TreeToggleGlyph => IsExpanded ? "v" : ">";
    public override string HoverInfoText => Action is { } action
        ? $"{FolderDisplayName}{Environment.NewLine}{FolderContextText}{Environment.NewLine}{action.OperationLabel}{Environment.NewLine}{Summary.ToDetailedText()}"
        : $"{FolderDisplayName}{Environment.NewLine}{FolderContextText}{Environment.NewLine}{Summary.ToDetailedText()}";

    internal static string BuildTreePrefix(int depth) =>
        depth <= 0 ? "" : string.Concat(Enumerable.Repeat("|  ", depth));
}

// Projects file sync into a row for WPF binding.
public partial class FileSyncRowViewModel : SyncPlanRowViewModel
{
    public FileSyncRowViewModel(
        PlanActionReviewViewModel action,
        string containingFolderDisplayName = "",
        int depth = 0,
        bool useCompactPathRow = false) : base(action)
    {
        ContainingFolderDisplayName = containingFolderDisplayName;
        Depth = depth;
        UseCompactPathRow = useCompactPathRow;
    }

    public override SyncPlanRowKind Kind => SyncPlanRowKind.File;
    public override PlanActionReviewViewModel Action => base.Action!;
    internal override ReviewTarget Target => ReviewTarget.FromAction(Action);
    public override int Depth { get; }
    public override string ContainingFolderDisplayName { get; }
    public override string FolderPathLabel => string.IsNullOrWhiteSpace(Action.ParentPath) ? "Root folder" : Action.ParentPath;
    public override string ReviewFolderPathText => Action.ReviewFolderPathText;
    public override string ReviewRightFolderPathText => Action.ReviewRightFolderPathText;
    public override string RelativePath => Action.RelativePath;
    public override string Type => Action.Type;
    public override string Reason => Action.Reason;
    public override string FileKindLabel => Action.FileKindLabel;
    public override string FileName => Action.FileName;
    public override bool LeftFileExists => Action.LeftFileExists;
    public override bool RightFileExists => Action.RightFileExists;
    public override string LeftFileName => Action.LeftFileName;
    public override string RightFileName => Action.RightFileName;
    public override string LeftSubtext => Action.LeftSubtext;
    public override string RightSubtext => Action.RightSubtext;
    public override string LeftSizeText => Action.LeftSizeText;
    public override string RightSizeText => Action.RightSizeText;
    public override bool IsRightToLeft => Action.IsRightToLeft;
    public override bool UseCompactPathRow { get; }
    public override string ReasonLabel => Action.ReasonLabel;
    public override string ReasonHoverInfoText => Action.ReasonHoverInfoText;
    public override string OperationLabel => Action.OperationLabel;
    public override string OperationToolTip => Action.OperationToolTip;
    public override string HoverInfoText => Action.BuildHoverInfoText(ContainingFolderDisplayName);
    public override bool IsIncluded
    {
        get => Action.IsIncluded;
        set
        {
            Action.IsIncluded = value;
            NotifyActionStateChanged();
        }
    }

    public override bool IsSkipped
    {
        get => Action.IsSkipped;
        set
        {
            Action.IsSkipped = value;
            NotifyActionStateChanged();
        }
    }

    private void NotifyActionStateChanged()
    {
        OnPropertyChanged(nameof(IsIncluded));
        OnPropertyChanged(nameof(IsSkipped));
        OnPropertyChanged(nameof(ReasonLabel));
        OnPropertyChanged(nameof(StateLabel));
    }

}

// Identifies the plan and folder-pair context used to build a review projection.
public sealed record SyncPlanReviewSource(
    int PlanIndex,
    string? FolderPairId,
    string FolderPairDisplayName,
    PlanResultDto Plan)
{
    public static SyncPlanReviewSource FromPair(int planIndex, WizardPair? pair, PlanResultDto plan) =>
        new(
            planIndex,
            pair?.Id,
            BuildFolderPairDisplayName(planIndex, pair, plan),
            plan);

    private static string BuildFolderPairDisplayName(int planIndex, WizardPair? pair, PlanResultDto plan)
    {
        var displayName = pair?.DisplayName?.Trim();
        if (!string.IsNullOrWhiteSpace(displayName) &&
            !IsGenericPairName(displayName, pair?.Id))
        {
            return displayName;
        }

        var left = string.IsNullOrWhiteSpace(pair?.LeftPath) ? plan.LeftRoot : pair.LeftPath;
        var right = string.IsNullOrWhiteSpace(pair?.RightPath) ? plan.RightRoot : pair.RightPath;
        if (!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right))
            return PlanReviewDisplayFormatter.FormatFolderContextText(left, right, "", PlanReviewDisplayFormatter.IsRightToLeft(plan.SyncMode));

        return $"Folder pair {planIndex + 1}";
    }

    private static bool IsGenericPairName(string displayName, string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) &&
            string.Equals(displayName, id, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return HasNumberedPrefix(displayName, "Pair ") ||
            HasNumberedPrefix(displayName, "Folder pair ");
    }

    private static bool HasNumberedPrefix(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(value[prefix.Length..].Trim(), out _);
}

// Associates a displayed action ID with its plan when review combines several pairs.
public sealed record SyncPlanActionIdentity(
    int PlanIndex,
    string PlanPath,
    string? FolderPairId,
    string FolderPairDisplayName,
    string LeftRoot,
    string RightRoot,
    bool IsRightToLeft = false,
    bool IsTwoWay = false,
    bool AllowsSkip = false)
{
    // The plan sets AllowsSkip for a one-way pair promoted to directional Review.
    internal bool UsesTwoWayComparisonByDefault => IsTwoWay && !AllowsSkip;

    public static SyncPlanActionIdentity Single(PlanResultDto plan) =>
        new(0, plan.PlanPath, null, "Folder pair", plan.LeftRoot, plan.RightRoot,
            PlanReviewDisplayFormatter.IsRightToLeft(plan.SyncMode), plan.SyncMode == nameof(SyncMode.TwoWay), plan.AllowsSkip);
}

// Exposes sync plan review plan state and commands to WPF.
public sealed class SyncPlanReviewPlanViewModel
{
    public SyncPlanReviewPlanViewModel(SyncPlanReviewSource source)
    {
        PlanIndex = source.PlanIndex;
        FolderPairId = source.FolderPairId;
        FolderPairDisplayName = source.FolderPairDisplayName;
        Plan = source.Plan;
    }

    public int PlanIndex { get; }
    public string? FolderPairId { get; }
    public string FolderPairDisplayName { get; }
    public PlanResultDto Plan { get; private set; }
    public string PlanPath => Plan.PlanPath;
    public int TotalActions => Plan.TotalActions;
    public long TotalCopyBytes => Plan.TotalCopyBytes;

    public void ReplacePlan(PlanResultDto plan) => Plan = plan;
}

// Exposes sync plan summary state and commands to WPF.
public sealed record SyncPlanSummaryViewModel(
    int PlanCount,
    int FolderPairCount,
    int TotalActions,
    int CopyNew,
    int CopyOverwrite,
    int Verify,
    int Skipped,
    long TotalCopyBytes)
{
    public static SyncPlanSummaryViewModel Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0);
}

// Exposes sync plan action filter state and commands to WPF.
public partial class SyncPlanActionFilterViewModel : ObservableObject
{
    [ObservableProperty]
    private string? _filterText;

    [ObservableProperty]
    private string? _typeFilter = "All";

    [ObservableProperty]
    private string? _approvalFilter = "All";

    [ObservableProperty]
    private string? _reasonFilter = "All";

    public bool Matches(PlanActionReviewViewModel action)
    {
        if (!string.IsNullOrWhiteSpace(FilterText))
        {
            var needle = FilterText.Trim();
            if (!action.RelativePath.Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                !action.ActionId.Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                !action.FolderPairDisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(TypeFilter) && TypeFilter != "All" &&
            !string.Equals(action.Type, TypeFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(ApprovalFilter) && ApprovalFilter != "All" &&
            !string.Equals(action.Approval, ApprovalFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(ReasonFilter) && ReasonFilter != "All" &&
            !string.Equals(action.Reason, ReasonFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }
}

// Owns review rows, filter state and approval requests derived from the displayed plans.
public partial class SyncPlanReviewViewModel : ObservableObject
{
    private readonly List<SyncPlanReviewPlanViewModel> _plans = [];

    public ObservableCollection<PlanActionReviewViewModel> Actions { get; } = [];
    public SyncPlanActionFilterViewModel Filters { get; } = new();

    [ObservableProperty]
    private SyncPlanSummaryViewModel _summary = SyncPlanSummaryViewModel.Empty;

    public IReadOnlyList<SyncPlanReviewPlanViewModel> Plans => _plans;
    public bool HasPlan => _plans.Count > 0;
    public bool HasActions => Actions.Count > 0;
    public bool HasNoActions => HasPlan && Actions.Count == 0;

    public string PlanPathDisplay => _plans.Count switch
    {
        0 => "",
        1 => _plans[0].PlanPath,
        _ => $"{_plans.Count:N0} plan artifacts prepared"
    };

    public string RunDirectionText
    {
        get
        {
            if (_plans.Count == 0)
                return "";
            var modes = _plans
                .Select(p => p.Plan.SyncMode)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var removalSides = Actions.Where(action => action.IsIncluded && action.IsMirrorRemoval)
                .Select(action => action.DestinationSideLabel)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (removalSides.Length > 0)
            {
                var location = removalSides.Length == 1
                    ? $"the {removalSides[0]} side"
                    : "the destination side of each affected pair";
                return $"Run approves the included removals from {location}. Files that cannot go to the Recycle Bin are permanently deleted.";
            }

            if (modes.Length > 1)
                return "Folder pairs use different sync modes. Check each pair’s direction before approving.";

            if (_plans.Any(plan => plan.Plan.AllowsSkip))
                return "Review the direction of each planned change. Resolve any open conflicts before running.";

            if (_plans.Any(plan => plan.Plan.IsInitialTwoWayComparison))
                return "Initial two-way comparison. Choose a direction for every difference before running.";

            return modes[0] switch
            {
                "OneWayLeftToRight" or "OneWayRightToLeft" => OneWayRunText(modes[0]),
                "VerifyOnly" => "Verification run.",
                "TwoWay" => "This is a two-way synchronisation run. Review every planned action carefully before approving.",
                _ => $"Sync mode: {modes[0]}."
            };
        }
    }

    private string OneWayRunText(string mode)
    {
        var direction = PlanReviewDisplayFormatter.IsRightToLeft(mode) ? "right to left" : "left to right";
        return Actions.Any(action => action.IsIncluded && action.IsMirrorAction)
            ? $"Run applies the included mirror changes from {direction}."
            : $"Approved actions copy one way from {direction}.";
    }

    public void Load(IReadOnlyList<SyncPlanReviewSource> sources)
    {
        _plans.Clear();
        Actions.Clear();

        foreach (var source in sources.OrderBy(s => s.PlanIndex))
        {
            var plan = new SyncPlanReviewPlanViewModel(source);
            _plans.Add(plan);
            var identity = SyncPlanActionIdentity.Single(source.Plan) with
            {
                PlanIndex = source.PlanIndex,
                FolderPairId = source.FolderPairId,
                FolderPairDisplayName = source.FolderPairDisplayName
            };

            foreach (var action in source.Plan.Actions)
                Actions.Add(new PlanActionReviewViewModel(action, identity));
        }

        Summary = new SyncPlanSummaryViewModel(
            PlanCount: _plans.Count,
            FolderPairCount: _plans.Count,
            TotalActions: _plans.Sum(p => p.Plan.TotalActions),
            CopyNew: _plans.Sum(p => p.Plan.CopyNew),
            CopyOverwrite: _plans.Sum(p => p.Plan.CopyOverwrite),
            Verify: _plans.Sum(p => p.Plan.Verify),
            Skipped: _plans.Sum(p => p.Plan.Skipped),
            TotalCopyBytes: _plans.Sum(p => p.Plan.TotalCopyBytes));

        OnPropertyChanged(nameof(Plans));
        NotifyStateChanged();
    }

    public void Reset()
    {
        _plans.Clear();
        Actions.Clear();
        Summary = SyncPlanSummaryViewModel.Empty;
        Filters.FilterText = null;
        Filters.TypeFilter = "All";
        Filters.ApprovalFilter = "All";
        Filters.ReasonFilter = "All";
        OnPropertyChanged(nameof(Plans));
        NotifyStateChanged();
    }

    public IReadOnlyList<PlanApprovalRequestDto> ToApprovalRequests() =>
        _plans
            .Where(plan => plan.TotalActions > 0 || plan.Plan.SyncMode == nameof(SyncMode.TwoWay))
            .Select(plan => new PlanApprovalRequestDto(
                plan.PlanPath,
                plan.Plan.SyncMode == nameof(SyncMode.TwoWay) ? [] : Actions
                    .Where(action => string.Equals(action.PlanPath, plan.PlanPath, StringComparison.OrdinalIgnoreCase))
                    .Select(action => new PlanActionApprovalDto(action.ActionId, action.Approval))
                    .ToArray(),
                plan.Plan.PlanRevision))
            .ToArray();

    public IReadOnlyList<PlanResultDto> ToPlanResults() =>
        _plans
            .Select(plan => plan.Plan with
            {
                Actions = Actions
                    .Where(action => string.Equals(action.PlanPath, plan.PlanPath, StringComparison.OrdinalIgnoreCase))
                    .Select(action => action.ToDto())
                    .ToArray()
            })
            .ToArray();

    public void ReplacePlans(IReadOnlyDictionary<string, PlanResultDto> updatedByPath)
    {
        if (updatedByPath.Count == 0)
            return;

        var sources = _plans
            .Select(plan =>
            {
                var updated = updatedByPath.TryGetValue(plan.PlanPath, out var replacement)
                    ? replacement
                    : plan.Plan;
                return new SyncPlanReviewSource(
                    plan.PlanIndex,
                    plan.FolderPairId,
                    plan.FolderPairDisplayName,
                    updated);
            })
            .ToArray();

        Load(sources);
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(HasPlan));
        OnPropertyChanged(nameof(HasActions));
        OnPropertyChanged(nameof(HasNoActions));
        OnPropertyChanged(nameof(PlanPathDisplay));
        OnPropertyChanged(nameof(RunDirectionText));
    }
}

// Exposes sync decision details state and commands to WPF.
public sealed class SyncDecisionDetailsViewModel
{
    private SyncDecisionDetailsViewModel(
        string title,
        string decisionText,
        string plannedActionText,
        string reasonText,
        string contextText,
        string sourceText,
        string targetText,
        string leftMetadataText,
        string rightMetadataText,
        string differenceText)
    {
        Title = title;
        DecisionText = decisionText;
        PlannedActionText = plannedActionText;
        ReasonText = reasonText;
        ContextText = contextText;
        SourceText = sourceText;
        TargetText = targetText;
        LeftMetadataText = leftMetadataText;
        RightMetadataText = rightMetadataText;
        DifferenceText = differenceText;
    }

    public string Title { get; }
    public string DecisionText { get; }
    public string PlannedActionText { get; }
    public string ReasonText { get; }
    public string ContextText { get; }
    public string SourceText { get; }
    public string TargetText { get; }
    public string LeftMetadataText { get; }
    public string RightMetadataText { get; }
    public string DifferenceText { get; }
    public bool HasSourceTarget =>
        !string.IsNullOrWhiteSpace(SourceText) || !string.IsNullOrWhiteSpace(TargetText);
    public bool HasMetadata =>
        !string.IsNullOrWhiteSpace(LeftMetadataText) || !string.IsNullOrWhiteSpace(RightMetadataText);
    public bool HasDifferenceText => !string.IsNullOrWhiteSpace(DifferenceText);

    public static SyncDecisionDetailsViewModel? FromRow(SyncPlanRowViewModel? row)
    {
        if (row is null)
            return null;

        if (row.Action is { } action)
        {
            var isFolder = row.IsFolderTreeHeader;
            return new SyncDecisionDetailsViewModel(
                isFolder ? row.FolderDisplayName : action.FileName,
                action.NeedsResolution ? "Direction required" : action.IsIncluded ? "Included in this run" : "Skipped for this run",
                action.OperationLabel,
                action.ReasonLabel,
                isFolder ? row.FolderContextText :
                    string.IsNullOrWhiteSpace(row.ContainingFolderDisplayName)
                        ? (string.IsNullOrWhiteSpace(action.ParentPath) ? "Root folder" : action.ParentPath)
                        : row.ContainingFolderDisplayName,
                FormatDecisionPath(action.PlannedLeftFullPath, action.LeftFileExists),
                FormatDecisionPath(action.PlannedRightFullPath, action.RightFileExists),
                isFolder ? "" : action.LeftMetadataText,
                isFolder ? "" : action.RightMetadataText,
                isFolder ? "" : action.DifferenceText);
        }

        var title = string.IsNullOrWhiteSpace(row.FolderDisplayName)
            ? "Folder"
            : row.FolderDisplayName;
        var context = !string.IsNullOrWhiteSpace(row.FolderContextText)
            ? row.FolderContextText
            : row.RelativePath;

        return new SyncDecisionDetailsViewModel(
            title,
            "Folder-level review",
            "",
            row.GroupSummaryText,
            context,
            "",
            "",
            "",
            "",
            "");
    }

    private static string FormatDecisionPath(string plannedPath, bool exists) =>
        exists ? plannedPath : $"{plannedPath} (not present)";
}
