# AegisSync Persistence and Artifact Standards

Use this file for changes involving profiles, manifests, plans, job state, endpoint-work results,
reports, staging metadata, baseline state, or format changes.

## General principles

- Prefer boring, inspectable formats.
- Prefer append-friendly output for long-running operations.
- Make artifacts useful for audit, troubleshooting, and resume.
- Be conservative about format changes once real jobs exist.

## Recommended formats

- Profiles: JSON.
- Endpoint configuration: JSON.
- Manifests: JSON Lines where practical.
- Sync plans: JSON.
- Job metadata/current state: JSON.
- Action event log: JSON Lines.
- Endpoint-work requests, progress, item state, source proof, results, and failures: JSON.
- Endpoint-work activity: JSON Lines.
- Failed orchestrator submissions: preserve the claimed `.processing.json` plus `failure.json` under
  a durable `failed-submissions/` folder when no safe failed job artifact can be created.
- Reports: Markdown or HTML plus machine-readable JSON where useful.
- Two-way baseline state: JSON or JSON Lines, with versioning.

## Artifact ownership and lifecycle

For each new or changed durable artifact, record its producer, consumers, and whether it is authoritative or derived.
Define when readers may use it, who owns cleanup, and what verification, recovery, or reporting depends on keeping it.
For example, distinguish a replaceable progress snapshot from the durable source proof or result that recovery needs to retain.

## Artifact traceability

Artifacts should preserve enough information to connect:

- profile;
- folder pair;
- endpoint id;
- operation id;
- run ID;
- job ID;
- action ID;
- relative path;
- planned action;
- execution state;
- endpoint item retry state;
- source proof metadata;
- verification result;
- failure/submission reason when execution could not start;
- final report.

## Format evolution

If a durable format changes:

- consider a schema/version field;
- document the change;
- consider migration only when real durable history must be preserved;
- for independently deployed components, record supported producer and consumer versions or the coordinated upgrade
  requirement. Verify supported combinations and safe rejection of incompatible ones.
- do not silently discard artifacts that the current product still needs for recovery or audit.

## Cleanup

Cleanup of job, staging, failed, endpoint-work, source proof, item state, and report artifacts must
be conservative and reportable. Never treat these artifacts as disposable build output.
