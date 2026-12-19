# Project Guidance: AegisSync Implementation Plans

## Applicability

Apply this companion when the repository has `AegisSync.slnx` at its root or contains `docs/AegisSync-Design.md`.

## Automated engineering acceptance

Define ownership, authoritative readers, regression cases and the automated acceptance command for every implementation stage.
Follow [the mandatory acceptance rules](../../../standards/automated-review.md). The implementing agent owns
corrections and re-verification. Only unresolved material design decisions go to the owner.

## Plan Location And Template

AegisSync persistent implementation plans live under `.agents/implementation-plans/`.

Use:

- `.agents/implementation-plans/active/` for active plans
- `.agents/implementation-plans/completed/` for finished plans
- `.agents/implementation-plans/superseded/` for replaced or obsolete plans
- `.agents/implementation-plans/template.md` as the local plan template when present

## Read Routing

For AegisSync plans, include relevant docs and standards explicitly in the plan:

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
