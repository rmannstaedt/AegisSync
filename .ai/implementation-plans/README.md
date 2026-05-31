# Implementation Plans

This folder contains persistent implementation plans used to continue multi-stage work across Codex sessions.

Implementation plans are not authoritative architecture documents. They describe how to move from current state
to a desired state.

Folders:

- `active/` — plans that may still be executed.
- `completed/` — plans that were implemented and retained for traceability.
- `superseded/` — plans that were replaced or abandoned.

Before continuing work from a plan, verify that the code, tests, documentation, and git status still match the
assumptions in the plan.

A non-trivial plan should include follow-on stages when warranted:

- `code-review` for non-trivial or high-risk code changes.
- `documentation-refresh` for durable documentation or context changes.
- `architecture-review` for ownership, dependency direction, topology, or major workflow-boundary changes.
