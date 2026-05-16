# Skill: Handoff Generation

Use this skill to prepare continuation context for a future session.

## Read first

- `CLAUDE.md`
- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- current git diff/status if available

## Handoff contents

Update `.ai/context/HANDOFF.md` with:

- current project state;
- recent changes;
- decisions made;
- files changed;
- build/test status;
- known risks;
- next recommended step;
- docs that must be read next time.

## Rules

- Keep it concise but complete enough for restart.
- Do not invent implementation progress.
- Distinguish completed work from proposed work.
- Include commands actually run.
- Include skipped verification and why.
