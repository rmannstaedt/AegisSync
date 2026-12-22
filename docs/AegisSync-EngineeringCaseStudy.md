# Two folders, one plan

**AegisSync Engineering Case Study** / Franz Ruben Mannstaedt / December 2026

Designing a file synchronizer for two Windows PCs. How do you help people choose the right changes and prove what arrived?

[Read the illustrated edition](../output/pdf/AegisSync-1.0-RC1-Engineering-Case-Study.pdf) · 1.0 RC1 · Windows x64

## What does AegisSync do?

AegisSync compares folders on two Windows PCs. You review the differences, decide what to copy, replace or remove, then get a report showing what each computer actually did.

Consider a survey team. On Friday the field laptop and the office PC had the same project files. By Monday the laptop held new readings and the office had a revised brief. Neither folder alone represented the current project.

![The new readings travel to the office while the revised brief travels back to the laptop. Both sides end up with the current files.](screenshots/1.0-rc1/diagrams/two-folders.png)

Once the laptop reconnects, the team can update both folders in one run. The same choice arises with engineering drawings, audio recordings and completed data exports. The software can compare files. The people doing the work decide which differences matter.

## What the user controls

I wanted a person to be able to answer two questions without reading a log. What will happen if I approve this? Once the job finishes, did it do what I asked?

![A saved pair is compared first. Review puts the decision in the operator’s hands. Approval starts the transfer and the report records the result.](screenshots/1.0-rc1/diagrams/workflow.png)

### Before approval

Save the folder pair as a **job**. Choose **Mirror** when one folder leads, or **Synchronise** when both PCs contribute. The first **Run** compares the folders. In **Review**, you can reverse a copy, skip an item or close the plan. The second **Run** approves the included work.

### After approval

The computers transfer and check the files. The operator can close the desktop and return to the same run later. For the survey team, success means that each PC received one verified file and that neither lost any work.

## Who does the work?

I placed the desktop on the PC where the operator makes decisions. Long transfers belong to Windows services so that closing a window does not abandon an approved job.

![The desktop asks the Orchestrator on the office PC to coordinate the job. A worker on each computer handles local files. File contents move directly between the workers.](screenshots/1.0-rc1/diagrams/topology.png)

The **Orchestrator** is the coordinating service. It keeps the approved plan, assigns work and assembles the report. An **endpoint** is the worker on each PC. Either worker can send or receive, even within a single job.

RC1 uses two configured roles called FIREBIRD and AEGIS. The actual Windows names can differ. The office PC hosts the Orchestrator in this example. The administrative cost is real. Three services need accounts, paths and permission to work together.

## When a missing file matters

A workshop receives drawings from a design office. **Mirror** makes the office folder the reference. AegisSync proposes adding a new drawing, updating another and removing a checklist found only in the workshop.

![In this practice run, extra.txt stands in for the checklist. The file arrow points left to bring the only copy back. The folder above still points right.](screenshots/1.0-rc1/review-copy-back.png)

The checklist might be obsolete. It might also be the only copy of a local inspection procedure. A comparison cannot settle that question.

### A default with an exception

I chose to make removals visible as individual actions. The operator can keep the checklist for this run with **Skip**, or copy it back to the office. If the checklist should always stay local, a narrower folder pair keeps it outside the mirror.

The file list also has to distinguish filtering from exclusion. A hidden file is still in the plan. Choosing an entire folder can affect its hidden children, so the operator needs the totals and a way to clear the filters before approving.

## Which version should win?

The survey team works in both directions. **Synchronise** uses a saved record of the last verified state of the pair, called the baseline. This gives a present-day difference a history.

![Both PCs had the same notes. One person corrected a date, the other added a reading. The program can detect the conflict but a person must resolve it.](screenshots/1.0-rc1/diagrams/edits.png)

A file that exists only on the laptop might be a new reading. It might instead be an old file that somebody deleted at the office. The baseline helps distinguish those histories. If there is no reliable history for a difference, the operator may have to decide.

### What the record cannot tell us

When two people change the same notes, the latest timestamp cannot identify the better edit. The operator can preserve both versions, combine them in an editor and refresh the plan. AegisSync requires every conflict to be resolved before approval.

A baseline records observations. Recovering a lost version still requires a backup of the actual contents.

## What counts as a successful copy?

Imagine sending the revised brief from the office to the field laptop. The original brief must remain usable until the laptop has checked its replacement.

