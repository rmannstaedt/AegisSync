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
- creates signed endpoint-work requests;
- aggregates progress;
- reconciles terminal endpoint results;
- writes reports and failed-submission evidence;
- exposes loopback HTTP for the UI.

### Endpoint

Each endpoint:

- owns one local endpoint-work root;
- validates signed trusted-orchestrator work;
- verifies that the request endpoint id matches the local endpoint id;
- optionally enforces restricted-path roots;
- performs endpoint-local stats, enumeration, hashing, source proof, destination verification, and
  finalization;
- writes progress and terminal result artifacts;
- preserves failed payload evidence where applicable.

Endpoints do not execute arbitrary remote commands and do not decide sync policy.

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

Preparation failures are pair-scoped when possible. A failed folder pair is returned as
`SkippedFailed`, omitted from generated review plans, and therefore has no submitted job actions.
The UI surfaces the skipped-pair warning before `Run` can be used, either on the Prepare screen or
on the automatically revealed Plan review summary/warning area; the user chooses whether to run the
successful pairs.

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

1. Orchestrator validates an approved plan and creates durable job/action state.
2. Orchestrator groups approved actions into endpoint-owned work batches, usually by folder pair,
   and selects endpoint roots by endpoint id.
3. Orchestrator writes signed requests to `<endpoint-root>\incoming\<operationId>.endpoint-work.json`.
4. Endpoint validates the request schema, signature, endpoint id, operation shape, and path policy.
5. Endpoint claims the request into `working`.
6. Endpoint writes batch and item progress to `working\<operationId>.endpoint-progress.json`.
7. Endpoint performs local work:
   - source proof and metadata/hash evidence for source-side work, reusing approved preparation
     checksums where available and hashing while staging otherwise;
   - staged payload verification, destination precondition recheck, and finalization for
     destination-side work.
8. Endpoint publishes one terminal artifact:
   - `completed\<operationId>\result.json`; or
   - `failed\<operationId>\failure.json`.
9. Orchestrator reconciles durable job/action state from terminal endpoint result evidence.
10. Orchestrator writes job events and reports.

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
- failed-submission folders;
- job metadata/current state;
- action event logs;
- reports;
- setup cleanup previews and results;
- wizard scratch artifacts.

Endpoint artifacts:

- endpoint-work requests;
- endpoint-work ownership/claim state;
- endpoint-work progress;
- completed result artifacts;
- failed result artifacts;
- failed payload evidence under the operation's failed-result folder where safe.

All durable artifacts should be JSON, JSON Lines, Markdown, or HTML where practical.

## Recovery

Recovery is state-based, not age-based.

Orchestrator recovery:

- reloads durable jobs;
- inspects dispatch proof and endpoint-work terminal artifacts;
- never invents success without endpoint result evidence;
- records failed submissions when submit claims cannot safely become jobs.

Endpoint recovery:

- inspects local endpoint-work roots;
- recovers claimed work only when ownership evidence supports it;
- revalidates trust and path policy before local I/O;
- publishes terminal failure when work cannot safely resume.

## HTTP control surface

The orchestrator HTTP surface is used by WPF and tests. `/health` reports:

- role `orchestrator`;
- version/configuration;
- `orchestratorId`;
- endpoint root map;
- execution mode `EndpointWork`.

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

It must not delete source or destination roots. It must explain the application effect of each clear
operation.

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
