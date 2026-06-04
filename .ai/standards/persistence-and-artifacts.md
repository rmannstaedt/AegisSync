# AegisSync Persistence and Artifact Standards

Use this file for changes involving profiles, manifests, plans, job state, endpoint results, reports, staging metadata,
baseline state, or format changes.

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
- Endpoint jobs/results: JSON or JSON Lines depending on cardinality.
- Failed orchestrator submissions: preserve the claimed `.processing.json` plus `failure.json` under a
  durable `failed-submissions/` folder when no safe failed job artifact can be created.
- Reports: Markdown or HTML plus machine-readable JSON where useful.
- Two-way baseline state: JSON or JSON Lines, with versioning.

## Artifact traceability

Artifacts should preserve enough information to connect:

- profile;
- folder pair;
- run ID;
- job ID;
- action ID;
- relative path;
- planned action;
- execution state;
- verification result;
- failure/submission reason when execution could not start;
- final report.

## Format evolution

If a durable format changes:

- consider a schema/version field;
- document the change;
- consider migration or backward compatibility;
- do not silently discard older artifacts.

## Cleanup

Cleanup of job, staging, failed, abandoned, and report artifacts must be conservative and reportable.
Never treat these artifacts as disposable build output.
