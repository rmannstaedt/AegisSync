namespace AegisSync.Presentation;

// Lists the draft changes that Review can apply to a selection.
public enum ReviewActionChoice
{
    Skip,
    LeftToRight,
    RightToLeft,
    TwoWay
}

// Describes a direction icon and whether the current selection can use it.
public sealed record ReviewActionOption(ReviewActionChoice Choice, string Label, bool IsEnabled);
