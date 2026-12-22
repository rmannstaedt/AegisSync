# AegisSync Product Brochure

**One project. Two PCs.** Bring the right files up to date on both Windows computers.

[Open the illustrated brochure](../output/pdf/AegisSync-1.0-RC1-Product-Brochure.pdf) · 1.0 RC1 · Windows x64 · December 2026

## What needs to go where?

You return from a survey with new readings on your laptop. While you were away, the office revised the project brief. Neither computer has the whole story.

![The laptop sends readings.csv to the office. The office sends the revised brief.pdf back. Both computers finish with both current files.](screenshots/1.0-rc1/diagrams/two-folders.png)

AegisSync compares two Windows folders. You choose the changes. Each PC checks the files it receives and reports the result.

## You see the plan first

Choose one folder on each PC. Save the pair as a **Synchronise** job for this trip and the next.

![AegisSync compares the files. You review the differences and approve a plan. The receiving PC checks each copy and the report shows the outcome.](screenshots/1.0-rc1/diagrams/workflow.png)

**Compare.** Once the laptop is connected, open your job. AegisSync finds the new readings and the revised brief.

**Decide.** Expect one copy each way and no removals. Change a direction, skip a file or close the plan without changing either folder.

**Check.** Approve the plan. Look for two verified copies in the report. You can leave with the latest brief while the office works with the readings.

## When one folder leads

The design office issues approved drawings. The workshop needs the current versions on its own PC. Choose **Mirror** to make the office folder the master.

![A new drawing goes to the workshop, a revised drawing replaces an earlier issue and a workshop-only checklist needs a decision.](screenshots/1.0-rc1/diagrams/mirror.png)

### Should the checklist stay?

A mirror proposes removing it because it exists only in the workshop. Choose **Skip** to keep it this time. Keep local documents outside the mirrored folder if they always belong on just one PC.

An approved removal can be permanent. Keep a versioned backup of files you may need to restore.

## When both sides change

The survey team uses **Synchronise** because both PCs contribute to the project. AegisSync remembers the last verified state of the two folders so it can spot changes on either side.

![Both PCs started with the same notes. One person adds a reading and another corrects the date. You decide which edits to keep.](screenshots/1.0-rc1/diagrams/edits.png)

### Two people edited the same notes

Keep a separate copy of each version. Combine the edits in your editor and refresh the plan. Choose the direction that sends the combined file to the other PC.

Review asks you to resolve every conflict before the run can begin.

## What else can you move?

Choose the folders to match the way you work. AegisSync compares ordinary files, from a small spreadsheet to a folder of audio recordings.

![Spreadsheets, audio recordings, documents and photographs can all be compared and transferred.](screenshots/1.0-rc1/diagrams/file-types.png)

### Data exports

Bring completed CSV files to the PC that runs your reports. Leave working calculations outside the incoming folder.

### Studio recordings

Send finished WAV mixes to a listening workstation. Keep alternate takes on the production PC.

### Personal archives

Update family documents and current photographs while older collections stay outside the mirror.

For a live database, use its own backup or export tool first. Transfer the completed output.

## Did the copy arrive intact?

Even at 100%, the receiving PC still has to check the file. It calculates a checksum from the temporary copy. Only a match with the original’s checksum lets the copy go into place.

![The receiving PC compares the copy with the source evidence. Matching content can be put in place. A mismatch keeps the copy out of the destination.](screenshots/1.0-rc1/diagrams/verification.png)

### Read the result

The report shows which files arrived, which you skipped and which need attention.

### If the connection drops

Find the original run in **Jobs** before starting another copy. The services can continue accepted work while the desktop is closed. An interrupted file may start again.

## Try it with one file

You need two Windows x64 PCs with reachable shared folders. An administrator sets up a service on each PC and installs the desktop and coordinating service on one of them.

1. Put `hello.txt` in an empty left practice folder. Leave the right folder empty.
2. Choose **Mirror left to right** and select **Run** to compare. Expect one copy, no overwrites and no removals.
3. Select **Run** in Review to approve. Open the received file and check the report for one finalized copy and zero failures.

### Explore AegisSync

[User Manual](AegisSync-UserManual.md) for a guided first copy

[Administrator’s Guide](AegisSync-AdministratorsGuide.md) for setup and recovery

[Engineering Case Study](AegisSync-EngineeringCaseStudy.md) for design and test evidence

RC1 is a release candidate. Live two-PC acceptance is pending. Evaluate with disposable files and read the [license terms](../LICENSE) for your intended use.

[github.com/rmannstaedt/AegisSync](https://github.com/rmannstaedt/AegisSync)

---

Original project - AegisSync, designed and developed by Franz Ruben Mannstaedt. Copyright (c) 2026 Franz Ruben Mannstaedt.
