# AegisSync UI Concept

## 1. Purpose

This document captures the current durable concept for the AegisSync WPF UI. It describes the
accepted product shape and plan-review interaction model without committing to exact XAML,
colors, or visual styling.

Stable behaviour rules live in `docs/AegisSync-UIBehaviour.md`. This concept explains how those
rules fit together as a user experience.

## 2. UI role

The UI is a control surface. It controls and observes jobs, but it does not perform long-running
transfer, hashing, verification, endpoint finalization, durable job execution, or resume logic.

The orchestrator service owns durable job state and approved execution. The UI may close at any
time without cancelling service-owned work. Reopening the UI reconnects to the orchestrator service and
shows current service/job state.

## 3. Primary window model

AegisSync is centered on the Jobs page. Earlier concepts included a permanent left navigation rail,
but the current product surface uses horizontal space for named jobs, folder pairs, run history,
and run details.

Primary surfaces:

- **Jobs**: default hub for saved named jobs, folder pairs, latest status, run history, run details,
  deep verification, and run-again flows.
- **Add job / edit job**: creates or edits saved named job definitions. Profile JSON remains the
  storage and CLI artifact; users primarily think in named jobs.
- **Run preparation and plan review**: launched from a selected named job. It prepares all enabled
  folder pairs, presents one combined review, and ends with a single reviewed `Run` command.
- **Reports and details**: opened from the relevant job/run context rather than as the main
  navigation focus.
- **Runtime details / Clear setup**: operational surfaces for service paths and conservative
  setup-data cleanup.

## 4. Run flow

The normal WPF run flow is:

```text
selected named job -> prepare run -> combined plan review -> Run -> retained review plan with execution state
```

Preparation is orchestrator-service-owned. Preflight runs before scan/compare/plan work. Blocking
preflight errors stop the run flow; warnings are visible but can allow continuation. Scan, compare,
plan, and deep-verification preparation work runs as durable wizard tasks so the UI can poll,
cancel, and display activity without owning the work.

The plan review page is the final review surface. There is no separate user-facing Submit page in
the primary WPF flow. Pressing `Run` submits the reviewed plan artifacts to the orchestrator service and
navigates to the retained review plan for the submitted run, where the planned actions remain
visible while per-action state updates.

In Jobs, `Run` selects Fast and `Run with deep verify` selects Checksum for every enabled
pair. Refresh retains the choice for that run. Both paths verify every transfer using SHA-256.

The focused run shell treats the main window title-bar close button as navigation back to Jobs
while the user is in Prepare run, Plan review, or a retained submitted-run view. This
keeps the desktop UI centered on the Jobs hub and avoids accidentally exiting the control surface
when the user reflexively closes a focused run surface. Closing from the Jobs page still closes the
application normally.

## 5. Combined plan review

For named jobs with multiple folder pairs, the user reviews one combined run-level plan. Internal
folder-pair and plan/action identity remains preserved for execution, reports, troubleshooting,
and recovery, but it is not the primary review axis.

The review must answer:

- Which files and folders are affected?
- What will AegisSync do?
- Why was each action proposed?
- Which side currently owns the visible file or folder?
- Are there warnings, conflicts, skips, failures, or destructive actions?

Accepted design decisions:

- Review uses four fixed columns called **Left path**, **Action**, **Right path**, and **State**.
- Each copy arrow points toward the destination. A combined review can show both directions.
  Mirror removal labels name the destination side affected by that action.
- Supported review modes are **Grouped by folder** and **Folder tree**.
- Folder tree is preferred for large trees. Each folder pair shows both folder names in its root
  row, with the full paths available on hover.
- Grouped by folder uses collapsible folder rows with file rows beneath the owning folder.
- Folder ownership must be explicit. The UI must not rely on indentation alone for the user to
  infer which folder owns a file.
- Missing files and missing folders are shown explicitly as `<not present>`, not as blank cells.
- File sizes are shown on the side where the file exists.
- Folder rows prioritize folder path/name. Statistics are useful but secondary and may be shortened
  before folder path context is lost.
- Row text and tooltips explain decisions in user language, such as `Only on left` or
  `Files differ`, not raw enum names.
- The selected-row details area names the file or folder first, then labels decision, action, and
  reason explicitly.
- The review can be detached into a larger resizable window while preserving the same selection and
  review state.
- Keyboard navigation supports Up/Down, Home/End, Left to collapse, and Right to expand.
- Folder expand/collapse mouse targets include the icon and nearby leading whitespace, not only the
  exact glyph pixels.

The UI intentionally avoids tri-state checkbox folder trees. They are too easy to misread in a
safety-critical review. Inclusion/exclusion decisions should use explicit per-action choices and
clear explanation.

## 6. Plan editing

Plan editing is limited to safe choices exposed by the Application/orchestrator workflow:

- process/approve an action;
- ignore/skip an action;
- quarantine where executable support exists;
- rename incoming as a numbered duplicate where executable support exists;
- leave a conflict unresolved where two-way support exists.

There is no ambiguous "keep both" command. Future preservation actions use explicit wording such
as "rename incoming file" or "copy incoming as numbered duplicate."

## 7. Jobs and run inspection

The Jobs page is organized around saved named jobs rather than raw run IDs. Selecting a named job
shows its folder pairs and run history. Selecting a run allows the retained review plan to be
opened for live or completed inspection.

The Runs table shows one row per launch with Started, Status and Updated. The Run details table
always shows Time, Pair, File, State and Message. A pair with no submitted work contributes no
file rows. Run details shows the selected run's ID above its status for troubleshooting.

The retained review plan shows:

- workflow stage;
- action counts and byte progress;
- current and last-minute copy/verify throughput;
- cautious ETA supplied by Application/orchestrator code;
- latest activity;
- per-action rows with the planned action and current state kept separate;
- pause/resume/cancel availability;
- report access when available.

The Jobs page exposes `Review plan` for a selected run when retained plan artifacts are available.
That surface answers both "which files/folders were selected and why" and "what is happening or
what happened."

Operational artifact commands are secondary. Opening job artifact folders, opening report
files/folders, and opening retained preparation task details live behind a `More` menu because they
are primarily diagnostic/audit tools rather than the normal user workflow.

## 8. Setup-data cleanup

`Clear setup` is an operational cleanup surface, not a sync workflow. It previews exactly which
AegisSync setup-data artifacts will be removed before clearing anything.

The cleanup UI must:

- list reset areas and the exact files/folders that will be removed;
- support clearing selected areas or all listed areas;
- select/deselect listed files when an area is checked or unchecked;
- explain the application effect of each reset area;
- avoid removing source or destination folders;
- block clearing while active wizard tasks would make cleanup unsafe;
- refresh the preview automatically after a successful clear.

The reset areas are defined by the orchestrator service and Application cleanup model. The WPF UI displays
the preview and sends the selected area kinds back to the orchestrator; it does not decide filesystem
cleanup policy.

## 9. Anti-goals

- No plan-less execute path.
- No UI-side file transfer, hashing, verification, endpoint finalization, durable job execution, or
  resume logic.
- No hidden destructive actions.
- No UI-owned durable job state.
- No raw internal IDs as the primary user-facing navigation model.
- No design-session artifacts in active documentation once their durable decisions have been moved
  into formal docs.
