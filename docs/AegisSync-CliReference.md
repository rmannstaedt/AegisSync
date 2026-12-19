# AegisSync CLI and Service Reference

This document describes the current command-line surface after the topology cleanup.

Supported runtime topology:

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

The CLI remains a development, diagnostics, automation, and service-submission tool. Production-style
execution is service-owned: the UI talks to the orchestrator, and the orchestrator coordinates signed
endpoint-work preparation with the endpoint services. Approved sync execution is dispatched as
signed source and destination endpoint buckets up front; endpoints execute and recover those buckets
autonomously while the orchestrator observes and reconciles durable state.

## Build and test commands

The CLI and service hosts target .NET 11. Use the .NET 11 SDK to build and test them.

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
```

Opt-in WPF smoke tests:

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = "1"
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```

## CLI command overview

Local `execute` writes diagnostic runs under `%LOCALAPPDATA%\AegisSync\DiagnosticJobs`.
Use `--jobs-root <folder>` to select another diagnostic workspace. The service uses its
own Orchestrator job root and recovers only jobs whose durable metadata identifies it as owner.
The `status` and `report` commands search both default roots. Supply `--jobs-root <folder>`
to inspect a configured or overlapping workspace explicitly.

For a multi-pair run, use the full child run ID from `_groups/<groupId>/group.json` or
`pair-001/job.json` with `--job`. Keep `--jobs-root` set to the Orchestrator's jobs root.
The store locates the pair and its reports under the shared run folder.

Prepare, resolve, and submit two-way plans in the saved job's Orchestrator Review workflow. The local
`plan`, `execute`, and `submit` commands use one-way and verification modes. Use `status` and `report`
to inspect a two-way service run under its configured Jobs root. Two-way reports record each
action's direction and the verified baseline generation when settlement succeeds.

```text
aegissync scan
aegissync inspect-file
aegissync compare
aegissync plan
aegissync profile new
aegissync profile show
aegissync profile validate
aegissync preflight
aegissync verify
aegissync execute
aegissync report
aegissync submit
aegissync status
aegissync maintenance check
aegissync maintenance preview
aegissync pairing generate-key
```

## `scan`

Scan a folder and write a metadata manifest.

```powershell
aegissync scan <folder> --out <manifest.jsonl> [--hash]
```

| Option | Required | Description |
| --- | --- | --- |
| `<folder>` | yes | Directory to scan. |
| `--out` | yes | Output manifest file path. |
| `--hash` | no | Compute SHA-256 for each file. |

A complete scan reports the file, byte and error counts and returns `0`, including for an
empty folder. If any entries could not be read, `scan` writes the diagnostic manifest,
reports **Scan incomplete** and the counts on standard error, and returns `2`. Inspect the
error records and rescan before comparing or planning. Both commands refuse a manifest
that contains errors. Cancelling an unfinished scan follows the normal cancellation path.

## `inspect-file`

Inspect one file and print metadata plus hash.

```powershell
aegissync inspect-file <path>
```

## `compare`

Compare two manifests and print a structured diff.

```powershell
aegissync compare --left <left.jsonl> --right <right.jsonl> --mode <fast|checksum> [--out <diff.json>]
```

| Option | Required | Description |
| --- | --- | --- |
| `--left` | yes | Left manifest file. |
| `--right` | yes | Right manifest file. |
| `--mode` | yes | `fast` uses size and modified time at each relative path, ignoring any manifest hashes. `checksum` requires comparable hashes for same-size files and accepts matching content regardless of timestamps. |
| `--out` | no | Optional JSON diff output path. |

Both manifests must end with a completion footer whose counts match the records. An incomplete
manifest or recorded scan error produces exit code `2` and no new diff.

## `plan`

Generate a sync plan from two manifests.

When AegisSync reads a plan, it rejects duplicate JSON property names, including those inside individual actions.

```powershell
aegissync plan --left <left.jsonl> --right <right.jsonl> --mode <oneway-lr|oneway-rl> --compare <fast|checksum> --out <plan.json>
```

| Option | Required | Description |
| --- | --- | --- |
| `--left` | yes | Left manifest file. |
| `--right` | yes | Right manifest file. |
| `--mode` | yes | `oneway-lr` or `oneway-rl`. |
| `--compare` | yes | `fast` or `checksum`. |
| `--out` | yes | Output plan file. |

`plan` requires complete, error-free manifests and returns exit code `2` if either scan is
incomplete or reports errors. Re-scan the affected root before preparing an executable plan.
Relative file names retain their spelling, including leading spaces.
Fast requires matching size and modification time at the same path to omit a file.
Checksum comparison omits files with matching sizes and comparable hashes.
Use `verify` to check both trees. Manifest-only drafts have no saved folder-pair binding.
Prepare a saved one-way job through Review to approve destination-only removals.

