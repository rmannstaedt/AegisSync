# Codex Operating Reference

`AGENTS.md` is the required entry point. This document contains longer operational guidance for Codex
and other repo-aware agents working in AegisSync.

## 1. Project character

AegisSync handles user files, backup-like workflows, long-running jobs, and trust-sensitive verification.
Optimize for correctness, auditability, resumability, and safety over cleverness.

The core workflow is:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Do not collapse this into “compare and immediately copy.” Sync plans are first-class artifacts and must be reviewable before execution.

## 2. Required posture

- Be careful, explicit, and calm.
- Read enough context before editing.
- Inspect existing code before proposing structure.
- Keep changes scoped to the request.
- Preserve user changes you did not make.
- Prefer existing patterns over new abstractions.
- Ask only when the next step is genuinely ambiguous or risky.
- Make steady progress when the request is clear.
- Explain meaningful tradeoffs briefly.
- Verify with the narrowest useful build or test command.

Do not:

- Revert or overwrite user changes unless explicitly asked.
- Use destructive git or filesystem commands without explicit approval.
- Modify generated build output.
- Make broad architectural rewrites as part of a narrow task.
- Treat documentation as optional when code affects runtime behavior.
- Add sync behavior that weakens the safety model.

## 3. Context reading

For most code tasks, read:

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- directly relevant source and test files

For architecture, workflow, safety, persistence, service, endpoint, UI-boundary, or documentation changes, also read the relevant design,
architecture, requirements, implementation-plan, and numbered-rule files.

For CLI-affecting changes, also read and keep in sync `docs/AegisSync-CliReference.md`.

If `.agents/` exists, read relevant context and standards. Use matching reusable global skills when available. If referenced `.agents/` files do not exist, use repository docs as source of truth.

## 4. Runtime topology reminder

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - master role

AEGIS
  AegisSync Service - endpoint role
