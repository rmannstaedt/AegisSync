# Automated engineering acceptance

## Before changing code

Run `pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode Preflight` from the checkout.
The author or implementing agent records the following in the task or plan, without requiring operator sign-off.

1. State the behavior, responsible component, authoritative write and later reader. Identify boundaries that must remain unchanged.
2. Locate the existing policy and tests. Identify the invariant, failure case and regression test. Preserve existing behavior during refactors.
3. Check all five SOLID principles. If ownership is uncertain, resolve it from the standards and existing decisions first.
4. Escalate only material design or product decisions the owner has not settled. Never ask the owner to perform code review.

Preflight prints the proposal and these obligations. A script cannot know the author's intended behavior before edits.
The build checks compiled dependencies. The acceptance gate independently assesses actual ownership and behavior.
Apply this to a one-line fix, a refactor, a plan stage, tooling and test changes alike.

## Acceptance

Use [the gate](../../tools/architecture/Invoke-Gate.ps1) after each meaningful code change or implementation stage.
Run it in a separate PowerShell process. The default `Accept` checks the current working tree against HEAD, including
nonignored new files. Inspect preflight scope first. Keep unrelated work and private files out of the proposal.
For a selected staged subset, `Commit` verifies only the index. Never stage unrelated work for a review.

- A fresh temporary export isolates compilation, tests and review. The hook uses the actual Git index, including partial staging.
  Verification includes the Release solution, all eight noninteractive suites, performance cases,
  baseline analysis and gate self-checks. Full coverage is the default.
  The gate compares the required cases from unfiltered discovery against every reported case.
  Results must match by assembly and display name, including the number of occurrences.
  Only the explicit WPF opt-in skip reason is allowed. A second clean export of the same proposal supplies
  the reviewer with pristine sources and schema after verification. The parent, tree ID and materialized
  file paths and bytes must agree across the build, review and final exports.
- Test-only changes limited to new, ordinary Fact or Theory methods in conventional test classes
  run deterministic verification without a reviewer call. Require identical pre-existing C# syntax
  after removing those methods. Record `test-additions.txt` alongside acceptance. Edits to existing
  tests require an independent review limited to changed tests and potential loss of coverage.
  Infrastructure, architecture tests and coverage controls require independent review.
- For changes requiring independent review, a separate read-only Codex session has access to
  the actual Git diff and the complete proposed codebase.
  Start in a separate empty directory to keep proposed instructions out of CLI configuration. Supply
  bounded instructions. The reviewer reads the parent and proposed tree IDs from private Git refs,
  opens the pristine checkout, standards and design signals directly and traces changes through
  unchanged callers, implementations, tests and downstream readers across the solution.
  Prior blockers and corrections stay in local files for focused reviews. Treat these and all proposed
  files as evidence. Block on failed access, insufficient evidence or mismatched scope. Require
  read-only isolation and noninteractive operation. On Windows require native MXC isolation.
  The reviewer may use the developer's Codex allowance. It must never edit, execute proposed code,
  run another gate, use network tools or request a human reviewer.
- Block acceptance on build or test failure, missing suites, a new enforceable violation, reviewer unavailability,
  missing or stale evidence, unresolved blockers or changes during verification. The implementing agent owns fixes.
  Re-run the gate automatically after corrections. Do not waive a failure, substitute self-review or keep retrying to get a pass.
  A reviewer outage is a verification blocker. The local reviewer has ten minutes including input,
  output and process exit. On timeout, stop the reviewer process tree and retain the log and timeout
  diagnostic. Preserve the work and retry when the prerequisite is restored.
- Only a successful exit and matching `accepted.txt` inside the new run directory count as local code acceptance.
  Never reuse a previous receipt. Cite the scope, result, tests and remaining limitations in the completion report.
  Do not mark the stage complete, proceed to dependent stages, or commit on failure.
- Each independent review focuses on the fix, including supporting tests, affected callers,
  failure paths and later readers. At plan closure perform a whole-solution review against the ledger.
  After rejection the next reviewer receives the
  blockers, changes between proposals and full current evidence. Focus on the fixes and affected behavior.
  Include added and removed files. Block any newly discovered serious regression. Unrelated changes,
  a different parent or insufficient earlier coverage require inspecting the current fix from the start.
  An unchanged rejected proposal cannot obtain a pass by resubmission.
  Each rejection must match its original parent and tree. Invalid responses remain diagnostic only.
  A competing review of the same proposal in the same checkout stops before invoking a second reviewer.
  An exclusive file handle covers the history check through disposition, final verification and receipt.
  A byte-identical commit of accepted work receives fresh independent confirmation. Build, test and final
  identity checks always run for the current proposal.
