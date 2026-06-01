# Implementation Plan: Setup Data Reset Ownership

Status: Active
Created: 2026-05-31
Last updated: 2026-05-31
Owner/context: Ruben / Aven / Codex
Source plan: `2026-05-31-setup-data-reset-ownership-plan.md`
Related skills:
- refactor-planning
- implementation-plan-runner
- code-review
- documentation-refresh
- architecture-review

Related docs/context:
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-SafetyRequirements.md`
- `.ai/context/architecture.md`
- `.ai/context/progress.md`
- `.ai/context/HANDOFF.md`
- `.ai/standards/architecture-principles.md`
- `.ai/standards/coding-standards.md`
- `.ai/standards/persistence-and-artifacts.md`
- `.ai/standards/service-and-job-design.md`

## Goal

Move setup-data reset ownership out of the HTTP endpoint and into Application-owned policy, with
Infrastructure limited to concrete filesystem mechanics. The reset operation must remove only
AegisSync-owned operational data and must not behave like a general-purpose folder deleter.

## Non-goals

- Do not delete source folders, destination folders, sync content folders, user media, or files that
  merely resemble AegisSync files.
- Do not make WPF responsible for deciding what is safe to delete.
- Do not make the HTTP endpoint responsible for destructive policy.
- Do not introduce a generic recursive delete API into Application.
- Do not silently broaden reset behavior to cover unrelated configured paths.

## Current Problem

`MasterSetupEndpoints` currently owns `DELETE /setup/data`, builds reset roots, applies a local
safety check, clears wizard tasks, and deletes files/directories directly. This places destructive
policy and filesystem mechanics in the HTTP host.

The current broad-root rejection is also too coarse for the desired model. Some configured paths may
point at broad containers, but the reset operation should still be allowed to remove only
AegisSync-created children inside them.

## Refactor Verdict

Justified.

The current implementation mixes HTTP translation, destructive reset policy, task-state decisions,
and filesystem deletion mechanics in the service host. Because this operation is destructive and
safety-sensitive, the reset policy needs an Application-owned, testable boundary. Infrastructure
should perform concrete deletion only after Application has classified the reset target and approved
what may be removed.

## Correct Ownership / Boundary

- **Application** owns reset policy, reset target classification, nonterminal-work rejection,
  per-target outcome modeling, and deciding which reset artifacts may be cleaned.
- **Infrastructure** owns concrete filesystem deletion mechanics behind a narrow Application port.
- **Service host / HTTP endpoint** translates HTTP requests and responses only.
- **Presentation/WPF** may display reset results and request reset operations, but must not decide
  destructive policy.

## Ownership Model

Classify each reset target as one of:

1. **Owned root**
   - A folder proven to have been created or owned by AegisSync.
   - Contents may be removed.
   - The root folder itself may be deleted if empty afterward.

2. **Container with owned artifacts**
   - A broad or shared folder that may contain AegisSync-created child artifacts.
   - Only proven AegisSync artifacts inside it may be removed.
   - The container folder itself must never be deleted.

3. **Unknown or unowned path**
   - No deletion.
   - Return a clear skipped or rejected result.

Ownership proof should come from markers, ledgers, category-specific durable artifacts, or
well-known AegisSync-owned default paths. File or folder names alone are not sufficient proof inside
a broad container.

## Behavior-Preserving Boundary

The implementation must preserve or strengthen these behaviors:

- `DELETE /setup/data` remains the reset entry point.
- Reset remains limited to AegisSync-created operational data.
- Reset must not delete user sync content, user media, broad/shared containers, or unrelated files.
- Missing reset folders should be handled as a non-error outcome.
- Active/nonterminal jobs must not be deleted from beneath running work.
- Running/nonterminal wizard tasks must not be silently cancelled and deleted during reset.
- The endpoint must return clear per-target outcomes rather than hiding skipped/rejected work.
- Copy, hash, sync, and verification workflow semantics must remain unchanged.

## Assumptions

- AegisSync already has or can add Application test coverage around reset policy without requiring
  live destructive filesystem operations.
- Infrastructure tests can use temporary directories to verify conservative deletion mechanics.
- Existing configured defaults may need transitional treatment until marker support is available.
- The exact HTTP status mapping for unsafe/unowned targets is not yet decided and must be resolved
  before or during Stage 1.

## Execution Control

Codex may execute this plan stage by stage using the `implementation-plan-runner` skill.

Codex must stop before proceeding when:

* an open question affects the current or next stage;
* tests or verification fail;
* verification cannot be run and the stage is risky;
* implementation differs materially from the plan;
* a new design or safety decision is discovered;
* public behavior, durable formats, safety guarantees, dependency direction, or runtime topology may change;
* a review stop point is reached;
* user testing or manual verification is required.

Open questions are decision gates. Codex must ask the user for input before implementing behavior that depends on them.

The runner may continue automatically from one stage to the next only when the completed stage explicitly allows it,
verification passes, and no stop condition applies.

## Runner State

Next stage: Stage 2 — Ownership Markers and Empty Owned Root Deletion
Last runner update: 2026-05-31 — Stage 1 completed with the suggested defaults approved by the user.

Stage statuses:

- Stage 1 — Completed
- Stage 2 — Pending
- Stage 3 — Pending
- Stage 4 — Pending
- Stage 5 — Pending
- Stage 6 — Pending

Runner note: Stage 1 used `409 Conflict` for reset blocks, treats only known operational defaults
as owned roots before marker support, treats other valid configured paths as containers with
owned-artifact cleanup only, and defers root-folder deletion to Stage 2 marker proof.

## Open Questions Requiring User Input

Codex must ask the user for input before implementing behavior that depends on these decisions.
Do not silently choose defaults for these questions unless the user has already answered them in the
current session or in an authoritative project document.

1. **HTTP status for unsafe/unowned reset targets**
   - Should unsafe/unowned reset targets return `409 Conflict`, `400 Bad Request`, or another status?
   - Suggested default: `409 Conflict` when the request is structurally valid but cannot be safely
     performed in the current state or against the current target.

2. **Default-root ownership before marker support**
   - Should existing well-known default operational roots be treated as AegisSync-owned before
     `.aegissync-owned-root.json` marker support exists?
   - If yes, which defaults qualify?
   - Suggested default: allow only explicitly known operational defaults, not broad configured
     containers, and document this as transitional behavior.

3. **Empty owned-root deletion timing**
   - Should Stage 1 delete empty owned roots for known defaults, or should root-folder deletion wait
     until Stage 2 marker support exists?
   - Suggested default: wait until Stage 2 for root deletion unless the root is a narrowly known
     AegisSync-created operational default.

If these questions remain unresolved when Codex begins work, Codex should pause and ask the user to
answer them before implementing the affected behavior.

## Review Stop Points

Stop for user review before proceeding when a stage:

- changes destructive deletion policy;
- changes HTTP response semantics;
- treats any unmarked path as owned;
- changes root-folder deletion behavior;
- changes safety guarantees or safety documentation;
- introduces or changes durable marker/artifact formats.

## Stage 1 — Move Reset Policy to Application

Stage type: Implementation
Status: Completed
Recommended implementation run size: one focused run

User input required before this stage:
- Yes. Resolve or explicitly defer the open questions that affect HTTP status mapping,
  transitional default-root ownership, and empty-root deletion behavior.

Review stop after this stage:
- Yes.
- Reason: changes destructive reset policy, endpoint response semantics, and Application/Service ownership.

Runner may continue automatically after this stage:
- No.
- Reason: this stage changes safety-sensitive destructive behavior and must be reviewed before marker/root deletion work.

### Goal

Remove destructive policy from the HTTP endpoint and make reset decisions testable.

### Affected files/classes

- `MasterSetupEndpoints` or equivalent HTTP endpoint file.
- New Application reset service, likely `SetupDataResetService`.
- New Application reset result/target models.
- New Application filesystem-cleaner port, such as `ISetupDataCleaner`.
- New Infrastructure implementation of the cleaner.
- Application, Infrastructure, and Service tests around reset behavior.
- Dependency-injection registration for new service/port implementation.

### Concrete implementation steps

1. Add an Application-owned `SetupDataResetService`.
2. Add typed reset target categories:
   - submit queue;
   - jobs root;
   - endpoint jobs root;
   - profiles;
   - wizard scratch/tasks;
   - deep verification reports.
3. Add result models for per-target outcomes.
4. Add a narrow Application port, such as `ISetupDataCleaner`, for destructive filesystem mechanics.
5. Implement the cleaner in Infrastructure.
6. Reduce `MasterSetupEndpoints` to HTTP request/response translation.
7. Reject reset when master jobs are nonterminal.
8. Reject reset when wizard tasks are nonterminal, rather than cancelling and deleting beneath
   running work.
9. Treat broad/system/user folders as containers, not owned roots.
10. Delete only recognized or proven AegisSync artifacts.
11. Never delete an unproven configured root folder.

### Behavior that must remain unchanged

- The setup reset remains callable through the existing endpoint.
- Legitimate AegisSync operational data can still be reset in development/setup scenarios.
- Non-reset sync workflows are not affected.
- Missing reset folders do not become fatal errors.

### Tests to add or update

Application tests:

- rejects nonterminal jobs;
- rejects nonterminal wizard tasks;
- classifies known AegisSync reset categories;
- treats broad folders as containers;
- rejects unknown/unowned paths;
- returns clear per-target outcome and reason.

Infrastructure tests:

- clears a target directory contents conservatively;
- does not delete a container root;
- handles missing folders as a non-error outcome;
- preserves unrelated files.

Service tests:

- `DELETE /setup/data` succeeds for valid owned targets;
- returns conflict or chosen status for active jobs;
- returns conflict or chosen status for active wizard tasks;
- maps unsafe/unowned outcomes without performing deletion.

### Verification

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

### Risks

- Accidentally deleting more than Application approved.
- Preserving old endpoint behavior that cancels/deletes beneath running wizard work.
- Ambiguous HTTP status mapping for unsafe/unowned outcomes.
- Treating configured broad containers as owned roots.

### Rollback point

After the endpoint delegates to Application but before broad target handling is expanded.
If tests show unsafe behavior, revert endpoint delegation and Application reset service changes as a
single unit.

### Documentation impact

Document the new Application-owned reset policy after implementation. Update service topology or
safety docs if this changes the described ownership model.

### Review stop point

Stop after Stage 1 if any open decisions affected HTTP status mapping, default-root ownership, or
nonterminal task handling.

### Runner completion/update

- Completed on: 2026-05-31
- Files changed:
  - `src/AegisSync.Application/Models/SetupDataResetModels.cs`
  - `src/AegisSync.Application/Ports/ISetupDataCleaner.cs`
  - `src/AegisSync.Application/Services/SetupDataResetService.cs`
  - `src/AegisSync.Application/Ports/IMasterControlClient.cs`
  - `src/AegisSync.Infrastructure/Control/HttpMasterControlClient.cs`
  - `src/AegisSync.Infrastructure/Setup/FileSystemSetupDataCleaner.cs`
  - `src/AegisSync.Presentation/ViewModels/SettingsViewModel.cs`
  - `src/AegisSync.Presentation.Wpf/SetupWindow.xaml`
  - `src/AegisSync.Presentation.Wpf/SetupWindow.xaml.cs`
  - `src/AegisSync.Service/Http/MasterSetupEndpoints.cs`
  - `src/AegisSync.Service/Program.cs`
  - `tests/AegisSync.Presentation.Tests/Fakes/FakeMasterControlClient.cs`
  - `tests/AegisSync.Presentation.Tests/SettingsViewModelTests.cs`
  - `tests/AegisSync.Application.Tests/Services/SetupDataResetServiceTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Setup/FileSystemSetupDataCleanerTests.cs`
  - `tests/AegisSync.Service.Tests/MasterEngineHttpContractTests.cs`
  - `tests/AegisSync.Service.Tests/MasterHttpHostFixture.cs`
- Implementation summary:
  - Added `SetupDataResetService` in Application to own reset policy, target classification,
    active job rejection, active wizard-task rejection, and per-target reset outcomes.
  - Added `ISetupDataCleaner` as the narrow Application port for concrete deletion mechanics.
  - Added `FileSystemSetupDataCleaner` in Infrastructure with two cleanup modes:
    owned-root content clearing and container-safe owned-artifact cleanup.
  - Added a non-destructive setup-data preview path that enumerates the exact files/folders the
    cleaner would remove, using the same target classification and cleanup rules as reset.
  - Updated the WPF Clear setup dialog to show reset areas and the full removal list before
    confirmation, with separate `Clear selected` and `Clear all` actions.
  - Refreshed the Clear setup preview automatically after successful `Clear selected` or `Clear all`
    actions so the dialog shows the remaining setup data instead of an empty stale state.
  - Added reset-area tooltips that describe each area and its clear effect, and synchronized
    reset-area checkbox selection with highlighted matching preview entries.
  - Expanded reset-area tooltips to describe application effects for Submit queue, Jobs,
    Scratch, Endpoint jobs, Profiles, and Deep verification reports, including what each area
    does not remove.
  - Added reference-aware Scratch artifact cleanup to wizard-task cleanup: terminal task cleanup
    removes unreferenced root manifest/plan artifacts while retaining Scratch plans still referenced
    by submit-queue records.
  - Increased the initial Reset areas pane height and added a draggable splitter between Reset
    areas and the file/folder preview list.
  - Reduced `MasterSetupEndpoints` to request construction and HTTP response mapping.
  - Preserved `DELETE /setup/data` as the entry point and extended path DTOs with status/reason
    fields while keeping existing fields compatible.
  - Registered the reset service and cleaner in the master service composition root and service
    test host fixture.
- Tests added or updated:
  - Added Application tests for nonterminal job rejection, nonterminal wizard-task rejection,
    known-owned-root classification, container/artifact-only classification, unsafe root
    rejection, per-target cleaner outcome projection, and reset-preview projection.
  - Added Infrastructure tests proving owned roots are cleared without deleting the root,
    containers preserve unrelated files, job artifact directories are deleted only when proven by
    `job.json`, setup previews enumerate exact entries without deleting them, and missing
    containers are non-errors.
  - Updated Service HTTP tests for artifact-based setup cleanup, reset preview, selected-area
    cleanup, and active wizard-task rejection coverage.
  - Added Service HTTP coverage proving wizard-task cleanup removes unreferenced Scratch artifacts
    and preserves Scratch plans referenced by pending submit records.
  - Added Presentation coverage for setup-data preview rows and selected-area clear requests shown
    to the UI, plus reset-area tooltip scope and application-effect text.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false`
  - `dotnet build AegisSync.slnx -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
    on 2026-06-01 after tooltip refinements: 129 passed.
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`
    on 2026-06-01 after tooltip refinements: passed with 0 warnings and 0 errors.
