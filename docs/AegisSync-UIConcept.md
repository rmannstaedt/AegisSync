# AegisSync UI Concept

## 1. Purpose and scope

This document captures the conceptual design of the AegisSync WPF user interface: layout, navigation,
screen-by-screen flows, and how each surface satisfies the safety model. It does not commit to visual
style, exact controls, colours, or XAML.

It is a companion to:

- `docs/AegisSync-UIBehaviour.md` — the stable, numbered UI behaviour rules (`UI-*`). This document
  is constrained by those rules and references them inline.
- `docs/AegisSync-ImplementationPlan.md` — defines **Phase 8 (M8)** as the WPF control surface phase.
  This concept feeds Phase 8.
- `docs/AegisSync-Design.md` — workflow, runtime topology, staged transfer, and safety model.

The concept is deliberately **forward-looking**: it describes the full UI surface needed across
Phases 8–14. Each surface is annotated with the phase that makes it real, so the Phase 8 build
can ship the subset that is honest about what the engine actually supports today, and later phases
can light up the rest without re-laying out the window.

## 2. UI role recap

From `UI-ROLE-001..003`:

- The UI is a **control surface**. It controls and observes jobs.
- The UI never performs long-running transfer, hashing, verification, endpoint finalization, durable
  job execution, or resume logic. All such work goes through the FIREBIRD master service.
- The UI never owns the source of truth for a job. The job lives in the master service and its
  job folder under `%ProgramData%\AegisSync\Jobs\<runId>\`.
- The UI may close at any time without affecting in-flight jobs. Re-opening reconnects and shows live status.

## 3. Reconciling common user mental models with the safety model

The way a user typically describes synchronization software is not yet the AegisSync workflow.
Three reconciliations are baked into the concept:

### 3.1 Plan review is mandatory (`UI-PLAN-001`)

A common user description is "Create a job, then watch its status." AegisSync inserts an explicit
plan-review step:

```text
Create job  ->  Prepare run  ->  Plan review  ->  Run  ->  Status
```

In the UI, saved named jobs start a **Run** flow whose last step is reviewing the generated plan. The final
user-facing command is **Run**; internal submit artifacts remain an implementation detail of the
master service.

### 3.2 "Mirror"

By "mirror" is understood the enforcement of byte-for-byte identity between two folders. Files and
folders in the destination are updated, renamed, created, or deleted to match the source folder, but
deletion happens only as an explicit planned action after the user has reviewed and approved it.

### 3.3 "Synchronize" is two-way sync and requires baseline state

Two-way sync requires durable baseline state (`BR-TWOWAY-001`) and is implementation Phases 12–13.
The UI reserves the affordance now but renders it as **disabled with an inline notice** until the
baseline exists for that folder pair. This keeps the eventual UI honest rather than inventing a
separate screen later.

## 4. Window structure and navigation

A single main window with a persistent service-status banner at the top and a Jobs-centered primary
content area. Earlier concept drafts used a left navigation rail with Jobs/Profiles/Reports. The
current product surface removed the visible rail because horizontal space is more valuable for
folder pairs, run history, and run details. Supporting task/report surfaces may still exist as
ViewModels/views and contextual pop-out windows, but Jobs is the primary hub.

```text
+----------------------------------------------------------------------------+
|  Service status banner: O Master OK  ·  O Endpoint OK  ·  12:04            |
+----------------------------------------------------------------------------+
|                                                                            |
|                            JOBS / RUN DETAILS HUB                          |
|                                                                            |
+----------------------------------------------------------------------------+
```

Primary surfaces:

- **Jobs** — default landing. Running jobs + recent jobs.
- **Add job** — editor to create a new named job. Use the Jobs-page `Copy` command to clone a selected job.
- **Profiles/settings** — saved folder-pair sets and runtime configuration where exposed by the shell.
- **Wizard tasks / Reports** — supporting inspection surfaces, preferably opened from the relevant
  job/run context or as detached/contextual windows rather than occupying permanent left-pane space.

The service-status banner satisfies `UI-STATUS-003`. It is always visible. Clicking it opens a
popover with master and endpoint host names, last successful heartbeat times, and a manual
reconnect action.

## 5. Flow 1 — Run preparation

### 5.1 Stage indicator

The top of the Run page shows the active execution-preparation stage. The user can step backward
inside the review flow. Forward navigation is gated by the safety rules.

```text
[ Prepare run ] -> [ Plan review ] -> [ Run ]
```

### 5.2 Named job selection

The run flow starts from a saved named job selected on the Jobs page. Creating or editing the job
name and folder pairs belongs in the `Add job` / edit-job-definition window, not in the run flow.
Back from the first Prepare-run screen returns to Jobs instead of showing the older ad-hoc
folder-pair entry form.

### 5.3 Step 2 — Prepare run

The UI presents preflight and compare as one coherent preparation screen. Preflight still runs first;
scan and plan generation only start when there are no blocking preflight errors.

The run flow starts preflight automatically for the selected named job. The results panel is
split by severity (`UI-PREFLIGHT-001`):

```text
[ Errors (1) ]   [ Warnings (3) ]   [ Info (5) ]

