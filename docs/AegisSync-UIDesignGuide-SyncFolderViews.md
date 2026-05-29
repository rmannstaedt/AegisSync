# AegisSync UI Design Brief: Folder-Structured Sync Plan Views

## 1. Purpose

AegisSync already has a conceptual model for comparing a left side and a right side, for example:

* Source vs. target
* Local path vs. backup path
* Existing file vs. missing file
* Same file vs. changed file
* Source-only vs. target-only
* Included vs. excluded
* Error/conflict states

The missing UI design problem is not the comparison itself. The missing design problem is how to present a potentially massive set of compared files in a folder-aware structure that remains simple, readable, trustworthy, and easy to act on.

The core design goal is:

> A user must be able to understand exactly which files belong to which folders, what AegisSync intends to do with those files, and why.

This design intentionally avoids tri-state checkbox folder trees. They are considered too prone to user confusion. The UI should favor explicit modes, clear summaries, simple filtering, and direct explanation over clever but ambiguous selection mechanics.

The guiding principle is:

> Simplicity first. Clarity second. Power only where it does not compromise the first two.

---

## 2. Scope

This document describes the intended UI concepts and view modes for presenting a synchronization plan.

It does not define the full sync engine, hashing engine, database schema, file-copy implementation, retry system, or long-term configuration model. It focuses on the presentation layer and the view-model structures needed to support it.

The design should enable Codex to produce a concrete WPF UI proposal and an implementation plan for AegisSync.

### 2.1 Current AegisSync decisions

The current WPF plan-review implementation follows these concrete decisions:

* Review is combined across all prepared folder pairs for the selected named job. The user should not review and approve one folder pair at a time.
* The plan-review page is the final review surface before execution. After approval, a prominent `Run` command starts the reviewed work; there is no separate user-facing submit page.
* The review grid is side-by-side: left item, planned action, right item, and reason.
* Supported review modes are `Grouped by folder` and `Folder tree`.
* `Folder tree` is the preferred inspection mode for large trees because the left and right column headers show the current visible folder path with folder icons.
* `Grouped by folder` uses collapsible folder rows with the expand/collapse icon first, then a folder icon, then the root-prefixed folder path. File rows are indented beneath the folder row, and direct files are listed before child folders.
* The review can be detached into a large resizable window. The detached view uses the same view model and selection state as the embedded view.
* File rows are compact. Native Windows file-type icons are used where possible, file sizes are right-aligned in the relevant side column, and row height should be kept low enough for laptop screens.
* Folder/path header rows use a very faint folder-yellow tint, a normal grid border, and folder icons so they are visually distinct without becoming decorative.
* Folder rows should prioritize showing the folder path/name over statistics. Folder statistics are useful but secondary and may be shortened as space tightens.
* Folder statistics use natural wording: `0 files`, `1 file`, `2 files`; `0 folders`, `1 folder`, `2 folders`.
* In tree views, direct files may be shown before child folder rows when that makes ownership clearer; the current folder path remains the primary context.
* Missing files and missing folders on either side are explicit: show `<not present>` rather than an empty cell.
* Missing right-side folders show a muted folder icon, `<not present>`, and a tooltip explaining the source folder, target folder, and that AegisSync will create the target folder when included copied files require it.
* Hover text is explanatory, not merely repetitive. File cells explain file decision/action/source/target. Reason cells explain why the file was selected. Folder-missing cells explain folder presence.
* The selected-row details/footer text should name the file or folder first, then label the decision, action, and reason explicitly.
* The action cell uses direct include/skip choices: a directional action glyph for inclusion and a `-` skip control. Skipped rows are greyed out across the full row.
* Filters use human-friendly labels. The text filter has an explicit clear button.
* Keyboard navigation is part of the review UI:

  * `Left Arrow`: collapse the selected folder row.
  * `Right Arrow`: expand the selected folder row and its subfolders.
  * `Up Arrow`: move selection up one visible row.
  * `Down Arrow`: move selection down one visible row. If there is no selection, select the topmost visible row.
  * `Home`: select the first row in the current view, even if it is currently offscreen.
  * `End`: select the last row in the current view, even if it is currently offscreen.
* Folder expand/collapse should not require pixel-perfect mouse targeting. The icon and nearby
  leading whitespace should activate the folder row toggle.

---

## 3. Key User Questions

The UI must answer these questions quickly and unambiguously:

1. What source and target roots are being compared?
2. How many files are included in the sync plan?
3. How many files will be copied, updated, skipped, deleted, excluded, or flagged?
4. Which files are in which folders?
5. Which folders contain changes, errors, conflicts, or exclusions?
6. Why is a given file included or excluded?
7. Why will a given file be copied, updated, skipped, or otherwise acted on?
8. What will happen before the user starts synchronization?
9. Are there warnings or risks that require user attention before execution?

---

## 4. Non-Goals

The first UI design should not attempt to solve everything.

Do not design around:

* Tri-state checkbox folder trees.
* Complex inherited include/exclude interaction inside the tree.
* A full two-way merge conflict editor.
* Visual diffing of file contents.
* A highly customized file explorer replacement.
* A destructive sync experience without a review screen.
* Showing every piece of metadata at once.

The UI should not ask the user to interpret hidden or ambiguous states. If an item is included, excluded, copied, updated, skipped, deleted, or conflicted, the UI should say so plainly.

---

## 5. Primary Concepts

### 5.1 Sync Plan

A `SyncPlan` is the result of comparing a source root and target root.

It contains:

* Source root path
* Target root path
* All compared items
* Folder summaries
* File actions
* Exclusion decisions
* Error states
* Conflict states
* Warning states
* Aggregate counts and sizes

The Sync Plan is inspectable before execution.

### 5.2 Sync Item

A `SyncItem` represents one file or directory known to the plan.

For files, it should expose enough information to drive all views:

* Relative path
* Relative folder path
* File name
* Source full path
* Target full path
* Source exists
* Target exists
* Source size
* Target size
* Source modified time
* Target modified time
* Hash status, if known
* Include/exclude decision
* Planned action
* Decision reason
* Error/warning/conflict information

### 5.3 Folder Summary Data

A `FolderSummary` represents aggregated information for a folder.

It should include:

* Relative folder path
* Total file count
* Included file count
* Excluded file count
* New file count
* Changed file count
* Target-only file count
* Conflict count
* Error count
* Warning count
* Total included size
* Total changed/copied size, if useful
* Child folder count, if useful

The folder summary is not only decorative. It is essential for large sync plans.

### 5.4 Sync Action

Each file should have a clear planned action.

Suggested action values:

* `None`
* `CopyToTarget`
* `UpdateTarget`
* `SkipUnchanged`
* `DeleteFromTarget`
* `TargetOnly`
* `Excluded`
* `Conflict`
* `Error`
* `WarningOnly`

The exact enum names can be adjusted to fit the existing codebase, but the UI should use plain language.

Example UI labels:

* Copy
* Update
* Skip
* Delete
* Target only
* Excluded
* Conflict
* Error

### 5.5 Decision Reason

Every item should be able to explain its decision.

Example reasons:

* Included because it is inside the selected source root.
* Excluded by file extension rule.
* Excluded by folder rule.
* Excluded manually.
* Copied because the target file does not exist.
* Updated because the source file is newer.
* Skipped because source and target match.
* Conflict because both source and target differ.
* Error because the source file could not be read.
* Warning because the path is very long.

This reason should be visible in a column and expanded in a details pane.

---

## 6. Main Layout

The proposed primary layout is:

```text
┌────────────────────────────────────────────────────────────────────────────┐
│ Sync Profile / Current Plan                                                │
│ Source: D:\Tmp                         Target: \\AEGIS\Backup\Tmp          │
├────────────────────────────────────────────────────────────────────────────┤
│ Sync Plan Summary                                                          │
│ Included: 128,421 files · 2.4 TB                                            │
│ New: 1,284 · Changed: 52 · Target only: 0 · Excluded: 714 · Errors: 1        │
├────────────────────────────────────────────────────────────────────────────┤
│ View: [All] [Will Copy] [Will Update] [Target Only] [Excluded]              │
│       [Conflicts] [Errors] [Warnings]                                       │
│ Mode: [Grouped by Folder v]     Search: [_________________________]         │
├────────────────────────────────────────────────────────────────────────────┤
│ Main content area                                                           │
│                                                                            │
│ Depending on selected mode:                                                 │
│ - Grouped by folder                                                        │
│ - Folder tree                                                             │
│ - Action-first filtered mode                                                │
├────────────────────────────────────────────────────────────────────────────┤
│ Details pane: Why is this included? / Why this action?                      │
└────────────────────────────────────────────────────────────────────────────┘
```

The UI does not need a checkbox tree. Instead, it uses:

* clear view modes,
* action filters,
* folder grouping,
* folder summaries,
* decision details.

---

## 7. Required View Modes

The user may choose between multiple view modes.

The following modes should be supported conceptually. Codex may propose an MVP subset, but the design should allow all of them over time.

---

## 7.1 Retired Inline Tree Concept

### Purpose

This retired concept showed folders and files together in a single hierarchical view.

It is useful when the user wants to inspect the exact physical folder structure and see files directly beneath their containing folders.

However, a standard file tree has a serious usability problem:

> When files appear at different indentation levels, the user must visually infer which folder each file belongs to by counting indentation.

This becomes error-prone very quickly.

Example problem:

```text
Fantastiske Billeder
└── Brugge
    └── upload to flickr & 500px
        └── org
            ├── file-under-org.jpg
            ├── file-under-org-2.jpg
        ├── file-under-upload-folder.jpg
    ├── file-under-brugge-folder.jpg
```

This is technically accurate, but visually risky. The user can easily misread which file belongs under which folder, especially in large folders with many files.

