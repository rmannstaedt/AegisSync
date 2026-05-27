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
Create job  ->  Preflight  ->  Compare  ->  Plan review  ->  Submit  ->  Status
```

In the UI this is folded into a single **New-Job wizard** whose last step is plan approval. "Submit"
is the action that produces the running job the user then watches on the Jobs page.

### 3.2 "Mirror"

By "mirror" is understood the enforcement of byte-for-byte identity between two folders. Files in the
destination folder are updated, renamed, and deleted to match the source folder.

### 3.3 "Synchronize" is two-way sync and requires baseline state

Two-way sync requires durable baseline state (`BR-TWOWAY-001`) and is implementation Phases 12–13.
The UI reserves the affordance now but renders it as **disabled with an inline notice** until the
baseline exists for that folder pair. This keeps the eventual UI honest rather than inventing a
separate screen later.

## 4. Window structure and navigation

A single main window. Left navigation rail, persistent service-status banner at the top, main
content area fills the rest.

```text
+----------------------------------------------------------------------------+
|  Service status banner: O Master OK  ·  O Endpoint OK  ·  12:04            |
+----------+-----------------------------------------------------------------+
|          |                                                                 |
| Jobs     |                                                                 |
| New job  |                                                                 |
| Profiles |                       MAIN CONTENT AREA                         |
| Reports  |                                                                 |
|          |                                                                 |
+----------+-----------------------------------------------------------------+
```

Nav destinations:

- **Jobs** — default landing. Running jobs + recent jobs.
- **New job** — wizard to create and submit a new job.
- **Profiles** — saved folder-pair sets.
- **Reports** — full history of reports, independent of any single job's details page.

The service-status banner satisfies `UI-STATUS-003`. It is always visible. Clicking it opens a
popover with master and endpoint host names, last successful heartbeat times, and a manual
reconnect action.

## 5. Flow 1 — New Job wizard

### 5.1 Stage indicator

The top of the New-Job page shows a five-step stage indicator. The user can step backward at any
time. Forward navigation is gated by the safety rules.

```text
[ Pairs ] -> [ Preflight ] -> [ Compare ] -> [ Plan review ] -> [ Submit ]
```

### 5.2 Step 1 — Pairs

A list of folder pairs. Each row shows enable/disable, name, Left path, Right path, mode, compare
mode, and verification mode (`UI-FOLDERPAIR-001`, `UI-FOLDERPAIR-002`).

```text
+----------------------------------------------------------------------+
| [x]  Name: "Photos archive"                                     [edit]|
|      Left  : D:\Photos                                          [...]|
|      Right : H:\Backup\Photos                                   [...]|
|      Mode  : [ Copy 1 -> 2 (add & update)             v ]  (i)       |
|      Compare    : [ Fast    v ]   Verification: [ Modified & new v ] |
+----------------------------------------------------------------------+
[ + Add folder pair ]    [ Load profile... ]    [ Save as profile... ]
```

#### Mode dropdown

The mode picker is the central piece of "create a job":

| Label in UI                         | Plain meaning                             | Maps to                      | Available in plan             |
|-------------------------------------|--------------------------------------------------------------------------|-------------------------------|
| **Mirror 1 → 2**                    | Right-side is changed to match left-side. | `SyncMode.MirrorLeftToRight` | Phase 8                       |
|  (add, update, rename, delete)      | Left-side is never modified.              |                              | (engine exists post-Phase 5)  |
|-------------------------------------|--------------------------------------------------------------------------|-------------------------------|
| **Mirror 1 ← 2**                    | Left-side is changed to match right-side. | `SyncMode.MirrorRightToLeft` | Phase 8                       |
|  (add, update, rename, delete)      | Right-side is never modified.             |                              | (engine exists post-Phase 5)  |
|-------------------------------------|--------------------------------------------------------------------------|-------------------------------|
| **Synchronize (two-way)**           | Bidirectional. Conflicts are surfaced     | `TwoWay` + baseline          | Phase 12–13. Disabled until   |
| — *requires baseline***             | explicitly in plan review.                | `TwoWay` + baseline          | baseline exists for the pair. |
|-------------------------------------|--------------------------------------------------------------------------|-------------------------------|

When the user picks an option that is not yet supported by the running engine, the row shows an
inline notice ("Available in a later release; see roadmap") rather than silently disabling the
option. This keeps the roadmap visible.

Direction is always explicit (`UI-FOLDERPAIR-003`); the mode label names which side is
authoritative. There is no "mirror" label and no "keep both" label.

### 5.3 Step 2 — Preflight

The wizard runs preflight automatically when the user advances from Pairs. The results panel is
split by severity (`UI-PREFLIGHT-001`):

```text
[ Errors (1) ]   [ Warnings (3) ]   [ Info (5) ]

