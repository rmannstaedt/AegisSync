# Project Guidance: AegisSync UI Review

## Applicability

Apply this file only when the current repository is AegisSync, such as when `AegisSync.slnx`, `docs/AegisSync-UIBehaviour.md`, or AegisSync-specific AGENTS guidance is present.

If the repository is not AegisSync, ignore this file and use the generic ui-review workflow.

## Read Routing

For AegisSync UI review, consider:

- `AGENTS.md`
- `README.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/AegisSync-UIConcept.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SafetyRequirements.md` and `docs/AegisSync-SystemArchitecture.md` when trust, endpoint, service, runtime, or permission scope is visible
- `.agents/standards/ui-design-standards.md`
- `.agents/standards/ui-mechanics.md`
- `.agents/standards/coding-standards.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/service-and-job-design.md` when UI controls or observes service, job, endpoint, scheduler, or background work

## AegisSync UI Lens

AegisSync is a WPF/MVVM product. The UI is a control surface: it manages user intent and displays status, but it must not perform long-running transfer, hashing, verification, finalization, durable job execution, or resume logic.

Pay special attention to profile editing, folder-pair editing, plan-review grids, filtering, action approval/skipping, progress display, report viewing, retained Review-plan state, and truthful distinction between copy, verification, finalization, skip, fail, pending, cancellation, and completion.
