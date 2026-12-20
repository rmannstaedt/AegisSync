# AegisSync System Architecture

## Topology

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

The topology has three backend service processes in the normal networked run:

- one orchestrator service;
- one FIREBIRD endpoint service;
- one AEGIS endpoint service.

The UI is a control surface. It does not perform backend filesystem work.

## Component responsibilities

### UI

The UI:

- edits profiles and folder pairs;
- starts preflight, scan, compare, and plan preparation tasks;
- presents plan review;
- submits approved runs;
- displays progress, jobs, reports, and setup cleanup previews.

The UI must not:

- hash file contents;
- copy payloads;
- verify or finalize endpoint work;
- inspect endpoint-work roots directly;
- decide sync policy outside Application/orchestrator workflows.

### Orchestrator

The orchestrator:

- owns sync policy and safety gates;
- owns durable jobs and action state;
- coordinates preparation and endpoint manifests;
- maps endpoint ids to endpoint-work roots;
- creates signed endpoint-work requests for all approved execution buckets after plan approval;
- aggregates progress;
- observes endpoint progress and reconciles durable endpoint item/result evidence;
- writes reports and failed-submission evidence;
- exposes its local control API over a Windows named pipe with a service and operator ACL.

### Endpoint

Each endpoint:

- owns one local endpoint-work root;
- validates signed trusted-orchestrator work;
- verifies that the request endpoint id matches the local endpoint id;
- optionally enforces restricted-path roots;
- performs endpoint-local stats, enumeration, hashing, source proof, destination verification, and
  finalization;
- writes progress, item state, source proof, and terminal result artifacts;
- preserves failed payload evidence where applicable.

Endpoints do not execute arbitrary remote commands, do not decide sync policy, and do not create new
destination work. They execute and recover only work already authorized by signed orchestrator
requests.

## Run preparation architecture

Current run preparation is orchestrator-coordinated and endpoint-executed:

- the orchestrator submits metadata preparation requests at folder-pair/root granularity;
- endpoints enumerate endpoint-local roots and write endpoint manifests;
- the orchestrator imports each folder pair's endpoint manifests as they become available;
- the orchestrator decides whether content hashes are needed for that pair and submits selective
  hash work for checksum compare where required;
- completed Fast pairs can advance to plan assembly while unrelated slow pairs are still scanning;
- Fast compare uses relative path, file size, and modified timestamp metadata;
- checksum compare uses endpoint-local content hashes only where policy requires them: same-size
  counterpart files are hashed because the hash can change the plan, while missing counterparts
  and size-different counterparts are already known mismatches and are not hashed during
  preparation merely to confirm that they differ.

The Orchestrator derives preparation hash estimates from the metadata manifests it already
imported. Endpoints enumerate again on ordinary hash passes to produce complete inventories
and preserve drift checks. The existing preparation operation family skips the separate
estimate walk. Other endpoint scans with lock journals count selected metadata during
the protected traversal. No progress estimate can inspect a file before replaying its
deadline or continue after expiry. Metadata and content progress use distinct measures. A terminal result's
inventory totals corroborate its manifest, and successful SHA-256 entries in that validated
manifest supply the final content count and bytes. Progress files can provide live observations
while import is pending.

Preparation failures are pair-scoped when possible. A failed folder pair is returned as
`SkippedFailed`, omitted from generated review plans, and therefore has no submitted job actions.
The UI surfaces the skipped-pair warning before `Run` can be used, either on the Prepare screen or
on the automatically revealed Plan review summary/warning area; the user chooses whether to run the
successful pairs.

Preparation records every dispatched endpoint operation durably. A timed-out pair requests
cancellation for its own operations. The Orchestrator can present completed pairs for review
while it delivers pending cancellation to an unavailable endpoint. On restart, the owner of the
submit folder recovers interrupted preparation and continues delivering the outstanding controls.

The preparation scheduler is endpoint-owned:

