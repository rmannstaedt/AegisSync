# AegisSync Progress Context

## Current state

AegisSync is in early design and documentation setup. The repository documentation and AI-support structure have been prepared for future implementation work.

## Documentation structure

Root files:

- `README.md`
- `AGENTS.md`
- `CLAUDE.md`

Main docs:

- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/Claude-Code-Operating-Reference.md`

Numbered rule catalogs:

- `docs/AegisSync-NumberedRules-Index.md`
- `docs/AegisSync-BusinessRules.md`
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-QualityRequirements.md`
- `docs/AegisSync-UIBehaviour.md`

AI support:

- `.ai/context/*`
- `.ai/standards/*`
- `.ai/skills/*`
- `.ai/prompts/onboarding.md`

## Implementation status

No implementation assumptions should be made from this file. The solution is expected to be early-stage and may not yet contain all planned projects.

Expected eventual projects:

- `AegisSync.Domain`
- `AegisSync.Application`
- `AegisSync.Infrastructure`
- `AegisSync.Service`
- `AegisSync.Cli`
- `AegisSync.Presentation`
- `AegisSync`
- `AegisSync.Tests`

## Recommended first implementation focus

1. Foundation/domain model.
2. Manifest scan/write.
3. Checksum support.
4. Manifest comparison.
5. One-way left-to-right plan generation.
6. Durable job state.
7. Master service skeleton.
8. Endpoint service skeleton.
9. Ready marker/staging protocol.
10. Streaming transfer with source hash.

## Known priority

Keep one narrow slice correct, buildable, and tested before expanding the full project structure.

## Build/test commands

```powershell
dotnet build AegisSync.slnx
dotnet test AegisSync.slnx
```

If the .NET 10 SDK is unavailable, report that clearly. Do not retarget or downgrade to make a local build pass.
