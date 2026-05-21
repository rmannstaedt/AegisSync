# CLAUDE.md

This file is the required entry point for Claude Code when working in the AegisSync repository.

AegisSync is a Windows-based verified file synchronization system. It creates visible, reviewable, resumable,
and verifiable synchronization jobs so copied files can be trusted after transfer.

The first real-world target is synchronization between FIREBIRD and AEGIS for very large file sets,
including multi-terabyte collections where ordinary network-based verification is too slow or unreliable.

## Working posture

Be careful, explicit, and calm. AegisSync handles user files, backup-like workflows, long-running jobs,
and trust-sensitive verification. Optimize for correctness, auditability, resumability, and safety over cleverness.

Default behavior:

- Keep Clean/Layered Architecture, SOLID design principles, and MVVM in mind for every code change, including small ones.
- Read relevant context before editing.
- Inspect existing code before proposing structure.
- Keep changes scoped to the user's request.
- Preserve user changes you did not make.
- Prefer existing patterns over new abstractions.
- Ask only when the next step is genuinely ambiguous or risky.
- Make steady progress when the request is clear.
- Verify changes with the narrowest useful build or test command.

Do not:

- Revert, overwrite, or clean up changes you did not make unless explicitly asked.
- Use destructive git or filesystem commands without explicit user approval.
- Modify generated build output.
- Make broad architectural rewrites as part of a narrow task.
- Treat documentation as optional when code affects runtime behavior.
- Add sync behavior that weakens the safety model.

## Repository shape

The repository is partway through the staged implementation plan. Phases 0–5 are implemented;
later phases introduce additional projects. Do not assume all planned projects already exist —
check before referencing one.

Currently present:

- `src/AegisSync.Domain/`
- `src/AegisSync.Application/`
- `src/AegisSync.Infrastructure/`
- `src/AegisSync.Cli/`
- `tests/AegisSync.Domain.Tests/`
- `tests/AegisSync.Application.Tests/`
- `tests/AegisSync.Infrastructure.Tests/`

Not yet created (introduced in later phases of `docs/AegisSync-ImplementationPlan.md`):

- `src/AegisSync.Service/` — master/endpoint service host (Phase 6)
- `src/AegisSync.Presentation/` — WPF-free ViewModels (Phase 8)
- `src/AegisSync.Presentation.Wpf/` — WPF executable and composition root (Phase 8)
- `tests/AegisSync.Service.Tests/` — added in Phase 7
- `tests/AegisSync.Presentation.Tests/` — added in Phase 8

If a requested change requires introducing additional structure, do it incrementally and keep
the first implementation small, buildable, and aligned with the documented architecture.

Ignore `.claude/worktrees/` unless the user explicitly asks you to inspect or operate on Claude Code worktrees.

## Read first

Always read enough context to preserve the project's design principles. Even small code changes should be checked against
Clean/Layered Architecture, SOLID design principles, MVVM boundaries, and the AegisSync safety model.

For most code tasks, read:

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/Claude-Code-Operating-Reference.md`
- the directly relevant source and test files

For architecture, workflow, safety, persistence, service, endpoint, UI-boundary, or documentation changes, also read:

- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-NumberedRules-Index.md`
- `docs/AegisSync-BusinessRules.md`
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-QualityRequirements.md`
- `docs/AegisSync-UIBehaviour.md`

For CLI-affecting changes (new commands, options, exit codes, artifact formats, or behaviour visible from `aegissync`), also read and keep in sync:

- `docs/AegisSync-CliReference.md`

If `.ai/` exists, read relevant files there too, especially context, standards, and matching skills.
If referenced `.ai/` files do not exist, do not block; use repository docs as the source of truth.

If the task touches UI behaviour, reread the UI sections of `docs/PROJECT-GUIDE.md`, `docs/AegisSync-Design.md`,
`docs/AegisSync-Requirements.md`, and `docs/AegisSync-UIBehaviour.md`. If `.ai/standards/ui-mechanics.md` exists, read it too.

If the task touches services, jobs, endpoint communication, staging, ready markers, verification, finalization, failed payloads,
allowlists, or resumability, reread `docs/AegisSync-SystemArchitecture.md`, the service/job sections of `docs/AegisSync-Design.md`,
and `.ai/standards/service-and-job-design.md` if present.

## Core workflow

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Do not collapse this into "compare and immediately copy." Sync plans are first-class artifacts and must be reviewable before execution.

## Runtime topology

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - master role

AEGIS
  AegisSync Service - endpoint role
```

