# AegisSync Design

## Vision

AegisSync provides calm, explicit, verified synchronization between FIREBIRD and AEGIS. It is built
for operators who need to know what will change, approve it, and later prove what happened.

## Product principles

- Show the plan before changing files.
- Make safety gates visible.
- Prefer inspectable artifacts.
- Verify content, not just copy completion.
- Keep UI control separate from backend execution.
- Keep endpoint-local work local to endpoints.
- Fail closed when safety-affecting data is invalid.

## Runtime model

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

The orchestrator is not a special endpoint. FIREBIRD and AEGIS both have endpoint services for
local filesystem work. FIREBIRD owns the left and AEGIS owns the right. A saved one-way direction
supplies the default for its pair. Review can vary the direction of individual actions. The
Orchestrator owns policy, dispatch, observation, reconciliation, and reports.

## User workflow

1. Create or edit a profile.
2. Configure folder pairs.
3. Run preflight.
4. Scan and compare.
5. Review a combined run-level plan.
6. Approve or reject actions.
7. Press `Run`.
8. Observe progress.
9. Inspect the report.

## Execution design

The orchestrator turns approved actions into endpoint-work operations. It signs endpoint-work
requests and writes them into the target endpoint-work root for the addressed endpoint id.

Approved work is submitted in endpoint-owned batches, typically scoped to a folder pair. For copies,
the orchestrator writes the signed source and destination buckets up front. After dispatch, endpoints can continue without the
orchestrator staying live. Endpoints decide the local order and resource scheduling inside an
approved batch; the orchestrator does not drip-feed copy actions one file at a time.

The Orchestrator schedules submission and deferred observation independently. Waiting work gets
a turn before a previous candidate can continually reclaim its slot. Operators can inspect
both loops and preview setup maintenance through the local control pipe.

Endpoint services:

- validate trust before local I/O;
- optionally enforce restricted path roots;
- calculate local hashes when required;
- write per-item state and source proof sidecars;
- wait for source proof/payload when destination work is authorized before the source side has
  finished staging;
- verify staged payloads;
- recheck destination preconditions;
- finalize only after verification succeeds;
- write terminal results.

Copied payloads always require content proof. If checksum preparation already produced an approved
source checksum for the file being copied, execution reuses that checksum as the source proof and
copies without rehashing the source. Otherwise the source endpoint hashes while staging. The
destination endpoint always hashes the staged payload locally before finalization.

The orchestrator reconciles those terminal results into job/action state and reports.
When online during or after execution, it may also reconcile durable item state and source
proof/result evidence to show truthful live progress. It must not invent success without endpoint
proof.

## Preparation design

Preparation work is endpoint-local where possible:

- file stats;
- ordered enumeration;
- hashing;
- manifest creation;
- endpoint manifest import into orchestrator preparation tasks.

The orchestrator aggregates progress and produces the reviewable plan. The UI displays progress and
results but does not perform preparation I/O.

The desktop chooses Fast for Run and Checksum for Run with deep verify. The choice applies to
all pairs in the job through Review and Refresh. The reviewed plan binds the chosen comparison.
Fast compares relative path, file size and modified timestamp only. Both mirror directions
and two-way Review use the same metadata rule, even when a baseline holds transfer hashes.
Direction changes reuse the stored inventories without asking either endpoint to read files.

One-way and two-way Checksum use endpoint-local content hashes where the hash can change the generated plan.
Same-size counterpart files are hashed, including files where only
modified timestamp differs. Missing counterparts and size-different counterparts are known
mismatches, so preparation skips their content hashes and leaves proof hashing to execution if the
operator approves a copy action.

Preparation uses a pair-level pipeline. Each endpoint schedules local preparation work by volume:
same endpoint-local volume work is serialized, independent endpoint-local volumes may run
concurrently, and the orchestrator can compare or request targeted hashes for one folder pair as
soon as that pair's metadata is available.

