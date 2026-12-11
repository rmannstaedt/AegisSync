# Project Guidance: AegisSync Architecture Review

## Applicability

Apply this file only when the current repository is AegisSync, such as when `AegisSync.slnx`, `docs/AegisSync-Design.md`, or AegisSync-specific AGENTS guidance is present.

If the repository is not AegisSync, ignore this file and use the generic architecture-review workflow.

## Read Routing

For broad architecture work, consider:

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-NumberedRules-Index.md`
- `docs/AegisSync-BusinessRules.md`
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-QualityRequirements.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/AegisSync-CliReference.md` when CLI behavior is involved
- `.ai/context/architecture.md`, `.ai/context/decisions.md`, `.ai/context/progress.md`, and `.ai/context/HANDOFF.md` when present
- `.ai/standards/architecture-principles.md`
- `.ai/standards/coding-standards.md`
- `.ai/standards/persistence-and-artifacts.md`
- `.ai/standards/service-and-job-design.md`
- `.ai/standards/ui-design-standards.md` and `.ai/standards/ui-mechanics.md` when UI is involved

## AegisSync Architecture Lens

Preserve Clean/Layered Architecture, SOLID design principles, MVVM boundaries, and the UI -> Orchestrator -> Endpoint topology.

Treat sync safety as architecture, not only implementation detail: plan review before execution, endpoint trust, restricted-path policy when enabled, checksum proof, staging/finalization ordering, resumability, failed-artifact truthfulness, and conservative destructive-action handling.

When reviewing services or endpoint work, distinguish orchestrator policy ownership from endpoint-local execution and verification responsibilities.
