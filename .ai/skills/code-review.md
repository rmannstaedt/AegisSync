# Skill: Code Review

Use this skill to review changed code for bugs, regressions, edge cases, safety issues, and verification gaps.

## Read first

- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- relevant numbered rule catalogs
- relevant source and test files
- `.ai/standards/coding-standards.md`
- `.ai/standards/architecture-principles.md`
- `.ai/standards/service-and-job-design.md` when service/job code is involved

## Review priorities

1. Data safety and verification correctness.
2. Layer boundaries and responsibility ownership.
3. Filesystem and path correctness.
4. Endpoint allowlist enforcement.
5. Ready marker and staging correctness.
6. Resume/retry/cancellation correctness.
7. Error reporting and durable artifacts.
8. Test coverage for changed behaviour.
9. Simplicity and readability.

## AegisSync-specific checks

- Does the change weaken checksum proof?
- Can a staged payload be processed before it is complete?
- Can endpoint code touch paths outside allowlists?
- Can UI code perform backend execution work?
- Did Infrastructure start making sync-policy decisions?
- Are source-changed-during-read cases handled?
- Are per-file/action failures recorded?
- Are large files streamed rather than loaded into memory?
- Are destructive behaviours guarded by explicit approval?

## Output format

Group findings by severity:

- Critical: likely data loss, corruption, security issue, or false verification success.
- High: serious architecture drift, unsafe workflow, or likely runtime bug.
- Medium: maintainability, missing edge case, or incomplete testing.
- Low: clarity or minor improvement.

For each finding, include file/location when possible, rationale, and suggested fix.
