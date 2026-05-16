# Skill: Architecture Review

Use this skill to review layering, ownership, runtime topology, design drift, and maintainability.

## Read first

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-BusinessRules.md`
- `docs/AegisSync-SafetyRequirements.md`
- `.ai/context/architecture.md`
- `.ai/standards/architecture-principles.md`

## Review focus

Check whether the change preserves:

- Clean/Layered Architecture.
- Domain purity.
- Application ownership of workflow and sync policy.
- Infrastructure as implementation, not policy owner.
- Presentation as UI state and commands, not backend execution.
- Service topology: UI control surface, FIREBIRD master, AEGIS endpoint.
- Staged workflow and plan-before-execution model.
- Endpoint allowlists and no arbitrary remote execution.
- Verification/finalization safety.

## Output format

Report:

1. Overall verdict.
2. Strengths.
3. Risks or drift findings, grouped by severity.
4. Affected files or areas.
5. Suggested smallest safe changes.
6. Relevant rule IDs when useful.

Do not rewrite architecture as part of review unless explicitly asked.
