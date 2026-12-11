# Project Guidance: AegisSync Documentation Refresh

## Applicability

Apply this file only when the current repository is AegisSync, such as when `AegisSync.slnx`, `docs/AegisSync-Design.md`, or AegisSync-specific AGENTS guidance is present.

If the repository is not AegisSync, ignore this file and use the generic documentation-refresh workflow.

## Authoritative Documents

AegisSync uses `docs/` as the baseline source of truth. `.agents/` provides agent-oriented context, standards, handoff notes, and implementation plans. Repository skills and their references are under `.agents/skills/`.

For documentation refresh work, consider:

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-CliReference.md` for CLI-visible behavior
- `docs/AegisSync-NumberedRules-Index.md`, `docs/AegisSync-BusinessRules.md`, `docs/AegisSync-SafetyRequirements.md`, `docs/AegisSync-QualityRequirements.md`, and `docs/AegisSync-UIBehaviour.md` for rule-bearing changes
- `.agents/context/architecture.md`, `.agents/context/decisions.md`, `.agents/context/progress.md`, and `.agents/context/HANDOFF.md` when present
- `.agents/standards/*` when standards routing or rule text is affected

## AegisSync-Specific Consistency Checks

Pay special attention to documentation that describes endpoint allowlists, restricted-path policy, trusted-orchestrator signing, endpoint authorization, source proof, staged-payload verification, failed payloads, failed submissions, suspicious-batch guards, retry/resume/recovery, Review plan state, progress display, and checksum behavior.

When retained Review-plan state or progress semantics change, keep `docs/AegisSync-UIBehaviour.md` and `.agents/standards/ui-mechanics.md` aligned.

When implementation plans are completed, superseded, or moved, check `.agents/implementation-plans/active/`, `completed/`, and `superseded/` directly before describing plan state.