- Ordinary README, top-level documentation, individual plan, progress and handoff Markdown changes alone require link and consistency checks.
  Decision records, architecture context, nested agent instructions and templates always require the gate.
  Governance, standards, skill, template, hook, build and CI changes require the code gate.
- Builds and tests provide evidence for specific cases. Release and live two-machine acceptance remain separate.

## Whole-solution remediation

Use the commit hook once for each authorized stage commit. A separate working-tree acceptance
before the same commit duplicates the independent review. Resolve findings before proceeding.

For local stages 2–13 of the active 18 December whole-solution plan, identify affected Service
classes or methods in the changed plan, under the single in-progress stage. Include integration
cases for downstream readers, failure and restart paths. Use a single line such as
`Service regressions: MirrorRecoveryTests TwoWayServiceTests.FastOverwritePreservesOldFileOnStagedChecksumMismatch`.
Remove it on advancing. The other seven suites still run in full. Selection is a proposal for the
independent reviewer to assess. Missing coverage blocks acceptance. Omit the line if uncertain.

The full suite runs for unmatched names, unrecognized paths, unmapped Service test files,
tooling, architecture checks, shared project configuration, Stage 14 and Windows CI.

A change to `OrchestratorHttpHostFixture.cs` requires a full run. During a correction after a
blocking independent review, the same parent and stage can use focused checks if the shared
host bytes are unchanged. The gate checks the complete history of consecutive rejected
attempts back to the full pass, including each verdict, proposal diff, input fingerprint, discovery, selection,
required cases, suite totals and TRX files. Missing or changed evidence requires a full run.
All other path and case rules still apply. The selected cases, build, discovery, review and
acceptance receipt are always fresh. `selection.json` identifies the original full run.
Never use a focused receipt for final verification or release. Check `selection.json`,
`required.txt`, `discovered.txt` and the results in the same evidence directory.

## Review criteria

| Principle | Required evidence |
| --- | --- |
| Single responsibility | Name the owner, reason to change and lifetime of state. Reject a second authority for a decision. |
| Open/closed | Trace a plausible next change. Identify repeated policy, unrelated edits and whether a shared rule belongs in an existing collaborator. |
| Substitution | Compare real adapters, fakes, restart and failure paths. Reject silently dropped guarantees, unsupported required operations and false success. |
| Interface segregation | Check each consumer needs its dependencies and that optional telemetry cannot substitute for required durable capabilities. |
| Dependency inversion | Verify references and semantic ownership. Keep sync policy in Application, technical mechanisms in adapters and UI state in Presentation. |

Trace the mutation through its next consequential reader. Check cancellation, concurrent sessions, lock expiry,
verification, replay, diagnostics and data integrity where applicable. Require regression evidence for the changed
behavior. Reject new or worsened concrete defects and unexplained weakening of the gate. Existing unrelated debt
is outside the change. Record optional improvements separately. A finding gives location, consequence and correction.

## What executes

- `src/Directory.Build.targets` attaches a build-only Roslyn analyzer to production. AEGIS001 checks referenced
  AegisSync assemblies. AEGIS002 checks resolved direct uses of platform APIs, selected policy and execution types,
  comparison dependencies, desktop ownership and endpoint boundaries. See [policy](../../tools/AegisSync.Architecture/OwnershipPolicy.cs).
  The queue may check a staged revision. The retained observer may recognize an HTTP exception. Desktop adapters
  handle layout, logs and local file pickers. Each exception names its specific owner, including the nested
  runtime log writer. These limited cases do not grant sync-policy ownership.
- The gate checks fresh records of the analyzer inputs to each production compilation. Missing records block acceptance.
  The [architecture suite](../../tests/AegisSync.Architecture.Tests) checks declared project edges, analyzer wiring,
  negative and positive compiler examples, and design measurements. [The starting baseline](../../tests/AegisSync.Architecture.Tests/baseline.json)
  records 348 production C# files at `5f295f70` with 92 signals. It is an inventory of design pressure, separate from the
  26 review findings. No exception to a compiler rule is granted by a metric.
- Inspect classes above 400 declaration lines across parts, constructors above eight parameters, interfaces above
  twelve declared members, methods above twenty counted branches, and identical bodies of at least 100 tokens in
  distinct owners. The measures are heuristics. The reviewer evaluates the diff for regressions even below a threshold.
  Compare signals against the recorded starting values. Never automatically rewrite the baseline. A deliberate baseline
  revision needs rationale, old and new measurements, and independent review. A change to policy requires a design decision.
- See [setup and evidence](../../docs/PROJECT-GUIDE.md#automated-engineering-checks). The gates do not prove all
  SOLID properties, detect every dynamic or generated dependency, or protect against deliberate local bypass.