![A temporary copy is checked against the source before the receiver can replace the final file. A mismatch blocks the replacement.](screenshots/1.0-rc1/diagrams/verification.png)

### Two different questions about the bytes

**Should we copy it?** Fast comparison uses the relative path, size and modification time. It can miss different contents with identical size and time. Deep comparison reads equal-size counterparts and compares their SHA-256 checksums.

**Did the copy arrive intact?** In either mode, the receiver checks the temporary file against the source evidence. A checksum is a value calculated from the contents. A mismatch prevents that file from being put in place.

Even a match is insufficient to authorize an overwrite. The receiver must also check that the destination still matches the approved plan.

## The last move

Back at the survey office, the laptop checks the temporary brief and moves it into its final folder. At that instant the worker stops. The office PC never receives confirmation. Should it send the brief again?

![The receiver records its intent before the move. The reply is lost after the move. A restarted worker must inspect the evidence before taking another action.](screenshots/1.0-rc1/diagrams/lost-reply.png)

A second replacement could overwrite a later edit. Trusting the filename could give credit for an unrelated file. I wanted the worker to explain the outcome before attempting another change.

### Record the decision while the evidence exists

The receiving service saves a **finalization intent** before the move. It identifies the approved operation, the verified file, its checksum and the previous destination where one existed.

The temporary file sits on the receiving volume. That lets the receiver move the same verified file into place without copying it again across a disk boundary. The trade-off is space for the staged copy and, during replacement, potentially the prior version.

## Four failed checks, one rename

To test the lost reply, we replaced the filesystem in a controlled test. It completed the rename and then withheld acknowledgement. We reconstructed the worker around its saved records.

![The worker encounters four failed volume checks after restart. Each leaves the intent intact. A successful check then confirms the earlier move without repeating it.](screenshots/1.0-rc1/diagrams/rename-test.png)

The test advanced a clock five seconds per poll. At each failed lookup it required one outstanding intent, a running operation, no final result and zero attempts charged to the file.

When access returned, the worker confirmed the earlier move. The key assertion was **one rename in total**. Checking only the final contents would have missed a second replacement with identical bytes.

### Why spare the retry budget?

The file might already be in place. Four failed observations tell us nothing about how many copies were attempted. The worker preserves the intent while it waits. If the identity or contents contradict the record, it must withhold success and preserve the evidence.

## What the first tests missed

A separate engineering framework experiment, Praxis, found behaviors that the existing endpoint tests had missed. I asked for the new tests to run against our current development branch before we changed the implementation.

![All 187 original cases passed. Of 18 added cases, four controls passed and 14 reproduced failures across four groups of checks.](screenshots/1.0-rc1/diagrams/regressions.png)

The baseline revision was `378cc7f2`. With the test-only patch, 191 of 205 cases passed. Several failures exercised different paths to the same underlying problem.

### Why start with the tests?

I wanted to know which assumptions still failed in the code we were shipping. We kept the historical correction out of the experiment and developed the fix against the current branch.

The practical questions were simple. Should one bad file hold up a whole delivery? When must a mirror stop? How much longer should a worker wait after a restart?

## How far should a failure spread?

One survey job contains a raw recording and a small set of notes. The volume needed for the recording is temporarily unavailable. The notes still have a clear path to their destination.

![The recording waits for its volume. The independent notes are copied, checked and finalized while the first item waits.](screenshots/1.0-rc1/diagrams/independent.png)

We first had to let the sender progress past the blocked file. Review then exposed a second blockage. The receiver was waiting for evidence about the first file before looking at the next one.

The sender now records the affected item’s wait and next retry time. A matching wait record lets the receiver examine later items. The outage costs no copy attempt. A repeatable item error before a move can consume that item’s attempts.

### When the whole operation must stop

An inaccessible source is different from an empty directory. Treating the two alike could turn a permission problem into a list of removals. A permanent ordinary Mirror source failure ends that check before the receiver is asked to act.

## Can Pause buy more time?

An endpoint discovers that another application has a file open. Just then, the user requests Pause. If the worker acknowledges Pause before recording the lock, a restarted worker could give the same file a fresh waiting period.

![A lock first observed at 09.00 expires at 09.10 under the example limit. A Pause and a restart do not move the deadline. A later Resume cannot reopen the expired action.](screenshots/1.0-rc1/diagrams/deadline.png)

The worker records the observation before acknowledging Pause. It also retains the start of the original check. If the first attempt to save the wait fails, that earlier time gives recovery a conservative starting point.

