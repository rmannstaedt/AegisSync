# Implementation Plans

This folder contains persistent implementation plans used to continue multi-stage work across Codex sessions.

Implementation plans are not authoritative architecture documents. They describe how to move from current state
to a desired state.

Folders:

- `active/` — plans that may still be executed.
- `completed/` — plans that were implemented and retained for traceability.
- `superseded/` — plans that were replaced or abandoned.

## Runner workflow

Use [plan-runner](../../.agents/skills/plan-runner/SKILL.md) to continue or execute an existing
plan in `active/`.

The runner should:

- select one active plan;
- verify that its assumptions still match the code, tests, documentation, and git status;
- gather all foreseeable user decisions for the requested stages before implementation;
- execute one stage at a time and verify it before continuing to a dependent stage;
- resolve review checkpoints in the run and request user action for concrete blockers;
- record verification and the next stage in the plan after each stage;
- move finished plans to `completed/` and replaced plans to `superseded/` when their disposition is clear;
- update the `AegisSync.slnx` solution-folder entries when a plan moves.

Use the plan named by the user or identified by the current work. Ask which one to run if several
active plans are genuinely plausible.

## Plan shape

Active plans should normally follow `template.md`.

Each active plan should include:

- plan status;
- current or next stage;
- related docs and skills;
- open questions and decision gates;
- per-stage status;
- concrete prerequisites for the next stage;
- verification commands or manual checks;
- review stop points;
- a completion log with runner updates.

A non-trivial plan should include follow-on stages when warranted:

- `code-review` for non-trivial or high-risk code changes.
- `documentation-refresh` for durable documentation or context changes.
- `architecture-review` for ownership, dependency direction, topology, or major workflow-boundary changes.
