# AegisSync UI Behaviour Rules

These rules define stable UI behaviour without committing to exact screen layout. They are suitable for WPF ViewModel design and tests
even while the visual design is still early.

## UI role

### UI-ROLE-001 — UI is a control surface

The UI controls and observes jobs. It does not perform long-running transfer, hashing, verification, endpoint finalization,
durable job execution, or resume logic.

### UI-ROLE-002 — Services own execution state

The UI displays service state but does not become the durable source of job truth.

### UI-ROLE-003 — UI actions map to explicit workflow stages

UI commands should make the current stage clear: prepare, plan review, execution, verification, report, repair/retry.

## Named job and folder-pair behaviour

### UI-JOBDEF-001 — Named jobs are user-visible

The UI presents reusable synchronization definitions as named jobs. A job name is required when
creating a new job, and that name becomes the saved definition that future runs use.

### UI-JOBDEF-002 — Profile storage is not the primary UI concept

The implementation may persist named jobs with profile JSON, but the WPF UI should not require a
separate "create profile" workflow. Users create a named job, then run it zero or more times.

### UI-JOBDEF-003 — Unsaved definition changes are visible

The UI should make unsaved named-job/folder-pair changes visible and should not discard them silently.
If another operator saves or deletes the definition while it is open, a stale save leaves the
editor's changes available. Reload the current definition before applying the edits again.
When switching jobs or closing AegisSync from the Jobs pane, incomplete folder-pair edits can be
discarded explicitly or kept open for editing. A valid draft can also be saved before continuing.

### UI-JOBDEF-004 — New named jobs and copies are explicit

The primary `Add job` action always starts an empty job editor with keyboard focus in **Job name**.
A selected named job can be cloned
with an explicit `Copy` command so the user can create a similar job without editing the original.
A selected named job can be removed with `Delete`, but only after a confirmation prompt.
Confirming deletion also discards that job's unsaved folder-pair edits in the Jobs pane.

### UI-FOLDERPAIR-001 — Folder pairs are listed clearly

The Jobs pane and job editor show both paths and the sync direction. The direction picker
labels its one-way choices **Mirror left to right** and **Mirror right to left**. Hovering over
the arrow opens the choices without moving keyboard focus or changing the direction. Clicking
or using the keyboard also opens the picker. Review shows the files and folders proposed for removal.
The operator chooses the comparison when starting the job. Internal keys and storage names are not primary user-facing fields.

The saved order is used for display. The services determine scan and execution order using
storage availability and safety constraints. Independent pairs can advance concurrently.

### UI-FOLDERPAIR-002 — Saved folder pairs are active

Every pair listed in a named job is active. The job editor has no enable/disable control.
In Review, choosing **Skip** for a pair excludes it from this run only. In Jobs, **Remove**
excludes it from future runs once the job is saved.

Each Add, Edit or Copy window retains its own draft and revision. Renaming or copying
keeps the saved endpoint identifiers and machine names. If a save is still running,
subsequent edits stay unsaved. A missing or replaced definition cannot open another
job's draft.

### UI-FOLDERPAIR-003 — Direction is explicit

For one-way sync, the UI must make the saved default clear. Copy arrows, side-by-side metadata,
and removal labels in Review reflect the resulting action, including any explicit direction choice.

## Prepare-run behaviour

### UI-PREPARE-001 — Preflight and compare can be presented together

The UI may present preflight checks and scan/build-plan progress as one coherent `Prepare run`
stage. Internally, preflight still runs first and compare must not start while blocking preflight
errors are present.

If the user navigates Back while scan/build-plan work is still running, the UI should ask whether to
stop preparation before returning to the previous step. Preparation cancellation targets the temporary
scans, hashes, and plan generation for that task. Preparation and deep verification remain
**Cancelling** while endpoint work is still stopping or the Orchestrator is waiting for an
unreachable endpoint. **Cancelled** means the task and its endpoint work have settled.

When a run is started from a selected named job, Back from the first Prepare-run screen returns to
the Jobs page. AegisSync does not support ad-hoc run preparation from loose left/right paths; named
job creation and folder-pair editing belong in the `Add job` / edit-job-definition experience.