### The regression I asked for

Would that rule hold while the worker was checking the Mirror source directory itself? We tried a late Resume on the original worker, after a restart, and after both a failed first wait write and a restart.

All three cases failed on the earlier proposal and passed after the correction. The test required the worker to leave the expired root closed and authorize no change.

## When is a job really over?

The office PC has heard nothing from the laptop for several minutes. That tells us the office has no recent update. It cannot tell us whether the laptop is still writing.

![An active or uncertain writer keeps the job reserved. After all writers stop, the evidence determines whether a result can be verified.](screenshots/1.0-rc1/diagrams/settlement.png)

I limited each Orchestrator and endpoint to one active job at a time. Independent files and folder pairs inside the job can still progress together. The cost is less concurrency between unrelated jobs. The benefit is clearer ownership after a failure.

### Two limits serve different purposes

The default file-lock limit is ten minutes. Automatic recovery normally allows 24 hours per interruption and treats a deliberate pause separately. A restart or poll cannot renew the interruption. Genuine progress can separate one interruption from another.

Once every writer has stopped, missing or contradictory transfer evidence can yield **Finished (unverified)**. The prior two-way baseline stays intact. A later comparison must not inherit a result that nobody could prove.

## What did we measure?

After updating a folder, a user often compares it again. I wanted to measure how long it takes to prepare a plan when almost everything matches.

![The local test compares 512 matching files per side across 16 directories, plus one extra file on the right. Timing stops when the comparison is ready for review.](screenshots/1.0-rc1/diagrams/fixture.png)

Each trial created two new local folders. Every matching file contained 1,024 copies of the letter “a”. The right folder also held `extra.txt`. We timed one Fast Mirror preparation request through the control client, then repeated it immediately on the same pair.

### A correctness check came first

All ten preparations found the same single proposed change and walked each root once. A quick comparison that overlooked the extra file would have failed the experiment.

The test used local endpoint workers on one Windows host. Timing stopped before approval. It excludes the time to transfer and verify any file.

## Five trials on the same build

The median first preparation took **862 ms**. The median immediate repeat took **333 ms**. Each pair of observations came from a single trial.

![First and repeat preparation times for all five trials, in milliseconds.](screenshots/1.0-rc1/diagrams/timings.png)

| Time in ms | 1 | 2 | 3 | 4 | 5 | Median |
| --- | --- | --- | --- | --- | --- | --- |
| First | 909 | 862 | 867 | 855 | 842 | 862 |
| Repeat | 333 | 366 | 334 | 323 | 316 | 333 |

### How much can we infer?

Both requests used the same software. Creating the folders can warm the filesystem cache. Cache state, background work and storage performance were uncontrolled. These numbers cannot predict network throughput or establish a speedup from a code change.