- same-volume work on an endpoint is sequential;
- different endpoint-local volumes may run concurrently;
- Windows volume identity is preferred as the lane key when available;
- drive root, UNC/share root, or a conservative normalized root key are fallbacks;
- metadata enumeration uses a distinct priority lane and does not wait behind content hashing
  for the same volume;
- content-hash, transfer, and verification work remain bounded through heavier endpoint I/O lanes.

This scheduler does not move sync policy to endpoints. The orchestrator remains responsible for pair
readiness, compare mode, targeted hash selection, plan assembly, skipped-pair reporting, and safety
gates.

## Layering

The HTTP client implements separate desktop roles on the same connection settings and
desktop identity. Status, settings, definitions, Review, run observation and downloads
request the operations they use. A journal position is an opaque byte offset for one run.
Resume at the returned position. Discard accumulated events on a reset and read again
from zero. A missing or truncated journal cannot authorize any file operation.
The HTTP event page rejects negative positions and limits outside 1–256 with HTTP 400.
The storage reader resets a negative position if called directly. A stale nonnegative
position can reach the reader through HTTP and the response carries the reset flag.

The job adapter supplies distinct contracts for display, complete inspection, admission,
recovery and publication. Endpoint item evidence and the two mutation intent stores
are mandatory. An unreadable record is an error. Disposable progress and destination
cursors may be reconstructed from authoritative evidence. The staged executor and its
resume wrapper both require dispatch evidence and a client capable of paired copy
delivery and Mirror observation.

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

Domain contains pure model and contracts. Application owns workflow and policy. Infrastructure owns
concrete filesystem, hashing, JSON, endpoint-work transport, submit, report, and HTTP-client details.
Presentation owns ViewModels. Executable projects wire dependencies.

## Endpoint-work lifecycle

Review returns a revision derived from the plan's roots, modes, actions, choices, preconditions,
and endpoint binding. The managed left side is FIREBIRD and the right side is AEGIS. Plan schema
2 records the binding, direction, named-job identity when present, and the path-mapping revision.
The approved direction determines which endpoint receives source and destination work. Endpoint
work schema 2 signs those paths and sides. Each endpoint opens the paths in its own namespace.
The Orchestrator imports endpoint manifests by operation identity and restores the logical plan roots.
Changing choices creates a new revision. For service submission the Orchestrator validates the
revision and publishes a sealed plan in its submit folder before publishing the version 2 queue
record. The worker verifies the snapshot and any approved suspicious-batch findings before
signing work. For one-way execution the job's dispatch proof records the authoritative side.
For two-way execution it records the endpoint for each approved operation.
An attended Review override on a one-way pair uses this per-operation routing too. Preparation
retains both imported inventories with the ordinary plan revision. The wizard engine checks
the pair, roots, direction and mode before rebuilding the plan from these inventories.
It binds the one-way defaults to the comparison snapshot without scheduling endpoint work.
Deep requires complete comparison evidence for same-size pairs. If that evidence is missing,
the operator must refresh the comparison.
Admission validates the saved pair, reserves both roots and proves the receiver for each approved
effect. The saved definition continues to supply defaults on future runs.

