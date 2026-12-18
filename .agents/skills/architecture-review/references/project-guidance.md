# Project Guidance: AegisSync Architecture Review

## Applicability

Apply this companion when the repository being reviewed has `AegisSync.slnx` at its root or contains
`docs/AegisSync-Design.md`.

If the repository is not AegisSync, ignore this file and use the generic architecture-review workflow.

## Automated engineering acceptance

For the independent gate review, trace the changed ownership and adjacent consumers, including the next authoritative reader. Report new drift against the baseline. Do not start a recursive review.
Follow [the mandatory acceptance rules](../../../standards/automated-review.md). The implementing agent owns
corrections and re-verification. Only unresolved material design decisions go to the owner.

## Read Routing

For broad architecture work, consider:

- `README.md`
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
- `.agents/context/architecture.md`, `.agents/context/decisions.md`, `.agents/context/progress.md`, and `.agents/context/HANDOFF.md` when present
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`, including the
  [composition and inheritance guideline](../../../standards/coding-standards.md#composition-and-inheritance) when reviewing shared behavior or overlapping classes
- `.agents/standards/persistence-and-artifacts.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/ui-design-standards.md` and `.agents/standards/ui-mechanics.md` when UI is involved

## AegisSync Architecture Lens

Preserve Clean/Layered Architecture, SOLID design principles, MVVM boundaries, and the UI -> Orchestrator -> Endpoint topology.

Treat sync safety as architecture, not only implementation detail: plan review before execution, endpoint trust, restricted-path policy when enabled, checksum proof, staging/finalization ordering, resumability, failed-artifact truthfulness, and conservative destructive-action handling.

When reviewing services or endpoint work, distinguish orchestrator policy ownership from endpoint-local execution and verification responsibilities.