`--mode oneway-lr` plans copies from left to right and skips right-only files.
`--mode oneway-rl` plans copies from right to left and skips left-only files. Local `execute`
uses the plan direction. For a saved desktop job, one-way sync proposes removals on the receiving
side. In Review, skip those items, copy them back or approve their removal.

## `profile`

Create, show, and validate profile JSON files.

```powershell
aegissync profile new --out <profile.json> --id <id> --name <name> [--left <path>] [--right <path>]
aegissync profile show --profile <profile.json>
aegissync profile validate --profile <profile.json>
```

`profile new` creates one active folder pair when both `--left` and `--right` are supplied.
`profile show` treats every listed pair as active, including legacy entries with `isEnabled` set to false.

## `preflight`

Run preflight checks for a profile and optional plan.

```powershell
aegissync preflight --profile <profile.json> [--plan <plan.json>]
```

Preflight validates folder-pair shape and, when a plan is supplied, destination-space proof for copy
actions. It does not execute the plan.

## `verify`

Run an explicit verification audit without modifying either side.

```powershell
aegissync verify --profile <profile.json> --mode deep-all [--out <folder>]
```

`deep-all` compares every relative path covered by the profile, hashes only files that exist on both
sides with matching file sizes, and writes Markdown and JSON verification reports. One-sided files
and size-mismatched counterparts are reported without content hashing because their verification
outcome is already known.

## `execute`

Execute an approved plan in the local diagnostic engine and produce a job folder.

```powershell
aegissync execute --plan <plan.json> [--mode local] [--jobs-root <folder>]
```

The local engine is useful for development and isolated workflows. Service-owned execution should use
the orchestrator plus endpoint services.