Therefore, this mode must not rely on indentation alone.

The design goal for this mode is:

> The containing folder of every visible file must be obvious without requiring the user to count indentation levels.

---

## 7.1.1 Core Rule: Folder Ownership Must Be Explicit

Every file row must make its containing folder clear in at least one of the following ways:

1. by being inside a visibly bounded folder group,
2. by showing a subtle folder ownership label,
3. by using connector lines or guide rails,
4. by showing the containing folder in a hover card,
5. by allowing the user to temporarily highlight all files belonging to the same folder.

AegisSync should not present a pure indentation-only tree for large file sets.

---

## 7.1.2 Recommended Visual Solution: Folder Blocks

Instead of showing a raw tree where files simply hang below folders, the UI should treat each expanded folder as a visible block.

Example:

```text
▾ Fantastiske Billeder                                      1.08 GB · 312 files
  ┌───────────────────────────────────────────────────────────────────────────
  │ ▾ Brugge                                                1.06 GB · 288 files
  │   ┌───────────────────────────────────────────────────────────────────────
  │   │ ▾ upload to flickr & 500px                           124 MB · 48 files
  │   │   ┌───────────────────────────────────────────────────────────────────
  │   │   │ ▾ org                                             53.7 MB · 24 files
  │   │   │   2016-08-06 18-25-04 X-E2.JPG        Copy       3.41 MB
  │   │   │   2016-08-06 18-49-42 X-E2.JPG        Copy       4.87 MB
  │   │   │   story for Brugge.txt                Skip       4.54 KB
  │   │   └───────────────────────────────────────────────────────────────────
  │   │
  │   │   Files directly in: upload to flickr & 500px
  │   │   2016-08-06 16-52-24 X-E2-1.jpg          Copy       2.67 MB
  │   │   2016-08-06 16-55-36 NIKON D5500-1.jpg   Copy       7.10 MB
  │   └───────────────────────────────────────────────────────────────────────
  │
  │   Files directly in: Brugge
  │   2016-08-06 19-02-25 X-E2-1.jpg              Copy       6.51 MB
  └───────────────────────────────────────────────────────────────────────────
```

The important design feature is the “Files directly in:” label.

This prevents the user from having to infer whether files belong to:

* `org`,
* `upload to flickr & 500px`,
* `Brugge`,
* or another parent folder.

---

## 7.1.3 Direct-Children Sections

Whenever an expanded folder contains both subfolders and files, the files that belong directly to that folder should appear under a small direct-children label.

Example:

```text
▾ upload to flickr & 500px
    ▾ org
        file-inside-org-1.jpg
        file-inside-org-2.jpg

    Files directly in: upload to flickr & 500px
        file-directly-in-upload-folder-1.jpg
        file-directly-in-upload-folder-2.jpg
```

Likewise:

```text
▾ Brugge
    ▾ upload to flickr & 500px
        ...

    Files directly in: Brugge
        file-directly-in-brugge-1.jpg
        file-directly-in-brugge-2.jpg
```

This is a simple but important clarification.

It changes the visual meaning from:

> “These files are somewhere around this indentation level.”

to:

> “These files belong directly to this named folder.”

---

## 7.1.4 Folder Boundary Lines / Guide Rails

The tree view should use subtle vertical guide rails or folder block boundaries.

The purpose is not decoration. The purpose is to help the eye track ownership.

Example:

```text
▾ Brugge
│
├─ ▾ upload to flickr & 500px
│  │
│  ├─ ▾ org
│  │  │
│  │  ├─ photo1.jpg
│  │  ├─ photo2.jpg
│  │  └─ story.txt
│  │
│  └─ Files directly in: upload to flickr & 500px
│     ├─ photo-direct-1.jpg
│     └─ photo-direct-2.jpg
│
└─ Files directly in: Brugge
   ├─ brugge-direct-1.jpg
   └─ brugge-direct-2.jpg
```

The visual style should be calm and not overly technical. The guide rails should be subtle, but visible enough that the user can follow folder boundaries.

---

## 7.1.5 Folder Header Rows Should Be Stronger Than File Rows

Folder rows should be visually distinct from file rows.

A folder header row should show:

* folder name,
* total file count below this folder,
* direct file count,
* included file count,
* excluded file count,
* errors/warnings/conflicts,
* total included size.

Example:

```text
▾ org        24 files · 24 included · 0 excluded · 53.7 MB
```

For folders containing direct files and subfolders, it may be useful to show both total and direct counts:

```text
▾ upload to flickr & 500px        48 files total · 24 direct · 24 in subfolders · 124 MB
```

This helps the user understand whether files shown later are direct children or nested descendants.

---

## 7.1.6 Optional Column: Containing Folder

For this tree mode, AegisSync may include a narrow optional column called `Containing Folder`.

In a pure tree, this may seem redundant, but it is useful for avoiding mistakes.

Example:

```text
Name                                      Containing Folder              Action     Size
----------------------------------------------------------------------------------------
2016-08-06 18-25-04 X-E2.JPG              org                            Copy       3.41 MB
2016-08-06 16-52-24 X-E2-1.jpg            upload to flickr & 500px        Copy       2.67 MB
2016-08-06 19-02-25 X-E2-1.jpg            Brugge                         Copy       6.51 MB
```

This column can be hidden by default if the folder block labels are strong enough, but it should be considered for accessibility and user confidence.

---

## 7.1.7 Row Hover Highlight: Show Folder Ownership

When the user hovers over a file row, AegisSync should highlight:

1. the file row,
2. its containing folder header,
3. the folder boundary/block that owns the file.

This gives the user an immediate visual answer to:

> Which folder does this file belong to?

Example behavior:

* User hovers `2016-08-06 16-52-24 X-E2-1.jpg`.
* The row is highlighted.
* The `upload to flickr & 500px` folder header is subtly highlighted.
* The boundary/block for that folder is subtly emphasized.
* A hover info card may appear with full details.

This should be implemented carefully so it does not feel noisy.

---

## 7.1.8 Hover Info Card: Decision and File Details

AegisSync should support a mouse-hover info card similar to Directory Opus file information popups.

This replaces or supplements a permanent details pane.

The hover card should answer:

* What is this file?
* Where exactly is it?
* Is it included?
* What will happen to it?
* Why?
* What source information exists?
* What target information exists?
* Are there warnings or errors?

Example hover card:

```text
2016-08-06 18-25-04 X-E2.JPG
JPEG image

Containing folder:
D:\Tmp\Fantastiske Billeder\Brugge\upload to flickr & 500px\org

Decision:
Included

Reason:
Included because it is below the selected source root:
D:\Tmp\Fantastiske Billeder

Planned action:
Copy to target because the target file does not exist.

Source:
Size: 3.41 MB
Modified: 2016-08-06 18:25:04

Target:
Missing
```

For an excluded file:

```text
story for Brugge - Copy.txt
Text document

Containing folder:
D:\Tmp\Fantastiske Billeder\Brugge\upload to flickr & 500px\org

Decision:
Excluded

Reason:
Excluded by rule:
* - Copy.*

Planned action:
No action. This file will not be synchronized.

Source:
Size: 4.23 KB
Modified: 2016-08-07 01:04

Target:
Not checked
```

For an error:

```text
large-video.mov
Video file

Containing folder:
D:\Tmp\Videos

Decision:
Error

Problem:
Source file could not be read.

Planned action:
Blocked until resolved or skipped.

Error detail:
Access denied.
```

---

## 7.1.9 Hover Card Timing and Behavior

The hover card should behave like an information tooltip, not like a modal dialog.

Recommended behavior:

* Show after a short delay, for example 300–500 ms.
* Do not appear instantly while the user is moving the mouse quickly.
* Stay visible while the mouse remains over the row or card.
* Disappear when the mouse moves away.
* Do not block selection or scrolling.
* Do not obscure the exact row being inspected if avoidable.
* Support copyable full path, if technically convenient.

For keyboard users, the same information should be available through the selected row details pane or a command such as:

```text
Show Details
```

The hover card improves mouse-based exploration, but it should not be the only way to access decision details.

---

## 7.1.10 Details Pane vs. Hover Card

AegisSync may support both:

1. Hover card for quick inspection.
2. Details pane for stable inspection of the selected item.

Recommended behavior:

* Hover card: transient, quick, Opus-like information popup.
* Details pane: stable, updates when the selected item changes.

If the UI must choose only one for the first implementation, the hover card is acceptable for quick clarity, but the details pane is better for accessibility and careful review.

A good compromise:

* Use hover cards in the tree and grouped list.
* Use a collapsible details pane that can be hidden by default.
* Let users pin or open details when they need longer inspection.

---

## 7.1.11 Avoid Ambiguous Mixed Lists

Do not show this kind of structure without clarification:

```text
▾ org
    file1.jpg
    file2.jpg
file3.jpg
file4.jpg
```

The user may not immediately know whether `file3.jpg` belongs to `org`, the parent folder, or some other section.

Instead, show:

```text
▾ org
    file1.jpg
    file2.jpg

Files directly in: upload to flickr & 500px
    file3.jpg
    file4.jpg
```

This was a core rule for the inline tree concept.

---

## 7.1.12 Retired MVP Notes

This concept has been retired in favor of `Grouped by folder` and `Folder tree`. If it is
ever revisited, it should include:

1. Folder header rows with counts and size.
2. Direct-children labels:

   * `Files directly in: [folder name]`
3. Hover highlight of the containing folder.
4. Hover info card with:

   * containing folder,
   * decision,
   * reason,
   * planned action,
   * source info,
   * target info.
5. Lazy expansion of folders.
6. Keyboard collapse/expand and row navigation.

Defer:

* complex custom guide-rail rendering,
* pinned hover cards,
* full metadata display,
* advanced column customization.

