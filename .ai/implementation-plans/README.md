# Implementation Plans

This folder contains persistent implementation plans used to continue multi-stage work across Codex sessions.

Implementation plans are not authoritative architecture documents. They describe how to move from current state
to a desired state.

Folders:

- `active/` — plans that may still be executed.
- `completed/` — plans that were implemented and retained for traceability.
- `superseded/` — plans that were replaced or abandoned.

## Runner workflow

Use `.ai/skills/implementation-plan-runner.md` when continuing or executing an existing plan in
`active/`.

The runner should:

- select one active plan;
- verify that its assumptions still match the code, tests, documentation, and git status;
- execute one stage at a time;
- stop at open questions, failed verification, review gates, stale assumptions, or user-input gates;
- update the plan after each completed stage;
- recommend moving finished plans to `completed/` and replaced plans to `superseded/`.
- when moving a plan, update `AegisSync.slnx` solution-folder file entries so Visual Studio shows
  the file in its new implementation-plan folder.

If multiple active plans exist, the user should identify which one to run. A runner may select one
only when the user request clearly names or uniquely describes it.

Before continuing work from a plan, verify that the code, tests, documentation, and git status still match the
assumptions in the plan.

## Plan shape

Active plans should normally follow `template.md`.

Each active plan should include:

- plan status;
- current or next stage;
- related docs and skills;
- open questions and decision gates;
- per-stage status;
- whether the runner may continue automatically after a stage;
- verification commands or manual checks;
- review stop points;
- a completion log with runner updates.

A non-trivial plan should include follow-on stages when warranted:

- `code-review` for non-trivial or high-risk code changes.
- `documentation-refresh` for durable documentation or context changes.
- `architecture-review` for ownership, dependency direction, topology, or major workflow-boundary changes.
