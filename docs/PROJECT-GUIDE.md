# AegisSync Project Guide

This guide is the practical entry point for the current AegisSync solution.

Current application version: **0.91 beta**. Package and assembly metadata are maintained in
`Directory.Build.props`.

AegisSync permits personal, noncommercial evaluation of authorized beta builds. The complete terms
are available from **About AegisSync → View license** and accompany published builds. [Read the license](../LICENSE).

## Product purpose

AegisSync is a verified synchronization system for controlled Windows folder synchronization between
FIREBIRD and AEGIS. It is built for large file sets where plain copy tools and network-side
verification are not enough.

The core safety claim is:

> Copy completion alone is not proof of success.

AegisSync produces inspectable plans, durable jobs, endpoint-local verification, and reports.

## Runtime topology

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

- UI controls and observes.
- Orchestrator owns policy, safety gates, preparation coordination, durable jobs, upfront endpoint
  bucket dispatch, recovery/reconciliation, progress, reports, and setup cleanup.
- Endpoint firebird owns FIREBIRD-local enumeration, hashing, source proof, and endpoint artifacts.
- Endpoint aegis owns AEGIS-local enumeration, hashing, destination verification, finalization,
  failed payload evidence, and endpoint artifacts.

Endpoint communication is file-based. The orchestrator is configured with endpoint-work roots by id:

```powershell
--endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs"
--endpoint-job-root aegis="D:\AegisDemo\AegisEndpointJobs"
```

Each endpoint process has one local root:

```powershell
--role endpoint --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-id firebird
```

## Main workflow

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

1. Profiles define folder pairs and sync direction.
2. Preflight validates profile shape, root accessibility, endpoint-root configuration, and safety
   prerequisites.
3. Scan/compare builds manifests and diffs.
4. Plan generation produces first-class JSON plan artifacts.
5. The operator reviews and approves the plan.
6. The orchestrator dispatches all authorized source and destination endpoint-work buckets for the
   approved run.
7. Endpoints autonomously execute signed buckets, recover valid in-flight buckets after restart,
   verify local content, and publish item/proof/result artifacts.
8. The orchestrator observes endpoint progress, reconciles durable job state, writes event logs,
   and reports.

## Safety model

- Plans before actions.
- One-way sync does not modify the authoritative side.
- Deletion is not default behavior.
- Destructive operations require explicit planned actions and approval.
- Suspicious batches are blocked or escalated before execution.
- Fast compare means file size plus modified timestamp.
- Checksum compare and `Run with deep verify` use content hashes only where they can affect the
  generated plan: same-size counterparts are hashed, while missing or size-different counterparts
  are already known mismatches.
- Copied payloads still require source proof and destination-local staged-payload checksum
  verification before finalization.
- Destination buckets wait for source proof/payload and must not finalize from source proof alone.
- Destination finalization requires destination-local checksum verification.
- Destination preconditions are rechecked before finalization.
- Endpoint work must be signed by the trusted orchestrator and match the local endpoint id.
- Optional restricted-path policy fails closed before endpoint-local I/O.
- Endpoint/process restart recovery does not count as a row processing failure attempt.
- Real row processing failures retry twice, for three total attempts, before the row is marked
  failed.
- Failed endpoint work writes durable evidence.
- Two-way sync requires stored baseline state and is future work.

## Solution layout

```text
src/
  AegisSync.Domain/
  AegisSync.Application/
  AegisSync.Infrastructure/
  AegisSync.Cli/
  AegisSync.Service/
  AegisSync.Service.Endpoint/       # VS local endpoint-pair helper
  AegisSync.Service.Endpoint.Aegis/ # manual AEGIS-only endpoint helper
  AegisSync.Presentation/
  AegisSync.Presentation.Wpf/

tests/
  AegisSync.Domain.Tests/
  AegisSync.Application.Tests/
  AegisSync.Infrastructure.Tests/
  AegisSync.Cli.Tests/
  AegisSync.Service.Tests/
  AegisSync.Presentation.Tests/
  AegisSync.Presentation.Wpf.Tests/
```

## Layer ownership

- Domain has no inward dependencies.
- Application depends only on Domain.
- Infrastructure depends on Application and Domain.
- Presentation depends on Application and Domain.
- Executable hosts compose.