Preparation failures are scoped to the affected folder pair when possible. Failed pairs are skipped
from the generated review plans and from submitted job actions, while successful pairs can continue
to Plan review after the UI surfaces the warning before `Run`.

Preparation tracks the metadata inventory and content hashing separately. The Orchestrator
estimates file and byte work from the imported metadata for the chosen hash selection. An
ordinary endpoint hash pass still inventories the tree so the Orchestrator can check for drift
where required. The endpoint reports bytes read and completed digests during the pass. On
completion, the Orchestrator counts successful SHA-256 entries in validated manifests.

For saved one-way jobs, both endpoints enumerate directory paths as well as file
metadata. The Orchestrator requires an error-free pair and checks collisions across files and
directories. The selected compare mode classifies counterpart files. Both modes check destination
metadata for removal. Review can change removal to a copy back.
[Mirror recovery](AegisSync-ResumeRecoveryDesign.md#mirror-removal-recovery)

For two-way preparation both endpoints prove root presence and storage identity and enumerate the
complete file and directory tree. When a file is missing or sizes differ, each survivor is
compared with its recorded size and modification time, including on the first Deep run after Fast.
Deep Review omits files whose current sizes and content hashes match, regardless of modification times.
Fast keeps timestamp differences visible.
The Orchestrator compares with the verified generation for the saved pair, recalculates effects
after each Review choice, and rejects unresolved or stale plans. It records when selection began,
before any later checksum pass. Each file retains its own size, modification time and available hash.

At completion the endpoints confirm the configured roots and storage identities without enumerating
their contents. The Orchestrator builds the next baseline from the reviewed inventories and the
verified effects of approved actions. A late edit to an unrelated file remains visible to the next
comparison under its chosen comparison mode. The same rule applies to plans with direction overrides.

The Orchestrator can also read the published results of a newer one-way run for the same pair
and physical roots. For each verified copy, the endpoints observe the volume and directory IDs
while holding the source and receiving paths open. The source proof and destination rename intent
carry the IDs through recovery into the finalized row in the run report. Review records the
copy's run ID, relative path, size, modification time, SHA-256, and whether both folder identities still match.
If the file is absent on one side, both folder IDs match, and the surviving copy matches the
recorded size and modification time, Review proposes removal of that copy. The normal two-way removal checks and explicit
approval still apply.

## Safety model

- The saved direction supplies the default. Review can choose either receiver or use baseline
  comparison for selected items, with authenticated evidence from both endpoints.
- Destructive actions are never implicit.
- Suspicious batches are blocked or escalated.
- Destination-space proof runs before copy actions.
- Source drift is detected where source proof is used.
- Destination finalization requires checksum match.
- Completed rows remain completed across restart.
- Process-down recovery does not count as a row processing failure attempt.
- Endpoint-local file locks defer only dependent work. Each wait survives restart and has
  a ten-minute minimum. See [recovery](AegisSync-ResumeRecoveryDesign.md) for expiry rules.
- Retryable copy and verification errors have three total attempts. A changed Mirror precondition
  rejects the row immediately. Journal recovery reconciles interrupted mutations.
- Endpoint failures preserve evidence.
- Reports distinguish planned, copied, verified, finalized, skipped, and failed work.

## UI design

The UI should feel like an operational tool:

- dense but readable;
- clear status and progress;
- explicit review controls;
- no hidden destructive behavior;
- report-first completion state;
- setup cleanup previews before clearing data.

## Artifact design

Use stable, inspectable artifacts:

- JSON profiles;
- JSON Lines manifests and event logs;
- JSON plans;
- JSON endpoint-work requests/progress/results/failures;
- JSON endpoint item states and source proof sidecars;
- Markdown/HTML reports.

Endpoint-work operation ids connect endpoint artifacts back to run id, action id, endpoint id, and
planned action.

## Future design slices

- bounded concurrent endpoint-coordinated execution;
- delete/quarantine/rename action phases;
- performance history beyond the current live progress model.