(!) Error    H:\Backup\Photos -- path does not exist
(!) Warning  D:\Photos is nested inside D:\        (UI-PREFLIGHT-002)
(i) Info     Endpoint trust and destination policy will be checked
```

`Next` is disabled while any Error is present. Warnings allow continuation but each must be
acknowledged with a single click. Acknowledgements are recorded in the job submission so the
report can show what the user explicitly accepted.

### 5.4 Step 3 — Compare

Runs scan + compare on the master service. Live progress shows files/second, bytes/second, current
pair, and which compare mode is being used (`UI-COMPARE-002`). Cancel is always available. The
result is either a proposed plan (advance to step 4) or an explainable failure (`UI-COMPARE-001`).

### 5.5 Step 4 — Plan review

The heart of the wizard.

```text
+-- Summary -----------------------------------------------------------+
|  124 Copy  ·  8 Overwrite  ·  3 Report  ·  2 Conflict  ·  0 Skipped  |
|  Total: 482 GB                              Compare mode: Fast       |
+----------------------------------------------------------------------+

[ Filter: pair v ] [ action v ] [ state v ] [ conflicts only [ ] ] [ search ]

+----------------------------------------------------------------------+
| (ok)  Copy        Photos/2024/cat.jpg          4.2 MB    OnlyInLeft  |
| (ok)  Overwrite   Photos/2024/dog.jpg (diff)   3.1 MB    Different   |
| (!)   Conflict    Photos/2024/edit.jpg  both changed     [Resolve]   |
| (i)   Report      Photos/old/orphan.tmp        0.4 KB    OnlyInRight |
| ...                                                                  |
+----------------------------------------------------------------------+

[ Re-run compare ]                       [ Cancel ]   [ Approve & submit ]
```

Required behaviours:

- Summary chips show action counts, total bytes, conflicts, errors, and target-only files
  (`UI-PLAN-002`).
- Filtering by folder pair, action type, state, conflict state, and error state (`UI-PLAN-003`).
- Every row exposes its reason on hover or click (`UI-PLAN-005`).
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

### 5.6 Step 5 — Submit

A confirmation panel summarises what will be submitted: action counts, total bytes, target
endpoint, the master service, any warnings the user acknowledged, and the verification mode.
On submit the wizard:

1. Posts the approved plan to the master service over the control channel (`UI-EXEC-001`,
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

Selecting a row opens a details page with header + tab strip:

```text
job-7a3f  ·  Photos archive  ·  started 12:04, running
master FIREBIRD  ·  endpoint AEGIS