- Verification result:
  - Application tests passed: 270 passed.
  - Infrastructure tests passed: 95 passed, 1 skipped.
  - Service tests passed: 41 passed.
  - Presentation tests passed: 124 passed.
  - WPF tests passed with 0 failures; 2 UI smoke tests skipped by default environment gate.
  - Full solution build passed with 0 warnings and 0 errors.
- Deviations from plan:
  - Stage 1 does not call `WizardTaskService.ClearAll`; it rejects nonterminal wizard tasks and
    clears terminal task artifacts through the cleaner as part of scratch/container cleanup.
  - Valid non-default configured paths are treated as containers and only category-specific owned
    artifacts are removed. They are not treated as owned roots before marker support.
- New risks or assumptions:
  - Container-mode cleanup is intentionally conservative and may leave empty structural folders
    such as endpoint `incoming/` behind until marker/root ownership support is added.
  - Endpoint job cleanup currently removes ready markers and completed/failed result directories
    proven by expected result/failure artifact names; broader endpoint working-area cleanup should
    wait for marker or durable ownership proof.
- New open questions:
  - Stage 2 should confirm the exact ownership-marker schema before implementing
    `.aegissync-owned-root.json`.
- Next recommended stage:
  - Stop for review, then proceed to Stage 2 — Ownership Markers and Empty Owned Root Deletion.