The host ran Windows build 26300 with 20 logical processors visible, .NET SDK 11.0.101 and a Release build at `f29d0bc6`. The [measurement procedure](#repeat-the-measurement) gives the filter and collection commands.

## How I directed the work

I set the requirements for approval, recovery and the limits on concurrent work. I used Codex for substantial implementation, investigation, regression tests and documentation. Three decisions illustrate how we worked together.

### Keep the operator in charge

I wanted the person who understands the files to be able to reverse a proposed removal. That meant treating each row as an approved action with a specific receiver. A single direction stored on the job could no longer describe all the work.

### Make the failure repeatable

I asked for the Praxis tests to arrive separately from the historical correction. We could then see the failures on the current branch and check each proposed remedy against them. Independent automated review traced what happened on the other side of a transfer and challenged the timing of Pause.

### Turn a review question into a test

I requested the Mirror-specific Pause regression. It changed what we considered a passing result. Once a lock had expired, the important observation was that the worker **never reopened the directory**.

The [decision record](../.agents/context/decisions.md#adr-030---keep-one-active-job-and-limit-automatic-recovery) and [regression history](../.agents/context/progress.md#endpoint-regression-checks) document the policy and the tests that followed.

## What remains to prove

Local Release runs passed 229 endpoint cases and 130 focused Infrastructure cases. The build completed without warnings or errors. Those results support specific behaviors on the tested revision. Live acceptance on two installed Windows PCs is still pending.

### The next exercise

1. Install the same kit on both PCs under the intended service accounts. Record the setup time and any manual corrections.
2. Transfer disposable files in both directions. Record the original run ID and the checksums at the final paths.
3. Interrupt the receiving service while work is in progress. Follow that same run through recovery and check for duplicated or missing changes.
4. Repeat with representative file sizes and network conditions. Time preparation, transfer and verification separately.

### Back at the survey desk

The team needs a current brief on the laptop and a usable set of readings in the office. If a cable comes loose, they also need an answer to a harder question. **Is it safe to try again?** The design earns its keep when the system can show what it completed, what remains uncertain and what it will allow next.

See the [administrator’s procedure](AegisSync-AdministratorsGuide.md#respond-to-interrupted-work) and the [two-PC exercise](../.agents/implementation-plans/active/2026-12-14-acceptance-installer.md#final-user-test-instructions).

## Inspect the work

Start with the [project repository](https://github.com/rmannstaedt/AegisSync). The implementation snapshot for this study is `f29d0bc6`. The earlier baseline is `378cc7f2`. Use a checkout containing those revisions to inspect the differences.

### Three paths through the evidence

1. **Trace the last move.** Read [EndpointFinalization.cs](../src/AegisSync.Application/Services/EndpointFinalization.cs) in `src/AegisSync.Application/Services`. Compare its intent validation and recovery branches with the [lost-reply regression](#four-failed-checks-one-rename).
2. **Challenge the boundary.** Find [EndpointWorkServiceTests.cs](../tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs) in `tests/AegisSync.Application.Tests/Services`. Look for the assertions on attempts, renames and access after expiry. The [recovery design](AegisSync-ResumeRecoveryDesign.md) describes the surrounding contract.
3. **Repeat the measurement.** Read [TwoWayServiceTests.cs](../tests/AegisSync.Service.Tests/TwoWayServiceTests.cs) and the [five-trial procedure](#repeat-the-measurement). Use a fresh results directory and preserve both readings from each trial.

### Reproduce two narrow regressions

In a Windows checkout with the .NET 11 SDK, run the commands below from the repository root in PowerShell. These tests use controlled fixtures. They require no installed endpoint services.

```powershell
$tests = 'tests/AegisSync.Application.Tests'
$project = "$tests/AegisSync.Application.Tests.csproj"
$a = 'RestartedRenameDefersVolumeErrorsWithoutSpendingAttempts'
$b = 'MirrorSourcePauseDuringDirectoryPinCannotReopenExpiredRoot'
dotnet test $project -c Release -nodeReuse:false `
    --filter "FullyQualifiedName~$a|FullyQualifiedName~$b"
```

For the two sides of the blocked-file example, inspect `DestinationAdvancesPastSourceStorageWaitOnlyWithMatchingEvidence` in the same test file.

## Repeat the measurement

The service test creates its own folders, requests two Fast Mirror comparisons and checks the outcome before discarding the folders.

### Collect five pairs of observations

From the repository root, confirm the revision and SDK printed by the following PowerShell commands. For a direct comparison, use the RC1 snapshot `f29d0bc6`. The filter selects a single service test each time. The results directory keeps each trial separate.

```powershell
$project = 'tests/AegisSync.Service.Tests/AegisSync.Service.Tests.csproj'
$out = "artifacts/measurements/mirror-$(Get-Date -Format yyyyMMdd-HHmmss)"
git rev-parse HEAD
dotnet --version
dotnet build $project -c Release -nodeReuse:false --nologo -v:q
if ($LASTEXITCODE) { throw 'Build failed' }
foreach ($run in 1..5) {
    dotnet test $project -c Release --no-build -nodeReuse:false --nologo -v:q `
        --filter 'FullyQualifiedName~TwoWayServiceTests.ScanEfficiency_LargerMirrorTiming' `
        --logger "trx;LogFileName=mirror-$run.trx" `
        --results-directory $out
    if ($LASTEXITCODE) { throw "Inspect failed run $run in $out" }
    $log = [xml](Get-Content "$out/mirror-$run.trx" -Raw)
    $log.TestRun.Results.UnitTestResult.Output.StdOut
}
```

### Interpret the output

Keep the first requests and immediate repeats in separate columns. Sort each column and take the third value. Record failures alongside the readings and check the test still found exactly the right-only file. Keep the TRX files, revision, processor count, storage type and operating system with the results.

For a two-PC experiment, also record the network path and service accounts. Time the transfer and verification phases separately.

---

Original project - [AegisSync](https://github.com/rmannstaedt/AegisSync), designed and developed by Franz Ruben Mannstaedt. Copyright (c) 2026 Franz Ruben Mannstaedt.
