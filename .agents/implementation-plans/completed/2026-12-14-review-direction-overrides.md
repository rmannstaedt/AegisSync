# Review direction overrides

Implementation complete on 2026-12-14. Separate-machine acceptance is pending.
The saved job direction supplies the default. Operators can choose either direction or
two-way comparison for selected Review rows.

## Plan

1. Replace the arrow dropdown with three icons and hover labels. Keep Skip on its own button.
2. Keep normal preparation for the saved default. When the operator first selects an arrow on a one-way pair,
   prepare both endpoint inventories for that pair and retain the saved direction and Keep or Mirror
   policy as defaults for other rows. Bind the resulting plan to the saved definition and to both
   observed roots. Preserve draft choices through Refresh. Two-way comparison uses the verified
   baseline and leaves ambiguous differences for Review.
3. Use signed, destination-verified endpoint work in each chosen direction. Reserve both roots
   whenever an override can write to them. Preserve explicit approval and prior saved plans.
   Verify selective changes, skips, conflicts, receiving-side checks and reporting.
4. Run Release verification and refresh the acceptance kit and operator guidance.

## Final User Test Instructions

Use Windows x64 acceptance build `20261214T152402Z-05417054` for the desktop, Orchestrator
and both endpoints. Compare the installer SHA-256 with its sidecar before installing.
Create a saved left-to-right **Keep** pair on disposable folders. Add a left-only file, two
right-only files in a folder with an empty subfolder, and a separate left-only item to skip.

1. Open **Review**. Select the right-only folder and open its action icon. Confirm the menu
   contains only **→**, **←**, and **↔** in that order. Hover over each icon to check its label.
2. Choose **←**. Verify that the selected folder and its two files now copy to the left and
   the unselected left-only file still copies to the right. Verify that the saved job still
   defaults to left-to-right when viewed in **Jobs**.
3. Use Ctrl or Shift to select two differences and apply **↔**. In a pair with no verified
   baseline, verify that ambiguous files require a decision and **Run** waits. Choose directions
   for those files. Skip the separate left-only file with **–**.
4. Add a new left-only file, remove one of the reviewed files, and select **Refresh**.
   Check that the missing file disappears and the remaining overrides and skip persist. The
   new difference should use the saved default.
5. Select **Run**. Verify both receiving folders and inspect the completed run report for
   finalized copies and the skipped item. For an additional Mirror check use a disposable
   right-to-left Mirror pair with one destination-only file left at its default and a
   second destination-only file selected for copy-back. Confirm the removal is listed in
   Review before approving and verify the removal and reverse copy in the report.
6. Save the build ID, run IDs and reports before cleaning up the test jobs and disposable folders.

## Progress

- 2026-12-14. Confirmed the direction is a default. Removed the caret and implemented the three icon menu.
- 2026-12-14. Managed Review now derives mixed-direction actions from immutable evidence for
  both endpoints. Admission checks the saved defaults with the reviewed snapshot. Endpoint
  writes retain explicit approval, route checks and checksum verification.
- 2026-12-14. Release build passed with zero warnings and errors. The standard suite passed
  1,298 tests and six opted-in WPF checks passed. Local real-service checks verified both
  directions, Keep and Mirror defaults, preserved file and folder choices, and unresolved
  first-comparison conflicts. Packaged Windows x64 acceptance build `20261214T152402Z-05417054`.