## Stage 2 — Ownership Markers and Empty Owned Root Deletion

Stage type: Implementation
Status: Pending
Recommended implementation run size: one focused run after Stage 1

User input required before this stage:
- Yes, if ownership-marker semantics or empty-root deletion timing remain unresolved.

Review stop after this stage:
- Yes.
- Reason: introduces or changes durable ownership-marker format and enables root-folder deletion.

Runner may continue automatically after this stage:
- No.
- Reason: root deletion and marker proof are safety-sensitive and should be reviewed before UI/reporting polish.

### Goal

Allow empty AegisSync-owned root folders to be deleted safely.

### Affected files/classes

- Application reset classification service/model.
- Infrastructure root creation code.
- Infrastructure reset cleaner.
- Marker read/write model.
- Tests around marker validation and root deletion.

### Concrete implementation steps

1. Add an AegisSync-owned root marker, for example `.aegissync-owned-root.json`.
2. Marker fields should include at least:
   - schema version;
   - application name;
   - category;
   - created timestamp;
   - root purpose.
3. Write markers when AegisSync creates operational roots.
4. Teach reset classification to treat a valid marker as ownership proof.
5. Delete the root folder itself only when:
   - ownership is proven;
   - all owned contents have been cleared;
   - the folder is empty afterward.
