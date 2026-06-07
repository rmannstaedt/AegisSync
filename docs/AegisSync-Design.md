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
local filesystem work. The orchestrator owns policy and coordination.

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

The orchestrator turns approved actions into endpoint-work operations. It signs each endpoint-work
request and writes it into the target endpoint-work root for the addressed endpoint id.

Endpoint services:

- validate trust before local I/O;
- optionally enforce restricted path roots;
- calculate local hashes;
- verify staged payloads;
- recheck destination preconditions;
- finalize only after verification succeeds;
- write terminal results.

The orchestrator reconciles those terminal results into job/action state and reports.

## Preparation design

Preparation work is endpoint-local where possible:

- file stats;
- ordered enumeration;
- hashing;
- manifest creation;
- endpoint manifest import into orchestrator preparation tasks.

The orchestrator aggregates progress and produces the reviewable plan. The UI displays progress and
results but does not perform preparation I/O.

Fast compare means metadata comparison: relative path, file size, and modified timestamp. It should
not require endpoint-local content hashing unless an explicit per-file checksum comparison override
requires it. Checksum compare and deep verification read file contents endpoint-locally to compute
hashes.

Preparation uses a pair-level pipeline. Each endpoint schedules local preparation work by volume:
same endpoint-local volume work is serialized, independent endpoint-local volumes may run
concurrently, and the orchestrator can compare or request targeted hashes for one folder pair as
soon as that pair's metadata is available.

Preparation failures are scoped to the affected folder pair when possible. Failed pairs are skipped
from the generated review plans and from submitted job actions, while successful pairs can continue
to Plan review after the user sees the warning on the Prepare screen.

Preparation progress terminology distinguishes metadata scanning from content hashing. UI text must
not label metadata enumeration as file content being read.

## Safety model

- One-way sync does not modify the authoritative side.
- Destructive actions are never implicit.
- Suspicious batches are blocked or escalated.
- Destination-space proof runs before copy actions.
- Source drift is detected where source proof is used.
- Destination finalization requires checksum match.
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
- Markdown/HTML reports.

Endpoint-work operation ids connect endpoint artifacts back to run id, action id, endpoint id, and
planned action.

## Future design slices

- bounded concurrent endpoint-coordinated execution;
- delete/quarantine/rename action phases;
- two-way sync with baseline and conflict handling;
- performance history beyond the current live progress model.