When the focused named-job run shell is showing Stage 1/Prepare, Stage 2/Plan review, submitted
live Plan review, or a retained submitted-run view, closing the main window with the title-bar close button
should behave as "return to Jobs" rather than closing the application. This close-as-navigation
rule applies only to the focused run shell. Closing from the Jobs page still exits the UI normally,
and the older folder-pair entry step is not intercepted.

The Jobs and Review completion sounds use the same saved preference. Load the preference
from the Orchestrator before playing a sound, including on the first opening after a restart.
A legacy configuration without this option enables sounds by default.

When preparation produces proposed actions, the UI may automatically reveal the combined Plan
review instead of requiring a separate "Review plan" click. Preflight, scan, and plan-generation
results must remain readable on Plan review through a compact preparation summary with expandable
details, so the user still sees the safety context before choosing whether to run.

For checksum one-way preparation, the UI may run a metadata-only empty-destination capacity check
before expensive hash compare. This early check may block only when destination scanning proves
there are no existing destination files to count as overwrite/delete space savings; otherwise the
full compare/plan stage must run before a space decision is made.

Preparation progress should use truthful terms for the work being performed. Fast compare metadata
enumeration should be shown as metadata scanning/scanned, not as file content being read. Checksum
compare content work should be shown as content hashing/hashed. If both kinds of work are active,
the UI should keep one preparation ETA and avoid making progress appear to move backwards by mixing
metadata-represented bytes with content-hashed bytes. The single preparation ETA should represent
the slowest active preparation lane that the service exposes; while active work exists but no
reliable rate is available, the UI may show an estimating message.

Content progress shows bytes read and completed file digests. The total stays provisional
while additional folder pairs can request hashing. The completed preparation summary shows
the number of files and bytes with confirmed hashes, including zero-byte files. Inventory totals
continue to describe all files represented in the scan.

When preparation fails for one or more folder pairs but other pairs produce review plans, the UI
must tell the user which pairs were skipped before `Run` can be used. This may appear in the
preparation summary and Plan review warning area after automatic Plan review reveal. Skipped failed
pairs must not contribute plan actions or submitted job actions. The user decides whether to run
the successful pairs.

### UI-PREFLIGHT-001 — Preflight problems are separated by severity

The UI should distinguish blocking errors from warnings, but the primary preflight view should use
plain human-readable status text. Raw codes may exist in artifacts or diagnostics, but they should
not be the main thing a GUI user sees.

### UI-PREFLIGHT-002 — Unsafe path relationships are prominent

Nested source/destination hazards must be shown clearly.

### UI-COMPARE-001 — Compare creates a plan or explainable failure

A compare run either produces a proposed plan or explains why it could not.

### UI-COMPARE-002 — Compare mode is visible

The UI shows whether a run used fast compare or checksum compare.

## Plan review behaviour

### UI-PLAN-001 — Plan review is mandatory before execution

The user must be able to review proposed actions before execution.
For named jobs with multiple folder pairs, Review should show all prepared pairs together.
Folder-pair identity may remain available internally and in details where needed for audit,
execution, or troubleshooting.

When the combined prepared run produces zero proposed actions, the UI should state that no changes
were found during preparation and may skip the action-review screen.

If preparation produced only zero-action plans plus skipped-pair warnings, the UI may still allow
Plan review so the user can inspect the skipped-pair warning, but it must not enable `Run` when
there are no included actions to submit.

Two-way Review can submit an empty action list to verify and record the baseline. A failed
two-way inventory or an unresolved conflict blocks the combined run.

### UI-PLAN-002 — Plan summaries are visible

The UI shows action counts, total bytes, conflicts, errors, target-only files, destructive action
counts, suspicious-batch indicators, and other important summaries before execution. Byte sizes
should be shown in human-readable units such as KB, MB, or GB.

### UI-PLAN-003 — Plan actions can be filtered and counted

Review can filter by text, reason, and action type. **Reason** lists the distinct displayed reasons
from the full plan. The **Type** checkboxes show any selected types, including **Skip** for actions
marked to be skipped. With no types checked, all types are shown. **Clear filters** resets all
three filters. Approval and execution use the full Review plan, including actions hidden by a filter.