6. Keep broad containers undeletable even when they contain owned children.

### Behavior that must remain unchanged

- Unmarked broad/shared containers remain undeletable.
- Malformed markers do not grant ownership.
- Unowned leftovers prevent root deletion.
- Reset must not delete user content or unrelated files.

### Tests to add or update

- Marked owned root is cleared and deleted when empty.
- Marked owned root is not deleted when unowned leftovers remain.
- Broad container containing marked AegisSync child loses only the child.
- Existing unmarked broad root is not deleted.
- Invalid or malformed marker does not grant ownership.

### Verification

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
```

### Risks

- Marker format becomes a durable artifact and may need versioning.
- Incorrect marker validation could grant ownership too broadly.
- Root deletion could become unsafe if broad containers are misclassified.

### Rollback point

After marker read/write support exists but before root deletion is enabled.

### Documentation impact

Document the marker format and ownership semantics if marker support is implemented.

### Review stop point

Stop before enabling root-folder deletion from marker proof.

### Runner completion/update

- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

## Stage 3 — Diagnostics and UI Reporting

Stage type: Implementation
Status: Pending
Recommended implementation run size: small follow-up run

User input required before this stage:
- No, unless Stage 1 or Stage 2 discovers new user-facing reset semantics.

Review stop after this stage:
- Yes.
- Reason: updates user-facing reset result reporting and should be checked for overpromising safety.

Runner may continue automatically after this stage:
- No.
- Reason: follow-on code review is required after implementation stages.

### Goal

Make reset outcomes visible and understandable.

### Affected files/classes

- Reset result DTOs.
- `SettingsViewModel` or relevant WPF/UI status logic.
- UI tests or ViewModel tests for summary/error text.
- Service response mapping tests, if DTO shape changes.

### Concrete implementation steps

1. Extend reset result DTOs with per-target status:
   - cleared;
   - deleted root;
   - skipped;
   - rejected.
2. Include reason codes and human-readable detail.
3. Update `SettingsViewModel` summary text to report removed items and skipped/rejected targets.
4. Keep WPF confirmation behavior, but improve wording to emphasize that only AegisSync-owned
   operational data is removed.
5. Add tests for UI status text and error handling.

### Behavior that must remain unchanged

- UI confirmation remains in place.
- UI must not decide destructive policy.
- Reset outcome should be more truthful and detailed, not more permissive.

### Tests to add or update

- UI/ViewModel status text for cleared targets.
- UI/ViewModel status text for skipped/rejected targets.
- Error handling when reset is rejected because jobs/tasks are active.
- Service response DTO mapping if response shape changes.

### Verification

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
```