Domain contains the model. Application owns workflow and policy. Infrastructure implements concrete
filesystem, hashing, JSON, endpoint-work, report, and HTTP-client details. Presentation owns
ViewModels and UI state. Service/CLI/WPF hosts wire the system.

## Build and tests

Build and test the solution with the .NET 11 SDK.

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
```

Run CLI tests explicitly when CLI behavior changes:

```powershell
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
```

Run opt-in WPF smoke tests when WPF composition, service startup, or UI control flow changes:

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = "1"
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```

If service or WPF processes lock output files:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

## Local CLI workflow

```powershell
aegissync scan "C:\Source" --hash --out "C:\Tmp\left.manifest.jsonl"
aegissync scan "D:\Dest" --hash --out "C:\Tmp\right.manifest.jsonl"
aegissync plan --left "C:\Tmp\left.manifest.jsonl" --right "C:\Tmp\right.manifest.jsonl" --mode oneway-lr --compare checksum --out "C:\Tmp\plan.json"
aegissync execute --plan "C:\Tmp\plan.json"
aegissync report --job <runId>
```

The local `execute` command is a diagnostic/dev path. Service-owned execution should use the
orchestrator and endpoints.

## Local service workflow

Run three service processes:

```powershell
AegisSync.Service --role endpoint --console --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-id firebird --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
AegisSync.Service --role endpoint --console --jobs "D:\AegisDemo\AegisEndpointJobs" --endpoint-id aegis --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
AegisSync.Service --role orchestrator --console --submit-folder "C:\Tmp\AegisDemo\Submit" --endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-job-root aegis="D:\AegisDemo\AegisEndpointJobs" --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs" --profiles-folder "C:\Tmp\AegisDemo\Profiles" --http-port 9444 --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
```

Then use:

```powershell
aegissync submit --plan "C:\Tmp\plan.json" --submit-folder "C:\Tmp\AegisDemo\Submit"
aegissync status --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs"
AegisSync.Presentation.Wpf --orchestrator-url "http://127.0.0.1:9444"
```

## Endpoint-work artifacts

Each endpoint-work root contains:

```text
incoming\
working\
  <operationId>.endpoint-progress.json
  <operationId>.endpoint-activity.jsonl
  <operationId>.<actionId>.endpoint-item-state.json
  <operationId>.<actionId>.endpoint-source-proof.json
completed\<operationId>\result.json
failed\<operationId>\failure.json
failed\<operationId>\payload.aegissync-failed
```

The orchestrator publishes signed source and destination requests up front after plan approval. The
endpoint claims requests, writes progress/activity/item state/source proof artifacts, retries real
item failures according to policy, and publishes one terminal result. The orchestrator reconciles
durable job state from endpoint item state, source proof, and terminal result evidence.

## Performance-history artifacts

Saved-job performance history is stored outside the job definition, under the configured profiles
folder:

```text
<ProfilesFolder>\performance\<profileId>.performance.json
```

These JSON sidecars are schema-versioned and inspectable. Records are scoped by saved job, folder
pair, sync direction, source/destination root identity, hash algorithm, and transfer mode so
different roots and storage backends do not contaminate each other's estimates. Historical
performance can seed early ETA text and report comparisons, but live execution progress remains the
primary truth source and safety/verification decisions do not depend on performance history.

## Setup cleanup

The UI can preview and clear owned setup data:

- submit queue;
- orchestrator jobs;
- reports;
- profiles;
- scratch/wizard artifacts;
- endpoint-work roots.

Cleanup must be previewed, conservative, and reportable. It must not delete source or destination
roots.

## Current limitations

- Two-way sync is not implemented.
- Delete/quarantine/rename action phases are future work.
- Bounded concurrent execution is future work.
- Endpoint preparation now uses folder-pair/root-granular work, endpoint-owned volume scheduling,
  pair-level orchestration, and separate metadata-scan/content-hash progress. Metadata enumeration
  uses a distinct priority lane and does not wait behind same-volume content hashing.
- The endpoint-preparation implementation plan has been archived under
  `.ai/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`.
- Windows service installation/operator packaging is future work.