---

## 7.1.13 Acceptance Criteria

This view mode is acceptable only if the following are true:

1. A user can tell which folder a file belongs to without counting indentation.
2. Files directly inside a parent folder are clearly separated from files inside child folders.
3. Hovering a file clearly identifies its containing folder.
4. Hovering a file explains why it is included, excluded, copied, updated, skipped, or blocked.
5. Folder rows summarize their contents.
6. Large trees can be expanded gradually without freezing the UI.
7. The view remains readable when folders contain both files and subfolders.
8. Folder rows can be collapsed and expanded with the keyboard.
9. Missing files and folders are shown explicitly rather than as blank space.

If these criteria cannot be met cleanly, this mode should be deferred and the default should remain `Grouped Flat List by Folder`.

---

# 7.2 View Mode: Grouped Flat List by Folder

## Purpose

This should probably be the default mode.

It shows a flat recursive list, grouped by folder path.

Example:

```text
▾ Brugge\upload to flickr & 500px\org
  24 files · 24 included · 148 MB

    Status     Action    Name                                  Size      Reason
    New        Copy      2016-08-06 18-25-04 X-E2.JPG           4.2 MB    Target missing
    New        Copy      2016-08-06 18-49-42 X-E2.JPG           4.0 MB    Target missing
    Same       Skip      story for Brugge.txt                   3 KB      Files match
    Excluded   Excluded  story for Brugge - Copy.txt            3 KB      Excluded by rule
```

## Requirements

Each folder group header should show:

* Relative folder path
* Total files
* Included files
* Excluded files
* Total included size
* Error/warning/conflict indicators if present

Each file row should show:

* Status
* Planned action
* File name
* Size
* Modified date, if useful
* Reason
* Warning/error indicator, if applicable

## Strengths

* Strong balance between simplicity and folder awareness.
* Shows exactly which files belong to which folder.
* Works well with action filters.
* Easier to scan than a deeply nested tree.

## Weaknesses

* Very large folders can still produce many rows.
* Group expansion/collapse must be efficient.

## Design Notes

This should be optimized as a virtualized flat row list if WPF grouping becomes too expensive.

A recommended implementation approach is to represent group headers and file rows as a single flattened row sequence:

```csharp
abstract class SyncPlanRowViewModel
{
    public abstract SyncPlanRowKind Kind { get; }
}

sealed class FolderTreeHeaderRowViewModel : SyncPlanRowViewModel
{
    public string RelativeFolderPath { get; }
    public int TotalFiles { get; }
    public int IncludedFiles { get; }
    public long IncludedBytes { get; }
    public bool IsExpanded { get; set; }
}

sealed class FileSyncRowViewModel : SyncPlanRowViewModel
{
    public string FileName { get; }
    public string RelativeFolderPath { get; }
    public SyncAction PlannedAction { get; }
    public string Reason { get; }
}
```

This avoids relying too heavily on WPF `CollectionViewSource` grouping for massive datasets.

---

# 7.3 View Mode: Sync-Preview / Action-First View

## Purpose

This mode organizes the UI around what AegisSync intends to do.

It answers:

> What will happen if I run synchronization now?

The user clicks a category, and the file list is filtered accordingly.

## Top-Level Summary

Example:

```text
Sync Plan
────────────────────────────────────
Source root: D:\Tmp
Target root: \\AEGIS\Backup\Tmp

Included:       128,421 files   2.4 TB
New:              1,284 files   38 GB
Changed:             52 files   4.1 GB
Deleted:              0 files
Excluded:           714 files   9.8 GB
Errors:               1 file
Conflicts:            3 files
```

Below that:

```text
View:
[All] [Will Copy] [Will Update] [Target Only] [Excluded] [Conflicts] [Errors]
```

## Requirements

Each number in the summary should be clickable or otherwise usable as a filter.

For example:

* Clicking `Excluded: 714` filters the main list to excluded items.
* Clicking `Errors: 1` filters to error items.
* Clicking `New: 1,284` filters to files that will be copied to the target.
* Clicking `Changed: 52` filters to files that will update existing target files.

## Strengths

* Excellent for sync verification.
* Prevents the user from drowning in unchanged files.
* Makes risks and consequences clear.
* Strong fit for pre-sync review.

## Weaknesses

* Less folder-oriented unless combined with grouped list mode.
* Needs clear mapping between summary categories and file actions.

## Design Notes

This is not necessarily a separate screen. It can be a persistent top section above the current selected main view.

Recommended design:

```text
Summary category selected: [Excluded]
Main mode selected: [Grouped by Folder]

Result:
The grouped list shows only excluded files, grouped by their folder.
```

This combines action-first filtering with folder-aware display.

---

# 7.4 Retired Folder-Level Summary Concept

## Purpose

This retired concept showed folders only, with aggregate counts.

The current implementation does not expose this as a separate view mode. Folder-level summaries are
available on collapsible folder rows in `Grouped by folder` and `Folder tree`, so a fully collapsed
tree gives the same overview without a separate mode.