If no Presentation test project exists, add appropriate ViewModel tests where the repository places
UI-facing tests, or record the missing test seam as a follow-up.

### Risks

- UI text may overpromise reset safety.
- UI may hide skipped/rejected targets in a success-looking summary.

### Rollback point

After DTOs are extended but before UI wording changes are finalized.

### Documentation impact

Update UI behavior or setup/reset documentation if user-facing behavior changes.

### Runner completion/update

- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

## Stage 4 — Code Review Follow-up

Stage type: Follow-on review
Status: Pending
Required: Yes, because this plan changes destructive behavior, reset policy, filesystem deletion,
HTTP mapping, and cross-layer ownership.

User input required before this stage:
- No, if Stages 1-3 are implemented.

Review stop after this stage:
- Yes.
- Reason: code-review findings may require fixes before documentation or architecture review.

Runner may continue automatically after this stage:
- No.
- Reason: review findings must be triaged explicitly.

Run the `code-review` skill after implementation, focusing on:

- destructive filesystem safety;
- ownership classification correctness;
- broad-container handling;
- root deletion safety;
- marker validation;
- nonterminal job/task rejection;
- HTTP status mapping;
- Application/Infrastructure/Service boundary correctness;
- missing test coverage.

The code review should read this implementation plan and verify that implementation matches the
staged plan or explicitly documents deviations.