(!) Error    H:\Backup\Photos -- path does not exist
(!) Warning  D:\Photos is nested inside D:\        (UI-PREFLIGHT-002)
(i) Info     Endpoint trust and destination policy will be checked
```

`Next` is disabled while any Error is present. Warnings allow continuation. When preflight passes,
scan + compare runs on the master service in the same screen. Live progress shows the current stage
and which compare mode is being used (`UI-COMPARE-002`). If the user goes Back while scan/plan work
is still running, the UI asks whether to stop preparation and return. The result is either a
proposed plan that pauses on the Prepare-run screen until the user chooses to review it, or an
explainable failure (`UI-COMPARE-001`).

### 5.4 Step 3 — Plan review

The heart of the wizard.

```text
+-- Summary -----------------------------------------------------------+
|  124 Copy  ·  8 Overwrite  ·  3 Report  ·  2 Conflict  ·  0 Skipped  |
|  Total: 482 GB                              Compare mode: Fast       |
+----------------------------------------------------------------------+

[ View: Folder tree v ] [ Filter ] [ action v ] [ reason v ] [ decision v ]

+--------------------------------------------------------------------------------+
| Left file                  Action        Right file                 Reason      |
| cat.jpg                    ->            <not present>              Only on left|
| dog.jpg - 3.1 MB           ->            dog.jpg - 2.9 MB           Files differ|
| orphan.tmp - 0.4 KB        -             orphan.tmp - 0.4 KB        Only on right|
| ...                                                                            |
+--------------------------------------------------------------------------------+

[ Back ]                                                            [ Run ]
```

Required behaviours:

- Summary chips show action counts, total bytes, conflicts, errors, and target-only files
  (`UI-PLAN-002`).
- The action list uses the same left/action/right mental model as folder-pair editing. Sizes are
  shown on the owning side in KB, MB, or GB, and reasons are user-readable rather than raw enum
  names (`UI-PLAN-002`, `UI-PLAN-005`).
- Filtering by folder/location, action type, decision state, conflict state, and error state
  (`UI-PLAN-003`). Internal folder-pair identity may be available in details, but it is not the
  main review axis.
- The combined review supports Grouped by Folder and Folder tree modes. Folder tree uses current
  left/right folder-path headers for large trees
  (`UI-PLAN-007`).
- The review can be detached into a large resizable window. Folder rows support keyboard
  selection, collapse, and expand (`UI-PLAN-008`).
- Every row exposes its reason on hover or click; reason cells explain the reason specifically,
  not just the file metadata (`UI-PLAN-005`).
- Only safe plan edits are permitted — approve, skip, quarantine, rename incoming, or leave
  a conflict unresolved (`UI-PLAN-004`).
- Conflicts are not hideable (`UI-WARN-004`). Approve is disabled while unresolved conflicts
  remain unless the user has explicitly marked each one "leave unresolved".

#### Conflict resolver popover (for two-way sync, Phase 12–13)

Surfaced from the `[Resolve]` button on a conflict row:

```text
edit.jpg -- both sides changed

  ( ) Use Left  (D:\Photos\...   3.1 MB  modified 2026-05-12)
  ( ) Use Right (H:\Backup\...   3.0 MB  modified 2026-05-15)
  ( ) Keep both -- copy Right as "edit (1).jpg" on Left
  ( ) Keep both -- copy Left  as "edit (1).jpg" on Right
  ( ) Leave unresolved (skip this file for now)

                                              [ Cancel ]   [ Apply ]