Review checks the identity of each prior run against its stored plan. Different job
or pair identifiers cannot prove that the files are separate. A write from another
job can invalidate a prior copy, but it can never supply copy evidence for this pair.
Check the approved actions against both reviewed trees and retain only the paths
that could affect the current differences. Release historical action lists as the
index is read. If job metadata loses its publication references,
check for the surviving report, current state and action journal independently.
An invalid required folder path leaves the scope unknown.
Matching inventories need no one-way history lookup. Row edits use the captured
comparison. At submission and again before dispatch, recheck prior copies and incomplete
history against the same captured inventories. A change to this evidence requires Refresh,
even if the pair has no two-way baseline. These checks read job artifacts without scanning
or hashing the user's files again.
For one-way runs the Orchestrator retains the existing completion evidence in
`job.json` as `settlementEvidence`. Review checks the approved action list and
reconstructs the completion decision from the published report. This binds the
observed roots, action times and transfer proofs to the original publication.
Only when the field is absent or null does Review replay the older job's action
journal. It reads the journal strictly, including the final line, and requires
the same terminal projection. A mismatch leaves the affected paths unresolved.
The plan and dispatch must predate or coincide with job creation. A positive copy
requires finalization and publication within the recorded job interval. Compare
overlapping runs that may affect the same paths together before attributing a file to its latest
writer. If several could have written a file, Review requires an explicit choice.
A two-way settlement can exclude earlier writes only after the Orchestrator confirms
the generation, approved plan and published report. The completion evidence binds
the publication time and terminal rows independently of the dates in `job.json`.
Fresh Review, Refresh and approval use the same check. If the settlement cannot be
verified, preserve it for diagnosis and require new choices for differences.
A confirmed rejection before dispatch, corroborated by the failed report and no
dispatch evidence, cannot supersede a copy. For a standalone plan or a different
set of roots, resolve each approved receiver in the endpoint namespace. In two-way
plans, check each direction separately. Use the same
mapping revision, including mappings for individual subfolders. Different share names
cannot establish physical separation. Exclusion requires a matching dispatch revision,
comparable canonical volume evidence and separation from both reviewed folders.
The approved receiver and physical reservation must agree on their relationship
to the reviewed roots and the relative path from the current receiver.
When the trees are nested, the same file can appear under different relative paths.
A standalone report without a dispatch proof leaves the scope unknown. For saved pairs
with identical endpoint IDs, configured roots and mapping revision, resolve each copy's
complete receiver path before filtering by the names in Review. A nested mapping can
redirect a copy to a different file under the same root. Preserve uncertainty for that
path and do not grant copy evidence if either endpoint redirects the file. A mapping
outside the tree leaves the scope unknown. Mirror removals and directory operations
resolve only the root and append the approved relative path, just as at dispatch. Undated writes remain uncertain on affected paths.
If the origins cannot be established, require choices on all differing paths.
Missing dispatch entries leave the history uncertain. The Application
checks the dispatch revision before using an action list to rule out an intervening write.
If only the claimed identity differs, check the job and pair identifiers independently.
The revision can still establish the affected paths for each possible owner.
When job metadata is unavailable,
only an existing Review can inspect the difference. Matching report rows may narrow
uncertainty to the recorded actions. They cannot establish success or authorize Run.
An unbounded gap requires an explicit choice for every remaining difference.

Two-way plans use schema 3. Their revision binds the captured snapshot, expected generation,
root observations, Review choices, and each approved action's source side. The same run ID
addresses both directions. The Orchestrator confirms both roots with schema 3 signed probes
before publishing mutation work. Explicit directory creation precedes copy buckets. File removals
and empty-directory pruning run afterward. Both independently deployed endpoint builds need
schema 3 for this workflow. Existing one-way plans and work continue to use schema 2.

1. Orchestrator validates an approved plan and creates durable job/action state.
2. Orchestrator groups approved actions into endpoint-owned source and destination work batches,
   usually by folder pair, selects endpoint roots by endpoint id, and records a dispatch proof.
3. Orchestrator seals the signed source and destination requests in the run's `endpoint-dispatch`
   folder. It publishes the same signed requests to
   `<endpoint-root>\incoming\<operationId>.endpoint-work.json` before execution depends on the
   orchestrator staying online.
4. Endpoint claims the queue file into `working`. This only establishes queue ownership.
5. Endpoint validates the schema, signature, endpoint ID, operation shape and path policy before payload work.
6. Endpoint writes batch progress, activity, and per-item state to `working`.
7. Endpoint performs local work autonomously:
   - source proof and metadata/hash evidence for source-side work, reusing approved preparation
     checksums where available and hashing while staging otherwise;
   - destination-side work waits for matching source proof/payload when needed, then performs
     staged payload verification, destination precondition recheck, and finalization.
8. Endpoint publishes one terminal artifact:
   - `completed\<operationId>\result.json`; or
   - `failed\<operationId>\failure.json`.
