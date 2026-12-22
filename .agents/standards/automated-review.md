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

Codex uses [the gate](../../tools/architecture/Invoke-Gate.ps1) after each meaningful code change or implementation stage.
Ordinary Git and Visual Studio commits are checkpoints and run no AegisSync verification.
Windows CI still checks pushes and pull requests. Codex remains responsible for verifying its work.
Run it in a separate PowerShell process. The default `Accept` checks the current working tree against HEAD, including
nonignored new files. Inspect preflight scope first. Keep unrelated work and private files out of the proposal.
For a selected staged subset, `Commit` verifies only the index. Never stage unrelated work for a review.

- A fresh temporary export isolates compilation, tests and review. The hook uses the actual Git index, including partial staging.
  Code verification builds the Release solution and checks analyzer receipts, architecture tests and gate self-checks.
  Local runs normally select affected suites. Full runs include all eight noninteractive suites and performance cases.
  The gate discovers all suites without filters and compares the selected cases against every reported case.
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
- Documentation-only proposals stop after link and consistency checks, before build, test discovery or
  independent code review. This includes the README, Markdown under `docs/`, the four context records
  (including `decisions.md` and `architecture.md`), the plan index, individual plans, archived phase notes,
  guide PDFs, screenshots and plain solution entries for those documents.
  Check simple local links and Markdown headings across these pages, including unchanged pages
  that link to a removed document. Check solution references to Markdown and PDF files.
  The installer and the gate share [the guide list](../../installer/guides.json). The gate checks
  the required PDFs and their headers, plus the matching setup entries and shortcuts.
  Agent instructions (including nested `AGENTS.md` and `SKILL.md`), standards, skills, templates,
  hooks, build and CI changes still require code verification.
- Builds and tests provide evidence for specific cases. Release and live two-machine acceptance remain separate.

## Local test selection

When authorized to commit its work, Codex verifies the staged proposal once. Use
`pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode Commit` before committing,
or opt into the configured hook by setting `AEGISSYNC_VERIFY_COMMIT=1` for that Git process only.
Check the fresh receipt against the actual parent and tree for code changes. A separate working-tree
acceptance of the same proposal duplicates the independent review. Never set the opt-in persistently.

- Changes confined to a recognized desktop, CLI, infrastructure or service project select its
  affected suites, including known downstream consumers. Changes confined to a test project
  select that suite. Architecture tests run in both cases. Keep the suite mapping in
  `tools/architecture/Verification.ps1` aligned with changes in project dependencies.
- A version-only edit to `Directory.Build.props` may change the values of `Version`,
  `AssemblyVersion`, `FileVersion` and `InformationalVersion`. The gate compares the rest of the
  file against the parent. It checks compiled versions and package metadata for the desktop,
  CLI, Orchestrator and both endpoint projects, and runs the CLI, desktop and architecture suites.
- The Inno definition, guide manifest, installer build and service configuration scripts and three role templates
  select the CLI, desktop and architecture suites. The gate checks script syntax, template identities,
  blank pairing keys and literal repository sources without running setup. These checks leave
  installed-service verification and release testing separate. Project and configuration changes
  still require full coverage.
- Core Application and Domain changes, shared build or test configuration, the shared Service host,
  gate changes and unrecognized paths require all suites. Mixed changes take the broadest required
  coverage. Windows CI compares the whole push or PR merge with its base. Only a clean, known
  documentation-only range qualifies for the shortcut. Other CI runs and final integration run all
  suites. Use `-FullSuite` for an explicit integrated check
  or set `AEGISSYNC_GATE_FULL_SUITE=1` for the pre-commit invocation when more coverage is needed.

Inspect `selection.json`, `required.txt`, `discovered.txt` and the results in the same evidence directory.
`version-check.json` records compiled metadata when the gate detects a version-only property edit.
The independent reviewer can block acceptance if the selected scope misses affected behavior.

## Whole-solution remediation

The completed 18 December remediation plan used an explicit `Service regressions:` line under
one in-progress intermediate stage. That historical route runs the other seven suites in full.
Its shared-host retry requires a matching, verified full run in the consecutive rejection history.
Closing that plan with code changes requires all suites and independent whole-solution review.
Editing the completed plan on its own follows the documentation rule.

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
