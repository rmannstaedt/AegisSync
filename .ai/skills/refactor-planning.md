# Skill: Refactor Planning

Use this skill before making structural changes or moving responsibilities.

## Goal

Plan the smallest safe refactor that improves ownership, testability, or clarity without changing behaviour unless explicitly requested.

## Read first

- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-SystemArchitecture.md` when service/runtime code is involved
- relevant rule catalogs
- relevant source and test files
- `.ai/standards/architecture-principles.md`

## Planning steps

1. State the current responsibility problem.
2. Identify the layer that should own the responsibility.
3. List affected files/classes.
4. Define the intended behaviour-preserving boundary.
5. Propose small steps, each buildable/testable where possible.
6. Identify tests to add or update.
7. Identify docs that need refresh.
8. Call out risks and rollback points.

## Output

Provide:

- recommended plan;
- alternatives considered;
- smallest first step;
- verification strategy;
- documentation impact.

Do not edit code during planning unless explicitly asked.