9. Orchestrator may be offline during endpoint-local execution. When online, it reconciles durable
   job/action state from endpoint item state, source proof/result evidence, and terminal endpoint
   result evidence.
10. Orchestrator writes job events and reports.

Application owns the acceptance rule in `EndpointCompletionEvidence`. Infrastructure supplies
the signed local dispatch, observed endpoint state, results and source proof. The Orchestrator
uses the source spool mapping to find a handoff. The signed receiver-side locator belongs to
the receiver's namespace. The source and receiver can legitimately have different views of
the same stage and destination. The finalization event carries the accepted source digest,
receiver operation, size and algorithm into the report's `transferProof` for settlement.
An unverified run includes `unverifiedReason`, has no settled baseline and releases its
reservation only after writer cessation is established.

## Staging and verification

Destination payloads stage on the destination volume where practical. Staged names are
AegisSync-reserved. The final destination is not updated until:

- the request is authorized;
- restricted-path policy passes when configured;
- the staged payload is complete and closed;
- checksum verification succeeds locally;
- destination preconditions are rechecked;
- the approved plan allows the finalization action.

Copy completion is never enough to mark an action successful.

## Durable artifacts

Orchestrator artifacts:

- submit queue artifacts;
- committed group admissions and incomplete group preparations;
- failed-submission folders;
- job metadata/current state;
- dispatch proof for submitted endpoint buckets;
- action event logs;
- reports;
- setup cleanup outcome records;
- wizard scratch artifacts;
- two-way comparison snapshots, immutable verified baseline generations, and atomic generation pointers.

Endpoint artifacts:

- endpoint-work requests;
- endpoint-work ownership/claim state;
- endpoint-work progress;
- endpoint-work activity logs;
- per-item endpoint state;
- source proof sidecars;
- completed result artifacts;
- failed result artifacts;
- failed payload evidence under the operation's failed-result folder where safe.

All durable artifacts should be JSON, JSON Lines, Markdown, or HTML where practical.

The Orchestrator's Jobs root contains `_two-way`. Captured inventories are kept under `reviews`.
The Orchestrator applies verified action results to these inventories and stages the next baseline
under `settlements`. Root identity checks at completion read no file contents. The snapshot metadata
preserves the Orchestrator's selection start time across hash passes, Review and publication.
New snapshots set `selectiveComparison` and record `comparisonRules` as `ModeSpecific`.
Older reviews replay their original rules. Fast uses only path, size and modification time,
including when Review switches direction or uses a verified copy from history. Deep compares
content only for same-path, same-size pairs. Review edits operate on captured inventories.

Overwrites check the current target's metadata and filesystem identity. For two-way Fast
overwrites the signed destination item selects `matchDestinationByMetadata` and requires
source proof. A same-size Deep two-way overwrite also checks its reviewed target digest.
Fast hashes the source while staging. The receiver independently verifies the closed staged
payload before replacement. Settlement retains the verified digest on both sides.
Each snapshot contains `snapshot.json`
and the `left.jsonl` and `right.jsonl` inventories. A stable job and folder-pair key selects the
pair directory under `pairs`. Its `current.json` points to the immutable generation in `generations`.
The terminal report records the generation ID. The Jobs cleanup preview includes the store.

### Workstation access

