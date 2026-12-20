# AGENTS.md

Read this file before making changes.

AegisSync uses repository documentation under `docs/` as the baseline source of truth. The `.agents/` directory contains
repository skills, context, standards, implementation plans, and handoff material. Codex discovers the repository skills
under `.agents/skills/`.

## Read first

Always read enough context to preserve the project's design principles. Even small code changes must respect Clean/Layered Architecture,
SOLID design principles, MVVM boundaries, and the AegisSync safety model.

For most code tasks, read:

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- the directly relevant source and test files

For architecture, workflow, safety, persistence, service, endpoint, UI-boundary, or documentation changes, also read:

- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`

For CLI-affecting changes (new commands, options, exit codes, artifact formats, or behaviour visible from `aegissync`),
also read and keep in sync:

- `docs/AegisSync-CliReference.md`

Also consider the numbered rule catalogs:

- `docs/AegisSync-NumberedRules-Index.md`
- `docs/AegisSync-BusinessRules.md`
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-QualityRequirements.md`
- `docs/AegisSync-UIBehaviour.md`

Read the context and standards under `.agents/` that apply to the task. Start with these files.

- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`

If referenced `.agents/` files do not exist, do not block. Use the repository docs as the source of truth.

If the task touches WPF profile editing, folder-pair editing, plan-review grids, filtering, action approval/skipping, progress display,
report viewing, editor bindings, or UI state or transition, also read:

- `.agents/standards/ui-design-standards.md`, if it exists
- `.agents/standards/ui-mechanics.md`, if it exists
- the UI sections of `docs/PROJECT-GUIDE.md`, `docs/AegisSync-Design.md`, `docs/AegisSync-Requirements.md`,
  `docs/AegisSync-UIBehaviour.md`, and `docs/AegisSync-UIConcept.md`

If the task touches services, jobs, endpoint communication, staging, endpoint-work artifacts, verification, finalization, failed payloads,
endpoint trust, optional restricted-path policy, suspicious-batch guards, or resumability, also read:

- `.agents/standards/service-and-job-design.md`, if it exists
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ResumeRecoveryDesign.md`
- the service/job sections of `docs/AegisSync-Design.md` and `docs/AegisSync-SafetyRequirements.md`

## Skills

Use the matching skill entry point:

- `.agents/skills/architecture-review/SKILL.md` — assess architecture, layering, ownership, topology, or drift.
- `.agents/skills/code-review/SKILL.md` — review implementation for bugs, regressions, safety issues, and verification gaps.
- `.agents/skills/documentation-refresh/SKILL.md` — update docs and context files.
- `.agents/skills/handoff-generation/SKILL.md` — prepare continuation context for a later session.
- `.agents/skills/implementation-plan/SKILL.md` — write or update a persistent implementation plan.
- `.agents/skills/plan-runner/SKILL.md` — execute a persistent implementation plan stage by stage.
- `.agents/skills/refactor-planning/SKILL.md` — evaluate and plan a refactor before editing.
- `.agents/skills/ui-review/SKILL.md` — review user-facing behavior, layout, accessibility, and MVVM boundaries.

If the relevant skill file does not exist, follow the repository docs and the user's request directly.

## Guardrails