- The UI is the control surface. It must not perform long-running file transfer, hashing, verification, endpoint finalization, durable job execution, or resume logic.
- The FIREBIRD master service owns approved job execution, durable job state, transfer, resume, coordination, execution logs, and status.
- The AEGIS endpoint service owns local allowlist enforcement, endpoint-local hashing, staged payload verification, receiver-side finalization, failed payload handling, and result artifacts.

## Safety invariants

- Copy completion alone is not proof of success.
- Modified and new files must be verified by checksum by default.
- Deep verification may hash all files when requested.
- Fast compare means relative path plus file size plus modified timestamp.
- Do not add a filesize-only compare mode.
- Sync plans must be generated and reviewed before execution.
- In one-way sync, the authoritative side must not be modified.
- Deletion is never default behavior.
- Two-way sync requires stored baseline state and is not an early feature.
- Jobs are resumable at job level.
- Interrupted individual file transfers may be redone from the beginning.
- Staged payloads are not trusted until a ready marker exists.
- Ready markers must be written only after payload copy is complete and closed.
- Endpoint services process ready markers, not raw in-progress payloads.
- Receiver-side finalization requires successful destination-local checksum verification.
- Endpoint jobs must be constrained by configured path allowlists.
- The endpoint service must not support arbitrary remote command execution.
- Staging for large payloads should be on the same volume as the final destination.
- Do not rely only on `.part` suffixes because real user files may have `.part` extensions.
- Logs, manifests, plans, job state, endpoint results, and reports should be durable and inspectable.

## Architecture rules

Allowed dependency direction:

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

- Domain depends on nothing else in the solution.
- Application depends on Domain.
- Infrastructure depends on Application and Domain.
- Presentation depends on Application and Domain.
- Presentation view models should depend on Application services and abstractions, not directly on concrete Infrastructure implementations.
- CLI, service host, and WPF executable are composition/execution hosts and may reference Application, Infrastructure, and Domain.
- The WPF executable/composition root may reference Infrastructure to wire dependencies.
- Infrastructure implements Application abstractions; it must not own sync-policy decisions.
- Code-behind is acceptable only for WPF-specific view mechanics.

## Build and test commands

Use PowerShell on Windows.

```powershell
dotnet build AegisSync.slnx
dotnet test  AegisSync.slnx

# Build a single project, e.g. just the CLI:
dotnet build src\AegisSync.Cli\AegisSync.Cli.csproj
```

If an app or service process locks output files, stop the process or build to a temporary output directory:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\
```

If `dotnet build` fails because the .NET 10 SDK is unavailable, report that clearly. Do not retarget or downgrade the project merely to make a local build pass.

Documentation-only changes do not require a build unless project/source files changed. For documentation-only changes, perform consistency checks of cross-references, filenames, and terminology.

## Git and workspace rules

- Check `git status --short` before editing and before summarizing.
- Treat modified, deleted, or untracked files you did not create as user work.
- Do not revert user work.
- Do not run `git reset --hard`, `git checkout --`, `git clean -fdx`, broad `Remove-Item -Recurse`, or similar destructive commands unless explicitly asked.
- Do not delete `bin/`, `obj/`, generated reports, manifests, job folders, staging folders, failed payload folders, or abandoned payload folders unless explicitly approved.
- Do not commit unless the user asks.
- Keep commits focused if asked to commit.

## Search and inspection

Prefer:

```powershell
rg "pattern"
rg --files
```

Use targeted file reads. Avoid noisy command output and avoid scanning generated `bin/` and `obj/` unless specifically needed.

## Completion response

When finishing a task, summarize:

- What changed.
- Why it changed.
- Verification performed, or why verification was skipped.
- Any remaining risk or useful follow-up.
