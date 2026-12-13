# Left-to-right mirror

**Status** Active  
**Created and updated** 2026-12-13  
**Related work** Phase 10.5 in [AegisSync-ImplementationPlan.md](../../../docs/AegisSync-ImplementationPlan.md)

## Goal and current behavior

Add a reviewed left-to-right mirror for folder pairs. A completed mirror should have the same in-scope relative files, file contents, and directory structure on the right as on the left. The left remains authoritative.

Before this change, the 0.93 beta run `6fea45b672fe0ff93960f2f080636fb1` for `Sync test 2` completed with 21 `Report / MissingLeft` entries. The saved pairs use `ReportOnly`. `OneWayLeftToRightPlanGenerator` mapped right-only entries to Report, and the preparation director used `ReportOnly` when it built a pair. The existing `DeletePolicy` enum names removal policies, but the reviewed action set and signed endpoint protocol had no mirror removal operation. The scan provided file inventory, so matching empty directories also requires a directory inventory.

New left-to-right folder pairs in the desktop app start with **Mirror**. **Keep** preserves and reports right-only items. Saved definitions load their recorded policy. The operator approves the removal rows in Review. Keep-both conflict processing, two-way synchronization, ACL synchronization, and unattended cleanup of recovered files are outside this work.

## Decision

Franz Ruben Mannstaedt chose permanent removal with the destination Windows Recycle Bin preferred when available. Run in the existing Review dialog approves the exact included removal actions. Review presents the removal count, possible permanent deletion, and applicable safety findings on that same screen.

## Ownership and safety

- Domain represents the policy, reviewed actions, and required evidence. Orchestrator owns inventory completeness, mirror planning, safety assessment, approval binding, and outcome aggregation. FIREBIRD observes the left. AEGIS alone commits changes on the right. Presentation and CLI expose the decisions and status.
- A missing, inaccessible, cancelled, or incomplete scan gives no basis for removal. A valid scan of an intentionally empty source is distinct and can proceed only with explicit approval of the resulting mass-removal plan. Recheck source absence and destination identity near execution. A reappearing source path, replaced destination object, or unverifiable observation requires fresh preparation or a truthful blocked result.
- Reserve removal targets and, where applicable, recovery paths as writes even for removal-only plans. Check canonical ownership across folder pairs, staging, active jobs, and endpoint path mappings. Use the existing endpoint-local path and identity checks. Include only precise reviewed paths and remove directories only when empty. Block a pair when a file and directory occupy the same relative path across the two sides.
- Persist and sign endpoint requests before publication. Bind each request to the approved plan, its preconditions, and its operation identity. Keep result and recovery evidence through restart. Recognize completion only from attributable durable evidence and preserve ambiguous outcomes for inspection. Keep existing copies on their normal checksum-before-finalization path.
- Treat ordinary Fast comparison as a size-and-timestamp comparison. Provide a checksum-based basis for any claim that a completed mirror matches file contents. Reports distinguish copied, removed, recovered, skipped, pending, and failed actions. Report-only success describes completed reporting.

## Stages

1. **Decision and preparation contract**. Record the chosen policy and the scope of equality. Carry the explicit folder-pair mirror policy through profile storage, preparation, UI and revision binding. Define the directory inventory representation and its validation. Characterize existing copy/update behavior and older saved plan interpretation before changing readers. Gate implementation on the policy choice.
2. **Planner, Review, and admission**. Generate the selected first-class actions from authoritative complete inventory. Cover right-only files, empty directory differences, and file/directory conflicts. Expose action counts, exclusions, and specific approval in Review. Extend suspicious mass-change policy and canonical write reservations, including removal-only jobs. Keep operation dispatch blocked until endpoint execution and recovery are verified. Test forged or stale approval, incomplete observation, intentional empty source, and overlapping physical roots. The rollback point is the existing copy/update admission path.
3. **Endpoint execution and recovery**. Add the signed removal operation and endpoint result projection. Revalidate exact source absence and destination preconditions, use pinned destination-local paths, and persist the removal intent before mutation. Verify request rejection for unsupported endpoints, unsigned work, changed objects, and stale evidence. Test interruption before mutation and after mutation but before result publication, cancellation, retry, and a removal-only run. Hold release until every recovery case has attributable results.
4. **Verification and documentation**. Exercise the normal profile, Prepare, Review, approve, run, and reopen report workflow with real local services and disposable files. Check original copy/update behavior, mixed copy/removal, recovered run status, and meaningful status when a row is left unapproved. Run a focused architecture, code, and UI review, then update the formal requirements, roadmap, workflow, and safety/recovery docs. Run `dotnet build AegisSync.slnx -nodeReuse:false` and the relevant service, infrastructure, presentation, and CLI tests.

## Final User Test Instructions

Manual acceptance after implementation is pending. From the AegisSync checkout, build and launch the documented test stack with fresh binaries. In a disposable pair, copy a few files left to right, then remove a file and an empty directory on the left and change another file. Enable mirroring, prepare again, and check that Review identifies and differentiates the precise removal and copy entries. Skip one removal once to confirm it is retained and reflected in the result. Prepare again, approve the remaining work, and confirm filenames, file hashes, and directory structure agree across the test trees. For a recycled file, inspect the holding path in the report. Restore it there through the AEGIS Windows account, then check its content and compare it with the original right-side path in the report. Repeat with a healthy empty left root and with a deliberately unavailable test source to check the different outcomes. Keep the approved plan and report for acceptance. Clean up only the directories created for the test.

## Runner state

Stages 1 through 3 are implemented. The saved per-pair option, exact review and safety approval, canonical reservations, and signed FIREBIRD and AEGIS operations are in place. AEGIS journals the verified holding identity and records whether Windows recycled the file or permanent deletion was needed. Empty right-only directories are removed nonrecursively.

Stage 4 automated verification is complete. The Release solution build succeeded with zero warnings and errors. The standard suite passed 1,166 tests with six opt-in skips. The focused run verified actual Windows recycling in mixed and empty-source local runs, blocked approval omission, and preserved changed destination bytes. The restart tests recovered a held file and preserved a replacement that appeared at the original destination. The PDF user guide now includes the mirror walkthrough, and the formal safety and recovery docs describe the holding location and interrupted outcomes.

Live acceptance on the target drives or hosts, including the no-Recycle-Bin fallback on its target storage, is pending. Keep the plan active for that acceptance.