### UI-PLAN-004 — Safe action editing only

Before submission, select files or folders and hover over or click an action icon on one of the
selected rows. The small down arrow inside the action button indicates that it opens a menu.
Both menus show the **Mirror left to right**, **Mirror right to left**, and **Synchronise** arrows
with their labels. The hover menu leaves keyboard focus in place. Click the action icon or activate
it with the keyboard to open the keyboard-navigable menu. Choose an arrow to apply it to the
selection across pairs. Review keeps the selected rows that remain visible after applying a
direction or Skip, so another choice can be applied to those rows. The saved direction supplies
the defaults for other rows.
The separate **–** button skips an item where available. Either direction chooses which side
supplies the result, and **Synchronise** uses the baseline comparison. Selecting a folder
applies the direction or Skip to its contents, including nested items hidden by a filter. A later
file choice applies only to that file. Review shows the resulting receiver, overwrite or removal.
**Synchronise** can use a verified copy from a previous one-way run for that pair and file.
If both files are present and exactly one version matches the verified copy, Review proposes
copying from the changed side. If one file is missing, Review can propose removing the surviving
copy when both folder IDs still match and the survivor's size and modification time match the verified copy.
Choose the direction from the surviving side to copy it back.
Review requires the published copy to agree with the original completion evidence
or, for older jobs, the action journal. Changed evidence can require a fresh Review
before Run even if the files themselves have not changed.
The Jobs list may omit unreadable records. Review checks each historical run's job and
pair IDs against the plan in that run's folder before excluding unrelated work.
If the records disagree, either pair can be affected. If a later
write cannot be ruled out, the affected difference requires a choice and explains that
the copy history is incomplete. Keep an unaffected file's own evidence when the gap can
be narrowed to other paths or another pair. Refresh reevaluates history. Compatible explicit
choices are retained. Fast comparison uses no content reads to fill gaps in history.
For copies and overwrites, a single arrow shows a direction set by the job or chosen in Review.
Double chevrons point in the direction determined by the two-way comparison.
**Run** waits for remaining conflicts to be resolved.

Direction edits use the observations already captured for Review and keep the grid and its filters
visible. When the saved comparison is unavailable or incomplete, Review requires Refresh.
A folder with approved actions in both directions shows the green two-way arrow.

Before submission, **Refresh** reloads the saved folder pairs and prepares a fresh revision.
Items no longer eligible for Review disappear. Skip choices and applicable directions stay with
the same paths and kinds in the same pair, including when a partial failure requires another
Refresh. New differences use the saved defaults, including new items inside a previously edited
folder. If a direction change could not prepare a Review revision, select it again after access
is restored and the pair is visible. The operator approves the refreshed plan with **Run**.

### UI-PLAN-005 — Action reasons are visible

Users should be able to see why each action was proposed.
Reasons should be phrased for users, for example "Only on left" or "Files differ", rather than
exposing internal enum names.

### UI-PLAN-006 — Ambiguous keep-both wording is avoided

Use explicit language such as “rename incoming file” or “copy incoming as numbered duplicate.”

### UI-PLAN-007 — Folder context remains visible in large reviews

Combined plan review should offer folder-structured modes that keep file ownership clear without
making internal folder-pair IDs the primary navigation. The Review columns are **Left path**,
**Action**, **Right path**, and **State**. Folder-pair rows show the left and right folder names
in their respective columns, with the full paths in the row tooltip. Folder tree views use natural
plural text for folder statistics, keep file sizes on the owning side, and mark missing files or
folders as `<not present>`.

### UI-PLAN-008 — Plan review supports keyboard and large-window inspection

Large plan reviews should be usable without precise mouse clicks. The user should be able to move
selection with Up/Down, select the first/last row with Home/End, collapse a selected folder row
with Left Arrow, and expand a selected folder row and its subfolders with Right Arrow. If no row is
selected, Down Arrow should select the topmost visible row. The review should also be detachable
into a larger resizable window while preserving the same selection and plan-review state. Folder
expand/collapse mouse targets should include the icon and nearby leading whitespace, not only the
exact glyph pixels.