For a read-only checksum audit, use [`aegissync verify`](#verify). Verification of copied files is
part of executing a copy action.

The local engine executes the plan it reads when the command starts. Unsupported sync directions,
copies in a verify-only plan, and overwrites without the planned destination size and timestamp
fail admission. Physical source and destination overlap also fails admission. On Windows, the
executor rejects redirected write paths and checks both file objects at overwrite commit. It uses
a same-volume retained path for the displaced file until completion is recorded. Inspect any
`.aegissync-replaced` file left by an interrupted overwrite before cleaning it up.

Ctrl+C ends the file operation and publishes a `Cancelled` diagnostic outcome with both final
reports. Wait for exit code `130`. Staged bytes are scoped to the run. After an abrupt process
exit, the next valid `execute` using the same diagnostic root settles abandoned records whose writers
have exited. It republishes a pending revision only when the plan, terminal rows and recorded
decision still match. Damaged evidence stays on disk and the diagnostic run receives a new
`Unverified` revision. With no pending completion it records cancellation.
Review a fresh plan before rerunning interrupted work.

## `report`

Print or regenerate a report for a job.

```powershell
aegissync report --job <runId> [--format <md|json>] [--jobs-root <folder>]
```

For a published completion the command checks run identity, revision and terminal status before
printing the requested file. Missing or inconsistent evidence returns exit code 1. Without a
published revision it generates an interim report from recorded events and warns on stderr.
Local diagnostic reports identify `CLI` and `LocalDiagnostic` in the topology fields.

## `submit`

Submit a plan file to the orchestrator submit queue. Use the saved job's desktop Review to
submit Mirror and two-way plans. The CLI rejects these plans with exit code 2.

```powershell
aegissync submit --plan <plan.json> [--submit-folder <folder>]
aegissync submit --plan <plan.json> --orchestrator-url aegissync://localhost:9444 [--request-id <guid>]
```

| Option | Required | Description |
| --- | --- | --- |
| `--plan` | yes | Plan JSON file to submit to the running orchestrator service. |
| `--submit-folder` | no | Orchestrator submit folder. Defaults to the configured ProgramData submit queue. |
| `--orchestrator-url` | no | Selects the authorized local Orchestrator pipe. |
| `--request-id` | no | Sets the request GUID for a pipe submission. Reuse it with the same reviewed plan to recover a lost response. |

A pipe submission with a missing, unreadable or mismatched receipt returns `1`. Standard error
includes the exact `--request-id` to retry with the same plan, even when the CLI generated it.
A confirmed rejection also returns `1` and explains why the plan needs attention. A timeout
after sending the request leaves its outcome unknown. Retrying under a new ID can start a
second job. If another desktop owns the Review, a confirmed refusal leaves that Review
with its owner. Submit from the owning desktop or close its Review before preparing again.

The submit queue is file-based. The orchestrator claims pending submit artifacts, creates durable
jobs, runs safety gates, dispatches signed endpoint buckets, observes and reconciles endpoint
evidence, and writes failed-submission artifacts when a claim cannot safely become a job.
Failed claims are archived under `failed-submissions/<runId>/` in the submit folder. The
Orchestrator retains the reason under `_groups/.failed-submissions/` in the jobs root so
clearing the submit queue alone does not erase the Jobs record. A job that has already started reports any
failed actions in its own report. Publishing that report releases the queue claim even for a failed job.

The reviewed plan defines which actions are included. The services determine processing order
and can run independent work concurrently across storage volumes.

`submit` saves an approved snapshot and writes a version 2 queue record containing the plan revision.
Edits to the input file after submission leave the queued snapshot intact. Use a matching CLI and
Orchestrator build. Publication shares the queue's maintenance lock with Clear setup.

Pipe submission generates a request ID when none is supplied. If the result is uncertain, the
command prints the request ID for retry. The Orchestrator returns the original run ID when the
request ID and reviewed content match. A request ID reused with different content returns a
conflict.

## `status`

Print an orchestrator job status snapshot.

```powershell
aegissync status [--jobs-root <folder>] [--job <runId>] [--format <text|json>]
```

`Status` is the recorded job lifecycle state. `Complete` indicates whether all action rows reached
terminal states. A cancelled diagnostic run can have unfinished rows.

## `maintenance check`

Inspect the running Orchestrator on this workstation. Use an account authorized for the
Windows control pipe. The default selector is `aegissync://localhost:51428`.

```powershell
aegissync maintenance check [--orchestrator-url <selector>] [--wait-seconds <0..3600>] [--format <text|json>]
aegissync maintenance check --orchestrator-url aegissync://localhost:9444 --format json
```

Text is the default. JSON includes `state`, `observedAtUtc`, `recoveryStatus`,
`endpointReachability`, `scheduler` and `activity`. Submission candidates include staged files.
Observation candidates include deferred runs. Each loop samples active slots, capacity, candidates,
last successful poll time and consecutive scan failures. Activity lists counts and up to ten
example IDs each for nonterminal jobs, wizard tasks and accepted queue entries including claims.
The categories can overlap. `awaitingReceipt` counts staged files without a committed group receipt.
An unreadable work inventory yields a null activity value.

| Exit | Result |
| --- | --- |
| 0 | **Idle**. Recovery completed, both spools were observed reachable, polls are current and no pending work was observed. |
| 2 | **Busy** for work in progress or still visible to a scheduler. **Attention** for incomplete recovery, unavailable or stale observations, unreadable work or remaining uncommitted submissions. |
| 1 | Invalid input, unreachable service, incompatible response, cancellation or request timeout. |

With no wait the command requests one snapshot with a ten-second timeout. A positive wait sets
the total deadline. It polls every two seconds while busy and prints the final observation.
The check neither reserves a window nor proves endpoint workers are alive. See the
[operator guide](AegisSync-Operations.md) for interpreting a snapshot and collecting evidence.

## `maintenance preview`

Request a read-only setup preview over the same local pipe. Omit `--target` to preview all areas.
Repeat it to select multiple areas. Valid names are `SubmitQueue`, `JobsRoot`, `EndpointJobsRoot`,
`Profiles`, `WizardScratch` and `DeepVerificationReports`.

```powershell
aegissync maintenance preview [--orchestrator-url <selector>] [--target <area>] [--format <text|json>]
aegissync maintenance preview --target WizardScratch --target Profiles --format json
```

Exit 0 returns the selected paths, scope and entries. JSON also includes the preview revision.
Exit 2 means the service blocked the preview. Exit 1 indicates an invalid request or unavailable
response. Output can include private file paths. Confirm any intended deletion in the desktop
app using a fresh preview. Clearing Jobs also removes two-way baseline history.

## `pairing generate-key`

Generate a base64 pairing key for orchestrator/endpoint service configuration.

```powershell
aegissync pairing generate-key [--bytes <count>]
```

The default key length is suitable for HMAC-SHA256 endpoint-work signatures.

## Service host

The service host has two roles: `orchestrator` and `endpoint`.

### Orchestrator role

```powershell
AegisSync.Service --role orchestrator --console `
  --submit-folder "C:\Tmp\AegisDemo\Submit" `
  --endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs" `
  --endpoint-job-root aegis="D:\AegisDemo\AegisEndpointJobs" `
  --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs" `
  --profiles-folder "C:\Tmp\AegisDemo\Profiles" `
  --scratch-folder "C:\Tmp\AegisDemo\Scratch" `
  --http-port 9444 `
  --orchestrator-id local-orchestrator `
  --pairing-key "local-dev-pairing-key"
```

| Option | Required | Description |
| --- | --- | --- |
| `--role orchestrator` | yes | Starts the orchestrator role. |
| `--config` | no | Optional JSON service configuration file. |
| `--submit-folder` | no | File-based submit queue. |
| `--endpoint-job-root` | yes | Repeatable endpoint id mapping, for example `firebird=<path>` and `aegis=<path>`. |
| `--jobs-root` | no | Durable orchestrator job root. |
| `--profiles-folder` | no | Profile storage root used by the HTTP/UI surface. |
| `--scratch-folder` | no | Wizard preparation and scratch artifact root. |
| `--http-port` | no | Local Windows control pipe selector. The number remains in the WPF launch argument. |
| `--operator-group` | no | Windows group name or SID entitled to use the shared control channel. |
| `--orchestrator-id` | no | Identity used when signing endpoint-work requests. |
| `--pairing-key` | yes | Shared key for endpoint-work signatures. Prefix with `base64:` for base64 input. |
| `--key-id` | no | Pairing key identifier. |
| `--destination-staging-root` | no | Fallback staging root for receiving endpoints without a `destinationStagingRoots` entry. Each service configures that directory in its own namespace. It must share the destination volume. |
| `--console` | no | Keep the service host attached to the console. |

The orchestrator fails startup when the endpoint root map does not include both `firebird` and
`aegis`.

### Endpoint role

```powershell
AegisSync.Service --role endpoint --console `
  --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" `
  --endpoint-id firebird `
  --orchestrator-id local-orchestrator `
  --pairing-key "local-dev-pairing-key"
```

| Option | Required | Description |
| --- | --- | --- |
| `--role endpoint` | yes | Starts an endpoint role. |
| `--config` | no | Optional JSON service configuration file. |
| `--jobs` | yes | Local endpoint-work root for this endpoint process. |
| `--endpoint-id` | no | Local endpoint id. Use `firebird` or `aegis` in the current topology. |
| `--orchestrator-id` | no | Trusted orchestrator identity. Must match the orchestrator signer. |
| `--pairing-key` | yes | Shared key for endpoint-work signatures. Prefix with `base64:` for base64 input. |
| `--key-id` | no | Pairing key identifier. |
| `--allowlist` | no | Repeatable restricted-path root. When configured, endpoint-local source, staged payload, and destination paths must stay inside these roots. Include any destination-volume staging root that endpoint work is allowed to use. |
| `--destination-staging-root` | no | Fallback staging root for receiving endpoints without a `destinationStagingRoots` entry. Each service configures that directory in its own namespace. It must share the destination volume. |
| `--console` | no | Keep the service host attached to the console. |

## WPF startup

```powershell
AegisSync.Presentation.Wpf --orchestrator-url "aegissync://localhost:9444"
```

WPF sends HTTP requests through a Windows named pipe. It uses the number in
`--orchestrator-url` to select the same pipe as the service. In a single-account stack the
account running the Orchestrator has access. On a shared workstation use the group that is
entitled to open the GUI and configure the distinct FIREBIRD and AEGIS writer accounts in
`endpointWriterPrincipals` in the Orchestrator service JSON.

For shared operation, provision local NTFS job, profile, scratch, and submit roots with writer
access for the Orchestrator account. Each endpoint spool needs its own writer and Orchestrator
access for signed submissions and control. Restrict proof and result writes to that endpoint.
Grant each receiving endpoint read access to the other endpoint's source evidence in the
directions you use. The Orchestrator reads both endpoints' work and outcomes. Use the actual
ACLs and Windows identities of the deployment. Set `destinationStagingRoots` by receiver in
the service JSON when the destinations use different staging directories. With no override
AegisSync uses `<destination volume>\.AegisSyncStaging`.
[Separate-machine configuration example](PROJECT-GUIDE.md#separate-machine-paths-and-staging)

Shared operators can use `aegissync submit --plan <path> --orchestrator-url aegissync://localhost:9444`.
The Orchestrator account must be able to read the plan file. The file-based submit command
continues to work where the caller has access to the configured submit folder.

## Orchestrator HTTP surface

The HTTP surface is intended for WPF/control use and tests. Important routes include:

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `/health` | Orchestrator status, recovery, cached scheduler counts, spool observations, configuration, execution mode and version. |
| GET | `/maintenance/check` | On-demand work inventory and scheduler observations. |
| GET/POST/DELETE | profile routes | List, load, save, and delete named jobs with profile revisions. |
| POST | preparation task routes | Preflight, scan, compare, and plan preparation tasks. |
| POST | run routes | Submit approved reviewed work to the orchestrator. |
| GET | job/report routes | Job status, reports, and report history. |
| GET | `/jobs/{runId}/report/markdown` | Stream the published run report for its terminal revision. |
| GET | `/wizard/tasks/{taskId}/report/markdown` | Stream the report for a completed deep-verification task. |
| GET | `/jobs/{runId}/events?since=<event-index>` | Legacy diagnostic read that loads the plan and scans the journal from the start. Use `event-page` for repeated observation. |
| GET | `/jobs/{runId}/event-page?position=<cursor>&limit=128` | Bounded action deltas. Use `nextPosition` for the next page, or start at zero when `resetRequired` is true. |
| GET | `/job-groups/{groupId}?includeExecutionProgress=true` | Compact whole-group progress, including queued folder pairs. |
| GET | `/setup/data/preview` | Preview owned setup data, optionally filtered by repeated `target` parameters. |
| DELETE | `/setup/data` | Confirm a current preview for the exact selection with `X-AegisSync-Clear-Revision`. |

Job and group status can include `executionProgress.fileWait` or `isWritingFinalReports`
while `executionProgress.isTelemetryUnavailable` is true. In that case the numeric transfer
fields are placeholders. Ignore them and show the notice. With no notice or measurement,
`executionProgress` can be null. Terminal action counts come from the published completion summary.

Use the `revision` from `GET /profiles/{name}` as `expectedRevision` when saving an existing
definition. An omitted `expectedRevision` creates a new definition when the name is available.
The save response includes the resulting revision and definition ID. Recreating a named job gives
it a new definition ID and a fresh run history. Pass `expectedRevision` on
`DELETE /profiles/{name}?expectedRevision=<revision>`. A stale revision yields HTTP 409.

Runtime configuration updates carry the `revision` returned by the configuration read. If another
operator saves first, reload and reapply your changes using the latest revision.

`/health` reports `role = "orchestrator"`, `executionMode = "EndpointWork"`,
`orchestratorId`, and `endpointJobRoots`.

## Endpoint-work root layout

Each endpoint process owns one local endpoint-work root:

```text
<endpoint-root>\
  incoming\
    <operationId>.endpoint-work.json
  working\
    <operationId>.endpoint-work.json
    <operationId>.endpoint-progress.json
    <operationId>.endpoint-activity.jsonl
    <operationId>.<actionId>.endpoint-item-state.json
    <operationId>.<actionId>.endpoint-source-proof.json
  completed\
    <operationId>\
      result.json
  failed\
    <operationId>\
      failure.json
      payload.aegissync-failed
```

The orchestrator writes signed source and destination requests after plan approval. Destination
requests may wait for matching source proof/payload before verification and finalization. The
endpoint claims requests, writes progress/activity/item state/source proof artifacts, and publishes
one terminal result. The orchestrator reconciles job/action state from endpoint item state, source
proof, and terminal endpoint-work result artifacts.

## Local service smoke path

```powershell
AegisSync.Service --role endpoint --console --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-id firebird --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
AegisSync.Service --role endpoint --console --jobs "D:\AegisDemo\AegisEndpointJobs" --endpoint-id aegis --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
AegisSync.Service --role orchestrator --console --submit-folder "C:\Tmp\AegisDemo\Submit" --endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-job-root aegis="D:\AegisDemo\AegisEndpointJobs" --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs" --profiles-folder "C:\Tmp\AegisDemo\Profiles" --http-port 9444 --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
AegisSync.Presentation.Wpf --orchestrator-url "http://127.0.0.1:9444"
```

## Artifact safety notes

- Invalid safety-affecting values fail closed.
- The endpoint service rejects unsigned, mismatched, malformed, or untrusted endpoint-work requests.
- Optional restricted-path policy is evaluated before endpoint-local I/O.
- Copy completion is not success; destination-local checksum verification is required before
  finalization.
- Process restart is not a row processing failure attempt. Valid signed claimed work is recovered;
  real row processing failures retry twice, for three total attempts, before a row is failed.
- Endpoint progress may include `fileWait`. Sharing and byte-range locks defer dependent work
  for the configured minimum per file (default ten minutes) while independent work continues. An expired action records
  `FileLocked` without any further access to that file. Incomplete scans block the pair.
- A busy job record can return HTTP 503 after retries. Its reservations remain protected.
- Failed endpoint work writes structured failure artifacts and may preserve failed payload evidence.