- Preserve Clean/Layered Architecture, MVVM for WPF, and SOLID design principles as hard requirements.
- Preserve the topology: UI control surface, Orchestrator, Endpoint firebird/FIREBIRD, and Endpoint aegis/AEGIS.
- Preserve existing user-visible behavior unless explicitly asked to change it.
- Prefer simple, small classes with one clear reason to change.
- Keep responsibilities explicit; do not let convenience blur layer boundaries.
- Add abstractions only when they clarify ownership, isolate dependencies, or remove real duplication.
- Follow the [composition and inheritance guideline](.agents/standards/coding-standards.md#composition-and-inheritance).
- Keep comments selective and useful; explain non-obvious intent, framework pitfalls, safety invariants, and boundaries.
- Prefer inspectable artifacts: JSON, JSON Lines, Markdown, and HTML.
- Use streaming file operations. Never load large file contents into memory.
- Use cancellation tokens for long-running scan, hash, copy, verification, finalization, and service operations.
- If `dotnet build` fails because the .NET 11 SDK is unavailable, report that clearly. Do not retarget or downgrade the project
  merely to make a local build pass.

## Layer rules

Allowed dependency direction:

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

- Domain depends on nothing else in the solution.
- Application depends only on Domain.
- Infrastructure and Presentation may depend on Application and Domain.
- Presentation view models should depend on Application services and abstractions, not directly on concrete Infrastructure implementations.
- CLI, service host, and WPF executable are composition/execution hosts and may reference Application, Infrastructure, and Domain.
- The WPF executable/composition root may reference Infrastructure to wire dependencies.
- Do not put file-system, JSON, WPF, Windows-service, SMB, or OS dependencies in Domain.
- Do not put concrete Infrastructure implementation details in Application.
- Do not move WPF/UI types into Domain or Application.
- Do not put sync-policy decisions in Infrastructure.
- Do not put transfer, hashing, verification, finalization, persistence, or sync-decision logic in `MainWindow.xaml.cs`.
- Keep WPF code-behind limited to WPF-only view mechanics.
- Keep endpoint services narrowly scoped. They verify trusted-orchestrator endpoint-work authorization, optionally enforce restricted-path policy,
  verify/finalize staged payloads or source proofs, and write results; they do not decide sync policy independently.

## Critical runtime invariants

- The UI controls and observes jobs; it does not perform long-running transfers.
- The Orchestrator service owns approved job execution, endpoint coordination, and durable job state.
- Endpoint services verify endpoint-local work locally and finalize approved destination payloads into destination paths.
- Endpoint work must be authorized by the configured trusted-orchestrator/pairing mechanism. Optional restricted-path policy may further
  constrain local roots when enabled.
- The endpoint service must not support arbitrary remote command execution.
- Sync plans are first-class artifacts and must be generated/reviewed before execution.
- Stage order is preflight, compare, plan review, sync execution, endpoint verification, report.
- Copy completion alone is not proof of success; checksum verification is required for proof.
- Default verification is checksum verification of modified/new files.
- Fast compare means file size plus modified timestamp; do not add filesize-only compare.
- Endpoint services must not process unsigned or untrusted endpoint-work requests.
- Destination endpoint-work finalization must not begin until the staged payload copy is complete and closed.
- Receiver-side finalization must not occur unless destination-local hash verification succeeds.
- Staging for large payloads should be on the same volume as the final destination.
- Do not rely solely on `.part` suffixes because real files may use `.part` extensions.
- The saved job direction supplies the default receiver. A Review override may select either receiver for its approved items and requires verified evidence from both endpoints.
- Destructive operations must appear as explicit planned actions and receive user or automation approval before execution.
- Suspicious mass-change plans must be blocked or escalated before execution, including scheduled jobs.
- Two-way sync requires stored baseline state.
- Interrupted jobs may resume; interrupted individual file transfers may be redone from the beginning.

## Workflow

### Mandatory automated acceptance

- Apply [automated engineering acceptance](.agents/standards/automated-review.md) to features, fixes, refactors,
  tests, tooling and governance changes. Run `pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode Preflight`
  before implementation. Identify ownership, existing policy, lifetime, safety constraints and the regression case.
- After each meaningful code change or plan stage, run `pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1`
  automatically. Resolve blockers and rerun after corrections. Require matching fresh acceptance evidence before
  completion. Never delegate code review to the user. Raise unresolved material design decisions only.
- Ordinary Git and Visual Studio commits run no AegisSync checks. Codex verifies its own work.
  For an authorized commit, use the [staged verification instructions](.agents/standards/automated-review.md#local-test-selection)
  once in place of duplicate working-tree verification. Keep the user's default commit behavior unchanged.
- Independent reviewers are read-only. Do not run a gate inside a reviewer. Standalone review requests remain diagnostic.
  Builds, deterministic CI and earlier reviews cannot replace the independent acceptance result.

### Implementation

- Inspect current files before editing.
- Keep changes scoped.
- Prefer existing patterns over new abstractions.
- If application development work is blocked or constrained by sandboxing, NuGet/network access, file permissions, process access,
  or similar restrictions, ask for the needed access when there is a valid project reason rather than silently skipping, weakening,
  or working around the task. The project owner will usually grant reasonable access requests.
- Before adding or moving code, identify which layer owns the responsibility.
- Before editing service/job logic, identify whether the responsibility belongs to the orchestrator service, endpoint service,
  Application workflow, or Infrastructure implementation.
- After changing code, check for design drift: dependency direction, class responsibility, MVVM boundaries, service boundaries,
  and sync-policy ownership.
- Use `rg` for searching.
- Do not modify generated build output.
- Do not change C# source code during documentation-only tasks unless explicitly asked.
- Run `dotnet build AegisSync.slnx` after meaningful code changes.
- Run relevant tests after meaningful code changes.
- For command-line builds/tests, prefer `-nodeReuse:false` to avoid leaving idle MSBuild worker processes behind on the developer machine.
- Documentation-only changes do not require a build unless source or project files changed.
- For documentation-only changes, check cross-references, filenames, and terminology for consistency.

If the app or service locks output DLLs, stop the relevant process or build to a temporary output directory:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

## Implementation Plans

Follow [AegisSync’s plan locations](.agents/skills/plan-runner/references/project-guidance.md#plan-location-and-moves)
when working with persistent plans. Use the [plan-runner skill](.agents/skills/plan-runner/SKILL.md) to select, execute,
and verify staged work, including its decision preflight.

## Service and job safety checklist

Before accepting changes that touch transfer, staging, endpoint work, verification, finalization, or resume behavior, check:

- Can the endpoint accidentally process an incomplete payload?
- Is endpoint work authorized by the trusted-orchestrator/pairing mechanism before local endpoint operations?
- If optional restricted-path mode is enabled, are paths checked against that policy before local endpoint operations?
- Are suspicious mass-change plans blocked or escalated before execution?
- Is finalization blocked when checksum verification fails?
- Are failed payloads moved or recorded in a structured failed area?
- Are failed orchestrator submissions moved or recorded as failed job artifacts / failed-submissions
  records instead of remaining active `.processing.json` claims?
- Can a service restart recover current job/action state?
- Are completed/failed result artifacts durable and inspectable?
- Is cleanup conservative and reportable?
- Are cancellation and interruption states explicit?
- Are per-file errors recorded without unnecessarily aborting the whole job?

## Git and workspace rules

- Check `git status --short` before editing and before summarizing.
- Treat modified, deleted, or untracked files you did not create as user work.
- Do not revert user work.
- Do not run `git reset --hard`, `git checkout --`, `git clean -fdx`, broad `Remove-Item -Recurse`, or similar destructive
  commands unless explicitly asked.
- Do not delete `bin/`, `obj/`, generated reports, manifests, job folders, staging folders, failed payload folders, or
  abandoned payload folders unless explicitly approved.
- Do not commit unless the user asks.

## Output expectations

When completing work, summarize:

- what changed
- why it changed
- verification performed or skipped
- risks or follow-up work, if any