### Runner completion/update

- Completed on:
- Files changed:
- Review summary:
- Findings:
- Verification run:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

## Stage 5 — Documentation Refresh Follow-up

Stage type: Follow-on documentation
Status: Pending
Required: Yes, because this plan changes durable reset policy, safety behavior, architecture
ownership, and possibly marker/artifact semantics.

User input required before this stage:
- No, after code-review findings are handled or intentionally deferred.

Review stop after this stage:
- Yes.
- Reason: documentation must be checked against implemented reset behavior before completing the plan.

Runner may continue automatically after this stage:
- No.
- Reason: the architecture-review condition should be evaluated explicitly.

Run the `documentation-refresh` skill after implementation.

Update or verify:

- `docs/PROJECT-GUIDE.md`;
- `docs/AegisSync-SystemArchitecture.md`;
- `docs/AegisSync-SafetyRequirements.md`, if a new reset safety rule is added;
- any CLI/API/setup documentation that describes `DELETE /setup/data` behavior;
- `.ai/context/architecture.md`;
- `.ai/context/progress.md`;
- `.ai/context/HANDOFF.md`;
- this implementation plan’s status and completion log.

Documentation refresh should correlate documented reset behavior against the actual implementation
rather than merely copying this plan into docs.

### Runner completion/update

- Completed on:
- Files changed:
- Documentation summary:
- Verification run:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

## Stage 6 — Architecture Review Follow-up

Stage type: Conditional follow-on review
Status: Pending
Required: Conditional.

User input required before this stage:
- No, unless the documentation refresh surfaces an unresolved architecture decision.

Review stop after this stage:
- Yes.
- Reason: this stage determines whether the ownership refactor introduced acceptable or unacceptable drift.

Runner may continue automatically after this stage:
- No.
- Reason: this is the final review gate before marking the plan complete.

Run the `architecture-review` skill if implementation materially changes:

- Application ownership of reset policy;
- Infrastructure cleaner responsibilities;
- service endpoint responsibilities;
- runtime topology or trust boundaries;
- marker/artifact ownership model;
- destructive-operation safety rules.

If implementation follows the plan narrowly and the architectural ownership remains as planned, this
can be recorded as not required.

### Runner completion/update

- Completed on:
- Files changed:
- Review summary:
- Findings:
- Verification run:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

## Overall Verification Strategy

Use focused tests during implementation:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

After the staged implementation is complete, run:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
```

Build success alone is not sufficient for this change. The implementation must be covered by tests
or scenario checks that prove reset cannot delete unrelated files or broad containers.

## Documentation Impact

After implementation, update:

- `docs/PROJECT-GUIDE.md`;
- `docs/AegisSync-SystemArchitecture.md`;
- `docs/AegisSync-SafetyRequirements.md`, if a new reset safety rule is added;
- `.ai/context/architecture.md`;
- `.ai/context/progress.md`;
- `.ai/context/HANDOFF.md`.

## Completion Log

- 2026-05-31: Plan updated to include staged automation expectations, explicit open-question
  handling, review stop points, and follow-on `code-review`, `documentation-refresh`, and
  conditional `architecture-review` stages.
