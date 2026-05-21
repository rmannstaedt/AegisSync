# AegisSync Coding Standards

## Platform and framework

- Target .NET 10.
- Use `net10.0` for non-Windows libraries and console projects where possible.
- Use `net10.0-windows` for WPF/Windows-specific projects.
- Keep nullable enabled.
- If the .NET 10 SDK is unavailable, report that clearly. Do not retarget or downgrade the project merely to pass a local build.

## Code shape

- Prefer small classes with one clear reason to change.
- Prefer composition over inheritance.
- Keep interfaces narrow and use-case focused.
- Add abstractions only when they clarify ownership, isolate dependencies, or remove real duplication.
- Preserve existing patterns unless there is a clear reason to change them.
- Keep comments selective and useful. Explain invariants, safety decisions, framework pitfalls, and non-obvious intent.

## File and stream handling

- Use streaming APIs for file hashing and copying.
- Never load large file contents into memory.
- Use cancellation tokens for long-running scan, hash, copy, verification, finalization, and service operations.
- Capture file size and modified timestamp before and after reads where file stability matters.
- Treat files that change during scan, hash, or transfer as unstable and not verified.

## Errors and results

- Prefer explicit failure reporting over silent success.
- Record per-file/per-action errors where practical.
- Do not allow one per-file failure to abort the entire job unless the failure is structurally blocking.
- Keep error/result artifacts inspectable.

## Persistence and artifacts

- Prefer JSON, JSON Lines, Markdown, and HTML.
- Be careful changing artifact formats once real jobs exist.
- Consider versioning and migration for durable formats.

## Build and test

```powershell
dotnet build AegisSync.slnx
dotnet test AegisSync.slnx
```

Use the narrowest useful build/test command for a change. Documentation-only changes do not require a build unless source or project files changed.
