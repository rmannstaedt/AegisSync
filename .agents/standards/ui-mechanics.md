# UI Mechanics Standards

Use this file for WPF/MVVM changes involving profile editing, folder-pair editing, plan review, filtering, action
approval/skipping, progress display, report viewing, or UI state.

Also check `.agents/standards/ui-design-standards.md`.

## UI role

The UI is a control surface. It manages user intent and displays status. It must not perform long-running transfer, hashing,
verification, endpoint finalization, durable job execution, or resume logic.

## MVVM boundaries

- ViewModels own UI state, commands, validation state, filters, selection, and display models.
- Application services own workflow and policy.
- Infrastructure owns concrete filesystem, persistence, hashing, endpoint, and report implementations.
- Code-behind is acceptable only for WPF-specific view mechanics.

## Profile and folder-pair behaviour

- Profile edits should not be silently lost.
- Show left and right paths and the sync direction in Jobs and the job editor.
- Show Mirror left to right, Mirror right to left, and Synchronise when the pointer rests on the Sync arrow.
  Keep click and keyboard access. Opening the hover menu leaves the current selection and focus in place.
- Show proposed removals in Review. Use the same labels for Review's direction choices.
- The Run buttons select comparison for all enabled pairs. Refresh keeps that choice.
- Every transfer requires SHA-256 verification.
- Direction must be clear for one-way sync.

## Plan review behaviour

- Plan review is mandatory before execution.
- Fast Review displays differences in relative path, size or modification time. A transfer
  checksum in retained metadata cannot add a hash difference to the Review explanation.
- Combined multi-folder-pair reviews should be presented as one run-level plan, not as serial
  folder-pair pages.
- Action reasons should be visible and phrased for users.
- Large action lists need filtering by folder/location, action, decision/status, reason, conflict,
  and error. Internal folder-pair identity should not be the primary review axis.
- Large tree reviews should provide folder-structured modes, explicit missing-side markers,
  detachable inspection, and keyboard navigation for row selection and folder collapse/expand.
- Safe edits include approve, skip, quarantine, rename incoming, or mark conflict unresolved.
- The Review action menu shows three direction icons with hover labels. The saved direction
  supplies the defaults. The selection can use either direction or the baseline comparison.
  The separate dash skips items where available. Folder choices apply to all eligible descendants,
  even under a filter or collapsed folder. A later file choice overrides its folder choice.
  The combined run waits for resolved conflicts.
- Preserve the selection of visible rows when a Review action rebuilds the grid. Match rows by
  folder pair, relative path, and file or folder kind so revised action IDs can change safely.
- Refresh compares the current folders before submission. It carries applicable choices within
  each pair to the new revision, including after a partial failure. New differences use the saved
  job default even inside a previously edited folder.
- Avoid ambiguous “keep both” wording.

## Execution and progress behaviour

- Keep preparation metadata and content counters distinct through polling and completion.
  Metadata describes the complete inventory. Content uses observed bytes and completed digests
  during work and validated manifest digests in the preparation summary. Use a single preparation
  ETA for discovered work, and leave the aggregate target open while more pairs can request hashes.

- Keep the endpoint's temporary file wait visible while progress continues for other files.
  Treat any reported application as an observation. Clear resolved waits and count a lock as a
  failure only when the endpoint reports expiry. The UI never probes or retries a file.
- Execution starts only from an approved plan.
- Execution is submitted to the orchestrator service.
- UI remains responsive during long-running work.
- Jobs shows one row per launch. Use the same bounded file activity table for all runs. Identify
  each row by pair and file, even when two pairs have the same relative path. Keep report choices
  under More and resolve the folder from the selected launch.
- Status distinguishes copy, verification, finalization, skip, fail, pending, mismatch, cancellation, and completion.
- Copy success and verification success are distinct.
- Show a pause request until workers acknowledge interruption. Display the
  acknowledged state from the Orchestrator.
- Refresh a compact run or group snapshot separately from bounded row pages. Back off when
  unchanged. Cancel background polls when a surface is hidden or replaced.
- Retained Review observation owns its run identity and cursors. Loading, discarding, or switching
  a draft or run invalidates earlier responses. Use the same Orchestrator projection in Jobs and Review.
- The focused run shell treats the main window title-bar close button as navigation back to Jobs
  during Prepare, Plan review, and retained submitted-run views. Do not use this as a
  backend cancellation mechanism; running jobs remain service-owned.
- For normal sync runs, Review plan is the primary inspection surface before, during, and after
  execution. It should keep planned action and execution state separate. Technical artifact access
  such as artifact folders, report folders/files, and retained preparation tasks belongs behind a
  secondary menu.
- Review plan keeps the planned `Action` stable. The `State` column shows the review reason before
  submission and execution state during/after execution.
- Long active copy/verify states may show an inline State-cell progress bar. Use text only for
  operations expected to finish in less than five seconds. For longer operations, sample from the
  first second, expand the row only while the progress bar is visible, and shrink the row when the
  operation leaves that active progress state.

## Warnings

Warn clearly for:

- deletion;
- replacement without quarantine;
- no-verification mode;
- conflicts;
- source-changed/unstable files;
- verification mismatch;
- endpoint unavailable, unpaired/untrusted, or blocked by optional restricted-path policy;
- suspicious mass-change batches.

## Testing posture

Prefer ViewModel tests for early UI behaviour. Avoid brittle visual automation until the engine and main workflows are stable.