### UI-PLAN-009 — Folder ownership is explicit

Plan review must not rely on indentation alone to show which folder owns a file. Grouped and tree
views should keep the owning folder path accessible through folder rows,
details text, or explanatory hover text. Missing files and folders should be shown explicitly as
`<not present>`.

AegisSync should avoid tri-state checkbox folder trees for the primary review surface. They are too
easy to misread in a safety-critical plan review. If future inclusion/exclusion controls are added,
they should use explicit per-action choices and clear explanation.

## Execution control behaviour

### UI-EXEC-001 — Execution starts only from an approved plan

The UI must not start execution without an approved plan.

### UI-EXEC-002 — Execution is submitted to the orchestrator service

The UI submits approved jobs to the orchestrator service rather than executing them directly.

### UI-EXEC-003 — Long-running commands do not block UI

The UI thread must remain responsive during scan, compare, copy, hash, verification, and report operations.

### UI-EXEC-004 — Pause/resume/cancel states are visible

The UI shows whether pause, resume, cancel, and retry are available and what state the job is in.

For the [accepted pause design](AegisSync-ResumeRecoveryDesign.md#operator-pause-and-resume),
keep the pause request visible while delivery or acknowledgment is pending. Show `Paused` once
the Orchestrator confirms that the affected workers have stopped.

### UI-EXEC-005 — Wizard task records are temporary

Wizard preflight, scan, and plan tasks are preparation records, not durable job history. They should
be shown as an in-wizard multiline status/activity field while a new job is being defined, not as a
separate top-level navigation page. The field is visible only when it has data and is empty when a
fresh definition begins.

Opening the desktop resets only that window. Other desktops can observe a preparation or Review
without taking it over, cancelling it or clearing its plans. An open Review belongs to its desktop
until the user closes Review, the desktop exits or the Orchestrator accepts Run. After a desktop
crash the next attempt must prepare again. A failed control request or Orchestrator restart leaves
an existing desktop's Review available for retry. If the destination-space check cannot reach
the service, explain why Run was not sent. Clicking Run again must repeat that check. If the
service may already have accepted the request, use the same request ID to retrieve its receipt.
After an explicit rejection of this request, explain the reason and allow corrections or
Refresh. This includes a confirmed refusal because another desktop owns the Review.
The owner's plans remain available. Until the outcome is known, Run retries the original
request and edits stay disabled.
Never admit another run merely because a reply was lost. If any earlier job's status cannot be
established, keep the current Review and its choices. Block new preparation, Refresh and Run
until the Orchestrator can establish that no job is active. The primary
left-navigation creation action says `Add job` and opens the named-job editor rather than resuming
or exposing temporary wizard task records.

Reviewed plans are not persisted as reusable UI state. Returning to a named job later starts a
fresh prepare/plan-review sequence so file-system changes on either side are recalculated before
the user can run anything.

After a job is submitted, its retained preparation task records may still be inspected from a
job-specific command in the Jobs details pane. These records are operational preparation details,
not the normal user path, and should be placed behind an advanced/technical menu rather than shown
as a primary command when no task details exist.

### UI-EXEC-006 — Job details follow the current selection

Background refreshes and detail loads must apply only to the job or group that is still selected
when the data returns. Fast selection changes must not display stale details from a previous row.
Clear prior status on selection change. Pause, resume and cancel belong to the selection that
initiated them. If the selection changes during an edit save, abandon the pending command even
when the operator returns to the original row. Ignore stale control replies.

### UI-EXEC-007 — Previous jobs can seed a new run

The Jobs details pane provides **Run again** for a prior run or job group. It saves outstanding
valid inline edits and resolves the current saved definition by stable ID. A missing, replaced
or ambiguous definition stops preparation. The operator must review a new plan before execution.
**Review plan** continues to display the retained snapshot. Destination free space covers approved
receiving volumes. Jobs without destination changes have no receiver to display.

On the Jobs page, `Run` selects Fast comparison and `Run with deep verify` selects Checksum
comparison for every listed pair. Button tooltips explain both choices and the mandatory SHA-256
transfer check. Refresh keeps the selected mode. Neither button saves that choice to the job.
Both start preflight, comparison and mandatory Review. Only Run in Review authorizes changes.
Fast keeps files with different timestamps in Review even if verified hashes exist. Changing
direction or skipping a row uses the current inventory without starting another content read.

## Progress and status behaviour

### UI-STATUS-001 — Progress distinguishes workflow stage

The UI shows whether work is scanning, comparing, awaiting approval, copying, awaiting endpoint verification, verifying, finalizing, reporting, or complete.

While a file is locked, show the waiting path alongside current preparation or execution
progress. Include the observation time and possible local applications when known.
Clear the wait when resolved. Only expired waits count as lock failures.
Show changes to the waiting paths even if no bytes have been read, the file is empty,
or the preparation totals have not changed. During an execution measurement gap,
show any active lock and mark the progress display indeterminate. Retained Review
may label an earlier measurement as last reported. Never retain an earlier lock message.
Use published completion counts for a finished run even if a progress sample is older.

### UI-STATUS-002 — Per-action state is visible when useful

For large jobs, users should be able to inspect per-action status.
The Jobs details pane should also summarize live progress with completed/active/pending counts,
latest activity, and last update time so users do not need to read console output to understand
whether a job is moving.
The Runs table shows Started, Status and Updated. Run details shows recent file activity for
the whole launch in a single table. The Pair column identifies each file's folder pair, even
when only one pair had work. Equal relative paths in different pairs remain separate.
The live window keeps up to 256 file rows. Review plan and the final reports provide further
detail. Deep verification shows up to 256 issues in Jobs and records the full list in its reports.

### UI-STATUS-003 — Endpoint status is visible

The status bar shows Orchestrator connection state and endpoint spool reachability separately.
Spool reachability describes access from the Orchestrator. Use operation progress or endpoint logs
to establish whether a worker is processing requests.

### UI-STATUS-004 — Copy success and verification success are distinct

The UI must not present copied files as verified until checksum verification has succeeded.
The Jobs activity message for a routine successful copy is **Copied and verified.**
It adds **Recovered after interruption.** when the run has recorded interruption recovery.

### UI-STATUS-005 — Failures remain inspectable

Failures, mismatches, skipped actions, and unstable files should remain available after the job completes.
Jobs continues polling a terminal run while its activity journal still has unread pages, including
those of grouped child runs. The activity pane retains its bounded recent window.
Jobs shows the recorded submission failure for a single run or a group child when admission
failed before a job folder existed. Clearing only the submit queue preserves this evidence.

### UI-STATUS-006 — Live throughput and ETA are displayed, not owned

When the orchestrator exposes live progress, the UI should display copy and verification bytes,
smoothed throughput, and cautious ETA from the orchestrator/Application progress
snapshot. The UI must not parse event-log message text or inspect files to reconstruct transfer,
verification, or ETA policy. Overall copy-plan progress should remain checksum-proof-oriented:
copied bytes and verified bytes may both contribute, but copied bytes alone must not make the run
look complete while verification work remains.

Historical performance may seed ETA text before a run has enough live evidence, but the UI should
make that source clear and replace it with current/rolling live-rate wording as soon as the
Application snapshot provides live rates. Historical estimates are diagnostic/estimation aids only;
they must not affect approval, verification, or safety decisions.

The [adaptive ETA design](AegisSync-Performance-Evaluation-Design.md#28-adaptive-eta-from-normal-runs)
uses a whole-run snapshot and requests row details on demand. While waiting for enough live
evidence, show `Estimating…` or label a provisional estimate based on matching history.
If the progress checkpoint is unavailable, job lifecycle status remains visible while progress is
rebuilt in the background. Whole-group metrics wait for the missing child snapshots.
Use the reported phase state when work is paused, waiting for an endpoint, or writing reports.
Visible surfaces slow refreshes from 2 seconds to 5, 10, and 30 seconds when unchanged. Closing or
hiding the surface cancels its pending poll. A retained run resumes observation with its own cursor
when reopened. Its results cannot overwrite a draft or a different selection.

### UI-STATUS-007 — Reviewed plans show execution state

The retained review plan should be the primary normal-run inspection surface. It should show the
planned action separately from current execution state so users can still see what was supposed to
happen after a row is done, failed, skipped, or still pending.

The Jobs page should provide `Review plan` for a selected normal run when retained plan artifacts
are available. Review plan opens the live or retained execution state on top of the selected plan
so the user can inspect which files and folders were selected, why, and what happened to each row.

When Review plan is showing a submitted or retained run with live execution progress, it should
show a compact overall progress strip near the filter controls. The strip should summarize whole-run
progress, copy and verification byte totals, smoothed rates when available, and cautious
ETA from the orchestrator/Application snapshot. It should not replace the row state column; it gives
the user one stable answer for overall job progress while the rows explain individual action state.
During a gap in progress updates, Review keeps the last reported percentage and copy and verification
totals for the selected run. It labels those figures as last reported and hides throughput and ETA
until fresh progress is available.

On the review plan grid, the `Action` column shows the planned action and must remain stable before,
during, and after execution. The `State` column shows the plan reason before submission, then shows
per-action execution state while a retained plan is running or after it has completed.
The bottom status area emphasizes the final success or failure beyond routine progress messages.

For active copy and verify operations, the State cell may show an inline progress bar. Short
operations should show only text such as `Copying` or `Verifying`. If the operation is estimated to
last more than five seconds, the State cell should add a progress bar using the same cautious
throughput/projection model as the rest of the UI, with sampling allowed from the first second. A
row should expand only while its progress bar is visible and shrink back to normal once the active
operation leaves the progress state.

Technical artifact commands such as opening job artifact folders, opening report files/folders, and
opening retained preparation task details should be grouped behind a secondary `More` menu. They
are useful for diagnostics and audit, but should not compete with the primary run control and
inspection commands. The More button shows a small down arrow to indicate that it opens a menu.

## Warning behaviour

### UI-WARN-001 — Deletion requires strong warning

Deletion requires clear warning and explicit user action/configuration.

Review proposes right-only removals for left-to-right pairs and left-only removals for
right-to-left pairs. It shows the receiving side, pending removals, and permanent fallback.
The user can choose the opposite arrow to copy a file back, skip a row, or approve its
removal with **Run**.
The execution result distinguishes recycled files, permanent removal and files preserved after a failure.

### UI-WARN-002 — Replacement without quarantine requires warning

Replacement of existing files without quarantine should be clearly signposted.

### UI-WARN-003 — No-verification mode requires warning

If no-verification mode is available, the UI must make clear that no content proof will be produced.

### UI-WARN-004 — Conflicts are not hidden

Conflicts must remain visible until explicitly resolved or left unresolved.

### UI-WARN-005 — Source-changed actions are visible

Files that changed during scan/hash/transfer must be shown as unstable or invalid rather than successful.

### UI-WARN-006 — Suspicious batches require stop-and-review

When a plan triggers the ransomware propagation guard, the UI must show the concrete reason and
affected counts before the user can change, cancel, or run the plan. A wizard-reviewed plan whose
final `Run` command is pressed may carry that operator decision to the orchestrator as the human escalation
for the guard; direct/manual submissions remain blocked unless they have an explicit safety approval
and must surface the concrete guard findings.

Suspicious-batch thresholds are orchestrator runtime configuration, not hidden UI constants. The WPF
`Configuration` surface should edit those values through the orchestrator control channel, and plan-review
warnings should use the same values that the orchestrator will use when deciding whether to block a
submission.

## Configuration behaviour

The gear is the first control on the status bar. `About AegisSync` is the last item in the gear menu.
Its `View license` link opens the complete [Community and Professional terms](../LICENSE)
inside the dialog for offline access.

### UI-CONFIG-001 — Runtime safety configuration is explicit

In **Configuration**, show **Wait limits** in nonnegative whole minutes. Default to 10 for
locked files, 2 for transfer records, 2 for job records, 5 for preparation pickup and 2 for the
stalled endpoint notice. Apply edits to new work. Zero permits immediate expiry once
independent work is done, or immediate display for the notice.

Show **Automatic recovery** in Configuration. Accept nonnegative whole hours per interruption.
The default is 24 and zero disables automatic recovery. Explain that changes apply to newly
approved runs. Display completed outcomes in Jobs regardless of how long the desktop was closed.

Use `Verifying...` in Jobs while the Orchestrator resolves missing or disputed evidence.
Keep Run disabled. If an active endpoint has been quiet for the configured interval (default two minutes),
include its name and elapsed wait, in minutes. Clear the delay on new activity, pause or
completion. Use `Finished (unverified)` in Jobs, run details and Reports once the writers
have stopped and the transfer remains unproven. This is a terminal outcome.
If that run already advanced a two-way baseline, the next Review requires fresh choices
for affected differences. The disputed baseline cannot propose a deletion.

The gear menu should expose `Configuration` for operator-editable safety policy. It should show and
save suspicious-plan thresholds and the destination free-space buffer through the orchestrator service,
not through a separate UI-only settings file. Save failures and validation problems must be visible
to the user. Each suspicious-plan guard field must explain its default and that `0 = disabled` for
that guard; the destination free-space buffer must explain that `0` removes only the extra buffer
and does not disable destination-space proof.
If another operator saves first, display the conflict and let the user reload the latest settings.

## Setup cleanup behaviour

### UI-SETUP-001 — Clear setup is explicit and previewed

The `Clear setup` surface must preview the exact AegisSync setup-data files and folders that will
be removed before clearing anything. The UI should show both reset-area summaries and the complete
file/folder list.

### UI-SETUP-002 — Selected areas control listed files

Checking a reset area selects that area's listed files/folders for clearing. Unchecking the area
deselects them. `Clear selected` clears only checked reset areas; `Clear all` clears all reset
areas shown by the preview.

### UI-SETUP-003 — Application effect is explained

Each reset area should explain what it contains and what removing it does to the application. The
text should distinguish saved job definitions, run history, scratch preparation artifacts, submit
queue records, endpoint result artifacts, and deep-verification reports.

### UI-SETUP-004 — Cleanup is conservative

The cleanup scope is AegisSync-owned setup data. Accepted queued jobs, active runs, and active wizard
tasks block cleanup. A change to the selected scope or its entries requires a new preview and
confirmation. After a successful clear, the preview refreshes automatically.

When a marked owned root is listed, the preview should make the root folder deletion visible like
any other folder entry. Invalid markers or unrecognized leftover files keep the root folder in
place; a valid marker remains when the root is kept so a later cleanup can still prove ownership.

## Report behaviour

### UI-REPORT-001 — Reports are easy to open

After completion, **More → Open report** downloads the published Markdown through the Orchestrator
and opens a local copy. For a multi-pair run the submenu offers a report for each finished pair.
Deep verification opens the report for the completed task. **More → Open report folder** opens
the selected run's reports directory, the shared launch folder for multiple pairs, or the
verification task's output directory. Direct folder access uses the current user's filesystem
permissions. The UI shows retrieval and folder access errors.

### UI-REPORT-002 — Report history is available later

The UI should eventually expose previous reports.

### UI-REPORT-003 — Report state matches job state

The UI should not display a job as successfully complete if the report indicates failures or mismatches.

## Early UI scope

### UI-SCOPE-001 — Initial UI may be minimal

The initial UI may be simple as long as it preserves named-job/folder-pair management, compare, plan review, approval, status, and report access.

### UI-SCOPE-002 — Layout is not yet fixed

These rules constrain behaviour, not exact layout, colors, screen structure, or visual style.

### UI-SCOPE-003 — ViewModel tests should target behaviour

Early UI tests should focus on ViewModel state and command behaviour rather than brittle visual automation.

### UI-SCOPE-004 — Window and splitter layout is remembered

The desktop UI should remember window size, window position, and user-adjusted splitters between sessions.
If a saved window rectangle is wholly or partly outside the current virtual screen, the UI should fall back
to a default centered size and then persist the corrected layout on exit.

**Reset to default layout** in the gear menu immediately centres the main window at its default size
and restores the Jobs pane arrangement, splitter sizes, and table columns. It clears the saved layout
preferences and keeps the selected job and any unsaved folder-pair edits.