```

There is no plain "Keep both" option. Numbered-duplicate wording is explicit (`UI-PLAN-006`,
`BR-RENAME-001`).

### 5.5 Execution handoff

There is no separate user-facing Submit page in the primary WPF flow. The plan review page is the
final review surface. Pressing `Run` from that reviewed plan surface:

1. Posts the reviewed plan to the master service over the control channel (`UI-EXEC-001`,
   `UI-EXEC-002`).
2. Navigates to **Jobs** and selects the newly created running job.

## 6. Flow 2 — Jobs page (status)

A single page with two sections: running jobs and recent jobs.

```text
+-- Running jobs -----------------------------------------------------------+
|  >  job-7a3f  Photos archive   12:04  Verifying    ####------ 62%  ..     |
|  >  job-7a40  Docs nightly     12:08  Copying      ##---------- 28%       |
+---------------------------------------------------------------------------+

+-- Recent jobs ------------------------------------------------------------+
|  (ok)  job-7a3a  Photos archive  2026-05-19 11:01-11:47  124 ok, 0 failed |
|  (!)   job-7a39  Docs nightly    2026-05-19 03:00-03:12   98 ok, 2 failed |
|  (x)   job-7a38  Movies backup   2026-05-18 22:10-22:11  cancelled        |
|  (ok)  job-7a37  ...                                                      |
+---------------------------------------------------------------------------+
[ Filter: status v ] [ profile v ] [ date range v ] [ search ]
```

### 6.1 Row affordances

- **Running row**: pause, resume, cancel, open details (`UI-EXEC-004`).
- **Recent row**: open details, open report, re-run plan.

### 6.2 Status badges

| Badge | Meaning |
|---|---|
| `Succeeded` | All actions Finalized, verification passed. |
| `Succeeded with warnings` | At least one Skipped or Unstable action, no Failed. |
| `Failed` | At least one Failed action. |
| `Cancelled` | User-cancelled. |

`UI-REPORT-003`: the badge is computed from the report's terminal counts, not from
"did the executor exit cleanly." A run that finished without crashing but ends with failed
verification reads as **Failed**.

### 6.3 Job details

Selecting a row opens a details pane. The exact layout can be compact rather than tabbed; the
information model is:

```text
job-7a3f  ·  Photos archive  ·  started 12:04, running
master FIREBIRD  ·  endpoint AEGIS

