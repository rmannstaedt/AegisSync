# AegisSync User Manual

**1.0 RC1** | Windows x64 | 22 December 2026

You come home with a new set of photos. Your editing PC has the new shoot and your archive PC has years of work, including albums you can no longer find on the editing PC. You want to bring the archive up to date and still have those older albums when you’re done.

Start with the practice job if the services are already installed. Use only disposable files until you can predict the plan, read the report and explain a proposed removal. The illustrations show RC1 practice folders. Your paths will differ.

- [Why updating a second copy gets tricky](#why-updating-a-second-copy-gets-tricky)
- [How AegisSync helps](#how-aegissync-helps)
- [Map it to your computers and folders](#map-it-to-your-computers-and-folders)
- [Get the computers ready](#get-the-computers-ready)
- [Make your first verified copy](#make-your-first-verified-copy)
- [Approve just the expected copy](#approve-just-the-expected-copy)
- [Confirm what arrived](#confirm-what-arrived)
- [See what a removal looks like](#see-what-a-removal-looks-like)
- [Bring a file back from the archive](#bring-a-file-back-from-the-archive)
- [Start using your own folders](#start-using-your-own-folders)
- [Choose a comparison](#choose-a-comparison)
- [When both PCs have edits](#when-both-pcs-have-edits)
- [Follow a run through an interruption](#follow-a-run-through-an-interruption)
- [Get unstuck](#get-unstuck)

## Why updating a second copy gets tricky

Last summer, you cleared space on your editing PC. You checked that the holiday album was safe on the archive PC and removed the local copy. Six months later, the two folders are supposed to be different. How do you update the archive without undoing that decision?

Now you’ve added Saturday’s shoot and retouched a portrait from last month. The new photos need to go to the archive. The retouched portrait should replace its earlier copy. But the album from last summer, which now lives only on the archive PC, needs to stay. All three are differences between the same two folders, and each needs a different decision.

You could compare and copy the files by hand. That gets harder when a library spans years and many folders, or when weeks have passed since the last copy. Afterward, seeing a filename in Explorer tells you where the file is. It gives you little assurance that the full copy arrived intact. You need a way to see what will change while you can still make a choice, and a way to check the result once the work is done.

<!-- figure:photos -->

### What would surprise you?

Before opening the app, say what you expect in plain language. “Add Saturday, update the portrait, leave last summer alone.” If the screen proposes anything else, pause there. You have already done the most important part of the review.

## How AegisSync helps

AegisSync compares one Windows folder with another and makes a plan you can read before it changes either folder. For the photo library, that means you can update the files that changed and leave the rest in place. You decide what to approve and can check the outcome afterward.

1. **See what will change.** In **Review**, a mirror from the editing PC to the archive PC would propose copying the new shoot, replacing the older portrait and removing the album that exists only on the archive. You can see which computer each change would affect.
2. **Choose what should happen.** Leave the new copies and the portrait update in the plan. **Skip** the removal if the album should stay on the archive PC for this run. If it belongs on both PCs, change that action to copy it back to the editing PC. Close Review if you only wanted to compare the folders.
3. **Check what arrived.** AegisSync compares a checksum from the source with one it calculates from the received copy. A checksum is a short value based on the file’s contents. If the values differ, the receiving PC holds the copy back from its final location. The report shows which files were verified and put in place, which were skipped and where anything failed.

<!-- figure:proof -->

### Choose what to keep in step

| What you want | Where to start |
| --- | --- |
| A second copy of selected folders from my editing PC | Use **Mirror** in the direction from the editing PC. Choose folders intended to contain the same files on both sides. Keep archive-only albums outside the folder you mirror. |
| Changes from either PC to reach the other | Use **Synchronise**. AegisSync records a starting point so it can later tell which side changed. When both sides change the same file, Review asks you to choose what happens. |
| A list of differences so I can decide later | Open **Review**, read the plan and close it without approving. |

> **Keep a backup that can restore older versions.** A mirror can carry an accidental deletion to the second PC if you approve it. A versioned backup lets you recover the file as it was before the deletion.

## Map it to your computers and folders

For the photo library, the decision is which folders should match. You might mirror `Current shoots` from the editing PC to the archive PC and leave `Older albums` outside the mirror. Those two `Current shoots` folders are a **folder pair**. A **job** saves the pair and the direction so you can use it again the next time you have photos to send.

Write down the two folder paths you want to use, which computer holds each folder and which way updates should go. Both Windows folders need to be reachable when you prepare and run the job. You can keep other folder pairs on the same two PCs, with their own directions.

<!-- figure:pair -->

### Match the example to your setup

The jobs screen calls the two sides **Left** and **Right**. In the photo example, the editing PC is on the left and the archive PC is on the right. You’ll use two empty practice folders on those same sides before working with photos. The desktop app opens on the **control computer**, which is also the left PC in this example. Its **Orchestrator** service coordinates runs, and a Windows service on each data computer checks and updates its files.

| Item to decide | Example and what to substitute |
| --- | --- |
| Where you will open the app | **FIREBIRD**. Use the computer that hosts your Orchestrator. |
| Left computer and folder | **FIREBIRD**, at `\\FIREBIRD\SyncData\Left`. Replace the computer and share names with the path your Orchestrator can reach. Its configured endpoint ID is `firebird`. |
| Right computer and folder | **AEGIS**, at `\\AEGIS\SyncData\Right`. Replace the computer and share names with the path your Orchestrator can reach. Its configured endpoint ID is `aegis`. |
| Which way the files should go | The practice job copies left to right. For your own job, mirror from the master or choose Synchronise if both sides can change. |

The computer names are examples. Keep the configured IDs `firebird` and `aegis` bound to the left and right roles. Ask for the paths the services use, especially if you normally open the folders through a mapped drive letter. Your personal drive mapping may be unavailable to a Windows service.

## Get the computers ready

### If someone has set it up for you

Ask your administrator for the **control computer**, your **authorized Windows account**, and **two empty practice folders** to use as Left and Right. Ask for the exact paths to enter in Jobs. Confirm both endpoints are running and that their accounts can reach the agreed folders. Then [make your first verified copy](#make-your-first-verified-copy).

### If you are setting it up yourself

This is the two-computer setup in the Installation Guide. Use either PC for the control role, with the matching endpoint installed alongside it. The steps below put control on the left PC.

1. **Install the same RC1 Windows x64 kit on both PCs.** Use a [verified download](AegisSync-InstallationGuide.md#check-the-download) or [build the kit from source](AegisSync-InstallationGuide.md#building-from-source-instead). Run Setup as administrator on both PCs. On the left, use **Custom selection** for the desktop, CLI, Orchestrator and **FIREBIRD endpoint**. On the right, select **AEGIS endpoint**. Check that `build-info.json` shows the same build ID on both PCs. See [Select the components](AegisSync-InstallationGuide.md#select-the-components).
2. **Prepare the two practice folders and their Windows permissions.** Create one empty practice folder on each computer. The administrator also prepares the separate work folders and temporary space on each receiving disk. Keep that temporary space on the same volume as the receiving folder and outside the folder you intend to synchronize. Check access under the service accounts as well as your own account. See [Prepare accounts and storage](AegisSync-InstallationGuide.md#prepare-accounts-and-storage).
3. **Configure and register all three services.** Setup puts the files in place. Use the installed role templates and registration script to tell the services which accounts, work folders and paths to use. The path mappings connect the network names you enter in Jobs to the folders each endpoint sees on its own machine. Follow [Configure all three roles](AegisSync-InstallationGuide.md#configure-all-three-roles).
4. **Start both endpoints, then the Orchestrator.** Sign in on the control computer with the authorized operator account. Open **Start → AegisSync Acceptance → AegisSync**. Once Jobs is available, try your practice job below. If the app connects but a folder fails preparation, check that both endpoints are running and that the configured accounts can reach the paths you entered. See [Prove the installation works](AegisSync-InstallationGuide.md#prove-the-installation-works).

For a one-computer evaluation with disposable files, the [local console walkthrough](PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h) runs the three roles locally. It is a command-line setup. The practice job below works once those roles are connected and you have two folders to use.

## Make your first verified copy

Run the same sequence you’ll use for the photo library on a file you can afford to lose. With one file on the left and an empty folder on the right, you can predict the entire plan and tell immediately if either path or the direction is wrong.

### Prepare a practice job

![Add job creates a saved definition. Select your saved job here on later visits.](screenshots/1.0-rc1/named-jobs.png)

1. Put a copy of `hello.txt` in the left practice folder. Leave the right practice folder empty. Keep the original file outside both folders.
2. On the control computer, open **Jobs → Add job**. Name it `Practice copy`. Enter your practice folder paths in **Left** and **Right**, choose **Mirror left to right** under **Sync**, and select **OK**.
3. Select **Practice copy** in **Named jobs**, then choose **Run** beside **Selected job**. This compares the folders and opens Review.

![The practice job connects the left practice folder to the right. Replace both example paths with the ones for your setup.](screenshots/1.0-rc1/job-editor.png)

![Use Run beside Selected job for this exercise. Run with deep verify also opens Review, but can take longer.](screenshots/1.0-rc1/selected-job.png)

> **Two buttons say Run.** The one beside the selected job starts the comparison. The one in Review authorizes the included changes. You can close an unsubmitted Review and leave the folders as they were.

## Approve just the expected copy

Wait for **Preparation complete**. Look for `hello.txt` on the left, `<not present>` on the right, and an arrow pointing right. The summary should show one new copy, with no overwrite or removal. If it shows anything else, close Review and check that you selected the two practice folders.

![The first Review shows one new copy of hello.txt to the empty right folder. Run is at the bottom right.](screenshots/1.0-rc1/review-first-copy.png)

### Read one row from left to right

| On the screen | What it tells you |
| --- | --- |
| Left path | `hello.txt` is the file you put in the practice folder. |
| Action | The right-pointing arrow means the other PC will receive a copy. |
| Right path | `<not present>` describes the right side when the plan was made. |
| State and totals | A missing counterpart explains the proposed copy. Check for one new file, zero overwrites and zero removals. |

Choose **Clear filters** before relying on the list. A filter hides rows but leaves them in the plan. Check the totals again, then select **Run** inside Review only if you can explain every included action.

> **If the arrow points left**, close Review. Check where you placed `hello.txt`, the names of the two shares and the saved direction. It is easier to correct the practice job now than to reverse a whole album later.

## Confirm what arrived

Wait for **Run succeeded**, then open `hello.txt` in the right folder. That confirms you’re looking at the folder you intended to update. In **Jobs**, select the run and choose **More → Open report**. One finalized file means the copy passed verification and was put in place. Expect zero failures and zero verification failures.

![Run details confirms one finalized file and zero verification failures. Use More to open the report.](screenshots/1.0-rc1/run-details.png)

Prepare the same job once more. Since you’ve changed neither file, **No changes found** is what you want to see. You can close Review.

### Why does the right side still look empty?

The grid retains the comparison you approved. The right-hand entry describes what was there **before** the copy. Read **State** for the outcome. A green bar alone cannot tell you whether the last verification succeeded.

![The copy is Done and the run succeeded. The original missing counterpart remains visible in the reviewed plan.](screenshots/1.0-rc1/copy-complete.png)

## See what a removal looks like

To rehearse the archive-only album decision, put a disposable `extra.txt` in the right practice folder and prepare the same mirror job. Look for the red cross on its row. The file is on the receiving side only, so the plan proposes removing it. Choose **Skip** and check that the included removal count drops to zero. Leave Review open while you compare your screen with the second picture. Then close it and look in the right folder to check that `extra.txt` is still there.

![The red cross beside extra.txt means the plan would remove this right-only file if you approved it.](screenshots/1.0-rc1/review-removal.png)

![After Skip, the file is grey and the summary shows one skipped action. Nothing is scheduled for removal.](screenshots/1.0-rc1/review-skip.png)

> **An approved removal can be permanent.** The service account may have a different Recycle Bin from yours. If recycling fails, the file can be deleted permanently. Never test a removal with the only copy of a file.

## Bring a file back from the archive

You have just kept `extra.txt` on the right. Now imagine it is the only copy of an album you want on both PCs. You can change the plan for this file while leaving the saved job’s direction alone.

1. Prepare **Practice copy** again. The proposed removal is back. Closing the previous Review discarded its choices. Even an approved Skip would apply only to that run. Select only the `extra.txt` file row.
2. Open the action beside the file and choose **Mirror right to left**. Check the arrow points from the surviving file towards the empty side.
3. Clear any filters. Expect exactly one included new copy, zero overwrites and zero removals. Close Review if the result differs.

![The file arrow now points left. The folder arrow above it still shows the job’s usual direction.](screenshots/1.0-rc1/review-copy-back.png)

### Prove the return path

Approve that one copy. Check for a successful, verified result. Open `extra.txt` on the left and compare it with the original on the right. Prepare once more. Both `hello.txt` and `extra.txt` should now match. Close that Review without approving any further work.

If the forward copy worked but this one fails, give the administrator the second run ID and the direction. Each PC needs permission to send as well as receive. Leave the failed run and both files available for inspection.

## Start using your own folders

### Start with one folder pair

For the photo library, create a job called `Photos to archive` and start with a single shoot folder on each PC. Keep the practice job to check your setup later. Before you prepare the first real job, back up both sides and ask what you expect to see in Review. If you added one shoot and revised one portrait, would those be the only changes? This gives you something concrete to check before you approve the plan.

### Keep old albums out of the mirror

On each PC make `Current shoots` the paired folder. On the archive PC put `Older albums` beside it, outside that pair. An album inside the paired folder can appear as a removal every time you prepare a mirror. A separate folder takes the decision out of the weekly routine.

<!-- figure:scope -->

### Before you approve the first real job

- Match the full source and receiving paths. Similar folder names are easy to confuse.
- Clear filters, check the totals for all pairs and read every overwrite and removal. Select a single file when you need an exception. A folder choice can affect hidden children.
- Explain any safety warning. A whole card of new JPEGs can be expected. Hundreds of revised portraits on a day you edited only one deserve a closer look.
- If the drive is offline, restore access before comparing again. Close Review if you are unsure. Keep a recoverable backup of both sides.

## Choose a comparison

For the usual Saturday copy you want to spot new work quickly. If you have just restored a disk or copied files with their old dates, you may want to compare the contents too.

| Start the job with | How it finds a difference | When to choose it |
| --- | --- | --- |
| **Run** | Fast uses the relative path, size and last modification time. | Routine work where changes normally alter size or time. |
| **Run with deep verify** | Deep reads equal-size counterparts at the same path and compares their SHA-256 checksums. | You suspect files may differ despite the same size and timestamp. Allow time to read both. |

### Try it without changing your photographs

Take your completed practice pair. Open **Run with deep verify** and let preparation finish. Matching contents need no transfer. In the example below the two copies of `hello.txt` have been read and matched. If you also copied `extra.txt`, expect more files to be checked.

![The preparation summary records what was hashed. No changes found means you can close this Review.](screenshots/1.0-rc1/review-deep-match.png)

Both choices lead to Review. The receiver checks the contents of every file it copies in either mode. A Fast comparison can overlook a same-size edit with an unchanged time. Deep can avoid copying a file whose time changed but whose contents match.

> **Review removals separately.** Even with Deep, the removal check relies on the path, size and modification time. Preserve anything in doubt before approving a deletion.

## When both PCs have edits

Create a separate **Shared notes** job with two disposable folders. Choose **Synchronise** under **Sync**. Put identical copies of `notes.txt` on both sides. Prepare and approve the initial comparison to record a common starting point, called a **baseline**. If the copies differ and there is no reliable history, resolve the differences first.

### Which notes should win?

Add a different sentence to each file and save them. Open the job with **Run with deep verify**. AegisSync cannot decide whether to discard one edit or keep both. Review marks conflicts with question marks and keeps **Run** unavailable while one is unresolved.

![The question marks on notes.txt tell you to decide which version should survive.](screenshots/1.0-rc1/review-conflict.png)

1. Save a copy of each version outside both trees. Read the files in an editor.
2. To keep both contributions, merge them in the left file and save. Choose **Refresh** in Review. Recheck all new rows. New differences receive the saved defaults.
3. Choose the arrow that sends the merged left file to the right. Check every other conflict and overwrite. Approve only the intended plan and read both files afterwards.

### What if one side is missing?

Check the drive or share first. A disconnected disk needs attention before you can trust a comparison. On reachable storage, copying from the surviving file restores the other side. Choosing the absent version may remove the survivor. A missing folder can involve every file below it. See [two-way differences](AegisSync-UserReference.md#resolve-two-way-differences).

## Follow a run through an interruption

You approved a large shoot and the archive PC stopped responding. Keep the original run ID. In **Jobs**, select that run and check which side is waiting. The services can continue accepted work while the desktop is closed.

| What you see | What to do next |
| --- | --- |
| A file is locked | If you are editing it, save and close it normally. Other files can continue. If the lock expires, let the run settle and review the file in a fresh plan. |
| Waiting for an endpoint | Keep both folders reachable. Ask the administrator to check the named PC, its service and storage. A quiet period alone does not establish a failure. |
| Copy at 100%, still verifying | Wait for finalization and the terminal report. Avoid changing either file in the meantime. |
| Finished (unverified) | Preserve the report and both versions. Ask which evidence was missing. Do not treat this as a verified copy. |

### Pause, cancel or close?

**Pause** asks the workers to wait. Let them acknowledge it before relying on the pause. **Resume** continues that job. A partly transferred file may start again. **Cancel** asks the workers to stop. It leaves completed changes in place and a change already being committed can finish.

Closing the desktop leaves an accepted job running. Closing it before submission discards that Review. If the connection failed just as you approved, check **Jobs** before creating another plan. With the original Review still open, retry there once the service is back so it can check the same request.

> **Keep the run ID.** Send the administrator the time, the direction, the exact message and the report through an approved channel. Avoid sending private photographs or credentials.

## Get unstuck

When something unexpected happens, note whether you were comparing, approving or watching a run. Before approval you can usually close the plan and start again. Once a submission may have reached the service, find the existing run first.

| You are trying to… | Start here |
| --- | --- |
| Connect the app for the first time | Open it on the control computer as an authorized operator. Check the Orchestrator is running. If the desktop connects and preparation still fails, check both endpoints and the exact folder paths. See [Prove the installation works](AegisSync-InstallationGuide.md#prove-the-installation-works). |
| Keep a file or pair out of one run | Use **Skip** in Review and confirm the skipped count. See [Review actions and filters](AegisSync-UserReference.md#read-and-change-the-plan). |
| Check whether a run is finished | In Jobs, open the run and its report. Check the final status, failures and verification failures. See [Check the result](AegisSync-UserReference.md#check-the-result). |
| Respond to a lock, interrupted run or lost reply | Keep your files and report, and check the state of the existing run before starting a new one. See [Recover after a problem](AegisSync-UserReference.md#recover-after-a-problem). |

### Your next Saturday copy

1. Open **Jobs** and choose the saved photo job. Check that the archive drive is available.
2. Prepare the plan and match it to your week’s work. Stop for unexpected totals, removals or unresolved conflicts.
3. Approve the reviewed changes. Confirm the final report, including any items deliberately skipped. Check that a sample opens on the receiving PC.
4. Keep a versioned backup. A verified transfer tells you the copy matched its source at the time of the operation.

The [User Reference](AegisSync-UserReference.md) explains the individual controls, statuses and settings. The [Installation Guide](AegisSync-InstallationGuide.md) covers the service setup in detail. Use the [Administrator's Guide](AegisSync-AdministratorsGuide.md) for permissions, logs and recovery.

---

Original project - [AegisSync](https://github.com/rmannstaedt/AegisSync), designed and developed by Franz Ruben Mannstaedt. Copyright (c) 2026 Franz Ruben Mannstaedt.

This guide accompanies AegisSync under the [Community and Professional licenses](../LICENSE). The full terms govern use and distribution.
