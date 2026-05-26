# Skill: Documentation Refresh

Use this skill when code, architecture, requirements, workflow, safety rules, or project structure changes require documentation updates.

## Inputs to inspect

Read the relevant subset of:

- `README.md`
- `AGENTS.md`
- `CLAUDE.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-CliReference.md` (when CLI surface, artifacts, or file formats change)
- numbered rule catalogs under `docs/`
- `.ai/context/*`
- `.ai/standards/*`

## Workflow

1. Identify what changed and which documents are authoritative for that topic.
2. Update only the docs affected by the change.
3. Preserve stable rule IDs unless the rule itself changes.
4. If a rule changes meaning, update references and explain the change.
5. Keep root files concise; move detailed guidance into `docs/` or `.ai/`.
6. Keep `.ai/context/*` current enough for future sessions.
7. Check cross-references, filenames, terminology, and duplicated statements.

## Consistency checks

Search for stale names and old filename conventions. Hyphenated filenames are the current convention;
old underscore-based documentation names and unrelated project names should not remain.

## Verification

Documentation-only changes do not require a build unless source or project files changed. They do require a consistency pass.

## Output

Summarize:

- documents changed;
- why they changed;
- consistency checks performed;
- any rule IDs added, changed, or deprecated.
