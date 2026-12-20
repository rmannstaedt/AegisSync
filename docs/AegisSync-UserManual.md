# AegisSync User Manual

**1.0 RC1** | Windows x64 | 19 December 2026

You come home with a new set of photos. Your editing PC has the new shoot and your archive PC has years of work, including albums you can no longer find on the editing PC. You want to bring the archive up to date and still have those older albums when you’re done.

- [Why updating a second copy gets tricky](#why-updating-a-second-copy-gets-tricky)
- [How AegisSync helps](#how-aegissync-helps)
- [Map it to your computers and folders](#map-it-to-your-computers-and-folders)
- [Get the computers ready](#get-the-computers-ready)
- [Make your first verified copy](#make-your-first-verified-copy)
- [Start using your own folders](#start-using-your-own-folders)
- [Get unstuck](#get-unstuck)

## Why updating a second copy gets tricky

Say you’ve added Saturday’s shoot and retouched a portrait from last month. The new photos need to go to the archive. The retouched portrait should replace its earlier copy. But the album from last summer, which now lives only on the archive PC, needs to stay. All three are differences between the same two folders, and each needs a different decision.

You could compare and copy the files by hand. That gets harder when a library spans years and many folders, or when weeks have passed since the last copy. Afterward, seeing a filename in Explorer tells you where the file is. It gives you little assurance that the full copy arrived intact. You need a way to see what will change while you can still make a choice, and a way to check the result once the work is done.

## How AegisSync helps

AegisSync compares one Windows folder with another and makes a plan you can read before it changes either folder. For the photo library, that means you can update the files that changed and leave the rest in place. You decide what to approve and can check the outcome afterward.

1. **See what will change.** In **Review**, a mirror from the editing PC to the archive PC would propose copying the new shoot, replacing the older portrait and removing the album that exists only on the archive. You can see which computer each change would affect.
2. **Choose what should happen.** Leave the new copies and the portrait update in the plan. **Skip** the removal if the album should stay on the archive PC for this run. If it belongs on both PCs, change that action to copy it back to the editing PC. Close Review if you only wanted to compare the folders.
3. **Check what arrived.** AegisSync compares a checksum from the source with one it calculates from the received copy. A checksum is a short value based on the file’s contents. If the values differ, the receiving PC holds the copy back from its final location. The report shows which files were verified and put in place, which were skipped and where anything failed.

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

1. Put a copy of `hello.txt` in the left practice folder. Leave the right practice folder empty. Keep the original file outside both folders.
2. On the control computer, open **Jobs → Add job**. Name it `Practice copy`. Enter your practice folder paths in **Left** and **Right**, choose **Mirror left to right** under **Sync**, and select **OK**.
3. Select **Practice copy** in **Named jobs**, then choose **Run** beside **Selected job**. This compares the folders and opens Review.

![The practice job connects the left practice folder to the right. Replace both example paths with the ones for your setup.](screenshots/1.0-rc1/job-editor.png)

### Approve just the expected copy

Wait for **Preparation complete**. Look for `hello.txt` on the left, `<not present>` on the right, and an arrow pointing right. The summary should show one new copy, with no overwrite or removal. If it shows anything else, close Review and check that you selected the two practice folders.

![The first Review shows one new copy of hello.txt to the empty right folder. Run is at the bottom right.](screenshots/1.0-rc1/review-first-copy.png)

### Confirm what arrived

If the plan looks right, choose **Run** in Review. Wait for **Run succeeded**, then open `hello.txt` in the right folder. That confirms you’re looking at the folder you intended to update. In **Jobs**, select the run and choose **More → Open report**. One finalized file means the copy passed verification and was put in place. Expect zero failures and zero verification failures.

![Run details confirms one finalized file and zero verification failures. Use More to open the report.](screenshots/1.0-rc1/run-details.png)

Prepare the same job once more. Since you’ve changed neither file, **No changes found** is what you want to see. You can close Review.

### See what a removal looks like

To rehearse the archive-only album decision, put a disposable `extra.txt` in the right practice folder and prepare the same mirror job. Look for the red cross on its row. The file is on the receiving side only, so the plan proposes removing it. Choose **Skip** and check that the included removal count drops to zero. Close Review, then look in the right folder to see that `extra.txt` is still there.

![The red cross beside extra.txt means the plan would remove this right-only file if you approved it.](screenshots/1.0-rc1/review-removal.png)

## Start using your own folders

### Start with one folder pair

For the photo library, create a job called `Photos to archive` and start with a single shoot folder on each PC. Keep the practice job to check your setup later. Before you prepare the first real job, back up both sides and ask what you expect to see in Review. If you added one shoot and revised one portrait, would those be the only changes? This gives you something concrete to check before you approve the plan.

### Choose a comparison

Start with **Run** for an ordinary comparison. It uses file size and modification time to spot changes between files at the same path. Use **Run with deep verify** when you need to check the contents of same-size files even when their timestamps match. Both choices open Review, and every transfer is verified on the receiving computer. See [Choose a comparison in the User Reference](AegisSync-UserReference.md#choose-a-comparison).

### Make the first decision on real files

**Keeping a master and a mirror?** If the old album appears with the same red cross as `extra.txt` did in practice, **Skip** protects it for this run. If the album should stay outside the mirror every time, close Review and choose a narrower folder pair. If it belongs on both sides, choose the arrow that points back toward the editing PC. Check the direction in Review before you approve.

**Editing on both computers?** Imagine you keep shoot notes on both PCs. With **Synchronise**, the first Review establishes what both computers are starting from. If the folders already match, approve that starting point. If they differ, review the differences and decide what belongs on both PCs. On a later run, a change to the notes on one PC can travel to the other. If both copies changed, keep a copy of each and choose the arrow that sends the version you want to keep. To keep edits from both files, combine them in your editor and choose **Refresh** to compare again.

![In a two-way comparison, the question marks on notes.txt show that you need to decide which version to keep.](screenshots/1.0-rc1/review-conflict.png)

For either mode, clear filters and check the whole plan before approving. Check every removal and overwrite, the direction of each copy and any skipped pairs. If a drive went offline or the totals are far larger than expected, stop and check the paths and files. After a successful run, use the report and the receiving folder to confirm the result before expanding to a larger job.

## Get unstuck

| You are trying to… | Start here |
| --- | --- |
| Connect the app for the first time | Open it on the control computer as an authorized operator. Check the Orchestrator is running. If the desktop connects and preparation still fails, check both endpoints and the exact folder paths. See [Prove the installation works](AegisSync-InstallationGuide.md#prove-the-installation-works). |
| Keep a file or pair out of one run | Use **Skip** in Review and confirm the skipped count. See [Review actions and filters](AegisSync-UserReference.md#read-and-change-the-plan). |
| Check whether a run is finished | In Jobs, open the run and its report. Check the final status, failures and verification failures. See [Check the result](AegisSync-UserReference.md#check-the-result). |
| Respond to a lock, interrupted run or lost reply | Keep your files and report, and check the state of the existing run before starting a new one. See [Recover after a problem](AegisSync-UserReference.md#recover-after-a-problem). |

The [User Reference](AegisSync-UserReference.md) explains the individual controls, statuses and settings. The [Installation Guide](AegisSync-InstallationGuide.md) covers the service setup in detail. Use the [Administrator's Guide](AegisSync-AdministratorsGuide.md) for permissions, logs and recovery.

---

Original project - [AegisSync](https://github.com/rmannstaedt/AegisSync), designed and developed by Franz Ruben Mannstaedt. Copyright (c) 2026 Franz Ruben Mannstaedt.

This guide accompanies AegisSync under the [Community and Professional licenses](../LICENSE). The full terms govern use and distribution.
