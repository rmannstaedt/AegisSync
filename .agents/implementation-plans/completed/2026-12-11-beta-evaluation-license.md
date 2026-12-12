# Implementation Plan for the AegisSync Beta Evaluation License

Status: Completed
Created: 2026-12-11
Last updated: 2026-12-11
Owner/context: Franz Ruben Mannstaedt / AegisSync
Plan file: `.agents/implementation-plans/completed/2026-12-11-beta-evaluation-license.md`

## Goal and decisions

Add the first tracked AegisSync project license. Ruben chose to permit individuals to evaluate an
authorized beta build for personal, noncommercial purposes. Commercial use and redistribution
require his written permission. The terms apply to the materials covered by his existing copyright
notice. Third-party components retain their own license terms.

The root `LICENSE` will supply the terms to the repository, build and publish outputs, NuGet
packages, and the offline About dialog. The change concerns the license and its presentation.
Release or distribution to recipients is a separate action.

Related project guidance includes `AGENTS.md`, `README.md`, `docs/PROJECT-GUIDE.md`, and
`docs/AegisSync-UIBehaviour.md`. The implementation-plan, UI-review, and documentation-refresh
skills apply. The licensing decision is resolved.

## Implementation and verification

- Add the proprietary beta evaluation terms, shared MSBuild delivery, and the About dialog link.
  Keep the existing About version and attribution. Put UI mechanics in the WPF presentation host.
- Document the grant and where readers can find the complete terms. Keep a single source file so
  the copies cannot drift. Verify the root, published, packed, and displayed text match.
- Build the .NET 11 solution and run the test suite. Exercise the license link in an isolated WPF
  test and inspect a local publish output and NuGet package. Update or roll back the file and its
  consumers together if verification fails.

## Final User Test Instructions

Post-completion user test: mandatory.

1. Launch the rebuilt WPF application and choose **About AegisSync** from the gear menu.
2. Select **View license** with the mouse or keyboard. The dialog displays the complete beta
   evaluation terms and supports selecting and copying the text.
3. Check that the About version matches the build and that the delivered folder contains `LICENSE`.
   Close About when finished. The check needs no changes to service or job data.

## Completion log

- 2026-12-11: Ruben selected personal beta evaluation with commercial rights reserved.
- 2026-12-11: Added the repository license, the shared build and package entries, and the offline
  About link. `dotnet build AegisSync.slnx -nodeReuse:false -m:1` passed with zero warnings.
  The full suite passed with 1,018 tests and four existing skips. The WPF test invokes the About
  hyperlink and compares the revealed terms with the build output. The WPF publish folder and
  the CLI, Orchestrator, and endpoint builds contain the exact repository license. The local
  AegisSync.Domain NuGet package contains the same file and references it in its license metadata.