Summary / live progress / action-event rows / failures / report access
```

The current Jobs hub embeds these details beside the selected job and can detach the selected run
details into a separate window. Detached windows stay pinned to the run snapshot selected at the
time of detaching.

#### Summary and progress

- Same summary chips as plan review (counts, total bytes, conflicts).
- Elapsed time, copied and verified bytes, current throughput, last-minute average throughput,
  cautious ETA, and paused ETA markers when relevant.
- Workflow stage indicator showing where work currently sits: Scanning / Comparing /
  Awaiting approval / Copying / Awaiting endpoint verification / Verifying / Finalizing /
  Reporting / Complete (`UI-STATUS-001`).

#### Action/event rows

Full action table. Each row carries a per-action state badge:

| Badge                | State                                    | Colour cue     |
|----------------------|------------------------------------------|----------------|
| `Approved`           | Not yet started.                         | Grey           |
| `Copying -> staging` | Bytes in flight.                         | Blue, animated |
| `Staged`             | Payload written, ready marker published. | Blue           |
| `Verifying`          | Endpoint hashing locally.                | Amber          |
| `Finalized`          | Destination-local verify passed.         | Green          |
| `Failed`             | With reason.                             | Red            |
| `Skipped`            | With reason.                             | Grey           |
| `Unstable`           | Source changed during read.              | Yellow         |

Clicking an action shows source path, destination path, expected vs actual size, expected vs
actual SHA-256, staging path, ready-marker path, and the endpoint result path.

`UI-STATUS-004` is structurally enforced: "Copying complete" never reads as "Verified."
A row only becomes green when its event log entry is `Finalized`.

#### Event feed

A scrollable feed reading the job's `action-events.jsonl`, searchable where practical, with live
running jobs tailing recent activity so the user does not have to keep scrolling.

#### Failures view

A filtered view of just the actions whose terminal state is `Failed`, with reasons and direct
links to the failed-payload metadata files in the endpoint's `failed/<runId>/<actionId>/`
folder.

#### Report access

Embedded Markdown report once available, with **Open file** and **Open folder** buttons
(`UI-REPORT-001`). Reports remain available for failed jobs (`UI-STATUS-005`).

## 7. Cross-cutting surfaces

### 7.1 Service status banner

```text
O Master OK    (FIREBIRD, connected since 09:12)
O Endpoint OK  (AEGIS, last marker processed 12:04:11)
```

States:

- **OK** — green. Both services reachable.
- **Degraded** — amber. For example, master reachable but endpoint silent beyond a configured threshold.
- **Disconnected** — red. The Run flow's `Run` button is disabled with a tooltip explaining why.

### 7.2 Jobs page as named-job hub

The Jobs page is anchored on saved named jobs, not raw run IDs. The primary list shows job name,
kind, folder-pair count, latest run, status, and total runs. Selecting a named job shows its
definition metadata, folder pairs, and run history. `Run` opens the run-preparation flow
pre-populated from the selected definition so scan, compare, plan review, and approval still happen
before submission. Edit affordances open the definition editor for folder-pair changes, and
deep-verify queues the selected named job's enabled folder pairs (`UI-JOBDEF-001`).

### 7.3 Report history surface

Report history remains useful, but the current UI emphasizes reports from the selected job/run
details pane rather than a prominent always-visible Reports tab. A fuller independent report
history surface may return later if it proves useful.

Independent of the Jobs page. Filter by profile, date, or status. Each row links back to its
source job. This is `UI-REPORT-002` — report history is browseable.

### 7.4 Warning surfaces

| Trigger                          | UI treatment                                                                                                           |
|----------------------------------|------------------------------------------------------------------------------------------------------------------------|
| Deletion actions present         | Inline red banner: "This reviewed plan will delete files or folders. Nothing is deleted unless you press Run." (`UI-WARN-001`) |
| Verification set to None         | Persistent red banner on plan review and on job details (`UI-WARN-003`)                                                |
| Source-changed file detected     | Action badged `Unstable` and counted separately (`UI-WARN-005`)                                                        |
| Unresolved conflicts present     | Approve disabled with tooltip (`UI-WARN-004`)                                                                          |
| Replacement without quarantine   | Plan-review row carries a "Will replace existing file" caption (`UI-WARN-002`)                                         |

### 7.5 What the UI never does

- It never reads or writes files directly. All work is requested from the master service.
- It never decides sync policy. It exposes choices and shows their consequences.
- It never reports a copy as succeeded until the corresponding event log entry reads `Finalized`.
- It never claims a job is complete that the report says is not.

## 8. ViewModel sketch

Reading aid for the Phase 8 implementation, kept off the critical path of the concept. All
ViewModels live in `AegisSync.Presentation` (`net10.0`, no WPF dependency). All file/IO/service
work goes through a client SDK abstraction so the ViewModels can be unit-tested against fakes.

| ViewModel                                                                       | Drives             | Backed by                    |
|---------------------------------------------------------------------------------|--------------------|------------------------------|
| `MainWindowViewModel`                                                           | Navigation, banner | Master client SDK            |
| `JobsListViewModel`                                                             | Named jobs + runs  | profiles, `list-jobs`, `status` |
| `JobDetailsViewModel`                                                           | One job, all tabs  | `status`, `events`, `report` |
| `NewJobWizardViewModel`                                                         | Run-preparation flow | Composes the below         |
| `ProfileEditorViewModel`                                                        | Job editing        | Definition/profile storage   |
| `PreflightViewModel`                                                            | Preflight step     | `preflight`                  |
| `CompareViewModel`                                                              | Compare step       | `compare`                    |
| `PlanReviewViewModel` (+ `PlanActionRowViewModel`, `ConflictResolverViewModel`) | Plan step          | `plan`                       |
| `ServiceStatusViewModel`                                                        | Banner + popover   | Heartbeat                    |
| `ReportsViewModel`                                                              | Contextual/report history surface | Report history |

No ViewModel references WPF. No ViewModel performs file I/O directly. No ViewModel becomes the source of truth for a job.

## 9. Scope mapped to the implementation plan

| UI surface                                         | Available in plan phase                      |
|----------------------------------------------------|----------------------------------------------|
| Jobs page (named jobs, run history, details)       | Phase 8                                      |
| Run-preparation flow with **Left to right**         | Phase 8                                      |
| Service status banner                              | Phase 8 (depends on Phase 6 hosts)           |
| Job definition editing from Jobs                   | Phase 8                                      |
| Contextual report opening and basic history support | Phase 8                                      |
| **Mirror 2 → 1**                                   | Phase 11                                     |
| Quarantine option in plan review                   | Phase 10                                     |
| Rename-incoming option in plan review              | Phase 10                                     |
| **Synchronize (two-way)** mode + conflict resolver | Phase 12–13 (requires baseline)              |
| Deep verify action                                 | Phase 9                                      |
| Throttling / low-priority controls / settings page | Phase 14                                     |
| Polished report history view                       | Phase 14                                     |

The **Phase 8 buildable UI** is therefore:

- Service status banner.
- Jobs page (named jobs + run history + details).
- Run-preparation flow for saved named jobs.
- Job definition editing from Jobs.
- Contextual report opening and basic history support.

Everything else in the concept renders as **disabled with an inline explanation** until its
supporting phase lands. The window layout, ViewModel skeleton, and navigation do not change as
later phases light up disabled affordances.

## 10. Open design decisions

The following are deliberately left open. They shape the look-and-feel without changing the
behavioural contract or the ViewModel skeleton, so any choice can be made at Phase 8 start
without re-laying out the window.

1. **Wizard vs. single page** for run preparation. The concept above uses a short staged flow; the
   same content can be one scrolling page with collapsing sections. The staged flow is friendlier
   for first-time users, the single page faster for power users.
2. **Inline plan editing vs. separate dialog**. The concept shows the conflict resolver as a
   popover; the plan otherwise is read-only. Alternative: allow per-row inline editing
   (skip / change action) directly in the table.
3. **Embedded report viewer vs. external open**. Render the Markdown report inside the Job
   details "Report" tab, or only expose "Open report file" / "Open report folder" and rely on
   the user's editor.
4. **Ad-hoc pairs**. The current UI treats named jobs as first-class. If ad-hoc one-off folder
   pairs become useful later, they should be reintroduced deliberately rather than through the
   older hidden Pairs screen.

## 11. Anti-goals (things this concept deliberately does not include)

- **No "keep both" label.** Replaced by explicit numbered-duplicate wording.
- **No plan-less execute path.** Every executed job comes from an approved plan.
- **No UI-side file I/O.** Anything that opens a file goes through the master service or, for
  reports, opens an existing service-produced artifact.
- **No durable job state in the UI.** Closing the UI does not affect running jobs; the UI
  reconnects on next launch and shows live status from the service.
- **No silent screens for safety-relevant choices.** Delete policies, no-verification mode,
  unresolved conflicts, and source-unstable files always carry visible warnings or badges.

## 12. Traceability to UI behaviour rules

| Concept section                                 | Satisfies                                              |
|-------------------------------------------------|--------------------------------------------------------|
| §2 UI role recap                                | `UI-ROLE-001..003`                                     |
| §4 Window structure, §7.1 Service status banner | `UI-STATUS-003`                                        |
| §5.2 Named job selection                        | `UI-JOBDEF-001..004`, `UI-FOLDERPAIR-001..003`         |
| §5.3 Prepare-run step                           | `UI-PREPARE-001`, `UI-PREFLIGHT-001..002`, `UI-COMPARE-001..002` |
| §5.4 Plan review step                           | `UI-PLAN-001..008`, `UI-WARN-002..005`                 |
| §5.5 Execution handoff                          | `UI-EXEC-001..002`                                     |
| §6.2 Status badges, §6.3 Report access          | `UI-REPORT-003`, `UI-STATUS-005`                       |
| §6.3 Action/event rows                          | `UI-STATUS-001..002`, `UI-STATUS-004`, `UI-STATUS-006..007` |
| §6.3 Job details controls                       | `UI-EXEC-003..004`                                     |
| §7.2 Jobs page as named-job hub                | `UI-JOBDEF-001..003`, `UI-EXEC-007`                   |
| §7.3 Report history surface                     | `UI-REPORT-001..002`                                   |
| §9 Scope mapping                                | `UI-SCOPE-001..003`                                    |
