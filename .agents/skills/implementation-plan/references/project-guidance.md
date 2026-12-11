# Project Guidance: AegisSync Implementation Plans

## Applicability

Apply this file only when the current repository is AegisSync, such as when `AegisSync.slnx`, `docs/AegisSync-Design.md`, or AegisSync-specific AGENTS guidance is present.

If the repository is not AegisSync, ignore this file and use the generic implementation-plan workflow.

## Plan Location And Template

AegisSync persistent implementation plans live under `.agents/implementation-plans/`.

Use:

- `.agents/implementation-plans/active/` for active plans
- `.agents/implementation-plans/completed/` for finished plans
- `.agents/implementation-plans/superseded/` for replaced or obsolete plans
- `.agents/implementation-plans/template.md` as the local plan template when present

## Read Routing

For AegisSync plans, include relevant docs and standards explicitly in the plan:

- `AGENTS.md`
- `README.md`
- `docs/PROJECT-GUIDE.md`
- relevant `docs/AegisSync-*.md` files
- `.agents/context/*` when present
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`
- `.agents/standards/persistence-and-artifacts.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/ui-design-standards.md` and `.agents/standards/ui-mechanics.md` when UI is involved

## Solution Bookkeeping

When creating, moving, completing, or superseding AegisSync implementation-plan files, update `AegisSync.slnx` so Visual Studio shows the plan in the proper `.agents/implementation-plans/...` solution folder.
