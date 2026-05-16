# AegisSync Numbered Rules Index

This index points to stable numbered rule catalogs used by implementation, review, testing, and documentation work.

## Catalogs

| Prefix | Catalog | Purpose |
|---|---|---|
| `BR` | `AegisSync-BusinessRules.md` | Product, workflow, domain, and feature semantics. |
| `SR` | `AegisSync-SafetyRequirements.md` | File safety, endpoint safety, verification safety, staging safety, and operational safety. |
| `QR` | `AegisSync-QualityRequirements.md` | Reliability, auditability, scalability, performance, maintainability, testability, and operational quality. |
| `UI` | `AegisSync-UIBehaviour.md` | Stable UI behaviour independent of exact screen layout. |

## Usage

Use rule IDs in:

- code reviews;
- architecture reviews;
- test names and test coverage discussions;
- implementation plans;
- documentation refreshes;
- bug reports;
- AI-agent prompts and handoffs.

Examples:

```text
Does this change violate SR-STAGE-004?
Which tests cover BR-PLAN-001?
Update docs affected by UI-PLAN-003.
The implementation satisfies QR-AUDIT-002 by writing endpoint results as JSON.
```

## Source of truth

The rule catalogs summarize and stabilize the intent of the design, requirements, implementation plan, and system architecture documents. If a rule conflicts with a fuller design document, update both in the same documentation pass rather than allowing divergence.
