# Project Guidance: AegisSync Implementation Plans

## Applicability

Apply this file only when the current repository is AegisSync, such as when `AegisSync.slnx`, `docs/AegisSync-Design.md`, or AegisSync-specific AGENTS guidance is present.

If the repository is not AegisSync, ignore this file and use the generic implementation-plan workflow.

## Plan Location And Template

AegisSync persistent implementation plans live under `.ai/implementation-plans/`.

Use:

- `.ai/implementation-plans/active/` for active plans
- `.ai/implementation-plans/completed/` for finished plans
- `.ai/implementation-plans/superseded/` for replaced or obsolete plans
- `.ai/implementation-plans/template.md` as the local plan template when present

## Read Routing

For AegisSync plans, include relevant docs and standards explicitly in the plan:

- `AGENTS.md`
- `README.md`
- `docs/PROJECT-GUIDE.md`
- relevant `docs/AegisSync-*.md` files
- `.ai/context/*` when present
- `.ai/standards/architecture-principles.md`
- `.ai/standards/coding-standards.md`
- `.ai/standards/persistence-and-artifacts.md`
- `.ai/standards/service-and-job-design.md`
- `.ai/standards/ui-design-standards.md` and `.ai/standards/ui-mechanics.md` when UI is involved

## Solution Bookkeeping

When creating, moving, completing, or superseding AegisSync implementation-plan files, update `AegisSync.slnx` so Visual Studio shows the plan in the proper `.ai/implementation-plans/...` solution folder.
