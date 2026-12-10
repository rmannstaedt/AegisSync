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
| `--mode` | yes | `fast` uses file size plus modified timestamp. `checksum` compares content hashes. |
| `--out` | no | Optional JSON diff output path. |

## `plan`

Generate a sync plan from two manifests.

```powershell
aegissync plan --left <left.jsonl> --right <right.jsonl> --mode <oneway-lr|verify-only> --compare <fast|checksum> --out <plan.json>
```

| Option | Required | Description |
| --- | --- | --- |
| `--left` | yes | Left manifest file. |
| `--right` | yes | Right manifest file. |
| `--mode` | yes | `oneway-lr` or `verify-only`. |
| `--compare` | yes | `fast` or `checksum`. |
| `--out` | yes | Output plan file. |

## `profile`

Create, show, and validate profile JSON files.

```powershell
aegissync profile new --out <profile.json> --id <id> --name <name> [--left <path>] [--right <path>]
aegissync profile show --profile <profile.json>
aegissync profile validate --profile <profile.json>
```

`profile new` creates one enabled folder pair when both `--left` and `--right` are supplied.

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
aegissync execute --plan <plan.json> [--mode local]
```

The local engine is useful for development and isolated workflows. Service-owned execution should use
the orchestrator plus endpoint services.

## `report`

Print or regenerate a report for a job.

```powershell
aegissync report --job <runId> [--format <md|json>]
```

## `submit`

Submit a plan file to the orchestrator submit queue.

```powershell
aegissync submit --plan <plan.json> [--submit-folder <folder>]
```

| Option | Required | Description |
| --- | --- | --- |
| `--plan` | yes | Plan JSON file to submit to the running orchestrator service. |
| `--submit-folder` | no | Orchestrator submit folder. Defaults to the configured ProgramData submit queue. |

The submit queue is file-based. The orchestrator claims pending submit artifacts, creates durable
jobs, runs safety gates, dispatches signed endpoint buckets, observes and reconciles endpoint
evidence, and writes failed-submission artifacts when a claim cannot safely become a job.

## `status`

Print an orchestrator job status snapshot.

```powershell
aegissync status [--jobs-root <folder>] [--job <runId>] [--format <text|json>]
```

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
| `--http-port` | no | Loopback HTTP control port. |
| `--orchestrator-id` | no | Identity used when signing endpoint-work requests. |
| `--pairing-key` | yes | Shared key for endpoint-work signatures. Prefix with `base64:` for base64 input. |
| `--key-id` | no | Pairing key identifier. |
| `--destination-staging-root` | no | Optional writable staging root for endpoint-coordinated execution. It must be on the same volume as each destination path; otherwise AegisSync rejects the work. If omitted, AegisSync uses `<destination volume>\.AegisSyncStaging`. Configure the same value on orchestrator and endpoint services. |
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
| `--destination-staging-root` | no | Optional writable staging root for endpoint-coordinated execution. It must be on the same volume as each destination path; otherwise AegisSync rejects the work. If omitted, AegisSync uses `<destination volume>\.AegisSyncStaging`. Configure the same value on orchestrator and endpoint services. |
| `--console` | no | Keep the service host attached to the console. |

## WPF startup

```powershell
AegisSync.Presentation.Wpf --orchestrator-url "http://127.0.0.1:9444"
```

WPF talks to the orchestrator over loopback HTTP. It does not access endpoint-work roots directly.

## Orchestrator HTTP surface

The HTTP surface is intended for WPF/control use and tests. Important routes include:

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `/health` | Orchestrator status, runtime configuration, endpoint root map, execution mode, and version. |
| GET/POST | profile routes | Profile listing, loading, saving, and validation. |
| POST | preparation task routes | Preflight, scan, compare, and plan preparation tasks. |
| POST | run routes | Submit approved reviewed work to the orchestrator. |
| GET | job/report routes | Job status, events, reports, and report history. |
| GET/POST | setup cleanup routes | Preview and clear owned setup data. |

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
- Failed endpoint work writes structured failure artifacts and may preserve failed payload evidence.