[ Summary ]  [ Actions ]  [ Events ]  [ Failures ]  [ Report ]
```

#### Summary tab

- Same summary chips as plan review (counts, total bytes, conflicts).
- Elapsed time, throughput, ETA.
- Workflow stage indicator showing where work currently sits: Scanning / Comparing /
  Awaiting approval / Copying / Awaiting endpoint verification / Verifying / Finalizing /
  Reporting / Complete (`UI-STATUS-001`).

#### Actions tab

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

#### Events tab

A scrollable feed reading the job's `action-events.jsonl` newest-first, searchable, with a
"jump to latest" affordance.

#### Failures tab

A filtered view of just the actions whose terminal state is `Failed`, with reasons and direct
links to the failed-payload metadata files in the endpoint's `failed/<runId>/<actionId>/`
folder.

#### Report tab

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
- **Disconnected** — red. The New-Job wizard's Submit button is disabled with a tooltip explaining why.

### 7.2 Jobs page as named-job hub

The Jobs page is anchored on saved named jobs, not raw run IDs. The primary list shows job name,
kind, folder-pair count, latest run, status, and total runs. Selecting a named job shows its
definition metadata, folder pairs, and run history. `New run` opens the New-Job wizard
pre-populated from the selected definition so scan, compare, plan review, and approval still happen
as a separate flow. Edit affordances open the definition editor for folder-pair changes, and
deep-verify queues the selected named job's enabled folder pairs (`UI-JOBDEF-001`).

### 7.3 Reports page

Independent of the Jobs page. Filter by profile, date, or status. Each row links back to its
source job. This is `UI-REPORT-002` — report history is browseable.

### 7.4 Warning surfaces

| Trigger                          | UI treatment                                                                                                           |
|----------------------------------|------------------------------------------------------------------------------------------------------------------------|
| Missing files detected           | Inline red banner: "Files only on the other side will be permanently removed. Confirm in plan review." (`UI-WARN-001`) |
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
| `NewJobWizardViewModel`                                                         | The 5-step wizard  | Composes the below           |
| `FolderPairsEditorViewModel` (+ `FolderPairItemViewModel`)                      | Pairs step         | Definition/profile storage   |
| `PreflightViewModel`                                                            | Preflight step     | `preflight`                  |
| `CompareViewModel`                                                              | Compare step       | `compare`                    |
| `PlanReviewViewModel` (+ `PlanActionRowViewModel`, `ConflictResolverViewModel`) | Plan step          | `plan`                       |
| `ServiceStatusViewModel`                                                        | Banner + popover   | Heartbeat                    |
| `ProfileEditorViewModel`                                                        | Job editing        | Definition/profile storage   |
| `ReportsViewModel`                                                              | Reports page       | Report history               |

No ViewModel references WPF. No ViewModel performs file I/O directly. No ViewModel becomes the source of truth for a job.

## 9. Scope mapped to the implementation plan

| UI surface                                         | Available in plan phase                      |
|----------------------------------------------------|----------------------------------------------|
| Jobs page (named jobs, run history, details)       | Phase 8                                      |
| New-Job wizard with **Mirror 1 → 2**               | Phase 8 (engine already exists post-Phase 5) |
| Service status banner                              | Phase 8 (depends on Phase 6 hosts)           |
| Job definition editing from Jobs                   | Phase 8                                      |
| Reports page (basic history)                       | Phase 8                                      |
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
- New-Job wizard with the single "Copy 1 → 2 (add & update)" mode enabled.
- Job definition editing from Jobs.
- Basic Reports page.

Everything else in the concept renders as **disabled with an inline explanation** until its
supporting phase lands. The window layout, ViewModel skeleton, and navigation do not change as
later phases light up disabled affordances.

## 10. Open design decisions

The following are deliberately left open. They shape the look-and-feel without changing the
behavioural contract or the ViewModel skeleton, so any choice can be made at Phase 8 start
without re-laying out the window.

1. **Wizard vs. single page** for New Job. The concept above uses a 5-step wizard; the same
   content can be one scrolling page with collapsing sections. The wizard is friendlier for
   first-time users, the single page faster for power users.
2. **Inline plan editing vs. separate dialog**. The concept shows the conflict resolver as a
   popover; the plan otherwise is read-only. Alternative: allow per-row inline editing
   (skip / change action) directly in the table.
3. **Embedded report viewer vs. external open**. Render the Markdown report inside the Job
   details "Report" tab, or only expose "Open report file" / "Open report folder" and rely on
   the user's editor.
4. **Profiles as first-class vs. ad-hoc**. Should the New-Job wizard always start from a
   profile, or are ad-hoc pairs (not saved as a profile) a normal use case?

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
| §5.2 Pairs step                                 | `UI-FOLDERPAIR-001..003`, `UI-PLAN-006`, `UI-WARN-001` |
| §5.3 Preflight step                             | `UI-PREFLIGHT-001..002`                                |
| §5.4 Compare step                               | `UI-COMPARE-001..002`                                  |
| §5.5 Plan review step                           | `UI-PLAN-001..006`, `UI-WARN-002..005`                 |
| §5.6 Submit step                                | `UI-EXEC-001..002`                                     |
| §6.2 Status badges, §6.3 Report tab             | `UI-REPORT-003`, `UI-STATUS-005`                       |
| §6.3 Actions tab                                | `UI-STATUS-001..002`, `UI-STATUS-004`                  |
| §6.3 Job details controls                       | `UI-EXEC-003..004`                                     |
| §7.2 Jobs page as named-job hub                | `UI-JOBDEF-001..003`, `UI-EXEC-007`                   |
| §7.3 Reports page                               | `UI-REPORT-001..002`                                   |
| §9 Scope mapping                                | `UI-SCOPE-001..003`                                    |