The Orchestrator admits Windows callers over the named pipe. A single-account stack grants
access to its own account. A shared workstation configures an operator group and distinct
Orchestrator, FIREBIRD, and AEGIS writer principals. The operator group has the same job controls
for every creator. Endpoint pairing and spool permissions authorize service work independently.
See the [shared-workstation setup](PROJECT-GUIDE.md#shared-workstation-control).

The acceptance kit installs the same service executable for the Orchestrator and both endpoints.
Windows manages each registered role under its configured account with a separate configuration
and diagnostic log directory. The desktop control surface runs on the Orchestrator's machine.
Registration and removal are installation operations outside the sync workflow.
[Windows acceptance installation](AegisSync-AcceptanceInstallation.md)

Saved job edits and deletes carry the revision read by the operator. The Orchestrator checks
that revision under the setup work gate and publishes a complete replacement profile atomically.
A missing legacy schema version reads as version 1. The profile API validates the
supported version before publishing any file. Unsupported versions return HTTP 400
with `PROFILE_SCHEMA_UNSUPPORTED`. The repository checks the version on direct writes
as well. The original bytes, revision and listing survive a rejected edit. A busy
definition returns HTTP 503 with `file-busy` instead of disappearing from a listing.

A successful `POST /jobs/submit` or `POST /job-groups/submit` returns the durable receipt.
The client checks the request identity and every child in submission order. A pre-commit
refusal returns HTTP 400 or 409 with `error`, `detail` and `rejectedAdmission` matching
`single-{requestId:N}` or `group-{requestId:N}`. The server shares one result across matching attempts
in flight and rechecks the durable receipt before issuing this refusal. A status code alone, a reused
ID with changed content, a failed write or a malformed response cannot prove rejection.
On either submission route a Review ownership refusal retains `job-not-ready`, `status`
and `taskId`. It includes the rejected admission ID only after the receipt check.
The owning desktop keeps its Review and can still submit the same request.
After uncertainty the caller retries the same request. Admission checks existing receipts
before reading temporary plans. The queue releases a durable terminal job even when its
report records failure. Only requests that failed to become jobs go to failed submissions.

For a delayed submission the local client can query
`GET /jobs/submit/{requestId}/waiting` or `GET /job-groups/submit/{requestId}/waiting`.
A boolean true means that the matching admission owner has retried a busy
record in the last 30 seconds. This only renews a transport wait. Neither value
establishes acceptance, rejection or authority to send a new request ID.
A stale edit or delete returns a conflict. Endpoint control replies include the effective intent
and its revision for each affected run.
The Orchestrator assigns a durable definition identity on creation and keeps it across edits.
Preparation and approval carry this identity so a recreated name starts a fresh history. Deep
verification retains the definition loaded when the task was accepted. Runtime settings also use
optimistic revision checks so two operators can detect simultaneous edits.

### Progress observation

The action journal and endpoint results support recovery and the final reports. The run writer
maintains a compact `progress.json` projection with position, action totals, and phase data. The
Orchestrator polls coalesced worker timestamps and settled counts separately. Aggregate queries
read those snapshots and the committed queued-child totals. Row inspection uses bounded pages
with byte-position cursors. Deferred row reconciliation reads the recent journal tail after
building the active run's lookup. Final reconciliation uses the full durable evidence.
If a progress checkpoint is absent, unreadable or inconsistent with a terminal outcome,
status still returns lifecycle metadata and live wait or report-writing notices. It queues
one coalesced rebuild under the run writer lease with bounded journal pages. Group totals
are unavailable until every contributing child has a usable checkpoint. The published
completion summary owns terminal counts for list, detail, group and retained Review.

Visible Review and Jobs consume the same status queries. Opening a retained Review creates an
observer tied to that run ID. The draft's approval and preparation lifecycle stays independent.
Review reads terminal status before deciding a page is the last one. Jobs keeps a bounded live
window and continues reading when a terminal job still has unread events. A grouped Jobs view
checks the cursors for all children. The run journal and reports preserve the complete history.
Worker timing supports [adaptive ETA](AegisSync-Performance-Evaluation-Design.md#28-adaptive-eta-from-normal-runs).

Preparation treats transient endpoint reads and request-marker transitions as unknown until
durable completion is visible. Deep verification batches activity appends, coalesces progress
snapshots, and reads activity in bounded byte-cursor pages. The task snapshot retains recent
activity and a bounded issue preview. Manifests and full reports remain the verification evidence.

### Submit admission

The Orchestrator admits one active launch at a time, including queued work. A competing launch
receives a `job-active` conflict, even on disjoint storage. A matching receipt retry returns the
existing launch. Each endpoint also serializes distinct launches locally. Grouped work is
admitted as a unit. The client supplies a request ID and the reviewed
revisions for the ordered children. Before staging, the Orchestrator checks normalized approved
copy targets against other pairs' source roots and rejects conflicting targets, including a file
that would occupy another target's parent directory. Shared read-only sources and disjoint
targets can be admitted together. The Orchestrator stages each child's approved plan and submit
envelope before atomically publishing `Jobs/_groups/<groupId>/group.json`. The worker requires
that commit record before it claims a child. Retry with the same request ID and approved content
returns the original group and child run IDs. Each admitted child has its own execution outcome.
A single reviewed submission uses the same durable receipt with one child and appears as a single
run. Retries reuse their request ID. Different reviewed content for that ID returns a conflict.

For a multi-pair run, the same folder that holds `group.json` contains `pair-001`, `pair-002`
and so on. Each contains the pair's `job.json`, `plan.json`, event log, progress, dispatch
records and `reports` directory. The numbers follow submission order. A subset of the saved
pairs may run, so use `group.json` to match each child run ID to its folder pair. Combining
the request ID and slot in the child run ID lets the store locate a pair directly after restart.
Single-pair runs keep their own `Jobs/<runId>` folder. Endpoint work remains in the configured
endpoint roots.

All Orchestrator submissions share the execution admission check, including separately submitted
runs. For a run with approved destination writes, the Orchestrator publishes a durable job and dispatch proof
under the setup work gate. The proof reserves the physical source and destination roots for the
approved writes. Dispatch rechecks ownership, capacity and path conflicts for every child.
Within a launch, shared reads can proceed when the approved writes are disjoint and stay
outside the other pairs' source roots. The reservation survives pause, deferment and restart.
Release requires terminal evidence or acknowledged cessation for every possible writer.

The Orchestrator records skipped actions as skipped. A saved one-way pair has an exclusive receiving
tree for its approved writes. The Orchestrator runs the approved copies
first, checks the mirror actions on the authoritative endpoint, and then signs and dispatches changes
to the receiving endpoint. File removal checks destination size, timestamp and filesystem identity.
The reviewed plan binds `metadataOnlyRemovals` and the signed delete item binds `metadataOnlyRemoval`.
Absent flags retain the legacy checksum requirement. Deploy matching service builds. Mirror removal
does not credit capacity to the copy batch.

Admission also checks each write parent in the Orchestrator's filesystem view and rejects a
parent that resolves outside the reviewed destination tree or into an authoritative source.
The source endpoint pins its write path into staging. The receiving endpoint pins staging and final
parents in its own namespace during commit. Deployments can configure staging per receiving endpoint
and map paths into each process's namespace. Use a consistent UNC address for the same shared storage.

Admission and startup use strict job inspection. The tolerant history listing cannot establish
that no reservations exist. Incomplete evidence blocks new writing work and triggers a startup
retry. Preparation, import, deep verification and settlement honor the same monitored spool
approval as execution. Manifest operation IDs must match their result descriptors.

The admission gate also reconciles destination capacity against reservations in existing dispatch
proofs. The Orchestrator probes capacity before entering the gate and accounts for runs that may
have written bytes since the probe. It combines work on the same resolved storage volume and
requires room for all incoming payload bytes plus the configured buffer before approving an
endpoint batch. The total staged-byte allowance remains reserved until settlement because source
work can stage ahead of destination verification.

One worker owns recovery and claim processing for a submit folder at a time. A claimed job is
published with its plan and dispatch proof together. If the worker exits before the job is
published, startup can requeue the original claim. An uncommitted group remains available for
retry or deliberate cleanup.

The Orchestrator uses separate four-slot pools for submission attempts and deferred observation.
Each loop keeps waiting identities ahead of retries and new arrivals, drops vanished candidates
and excludes active identities. A queue file is only a candidate. The claim still checks the
committed group receipt under the work gate. On a submission directory I/O or access failure
the worker retries with delays from two to 32 seconds. Observation runs independently.
Managed two-way observations return pending when an endpoint has no terminal result. Validated
observations are read directly without creating scratch copies per poll. Large pending runs sample
the approved routes between full reconciliation passes. Terminal metadata publication releases
the client's per-run operation registrations.

The in-memory ordering resets on restart. The durable queue, job records and endpoint proofs
remain authoritative.

## Recovery

Recovery is state-based, not age-based.

Orchestrator recovery:

- reloads durable jobs;
- starts the local control surface while endpoint exchange roots recover independently;
- inspects dispatch proof, endpoint item state, source proof sidecars, and endpoint-work terminal
  artifacts;
- treats still-running endpoint buckets as running rather than failed;
- continues checking deferred source and destination batches while the service runs;
- gives each deferred run its own observation slot within the bounded pool;
- writes the final reports before recording terminal status for the control surface;
- never invents success without durable endpoint item/result proof;
- records failed submissions when submit claims cannot safely become jobs.

The Orchestrator acquires a filesystem writer lease per run before it changes the journal or
publishes completion. Observation routes read the journal and the published revision. Completion
records a pending revision and makes its terminal status visible after the action snapshot and
both final reports are durable. A restarted writer can finish that same revision.
An authorized local control client can stream published Markdown for that revision or for a
completed deep-verification task. The workstation saves a local copy for the viewer.

Endpoint recovery:

- takes an exclusive lease on its spool before reclaiming requests and holds it through shutdown;
- inspects local endpoint-work roots;
- recovers a destination rename using the verified file identity recorded before the move;
- recovers valid claimed work without counting process-down recovery as a row failure attempt;
- skips rows already durably completed;
- schedules locked rows locally, preserving the first observation across restart and
  reporting expiry from stored evidence without further file access
- retries real per-row processing failures up to three total attempts before marking the row failed;
- revalidates trust and path policy before local I/O;
- publishes terminal failure when work cannot safely resume.

## HTTP control surface

The Orchestrator's local control surface serves WPF, the CLI and tests. `/health` reports

- role `orchestrator`;
- version/configuration;
- `orchestratorId`;
- endpoint root map and spool observations;
- execution mode `EndpointWork`;
- local recovery status and cached scheduler samples.

`GET /maintenance/check` reads local job, task and submit records on demand under the work gate.
The response includes counts, a bounded sample of IDs and the two cached worker samples.
Health polling itself does not scan the job archive. A successful spool observation older than
30 seconds is displayed as stale. A scheduler poll older than 15 seconds requires attention.
These thresholds affect observation only. They never expire a job, worker lease or payload.
The check releases the gate before returning and provides no authorization to clear data.

The HTTP surface exposes profiles, preparation tasks, run submission, jobs, reports, setup cleanup,
and runtime details. It is not an endpoint transport.

## Setup cleanup

Setup cleanup is explicit and previewed. It may clear owned setup data:

- submit queue;
- jobs;
- reports;
- profiles;
- scratch/wizard artifacts;
- endpoint-work roots.

Source and destination data are outside the cleanup scope. The Orchestrator checks for accepted
pending requests, claimed work, active jobs, and active wizard tasks under the same maintenance
lock used for queue publication and claims. Confirmation carries the revision of the selected
preview, including the contents of listed directories. Changes require a fresh preview.

Recognized artifacts can be removed from configured containers. Removing a root also requires a
valid ownership marker and an empty directory after its approved entries have been removed.
Cleanup keeps its activity records under `Submit/.aegissync-maintenance/cleanup`. An interrupted
record preserves the attempted scope and confirmed results for inspection before another preview.

## Safety checks

Before accepting service/job changes, verify:

- dependency direction remains intact;
- UI still controls and observes only;
- endpoints validate trusted-orchestrator authorization before local I/O;
- restricted-path policy fails closed when enabled;
- suspicious-plan and destination-space gates remain orchestrator-owned;
- destination finalization is blocked unless checksum verification succeeds;
- failures write durable, inspectable artifacts;
- cleanup remains conservative and reportable.