```

- UI: profiles, folder pairs, compare, plan review, job approval, progress, reports.
- FIREBIRD master service: approved job execution, durable job state, transfer, resume, coordination, logs, status.
- AEGIS endpoint service: trusted-master authorization, optional restricted-path enforcement, local hashing, staged payload verification, receiver-side finalization, failed payload handling, endpoint results.

The UI must not perform long-running file transfer, hashing, verification, endpoint finalization, durable job execution, or resume logic.

## 5. Non-negotiable safety invariants

- Copy completion alone is not proof of success.
- Modified and new files are checksum-verified by default.
- Fast compare means relative path + file size + modified timestamp.
- No filesize-only compare mode.
- Sync plans are generated and reviewed before execution.
- One-way sync does not modify the authoritative side.
- Deletion is never default behavior, and destructive operations must be explicit planned actions.
- Suspicious mass-change plans must be blocked or escalated before execution, including scheduled jobs.
- Two-way sync requires stored baseline state.
- Jobs are resumable at job level.
- Interrupted individual file transfers may be redone from the beginning.
- Staged payloads are not trusted until a ready marker exists.
- Ready markers are written only after payload copy is complete and closed.
- Endpoint services process ready markers, not raw in-progress payloads.
- Receiver-side finalization requires successful destination-local checksum verification.
- Endpoint jobs require trusted-master authorization. Optional restricted-path policy may further constrain local roots when enabled.
- Endpoint services do not support arbitrary remote command execution.
- Large payload staging should be on the final destination volume.
- `.part` alone is not a safe state suffix.
- Logs, manifests, plans, job state, endpoint results, and reports are durable and inspectable.

## 6. Architecture rules

Use Clean/Layered Architecture, SOLID design principles, and MVVM for WPF.

Allowed dependency direction:

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

Layer ownership:

- Domain contains core concepts and invariants, not implementation mechanics.
- Application owns workflows, validation, sync policy, orchestration, and abstractions for external concerns.
- Infrastructure implements filesystem, hashing, persistence, reports, ready markers, endpoint stores, and OS abstractions.
- Service host owns process lifetime and composition for master/endpoint service execution.
- Presentation owns WPF ViewModels, commands, UI state, filtering, plan review state, progress display, and report-opening commands.
- CLI provides diagnostics, automation, and isolated engine workflows using Application and Infrastructure.

Presentation ViewModels should depend on Application services and abstractions, not concrete Infrastructure implementations.
The WPF executable/composition root may reference Infrastructure to wire dependencies.

## 7. Coding standards

- Target .NET 10.
- Use `net10.0` for non-Windows libraries and console projects where possible.
- Use `net10.0-windows` for WPF/Windows-specific projects.
- Do not downgrade target frameworks to pass a local build.
- Keep nullable enabled.
- Prefer small classes with one clear reason to change.
- Prefer composition over inheritance.
- Add abstractions only when they clarify ownership, isolate dependencies, or remove real duplication.
- Keep interfaces narrow and use-case focused.
- Use streaming APIs for file hashing and copying.
- Never load large file contents into memory.
- Use cancellation tokens for long-running scan, copy, hash, verification, finalization, and service operations.
- Capture source metadata before and after hashing/transfer where file stability matters.
- Treat files that change during hashing or transfer as unstable and not verified.
- Keep comments selective and useful.

## 8. Artifact and persistence guidance

Prefer durable, append-friendly, inspectable artifacts:

- Profiles: JSON.
- Manifests: JSON Lines where practical.
- Plans: JSON.
- Job state: append-only JSON Lines event log plus optional compact current-state JSON.
- Endpoint jobs/results: JSON files in incoming/working/completed/failed folders.
- Reports: Markdown/HTML plus machine-readable JSON where useful.

Be conservative about changing artifact formats once real jobs may exist. If a format change is necessary, consider versioning and migration.

## 9. Transfer and endpoint checklist

For FIREBIRD-to-AEGIS transfer:

1. Master service creates/resumes a durable job from an approved plan.
2. Master service opens source file and records source metadata.
3. Master service streams source bytes to AEGIS destination-volume staging.
4. Master service computes source hash during transfer where practical.
5. Master service records source metadata again after transfer.
6. If metadata changed, the action is not verified.
7. Master service closes staged payload.
8. Master service writes temporary ready marker and atomically renames it.
9. Endpoint service claims ready marker.
10. Endpoint service validates trusted-master authorization and optional restricted-path policy.
11. Endpoint service hashes staged payload locally.
12. Endpoint service finalizes only if hash matches.
13. Endpoint service writes completed or failed result.
14. Master service reads endpoint result and updates durable job state.

## 10. UI guidance

The UI should feel like a calm operational tool.

Design priorities:

- Clear profile and folder-pair management.
- Visible compare and preflight status.
- Reviewable sync plan before execution.
- Filtering/grouping for large action lists.
- Obvious approval, skip, retry, pause, resume, and cancel flows.
- Clear warnings for deletion, overwrite, conflicts, target-only files, source changes, and verification failures.
- Progress that distinguishes copied, verified, skipped, failed, pending, and mismatched.
- Report history and easy report opening.

Implementation priorities:

- Keep UI state in ViewModels.
- Keep commands explicit.
- Do not block the UI thread with scan/copy/hash/verify work.
- Do not let WPF code-behind grow backend responsibilities.

## 11. Build and test commands

```powershell
dotnet build AegisSync.slnx
dotnet test  AegisSync.slnx

# Build a single project, e.g. just the CLI:
dotnet build src\AegisSync.Cli\AegisSync.Cli.csproj
```

If the app/service locks output DLLs:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\
```

Documentation-only changes do not require a build unless source or project files changed. They still require cross-reference, filename, and terminology checks.

## 12. Testing expectations

Focus tests first on non-UI logic:

- Path normalization.
- Folder pair validation.
- Manifest writing/reading.
- Fast compare and checksum compare.
- Plan generation and safe plan editing.
- Source-changed-during-read detection.
- Streaming hash calculation.
- Staged copy naming.
- Ready marker handling.
- Endpoint trust authorization and optional restricted-path enforcement.
- Receiver-side verification/finalization.
- Failed payload handling.
- Job state persistence and resume.
- Report summary generation.
- Two-way baseline conflict detection when implemented.

Use temporary-directory integration tests for filesystem behavior. Keep large-file tests optional and outside the default fast suite.

## 13. Git and workspace rules

- Check `git status --short` before editing and before summarizing.
- Treat modified, deleted, or untracked files you did not create as user work.
- Do not revert user work.
- Do not run `git reset --hard`, `git checkout --`, `git clean -fdx`, broad `Remove-Item -Recurse`, or similar destructive commands unless explicitly asked.
- Do not delete `bin/`, `obj/`, generated reports, manifests, job folders, staging folders, failed payload folders, or abandoned payload folders unless explicitly approved.
- Do not commit unless asked.

## 14. Completion response

When finishing a task, summarize:

- what changed;
- why it changed;
- verification performed or why it was skipped;
- remaining risk or useful follow-up.