Example:

```text
Folder                                         Files   Included   New   Changed   Excluded   Errors   Size
----------------------------------------------------------------------------------------------------------
Brugge\upload to flickr & 500px\org              24         24    24         0          0        0   148 MB
Zyxel NAS326\firmware                            12         10     1         2          2        1    82 MB
Photos\2024\Raw                               3,842      3,842   400        12          0        0   96 GB
```

## Requirements

Columns should include:

* Folder path
* Total files
* Included files
* New files
* Changed files
* Target-only files, if applicable
* Excluded files
* Conflicts
* Errors
* Warnings
* Included size
* Changed/copied size, if useful

## Historical Interactions

Clicking a folder row would have switched to Grouped Flat List mode or filtered the file list to that folder.

Clicking a number should filter the file list to that category within that folder.

Examples:

* Click folder path: show all files in folder.
* Click `Excluded = 2`: show the two excluded files in that folder.
* Click `Errors = 1`: show the error item in that folder.

## Strengths

* Excellent overview mode.
* Scales better than file-level views.
* Helps users find problematic folders quickly.
* Gives the user “forest before trees.”

## Weaknesses

* Does not show individual file names until the user drills in.
* Requires reliable folder aggregation.

---

# 7.5 View Mode: Final Selection Summary Before Execution

## Purpose

Before synchronization begins, AegisSync should present a final confirmation summary.

This should be a separate review step or a prominent panel shown when the user clicks a command such as:

```text
Start Synchronization
```

Example:

```text
Ready to synchronize

Source: D:\Tmp
Target: \\AEGIS\Tmp

Will copy:
  1,284 files
  38.2 GB

Will update:
  52 files
  4.1 GB

Will delete:
  0 files

Will skip:
  43,002 unchanged files

Excluded:
  714 files
  9.8 GB

Warnings:
  1 long path
  2 access-denied files
```

## Requirements

Every count should be clickable or inspectable.

For example:

```text
Excluded: 714
```

Clicking this should filter the main file list to excluded files.

Warnings should be inspectable before execution.

Errors and conflicts should either block execution or require an explicit user decision, depending on AegisSync’s sync rules.

## Design Notes

This view is important for trust. The user should never feel that AegisSync is about to do something hidden.

If destructive actions are supported, such as deleting from target, those actions must be extremely visible.

Suggested visual ordering:

1. Copy
2. Update
3. Delete
4. Skip
5. Excluded
6. Warnings
7. Errors
8. Conflicts

If delete count is non-zero, it should receive special emphasis.

---

# 7.6 Details Pane: “Why Is This Included?”

## Purpose

For trust, every file should be able to explain its sync decision.

When a file or folder is selected, a details pane should answer:

* What item is selected?
* Is it included or excluded?
* What is the planned action?
* Why?
* What source information exists?
* What target information exists?
* Are there warnings, errors, or conflicts?

Example:

```text
Selected file:
D:\Tmp\Fantastiske Billeder\Brugge\upload to flickr & 500px\org\photo.jpg

Decision:
Included

Reason:
Inherited from selected folder:
D:\Tmp\Fantastiske Billeder

Planned action:
Copy to target because file does not exist there.

Source:
Size: 4.2 MB
Modified: 2016-08-06 18:25:04

Target:
Missing
```

## Requirements

The details pane should work for both file rows and folder rows.

For a folder, it might show:

```text
Selected folder:
D:\Tmp\Fantastiske Billeder\Brugge\upload to flickr & 500px\org

Decision:
Included

Summary:
24 files
24 included
0 excluded
24 will be copied
0 errors
148 MB included

Reason:
Included because it is below the selected source root.
```

For an excluded file:

```text
Decision:
Excluded

Reason:
Excluded by rule:
*.tmp

Planned action:
No action. This file will not be copied or updated.
```

For an error:

```text
Decision:
Error

Problem:
Source file could not be read.

Planned action:
Blocked until resolved or skipped.

Details:
Access denied.
```

## Design Notes

The details pane is not merely optional metadata. It is part of the trust model.

The user should not have to guess why AegisSync made a decision.

---

## 8. Filtering Model

The UI should support simple, explicit filters.

Recommended primary filters:

```text
[All]
[Will Copy]
[Will Update]
[Target Only]
[Will Delete]
[Skipped]
[Excluded]
[Conflicts]
[Errors]
[Warnings]
```

Filters should be combinable with search and folder scope where reasonable.

Examples:

* Show all excluded files.
* Show all excluded files under `Brugge`.
* Show all errors.
* Show all files named `*.jpg` that will be copied.
* Show all target-only files.

The UI should visibly display the active filter.

Example:

```text
Filter: Excluded
Scope: Brugge\upload to flickr & 500px
Search: .jpg
Showing: 12 files
```

---

## 9. Search Model

The UI should include a search box.

Search should match:

* File name
* Relative folder path
* Full source path, if needed
* Full target path, if needed
* Extension
* Reason text, possibly
* Error/warning text, possibly

Search should not hide the active filter state. If the user is filtering to `Excluded` and searches for `.jpg`, the UI should make clear that it is showing excluded `.jpg` files only.

---

## 10. Folder Path Display Rules

Folder paths are central to this UI. They must be readable.

Use relative folder paths by default.

Example:

```text
Brugge\upload to flickr & 500px\org
```

Avoid showing full paths repeatedly in the main grid when they are long.

When space is tight, folder path text is more important than folder statistics. Truncate folder
paths from the front so the last path segments remain visible. If folder statistics cannot fit,
drop or shorten them in this priority order: included/excluded counts first, then total size, then
folder count, and only then file count.

The full path should be available in:

* tooltip,
* details pane,
* copy path command,
* context menu.

The UI should distinguish between:

* Relative folder path
* File name
* Source full path
* Target full path

Do not concatenate everything into one unreadable column unless the user explicitly chooses a full-path mode.

---

## 11. Recommended Columns

### 11.1 File-Level Views

Recommended file row columns:

```text
Status
Action
Name
Relative Folder
Size
Source Modified
Target Modified
Reason
Issue
```

In grouped-by-folder mode, the `Relative Folder` column may be hidden because the folder group header already provides it.

### 11.2 Folder-Level Summary Data

Folder rows should expose these summary values through row text, hover text, and details panes where
space allows:

```text
Folder
Files
Included
New
Changed
Target Only
Excluded
Conflicts
Errors
Warnings
Included Size
```

### 11.3 Final Summary View

Recommended categories:

```text
Will copy
Will update
Will delete
Will skip
Excluded
Warnings
Errors
Conflicts
```

Each category should show:

* Count
* Size, where meaningful
* Click/filter behavior

---

## 12. Status and Action Terminology

The UI should use consistent plain-language terms.

Suggested terms:

| Internal Meaning                      | UI Label    |
| ------------------------------------- | ----------- |
| File exists only in source            | New         |
| File will be copied to target         | Copy        |
| File exists on both sides and differs | Changed     |
| Target will be overwritten/updated    | Update      |
| File exists only in target            | Target only |
| File will be deleted from target      | Delete      |
| Source and target match               | Same        |
| No action needed                      | Skip        |
| File excluded from sync               | Excluded    |
| Cannot decide safely                  | Conflict    |
| Operation cannot proceed              | Error       |
| Needs attention but may not block     | Warning     |

Avoid technical or ambiguous terms in the main UI.

---

## 13. Interaction Principles

### 13.1 Clicking a Summary Number Filters the List

If the UI shows:

```text
Excluded: 714
```

Then clicking `714` or the whole `Excluded` card should show those excluded files.

### 13.2 Folder Rows Expand and Collapse

Clicking a folder row should expand or collapse that folder’s files.

### 13.3 File Rows Explain Themselves

Selecting a file row should update the details pane.

### 13.4 Folder Rows Explain Themselves

Selecting a folder group/header should update the details pane with folder-level summary and decision logic.

### 13.5 No Hidden Destructive Actions

If deletions are supported, they must be visible in:

* top summary,
* filters,
* final confirmation,
* row action,
* details pane.

### 13.6 Avoid Ambiguous Checkbox Behavior

Do not use tri-state folder trees in the initial design.

If inclusion/exclusion selection is later added, it should be explicit and explained.

---

## 14. View Model Suggestions

Codex should design view models that separate sync data from UI presentation.

Suggested conceptual classes:

```csharp
public sealed class SyncPlanViewModel
{
    public string SourceRoot { get; }
    public string TargetRoot { get; }

    public SyncPlanSummaryViewModel Summary { get; }

    public IReadOnlyList<SyncItemViewModel> Items { get; }

    public IReadOnlyList<SyncPlanRowViewModel> CurrentRows { get; }

    public SyncViewMode SelectedViewMode { get; set; }
    public SyncActionFilter SelectedFilter { get; set; }
    public string SearchText { get; set; }

    public SyncDecisionDetailsViewModel? SelectedDetails { get; }
}
```

Suggested row model:

```csharp
public abstract class SyncPlanRowViewModel
{
    public abstract SyncPlanRowKind Kind { get; }
}

public enum SyncPlanRowKind
{
    FolderTreeHeader,
    File
}
```

Folder row:

```csharp
public sealed class FolderTreeHeaderRowViewModel : SyncPlanRowViewModel
{
    public string RelativeFolderPath { get; }
    public string FolderDisplayName { get; }
    public int TotalFiles { get; }
    public int IncludedFiles { get; }
    public int ExcludedFiles { get; }
    public int ErrorCount { get; }
    public long IncludedBytes { get; }
    public bool IsExpanded { get; set; }
}
```

File row:

```csharp
public sealed class FileSyncRowViewModel : SyncPlanRowViewModel
{
    public string Name { get; }
    public string RelativeFolderPath { get; }
    public string SourceFullPath { get; }
    public string TargetFullPath { get; }

    public SyncItemStatus Status { get; }
    public SyncPlannedAction PlannedAction { get; }

    public long? SourceSize { get; }
    public long? TargetSize { get; }

    public DateTimeOffset? SourceModified { get; }
    public DateTimeOffset? TargetModified { get; }

    public string Reason { get; }
    public string? Issue { get; }
}
```

Folder rows carry folder-level summary data directly; there is no separate folder-summary row type in
the current implementation.

Decision details:

```csharp
public sealed class SyncDecisionDetailsViewModel
{
    public string SelectedPath { get; }
    public string Decision { get; }
    public string Reason { get; }
    public string PlannedAction { get; }

    public string? SourceSummary { get; }
    public string? TargetSummary { get; }

    public IReadOnlyList<string> Warnings { get; }
    public IReadOnlyList<string> Errors { get; }
}
```

---

## 15. Performance Requirements

AegisSync may need to handle very large file sets.

The UI design should assume:

* Thousands of folders.
* Tens or hundreds of thousands of files.
* Large media collections.
* Network paths.
* Slow scans.
* Partial/incremental results.

Important requirements:

1. The UI must remain responsive while scanning.
2. Rows should be virtualized.
3. Large grouped lists should not create a visual element for every row up front.
4. Folder summaries should be calculated efficiently.
5. The user should be able to filter to important items instead of browsing everything.
6. Long operations should be cancellable.
7. The UI should support incremental progress updates.

Recommended WPF concerns:

* Use virtualization for file lists.
* Be careful with WPF `TreeView` for huge trees.
* Be careful with `CollectionViewSource` grouping for massive datasets.
* Consider a flattened row model for grouped views.
* Avoid excessive property change notifications during bulk updates.
* Batch UI updates when scan results arrive.

---

## 16. Suggested MVP

The first version should not implement every possible mode.

Recommended MVP:

### Required

1. Sync Plan Summary
2. Action filters
3. Grouped Flat List by Folder
4. Folder tree with collapsible folder rows
5. Details Pane explaining selected item
6. Final confirmation summary before execution

### Optional for MVP

1. Advanced search
2. Side-by-side compare view
3. Column customization
4. Export report

The most important MVP view is:

> Grouped Flat List by Folder + Action Filters + Details Pane

This combination solves the central problem:

* which files are in which folders,
* what will happen to them,
* why.

---

## 17. Suggested Initial UI Flow

1. User selects or opens a sync profile.
2. AegisSync scans source and target.
3. A Sync Plan Summary appears.
4. Default view opens as `Grouped by Folder`.
5. User can click summary categories to filter:

   * Will Copy
   * Will Update
   * Excluded
   * Errors
   * Conflicts
6. User can switch to Folder tree or collapse folders to inspect folder-level totals.
7. User selects any file or folder to see the explanation pane.
8. User clicks `Start Synchronization`.
9. A final confirmation summary appears.
10. User confirms or returns to review.

---

## 18. Design Tone

The UI should feel like a serious backup/synchronization tool, not a general-purpose file explorer.

It should be:

* calm,
* clear,
* predictable,
* sparse,
* informative,
* trustworthy.

Avoid making the user decode complex iconography or hidden state.

Text is acceptable where text improves trust.

Examples:

Good:

```text
Copy to target because target file is missing.
```

Bad:

```text
Δ / R / inherited state icon only
```

Good:

```text
Excluded by rule: *.tmp
```

Bad:

```text
Grey unchecked row with no explanation
```

---

## 19. Open Design Questions for Codex

Codex should propose answers to the following:

1. Should the default main content control be a `DataGrid`, `ListView`, or custom virtualized control?
2. How should grouped rows be represented efficiently in WPF?
3. Should `Grouped by folder` remain as a separate mode if a fully collapsed `Folder tree` covers
   the same inspection need?
4. How should the UI avoid expensive regrouping when filters change?
5. What is the cleanest separation between sync engine models and UI view models?
6. How should click-to-filter summary cards be implemented?
7. Should the final confirmation screen be a modal dialog, separate page, or expandable panel?
8. Which columns should be visible by default in each mode?
9. How should long paths be displayed and copied?
10. How should warnings and errors be surfaced without overwhelming the user?

---

## 20. Deliverables Requested from Codex

Codex should use this document to produce a concrete UI design proposal for AegisSync.

The proposal should include:

1. Recommended WPF layout.
2. Recommended view model structure.
3. Recommended row model structure.
4. Recommended default view.
5. Recommended MVP scope.
6. Suggested XAML structure.
7. Suggested filtering model.
8. Suggested details pane design.
9. Performance concerns and mitigations.
10. Implementation sequence.

The resulting design should preserve the main goal:

> AegisSync must let the user understand, with minimal confusion, which files are in which folders, what will happen to them, and why.
