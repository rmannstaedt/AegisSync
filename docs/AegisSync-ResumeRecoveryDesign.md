# AegisSync Resume and Recovery Design

## 1. Scope

This document describes durable recovery for the current Orchestrator + Endpoint firebird +
Endpoint aegis topology.

An uninterrupted operation can run for as long as it needs. Automatic recovery after
interruption has a [configurable limit](#7-automatic-recovery-after-interruption).

## 2. Durable state

Orchestrator durable state:

- submit queue artifacts;
- claimed submit artifacts;
- failed-submission folders;
- job metadata/current state;
- action event logs;
- dispatch proof for endpoint-work operations;
- both pre-publication signed requests in the job's `endpoint-dispatch` directory;
- reports.

Endpoint durable state:

- `incoming/*.endpoint-work.json`;
- `working/*.endpoint-work.json`;
- `working/*.endpoint-progress.json`;
- `working/*.endpoint-activity.jsonl`;
- `working/*.<actionId>.endpoint-item-state.json`;
- `working/*.<actionId>.endpoint-source-proof.json`;
- `working/<operationId>/<actionId>.finalization-intent.json` destination commit evidence
  (single-file operations use `_single.finalization-intent.json`);
- `<staged-path>.aegissync-replaced` on the destination volume when an overwrite has moved the
  prior destination to a retained path;
- `completed/<operationId>/result.json`;
- `failed/<operationId>/failure.json`;
- `failed/<operationId>/payload.aegissync-failed` when payload evidence is preserved.

## 3. Endpoint operation states

Endpoint-work operations are inferred from artifact placement and terminal result files:

- pending: request exists in `incoming`;
- claimed/running: request exists in `working`;
- item-running: per-item state records source proof, staging, destination verification,
  finalization, waiting-for-proof, retry, or terminal item status;
- completed: terminal completed result exists;
- failed: terminal failed result exists;
- cancelled: explicit cancellation work has produced a terminal result.

## 4. Endpoint recovery

On startup, an endpoint service:

1. Scans its local endpoint-work root.
2. Identifies pending and claimed requests.
3. Validates schema, trusted-orchestrator signature, endpoint id, operation kind, and path policy.
4. Resumes valid signed work based on durable ownership, per-item state, source proof sidecars, and
   terminal artifacts.
5. Skips items already durably completed.
6. Retries real item processing failures up to three total attempts.
7. Writes terminal failure evidence when work cannot safely continue.

Endpoint recovery must not perform local I/O before authorization and path-policy checks pass.
Process-down recovery does not count as an item failure attempt. Malformed, unsigned,
wrong-endpoint, wrong-policy, or unsafe claimed work still fails closed with durable evidence where
safe.

### Destination rename recovery

After local checksum verification, the destination endpoint flushes a version 2 finalization intent before
renaming the staged file.
The intent identifies the verified file object, the prior destination object for an overwrite, the signed
operation and attempt, the approved destination preconditions, and the expected payload and timestamp.
Recovery rejects an intent with any other version and preserves the payload files.
The commit stays on the destination volume. For an overwrite, the destination endpoint opens and checks both
objects, moves the approved prior destination to the retained path, then installs the verified
stage only if the final name is vacant. The final name may be briefly absent between renames.
If installation fails, the worker attempts to restore the prior file into a vacant final name.

On restart, if the stage and verified prior backup are both present and the final name is vacant,
the worker restores the prior object before retrying or settling cancellation. If the stage is gone,
it recovers a successful commit only when the final file has the staged identity, size and
checksum, and an overwrite also has the expected prior identity at the retained path. The worker sets
the approved timestamp on the verified file object and publishes the outcome. It removes the
retained prior object only after success is durable and the backup can still be attributed to
that commit. A changed or unattributable destination and its available evidence are preserved
with `FinalizationAmbiguous`. Keep the request, intent, endpoint result and retained files when
investigating.

### Mirror removal recovery

Approved mirror operations have durable source and destination operation IDs. The receiving endpoint writes an intent
that binds the signed request, action, original destination path and filesystem identity before it
moves a file to a same-volume holding path or removes an empty directory.

For a one-way mirror, the Orchestrator checks physical write paths before dispatch. If a directory
disappears during Windows path resolution, the resolver uses the nearest surviving physical ancestor
and preserves the missing suffix. An unreadable directory does not count as a confirmed removal.

Before a new removal, the source endpoint must open and hold the reviewed directory.
If an ordinary Mirror source has disappeared, become a file or cannot be opened, the
endpoint publishes a terminal rejection. The Orchestrator fails the reviewed actions
and withholds the destination request. A sharing violation waits for access, and an
identified device or share outage waits for storage. Two-way removal checks still
use the signed root observation and can confirm absence on the expected storage.

Once the receiving endpoint owns the batch, the Orchestrator follows the same operation through
completion, including after a restart. It matches the pending rows against the saved signed request
and checks for publication in the receiving endpoint's queue or results. A saved request alone
does not prove publication. Observation does not repeat the source check or reapprove paths that
the receiver is removing. A missing target alone cannot prove success. The result must match the
reviewed action and destination. New file removals require a recorded holding path. The reviewed
plan and signed endpoint item explicitly select metadata checks. Older approvals and signed
requests retain their required checksum checks, including during recovery.

If the receiving endpoint restarts after moving a file, it can recover the held object by identity, size and modification time and
complete its disposal. A recorded disposal is reused during recovery. If the file is absent and the
disposition could not be recorded, the outcome needs inspection. If another item appears at the original
path, the worker preserves it. Keep the intent, report and holding path when investigating an interruption.
For a recorded recycle, Windows restores the file to the holding path shown in the report. Copy or move
it back to the original destination after checking for a replacement there.

Pause and cancellation let the item being settled finish or leave inspectable recovery evidence.
The receiving endpoint acknowledges controls before starting any further filesystem work. The Orchestrator reconciles
the completed mirror result into the run log after an interruption.

### Two-way settlement and recovery

The job keeps durable operation routes for both endpoints. Recovery matches each copy result,
source proof, and directory or removal outcome to its recorded action and endpoint. Pause,
resume, and cancel address the saved operation routes even when the Orchestrator has restarted.
Completed rows retain their outcomes and a resumed request uses the original signed batch.

After all approved actions succeed, the Orchestrator checks their journaled outcomes against the
plan, including matching SHA-256 evidence for copies and holding evidence for removals. Each endpoint confirms
the identity and presence of its configured root without listing or hashing files. A root created
by the job must match its recorded creation identity. A removed root must be absent.

The Orchestrator updates the reviewed inventories with finalized copies, removals and directory
changes. Skipped and untouched paths keep their original observations. An unrelated edit during
the run can therefore surface in the next comparison. The Orchestrator stages this baseline,
writes completion intent with the generation ID and publishes against the expected previous
generation before reporting terminal success. Recovery repeats publication from the same staged
snapshot and completion revision after an interruption. If the generation already belongs to that
run, publication is idempotent.
Failed or cancelled runs retain the previous generation.

Deploy matching Orchestrator and endpoint builds for schema 3 work. When rolling back, settle
or recover any active schema 3 runs with the producing version and keep their job and baseline artifacts.

## 5. Orchestrator recovery

The job store discovers both single runs directly under the jobs root and published pairs in
`_groups/group-*/pair-*`. It checks each `job.json` run ID against its location. A missing or
unreadable group receipt cannot hide an already published pair from recovery. Claiming a new
submission still requires the committed receipt.

On startup, the orchestrator:

1. Reloads durable jobs.
2. Reconstructs action state from job metadata and event logs.
3. Uses the dispatch proof to identify the submitted operations and authoritative side. Recovery
   checks that side against the reviewed plan before dispatching. In a right-to-left run it observes
   source progress on AEGIS and checks destination evidence on FIREBIRD.
4. Reads endpoint item state, source proof sidecars, and terminal endpoint-work result artifacts
   from configured endpoint roots.
5. Updates job/action state truthfully.
6. Keeps jobs running when endpoint buckets are still active.
7. Records failures when endpoint evidence proves real retry-exhausted or unrecoverable failure.

If dispatch evidence is missing, invalid or inconsistent with the approved revision or direction,
recovery does not dispatch. A job still in `Created` can fail before dispatch. Once delivery may have
occurred, the job stays nonterminal and retains its reservations even during cancellation. Restore
the original matching evidence and reconcile the existing work before releasing those reservations.

The Orchestrator makes an initial observation after delivering a batch, then releases the dispatch
worker while endpoint work remains pending. Background recovery restores tracking from nonterminal
job records. Local control and admission start independently of the remote exchange roots. Each
root has a separate reachability probe and retries after a connection outage. The local health
response reports spool access alongside the Orchestrator's local recovery state. A worker can
still be stopped while its spool is reachable. A pending execution probe yields its slot after one observation.
Interactive preparation retains its own pickup deadline and cancellation handling.

After creating a two-way root, the receiving endpoint records the directory identity. Subsequent
signed work and settlement recover that identity from the creation journal and sealed request.
A different directory at the same path fails verification even if both inventories are empty.
At the next comparison a root present in both the baseline and current inventory must keep its
directory identity. A replacement blocks planning. An absent folder on a reachable volume still
uses the missing-folder Review rules. Unavailable volumes cannot imply deletions.

Incomplete endpoint startup scans retry under the exclusive spool lease before new intake.
A transient lock before or after a claim defers that request so the worker can take other work.
The worker retains responsibility for requests already moved to `working`.

The Orchestrator worker that owns the submit folder reconciles interrupted wizard preparations at
startup. Timed-out operations keep their cancellation records independently of other folder pairs.
A responsive endpoint can acknowledge cancellation while another endpoint is still reconnecting.

The Orchestrator signs and saves both endpoint requests before either is delivered. Recovery checks
the saved requests against the approved work, then delivers any missing request with the original
operation ID and signature. A temporarily inaccessible spool leaves delivery pending. The receiving endpoint uses
terminal source item evidence from the same authorized operation to finish failed or cancelled rows
without committing a payload for those rows. Successful rows still require a matching source proof
and local checksum verification.

For example, one inaccessible subfolder can prevent the first of three photos from
being staged. Failure to pin the authorized file or directory, or to identify its
staging volume, consumes one of that row's three attempts. The other photos can still
finish with zero failed attempts. Policy refusal, loss of storage, lock waits and
interruption have separate outcomes. Windows supplies the storage and sharing errors.
The endpoint decides whether to retry a row, park work or reconcile a prior write.

On the receiver, read the finalization intent before resolving the staging volume.
With a pending intent, the rename may already have succeeded. Retain the intent and
attempt count if a volume or directory probe fails. Recheck authorization, identity
and checksum before crediting the rename. Never repeat a rename to test its outcome.

On replay, cursor reconstruction and cancellation, the worker verifies operation, endpoint, run,
action, direction and relative path before using a saved row. Success also requires the evidence
for that operation. Once the source publishes a matching proof, a restart can rebuild its success
state even if the receiver has consumed the stage. A conflicting proof blocks the transfer.
A definitive size or digest mismatch ends that destination row with `DestinationVerificationFailed`.
The endpoint records the mismatch before preservation. A second write sets `failedPayloadSettled`.
Until then, the Orchestrator waits for this write or a matching terminal batch result before
recording a path. Older rows without the field also need confirmation. After a crash the endpoint
checks the authorized stage and archive locally without repeating the move. Restricted storage
can retain the stage. An ambiguous location is reported without guessing a path. Other rows
can continue. Long staging names use a digest of run, action and path
when the normal component and overwrite backup suffix would exceed 255 characters. Recovery uses
the approved paths.

A sharing violation or byte-range lock starts a separate wait on the affected endpoint.
A batch row records `WaitingForStorage`, `lockedSinceUtc`, the next retry time and the
observed error. Source proof consumers may pass that gap to process later ready rows.
A dependent directory removal waits for its children. The destination cursor covers
only the contiguous settled prefix. Replay checks every later row against its evidence.

An endpoint applies the configured minimum (default ten minutes) from the first observed lock. It can continue
retrying while independent work in the same batch is proceeding. When only waits
remain, each one expires at its own deadline. A recovered wait already past its deadline
is closed to further access. The endpoint records `FileLocked` from saved evidence alone.
There is no final probe, lock-owner lookup, cleanup or replacement of that file. Pause,
restart and loss of Orchestrator contact cannot grant a new wait. A new approved sync
has its own operation identity.

A lock encountered while checking the root applies to the signed operation. Its
claim in `working/active-run.json` records `rootProbeStartedAt` before opening the
root. A successful check clears the marker. A lock replaces it with `rootWait`,
which retains the first observation. If that write fails, retry the journal before
accessing the root again. After process loss with only the marker, count from the
earlier probe start. This can shorten the remaining wait but cannot extend it.
Older claims without either field have no recorded root wait. The endpoint returns
the request to `incoming` between polls. A restart, a later storage outage or a new
progress sample cannot renew the lock or interruption deadline. If a signed Pause
arrives while a root is opening, persist the observed lock before acknowledging
the pause. Paused time still counts towards the file lock deadline. At expiry use
stored evidence only, even when acknowledging a signed cancellation.

While blocked, the endpoint updates `FileWait` and advances `SequenceNumber`.
The wait message identifies the root. Execution progress reserves `CurrentPath`
for relative action paths. Opening the root clears the wait before work continues.
The preparation reader and Orchestrator also retire the notice on a terminal result
even if the last visible sample still says the root was busy. Preparation stays
active until all roots settle. A failed root clears only its own wait. Progress never proves
that a write completed or that the endpoint has stopped.

The approved job, group children and signed endpoint requests carry the whole-minute
`waits` settings. Legacy work retains the defaults. New preparation requests capture their
own limits. Changing Configuration cannot restart an existing timer. A zero lock minimum
allows failure as soon as independent work in the endpoint batch is done.

A blocked proof or rename intent has its own `recordWait` in the item or single-file journal.
Its default is two minutes. Preserve an earlier payload lock and apply the earlier deadline.
Report the affected record and uncertainty if the wait expires. Do not retry a mutation to
discover whether it happened. The pickup limit defaults to five minutes. The stalled endpoint
notice defaults to two minutes and never terminates work.

Each scan appends lock and release transitions to `.scan-locks.jsonl` in the endpoint
working directory. It flushes each change before publishing the byte length, hash chain
and request signature in `.scan-locks.json`. Reopen the journal before traversal. An
inconsistent log and header, including either half missing, blocks the comparison.
Read earlier snapshot arrays directly and convert them on the next change.

Transfer retries can keep the indexes of parked rows for the same signed batch in
memory. A restart can discard this hint. The destination cursor only skips a contiguous
prefix during processing. Reconstruct the terminal result from validated row evidence
before publishing. A cursor can never substitute for a row or a transfer proof.

Single-file transfers use `.transfer-locks.json` in the working directory. They also
record consumed attempts in a signature-bound `.transfer-attempts.json` on payload errors.
A lock or service restart cannot reset that count. A failed scan cannot
publish a successful comparison for the affected pair. Never convert unresolved paths
into an empty inventory.

Job metadata has a separate policy. A non-default budget is published in the job directory
as `record-wait.json` before the job becomes visible. Readers consult it only on contention,
so a locked `job.json` cannot force the reader to use the current Settings value. Legacy and
default jobs use the original two minutes. Reads and atomic publication retry sharing conflicts
at roughly 50 ms intervals for the configured wait (default two minutes). Admission releases its shared gate between
probes. A known journal with missing metadata blocks admission even if the temporary
publication gap outlasts its retry window. Status may report temporary unavailability.

A sharing violation during an approval check leaves the saved definition unknown.
The admission reader surfaces contention on reviewed and staged plans immediately
so a second retry loop cannot obscure a wait or restart the clock.
The Orchestrator releases the setup gate before the next attempt, waits roughly
50 ms and repeats validation with the same request ID, plan revisions and setup
generation. A committed receipt is authoritative. A competing start cannot take
over a pending wait. A queued two-way child uses its captured job-record limit
and repeats the dispatch checks after the gate is available. If the limit expires
before admission, return temporary unavailability. A genuine change to a reviewed
folder or direction requires new approval. The desktop and CLI allow
submission responses at least the configured job-record wait plus 30 seconds,
with a 150-second minimum transport timeout. Caller cancellation still applies.
Ordinary control requests keep their separate timeout. This includes the time to
receive report headers. If several records are locked in succession, the client can
renew a submission timeout while the Orchestrator confirms recent contention for
that same request ID and submission type. It keeps the original POST outstanding.
An unavailable response is uncertain until the receipt can be checked.

If storage goes offline before publication, either endpoint records `WaitingForStorage`
and the affected row's next retry time. The delay grows from one to 32 seconds. Other
files can finish while that folder remains offline. A receiver can look past a missing
proof when the corresponding source row records a wait for the same operation, run,
action and paths. Each later file still needs its own proof and local verification.
The retry time, remaining attempts and completed rows survive a service restart.
An outage alone leaves `FileWait` empty. An earlier lock keeps its original deadline.
If the receiver has a pending rename intent, it must reconcile that intent first.

The Orchestrator reconciles endpoint evidence independently of status and event reads. The
writer for each run records a pending completion once the required action outcomes are known
or a failure or cancellation is terminal. It writes current action state and both final reports
for that revision, then publishes the revision and terminal status together in job metadata.
Recovery retries the pending revision if a report write fails. This runs with the UI closed.
One pass over the action journal builds the current state and timing observations for the completion
snapshot. The job store streams both formats through temporary files for that same revision.

The pending record carries two versioned SHA-256 values over structured data. The snapshot
revision covers the run, reviewed plan, terminal rows, transfer evidence, topology and totals.
The decision binds that snapshot to the completion revision, time, verdict, explanation,
superseded revision and any baseline generation. This work reads no synchronized file content.
The staged settlement identifies the snapshot. The published generation and job metadata
share the decision, completion revision and totals with the reports.

Recovery replays publication only after confirming that the writers have stopped. It
reconstructs the terminal rows, checks the binding and rechecks the required endpoint proof.
It preserves the original journal, including a damaged tail. A missing, altered or unverifiable
binding yields a separate diagnostic revision and retains the original intent. A retry of that
diagnostic publication must also match its evidence. Each replacement references the first
disputed decision and must replace the exact pending record that the writer read. Progress
repair preserves the journal after terminal publication. A transient read or write failure keeps
the job pending. Missing dispatch evidence continues to hold reservations when the original
writers cannot be identified. No recovery of a pending report starts a transfer or root probe.

Routine reconciliation of a verified copy records **Copied and verified.** Startup marks an
interrupted running job in its metadata. An endpoint that requeues a claimed copy batch at
startup records its operation and run IDs in `working/<operationId>.endpoint-recovered-claim.json`.
Copy activity can say **Recovered after interruption.** when it finds one of these records or
evidence of a recovered destination rename. Endpoint authorization still comes from the signed
work request.

The progress checkpoint is a read model. It records a journal byte position and the latest
accepted worker timing generation and sequence. A replaced or truncated cursor starts a bounded
replay from zero. The Orchestrator can rebuild progress from its journal and current worker
snapshots. Final verification, outcomes, and report revisions use durable evidence.
Status queries serve lifecycle metadata and independent endpoint waits while the checkpoint
is unavailable. A coalesced background rebuild under the run's writer lease replays the
journal in bounded pages. It takes terminal counts from the published outcome, retires
remaining work without crediting unsuccessful bytes and records the completion revision.
A conflicting revision, active rows, outstanding work or counters inconsistent with a terminal
summary invalidate a sample. Repair never rewrites reports, authorizes work or extends a lock.
If replacement of the optional sample is blocked, the next flush or a background repair
can publish it. Authoritative job records retain their two-minute contention budget.
Review shows `Run succeeded.` when its next status refresh observes a successful terminal run.
It reads the action journal after observing terminal status and keeps polling while another event
page is available. The final row events remain available in the journal and the final reports.

The orchestrator must not mark an action successful without durable endpoint proof. Destination
finalization success requires endpoint evidence that checksum verification and finalization
completed; source proof alone is not success.

### Operator pause and resume

The Orchestrator records ordered control intent under `.aegissync-control/intents.json`,
gates new dispatch, and sends signed control tickets independently of progress observation.
The control path is `control/<operationId>.endpoint-work.json` in each endpoint spool.
Each endpoint receives controls independently. A reachable endpoint can act on a newer request
while its peer is unavailable. The Orchestrator persists the acknowledgments for each revision
and records the overall acknowledgment once both sides have settled it.
On receipt, each endpoint stops starting files
and signals cancellation of its in-flight copy or verification immediately. This control path is
independent of progress polling. The UI shows the request as pending while an endpoint is
unreachable or an in-flight operation is unwinding. The Orchestrator records the run as paused
once the affected workers have acknowledged that their work is stopped.

An interrupted copy cannot publish source proof or become eligible for finalization. Completed
stages remain usable on Resume when their durable evidence still passes the normal checks.
An interrupted stage can restart from the beginning. An operator pause preserves the file's
failure retry budget and survives service restart. If the final file move was already in its
commit step when Pause arrived, let that step settle and record its outcome before acknowledging
the pause.

The UI shows **Pausing**, **Resuming**, or **Cancelling** while the corresponding request is
pending. Cancellation settles the endpoint operations before the Orchestrator writes final reports
and publishes the cancelled run state. If a finalization intent already exists, the endpoint
reconciles it before classifying the row. A verified commit stays successful inside the cancelled
run. A partially moved prior object is restored when safe, and the untouched stage can remain
cancelled. A later Pause or Resume receives the effective Cancel intent
and its revision. The latest control revision survives restart. Start both
roles and the Orchestrator from the same build because the signing format covers the new controls.

### Cancelling preparation and deep verification

The Orchestrator records each endpoint scan or hash operation in `preparation-controls.json`
under the wizard task root before publishing it. Cancelling the task records durable intent,
stops further publication, and sends a signed stop to each registered endpoint operation.
An endpoint checks the stop before starting queued work and during active scans and hashes.
The task remains **Cancelling** until local work has stopped and every registered operation has
settled. Pending intent and acknowledgments survive Orchestrator restart and are retried when
an endpoint reconnects.

### Review ownership and cleanup

Startup and competing starts inspect all task records and the endpoint cancellation ledger.
A busy, damaged or missing snapshot cannot prove that the endpoints are idle. A registration
without its task is cancelled and stays reserved until the endpoints acknowledge it.

A Review belongs to one desktop instance, identified by its local process ID, start time and
instance ID. Loss of a named-pipe request does not establish exit. If the desktop exits before
Run, the Orchestrator records the reason in `Tasks/review-history.jsonl` before reclaiming
the abandoned files. If ownership is unknown, the operator can explicitly discard old records
with `DELETE /wizard/tasks` after active work has stopped. Opening another window never does so.
Committed runs continue independently. The receipt remains authoritative after a restart.

New scratch plans, imported manifests and Review inventories have adjacent `.aegis-review`
ownership records. Reclamation checks the task, pending submissions and file identities.
An unknown file, replacement or referenced revision stays in place. Setup cleanup rechecks
the preview and refuses cleanup while an open Review still needs the workspace.

## 6. Failed submissions

If a submit claim cannot safely become a job, the Orchestrator publishes
`failed-submissions/<runId>/` with `failure.json` and a copy of the claimed artifact. It removes the
active claim after recording the failure in the jobs store. Startup recognizes a published failure and can safely
release a claim left behind during that transition. The queue owner also checks inactive processing
files every five seconds during normal operation. It excludes live workers, preserves uncertain
I/O outcomes, verifies durable job ownership and revision before releasing a claim, and requeues
a valid interrupted claim when its job directory is absent.

Failed submissions are inactive evidence. The jobs store retains
`_groups/.failed-submissions/<runId>.submission-failure.json` independently of queue cleanup.
A single run and a group child can both show the reason in Jobs even without a published job
folder. A missing child with neither a job nor an active submission is reported as failed.
A repeated submission with the original request identity returns its original receipt.

## 7. Automatic recovery after interruption

At approval, capture **Settings → Configuration → Automatic recovery** in the group receipt,
submission, job and signed endpoint work. The setting is a whole number of hours per interruption.
Use 24 hours for absent legacy values. Zero disables automatic recovery. Editing the configuration
only affects newly approved work. A non-default limit changes the signed request. Use matching
service versions to keep both endpoints bound to the approved setting.

Measure each interruption independently, excluding deliberate operator pauses. Durable progress
such as a new successful item ends an interruption. A later interruption uses its own checkpoint.
Each successful mutation carries its original `performedAt` through item state and batch results.
Reading an existing proof, rediscovering a completed rename or writing a later report cannot reset
the clock. When the work time is missing, predates the interruption or is ahead of the
Orchestrator clock, the evidence can still settle the action without renewing the deadline.
Three separate 18-hour interruptions with progress between them are each within the default limit.
Closing the desktop after approval does not interrupt the job. A successful 122-hour run still
appears as successful when the user returns at hour 160.
Use the last reliable checkpoint after an abrupt shutdown. Restart, polling and unsuccessful
attempts cannot renew that deadline. Without reliable evidence, block automatic execution.
This window is independent of each file's lock deadline. Expired actions can be reported from
their journals without touching the affected files.

The Orchestrator records `interruptedAt` in the job record. Each endpoint independently owns a
version 1 `working/active-run.json` checkpoint for its spool. It binds the endpoint, launch,
operations and signatures, and records activity and pauses. The endpoint checkpoints long
operations every minute. A valid older signed request time supplies a conservative lower
bound when no local checkpoint exists. Reject unknown checkpoint versions and keep the
original claims for inspection. Use matching service builds. Older services cannot enforce
the new deadline or distinguish incomplete preservation. Drain pending work before rollback.

Before returning a signed working request to the queue, persist its operation, endpoint,
run, request signature and signed request time in the recovered claim. If the active
checkpoint is missing, use that conservative timestamp for the interruption. A parked
request retains that deadline. Zero hours prevents recovery of an interrupted request.
Recheck the retained interruption before each new attempt and after acquiring or
reacquiring a volume slot. Time in the queue, a failed attempt and replay of earlier
evidence do not resume work. If the window closed, settle from records without opening
the payload. The limit does not interrupt an attempt already doing authorized work.
Apply the same check to a locked entry retried during enumeration and to cancellation
while waiting for a slot. Acknowledge cancellation after expiry using the journal alone.
Leave displaced files and pending rename records intact for inspection.
On expiry a matching, already published source proof can settle the source from records
alone. Preserve the proof time. Never recreate the payload or count replay as progress.
Dispute a successful Mirror destination action if its source check failed.

An abandoned processing claim with no durable job retains its original submission time.
Before requeueing, the Orchestrator atomically marks the envelope with `recoveredClaim`.
Use the submission time as a conservative interruption checkpoint for that claim, including
across further restarts and job creation. An ordinary pending submission has no such marker.
For a job first recovered in `Created`, persist the original checkpoint before entering
`Running`. A deferred attempt cannot turn an interrupted run into a new one.

Signed control tickets carry the completed pause intervals. An endpoint credits only the overlap
with its acknowledged pause. Time between Resume and another Pause counts as elapsed even if
the endpoint missed both controls. For an older ticket without intervals, require consecutive
revisions before crediting a pause. A transient journal or request move failure leaves
the operation protected while other requests can proceed. After a published result, retry
only the outstanding request move or journal update.

An observation failure cannot establish that an approved writer stopped. Preserve its
reservation across disconnection, restart and partial delivery. Recovery may reconcile
previously published evidence after expiry. Only verified cessation of all possible writers
allows the Orchestrator to release a run. A new approved launch has independent deadlines.
The same terminal evidence rules apply to execution-time root probes. Conflicting results
or a result in the wrong terminal folder block further dispatch. A reviewed Mirror root
outside the allowlist or overlapping the endpoint spool receives a terminal policy rejection.
Before resuming dispatch, the Orchestrator checks all routed terminal results for conflicts,
including results of actions previously marked complete. It retains the oldest active launch
as dispatch owner even when fresh progress has cleared another run's interruption marker.
An expired scan lock ends preparation with a failed result. Retry an uncertain publication
or request move separately so the scan cannot hold the next launch indefinitely.

The Orchestrator signs both copy requests before delivering either. A local file under
`endpoint-dispatch` ending in `.prepared` preserves the signed request for retries. Before
the first possible publication, the Orchestrator atomically moves that file to the original
request name. Treat that name as a possible delivery, including on older installations.
If the source fails before destination delivery begins, an accessible empty destination
spool and an unattempted request allow the run to settle without sending new work.

After expiry the Orchestrator may finish a two-way run using an existing validated settlement.
It must never start new endpoint observations to construct that evidence. Without the required
evidence, record the failure and leave the prior baseline unchanged.

For each dispatched operation, accept just one terminal result matching both operation and
endpoint. Success and cancellation belong in the completed folder. Failure and rejection
belong in the failed folder. Contradictory or misfiled results leave the claim protected
for diagnosis. A signed cancellation requires acknowledgement. Evidence that an operation
has stopped says nothing by itself about whether a particular transfer was verified.

An incoming or working request still blocks release, even if a terminal result is already
visible. A crash, inaccessible share or stalled worker cannot prove cessation. While waiting,
show `Verifying...` for a disputed outcome. After the configured delay without an observed update (default two minutes),
show the endpoint and elapsed wait. This timer begins with observation by the current
Orchestrator process. It authorizes no retry or timeout.

Distinguish conflicting terminal envelopes from incomplete or contradictory rows within a
single matching envelope. The former leave cessation uncertain. For the latter, once no
endpoint has any remaining work, immediately record `Unverified` and preserve the reason in
both reports. Show `Finished (unverified)` after reconnect and restart. No further recovery
interval applies. Missing historical proof cannot become success or authorize a baseline.

Check even a pending successful completion before publication. If the finalized action
lacks transfer proof, retain the original intent in `disputedCompletion` and write a fresh
unverified revision referencing it through `supersedesRevision` while publication is pending.
Once published, metadata retains the original disputed intent alongside the new revision ID.
Compare even a self-consistent Fast journal against the signed dispatch and both endpoint
outcomes before publishing pending success. Publish no new generation on disagreement.
A receiver success requires its own confirmed sender outcome when the sender has stopped.
Keep monitoring a silent request until it leaves the incoming and working queues, even
when its result is already visible. Monitor only operations in the approved dispatch.
An unreachable spool preserves an existing wait. Only a request or observed progress starts
a new wait. Missing or incomplete endpoint assignments cannot establish cessation.

A submission rejected before dispatch records `rejectedBeforeDispatch` at job creation.
Only that explicit marker on a Created job with no dispatch proof permits publication of
a pending failure without assignments. If its evidence is disputed, the diagnostic revision
must identify that retained failure. A missing marker, a broken link or a pending baseline
publication keeps the normal assignment checks in force.

If publication of a two-way generation preceded a disputed completion, preserve the
generation and its predecessors. Verify physical root continuity and the settling run
before using the current generation. Require a fresh comparison and explicit choices on
differences when that run is unverified. Recheck the settling run when opening a saved
comparison. Do not recover an old deletion choice from the disputed generation.
This includes empty folders and missing configured roots. An approved child creation
or copy may create its required parents without resolving unrelated folders.

For a checksum mismatch, the endpoint records the cause before attempting preservation.
Only the settled item state (`failedPayloadSettled`) or matching terminal result supplies
the final disposition to reports. On restart, an older or interrupted item without this
flag requires endpoint-local reconciliation. Never repeat the move. Recheck the current path
policy before probing the stage. If access has been revoked, the action has expired or the
location cannot be established, record the uncertainty and omit any unconfirmed path.

## 8. Cross-references

- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-SafetyRequirements.md`
- `.agents/standards/service-and-job-design.md`
