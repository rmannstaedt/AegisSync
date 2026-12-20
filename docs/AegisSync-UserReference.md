# AegisSync User Reference

**1.0 RC1** | Windows x64 | 19 December 2026

Keep this reference open when you need to look up a control, interpret a status or check what an action will do. If you are deciding whether to use AegisSync or setting it up for the first time, start with the [User Manual](AegisSync-UserManual.md).

- [Where to start a run](#where-to-start-a-run)
- [Saved jobs and folder pairs](#saved-jobs-and-folder-pairs)
- [Fast and deep comparison](#choose-a-comparison)
- [Review actions and filters](#read-and-change-the-plan)
- [When Review proposes a removal](#when-review-proposes-a-removal)
- [Resolve two-way differences](#resolve-two-way-differences)
- [Approve and follow a run](#approve-and-follow-a-run)
- [Set recovery, waits and sounds](#set-recovery-waits-and-sounds)
- [Check the result and read the report](#check-the-result)
- [Recover after a problem](#recover-after-a-problem)

## Where to start a run

| Where you are | Control | What happens |
| --- | --- | --- |
| Jobs | **Run** | Prepares Review with Fast comparison. |
| Jobs | **Run with deep verify** | Prepares Review with checksum comparison. |
| Review | **Run** | Approves the included changes, including overwrites and removals. |
| Review | **Close** | Discards an unsubmitted Review. An accepted run continues in the services. |

![In Selected job, the Run and Run with deep verify buttons prepare Review for the saved pairs.](screenshots/1.0-rc1/selected-job.png)

![Review shows the prepared action for hello.txt. The Run button at the bottom approves the included work.](screenshots/1.0-rc1/review-first-copy.png)

## Saved jobs and folder pairs

A job saves instructions. A run records one attempt to carry them out. A folder pair connects a left folder on FIREBIRD with a right folder on AEGIS. Those are the two fixed endpoint identities in RC1. The computer names in your paths may differ.

**Sync type** in Named jobs summarises the modes used by the job's folder pairs. **Mixed** means the job uses more than one sync type.

The Orchestrator admits one active job at a time. While that job runs, independent files or pairs in it can continue even if one file is waiting.

### Sync direction

Hover over or click the **Sync** arrow in Jobs or the job editor to see the choices. With the arrow focused, **F4** also opens the picker.

| Sync mode | What the next Review proposes |
| --- | --- |
| **Mirror left to right** | Make the right match the left. A right-only file is a proposed removal. A newer file on the right can be overwritten. |
| **Mirror right to left** | Make the left match the right. A left-only file is a proposed removal. A newer file on the left can be overwritten. |
| **Synchronise** | Compare both sides with their last verified record. Resolve differences on first use and any later conflicts. |

Review lists the specific files proposed for removal. To preserve an extra file, skip its removal for this run or copy it back in Review.

![The job editor shows the saved direction between the left and right folder fields.](screenshots/1.0-rc1/job-editor.png)

### Change a definition

![In Named jobs, select the definition before choosing Edit, Copy or Delete. Add job creates a separate definition.](screenshots/1.0-rc1/named-jobs.png)

- Choose **Edit** for the selected job, or edit the folder pairs directly in Jobs. Use **Add** for another pair. Every listed pair participates in a fresh comparison.
- To leave a pair out of one run, choose **Skip** for that pair in Review. The next run includes it again. To exclude it from future runs, use **Remove** in Jobs and save. This changes only the job instructions.
- Use paths visible to the Orchestrator. For network storage, use the exact share names supplied by your administrator. Drag a row by its handle to reorder the display. Pairs can finish in a different order.
- Use **OK** in the editor or **Save** for inline edits. **Reload** retrieves saved settings. If a colleague saved first, record your changes, reload and reconcile them.
- **Copy** starts a separate definition. Check the name and roots before saving. **Delete** removes the selected job definition after confirmation and discards its unsaved edits.

> **Coming from an earlier beta?** Check the entire pair list before starting. A pair that an earlier version marked disabled now participates. A saved one-way job can propose removals where an older version reported extra files.

## Choose a comparison

Choose how to find differences when you start the job. The choice applies to every listed pair and stays in effect when you select **Refresh** in Review. Both buttons take you to Review before anything changes.

| Choice | How to use it |
| --- | --- |
| **Run** | Uses Fast comparison. A file with the same size and modification time can be skipped even if its contents changed. |
| **Run with deep verify** | Compares SHA-256 checksums for files with the same relative path and size, even if the timestamps match. |

Fast compares relative path, size and modification time. A timestamp change can show a difference even when the contents match. Deep reads and hashes equal-size files at the same path, then leaves matching content out of the plan. A missing file or a different size already establishes a difference in either mode.

For example, if only the modification time of `hello.txt` changes after the practice copy, Fast lists it as a difference. Deep hashes the two copies and shows **No changes found** when their contents match. You can close that Review.

![Deep hashed both copies of hello.txt and found no changes. The preparation summary shows two files hashed.](screenshots/1.0-rc1/review-deep-match.png)

**Every transfer is verified with SHA-256.** The receiver checks the temporary file before putting it in place.

**Check removals carefully.** Both modes check the file’s path, size and modification time before removal. A change to the contents that preserves the size and time can go undetected. The file at that path can still be removed.

### Read the preparation result

1. Check **Preflight checks** for a wrong path, unavailable storage or a configuration problem. A blocking error must be resolved before proceeding.
2. During **Build plan**, Fast reads only metadata. Deep also reads file contents for comparison. The preparation summary shows how many files and bytes the endpoints hashed.
3. Expand **Details** to read warnings. Compare the number of prepared pairs with the number you expected. A failed pair can be omitted from an otherwise reviewable job. A two-way problem can block the whole run.
4. If access returned, choose **Refresh** and check whether the pair reappeared. If the saved paths or settings need changing, close Review, save the correction in Jobs and prepare again. Approve a partial plan only if you intend to run just the pairs shown.

> **Deep comparison still opens a plan you can run.** Close Review after inspecting differences if you only wanted to compare. For a separate checksum audit, see [CLI verify](AegisSync-CliReference.md#verify).

## Read and change the plan

Read across a row from **Left path** through **Action** to **Right path**. Before approval, **State** explains why the change was proposed. Hover over the action and paths for detail. Check the folder pair heading whenever similar filenames appear in several pairs.

| Choice | Effect |
| --- | --- |
| **Mirror left to right** | Use the left version and change the right. If the left version is absent, the result can be a removal on the right. |
| **Mirror right to left** | Use the right version and change the left. If the right version is absent, the result can be a removal on the left. |
| **Synchronise** | Ask AegisSync to compare the selected items with verified history. It can return an unresolved conflict. |
| **Skip** | Use the short horizontal bar beside the action where available. Leave the item alone for this run. Check the skipped count. |

### Apply a choice to one or more rows

1. Select the file row. Use **Ctrl** to add individual rows and **Shift** to select a range. Hover over or click an action icon on a selected row and choose a direction.
2. Wait for Review to update. Read the resulting action, especially where the chosen side is empty. The saved direction still applies to other items.
3. Use **Filter**, reason and type controls to find items. With no types checked, all types are shown. Filtering changes what you see. To exclude an action from the run, use **Skip** where available. Use **Clear filters** before checking the totals and approving.

> **A folder choice includes hidden descendants.** If a filter shows only `draft.txt` under `Album`, selecting the folder also affects `final.txt`. Select just the file row to limit the change.

### After editing files outside the app

Choose **Refresh**. Review keeps compatible choices for the same items. New differences receive the saved defaults, even inside a previously skipped folder. Recheck new rows, direction changes and removals before approving. Repeat a choice if an outage prevented it from being applied.

If Review says the copy history is incomplete, AegisSync cannot tell which version was last
shared. This can happen when a folder was replaced or a report disagrees with the
original job records. Check both sides before choosing a direction. To keep the only remaining copy,
choose the direction from the side that has the file. To leave it alone, resolve the direction
first and then choose **Skip** where available. If you restore missing job records, choose
**Refresh** to compare again.

## When Review proposes a removal

In this example, the saved direction is left to right and `extra.txt` exists only on the right. Review offers three outcomes. Approve the removal, skip it for this run, or copy it back to the left.

### Read the warning

![The red cross on extra.txt and Remove 1 show that approval would remove the right-hand file.](screenshots/1.0-rc1/review-removal.png)

**Stop here before pressing Run.** The folder arrow gives the default direction. The file row tells you what will happen to this particular file.

### Leave the file on the right

Choose the short bar next to the red cross on the `extra.txt` row. Confirm the row fades and the summary shows one skipped item and zero included. The file stays on the right for this run. The same saved Mirror job can propose its removal again on the next comparison.

![The dimmed extra.txt row and the summary show one skipped item and zero included changes.](screenshots/1.0-rc1/review-skip.png)

### Copy the file back instead

If you tried Skip, click the short bar again to include the row. Open the action choices on the **extra.txt** row, choose **Mirror right to left** and wait for Review to update.

![The left arrow on extra.txt shows the copy will come from the right. The summary shows one new copy and zero removals.](screenshots/1.0-rc1/review-copy-back.png)

Check for one new copy and no removals. Choose **Run** only if you want to make that copy. Confirm that both folders now contain `extra.txt`. The saved job still runs left to right.

## Resolve two-way differences

A **baseline** records what the scan found on each side, updated with the changes AegisSync verified. It distinguishes a new file from a deletion. Keep backups for the actual contents.

### Establish the first baseline

A first comparison in **Synchronise** needs a decision when the two sides disagree and verified history cannot settle the difference. Review shows question marks and disables Run while a conflict is open.

![The question marks on notes.txt show an unresolved difference. Run stays disabled until you choose a direction.](screenshots/1.0-rc1/review-conflict.png)

Decide which side should supply each difference. If the trees match, approve the baseline run to record the starting point without copying files. Review can use a prior verified one-way copy for that pair when the folder identities and copy evidence still agree.

After a Fast run, **Run with deep verify** starts a fresh checksum comparison. If same-size copies differ, inspect both before choosing a direction. When one copy is missing or the sizes differ, both modes compare each remaining file’s size and modification time with its previous record. An edited survivor needs a decision.

AegisSync checks both folder roots at completion without scanning the files again. If someone edits an unrelated file during Review or a transfer, the next comparison can pick up that edit.

### Work through a conflict

Suppose `notes.txt` matched at the last successful run. You edited the left copy while a colleague edited the right copy.

1. Copy both versions outside the synchronized trees. Compare their contents in an editor.
2. Choose the arrow pointing from the version you want to keep. To combine both, merge the changes yourself, save on one side and choose **Refresh**.
3. Check which file will be overwritten. Resolve every conflict. The double arrow asks AegisSync to compare both versions and can leave the conflict open. If you mean to leave an unresolved item untouched, first choose a direction, then choose **Skip** where available and verify the row is skipped.

### When one side disappears

| Situation | What to check |
| --- | --- |
| A tracked file was deleted | To restore it, copy from the surviving side toward the missing side. Choosing the missing version can delete the survivor. |
| A file was deleted on one side and edited on the other | Inspect the surviving content and explicitly choose restoration or removal. |
| A whole folder is gone | On reachable storage, Review can propose removal of the counterpart root and its contents. Restoring a child keeps the folders it needs. The saved pair remains. |
| A drive or share is offline | Restore access and refresh. Never approve a mass removal to work around an outage. |

A rename can appear as an addition and a removal. Check both paths. A failed or cancelled run leaves the previous verified baseline in place.

## Approve and follow a run

Before pressing **Run** in Review, clear the filters and check these items.

- The folder pairs match your intended paths, and you know which side receives each change.
- Every overwrite and removal is expected. Review may show a different direction for an individual file.
- The new-copy, overwrite, removal and skip counts, as well as the total data size, look right.
- Every two-way conflict has a decision, and any omitted or skipped pair is intentional.

> **Deletion can be permanent.** The receiving service tries its own Windows account's Recycle Bin. If it cannot recycle an approved file, it can permanently delete it. Empty directories are removed directly. Never rely on your desktop Recycle Bin as a backup.

A safety warning may flag many overwrites, a large data volume or a wave of new files with the same extension. If you cannot explain the pattern, close Review, check the source and consult the administrator. Pressing **Run** approves the included work and the displayed safety findings.

### If Run cannot reach the Orchestrator

Keep Review open and read the message. Once the service is available, choose **Run**
again in the same window. If the first request may have arrived, AegisSync checks that
same request so it cannot start a second copy. If the service rejected the plan, correct
the problem or choose **Refresh** before trying again.

If an earlier job's status is unknown, the Orchestrator blocks preparation, **Refresh**
and **Run**. Your current choices stay visible. Ask the administrator to restore access
to the job records. The desktop that opened a Review owns it. If another desktop is rejected,
return to the owning window or close that Review before preparing again. Closing the
owning desktop discards an unsubmitted Review. If you had
already clicked **Run**, check Jobs for an accepted run before preparing another one.

### During execution

Once the Orchestrator accepts **Run**, you can close AegisSync. The services continue working.
Return to **Jobs** to see the result, even if the run finished days ago.

| What you see | What is happening |
| --- | --- |
| Waiting or copying | A worker is waiting for resources or writing a temporary file on the receiving volume. |
| Waiting for an endpoint | After the configured delay without an update (two minutes by default), Jobs shows the endpoint and how long the Orchestrator has waited. Check the endpoint service and its connection. A long transfer can also have a quiet period. |
| Verifying... | The Orchestrator is reconciling job evidence. Keep the folders available while a worker may still have work left. |
| Finished (unverified) | All writers have stopped. The report explains which transfer evidence was missing or inconsistent. The two-way baseline stays unchanged. Review the folders before approving a new run. |
| Verifying | The receiver checks the temporary file against the expected checksum. A finished copy bar alone cannot establish success. |
| Finalizing | The receiver checks that the target still matches the approved plan and puts the verified file into place. |
| Skipped, failed or cancelled | Inspect the reason and the report. An intentional skip differs from a safety failure. |

Expand progress details to see copying and verification separately. The time estimate can change as different drives and file sizes come into play. A completion sound can also signal failure or cancellation. Read the final status.

### When a file is temporarily locked

AegisSync shows the waiting file while other files continue. If an application is listed,
check whether you have the file open. Save your changes and close it normally if appropriate.
A listed application was using the file when the wait began. It may have released it since.

By default each endpoint waits at least ten minutes per file and can keep retrying while it works
on other files in the same batch. If a lock expires, the old action can never touch that file
again. A locked file during scanning can block the folder pair so that missing data cannot
be mistaken for a deletion. After resolving the lock, start a fresh sync and review its plan.

### If you need to stop

Use **Pause** and wait for confirmation. **Resume** continues the same run. An interrupted file may start again. **Cancel** asks the workers to stop and leaves completed changes in place. Allow control requests to settle. Closing the desktop window leaves the services responsible for accepted work.

## Set recovery, waits and sounds

Open **Settings → Configuration**. New recovery and wait limits apply to new work. A job already approved keeps its limits, even while the desktop is closed.

![Configuration shows the automatic recovery limit in hours, the five wait settings in minutes and the completion sound setting.](screenshots/1.0-rc1/configuration.png)

### Automatic recovery

Enter the number of whole hours a newly approved job can be interrupted and still resume automatically. The default is **24**. Set it to **0** to disable automatic recovery. When a job makes genuine progress, a later interruption gets its own window. After an abrupt shutdown, the service uses the last reliable checkpoint. Deliberate pauses, time spent running and time away from the desktop do not count.

### Wait limits

Enter whole minutes for each wait and select **Save**.

| Setting | Default | What it controls |
| --- | ---: | --- |
| Locked file | 10 | Minimum time to retry a blocked file |
| Transfer proof or rename record | 2 | Minimum time to regain access to the evidence of a transfer |
| Job record | 2 | How long to retry access to a busy job record |
| Preparation pickup | 5 | Time for an endpoint to pick up a preparation request |
| Show stalled endpoint after | 2 | When Jobs starts showing an elapsed wait |

Zero allows immediate failure once independent work is done. A zero notice delay shows
the wait immediately. The notice never stops a job. If a transfer record stays locked,
AegisSync reports that it cannot confirm the outcome. An earlier file deadline still applies.

### Completion sounds

Clear **Play completion sounds** under **Notifications** to silence Jobs and Review. The setting persists across restarts. A sound can signal success, failure or cancellation. Use the final status to tell which occurred.

## Check the result

![The practice run shows Copy and Verify complete, Done on the file row and Run succeeded below the grid.](screenshots/1.0-rc1/copy-complete.png)

**Why does the right side still say “`<not present>`”?** The grid keeps the plan as it was before the copy. Read **State** for the outcome. Confirm the file on the receiving side and use the report for the final evidence.

Return to **Jobs** and select the run by its **Started** time. **Run details** shows recent file activity across all pairs. The **Pair** column distinguishes files with the same name. **Review plan** shows the approved actions and their outcomes. **Run again** prepares a fresh plan.

![Run details lists the verified hello.txt transfer. More opens the report options.](screenshots/1.0-rc1/run-details.png)

### Read the report

1. Choose **More → Open report**. If several pairs ran, choose the pair. **Open report folder** opens the selected run's folder in Explorer. It may require additional permissions.
2. Check terminal status, finalized files, skipped items, failures and verification mismatches. Compare the counts with the plan. A completed run can include intentional skips.
3. For removals, check whether the item was recycled, permanently removed or preserved. For two-way work, check the baseline generation. Keep the run ID from the Run details heading with the report.

## Recover after a problem

Pause new submissions while you identify the affected job. Note its **Run id**, the last visible **State** and which side was receiving the change. Preserve the surviving files and the original report.

| Symptom | Next step |
| --- | --- |
| No reply after Run | Keep Review open. Restore the Orchestrator and click **Run** again in that window. If the desktop closed, check Jobs for the original run. |
| Destination changed or checksum failed | Preserve both versions and the report. Have the administrator inspect the failed payload. Prepare a fresh plan only after the original run settles. |
| A file was removed by mistake | Stop further runs. Give the administrator the original path, holding path, receiving side and run ID. A recycled file restores to the holding path first. A permanent removal needs a backup. |
| No progress after a restart | Reopen the same run. Record the last State and time. A reachable exchange folder alone cannot prove a worker is running. |

> **Leave Clear setup alone during recovery.** It can remove history needed to investigate the run. Send only redacted details to anyone outside your administration team.

### Restore the layout

Use **Reset to default layout** in the gear menu to restore the main window, Jobs panes, splitters, and table columns. Your job edits stay in place.

### Find the version and license

Use the gear menu to open **Runtime details** or **About AegisSync**. Record the version when reporting a problem. Choose **View license** to read the Community and Professional terms offline.

![About AegisSync shows Version 1.0 RC1 and the View license link.](screenshots/1.0-rc1/about.png)

---

Original project - [AegisSync](https://github.com/rmannstaedt/AegisSync), designed and developed by Franz Ruben Mannstaedt. Copyright (c) 2026 Franz Ruben Mannstaedt.

This reference accompanies AegisSync under the [Community and Professional licenses](../LICENSE). The full terms govern use and distribution.

[User Manual](AegisSync-UserManual.md) | [Installation Guide](AegisSync-InstallationGuide.md) | [Administrator's Guide](AegisSync-AdministratorsGuide.md)
