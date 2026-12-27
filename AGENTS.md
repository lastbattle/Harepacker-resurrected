# AGENTS.md

## Purpose
This file gives coding agents a reliable operating guide for `Harepacker-resurrected`.
Use it to make changes that match this codebase.

## Project Snapshot
- Solution: `MapleHaSuite.sln`
- Main apps:
  - `HaCreator` (MapleStory map editor)
  - `HaRepacker` (WZ/IMG editor)
- Shared/core libraries:
  - `HaSharedLibrary`
  - `MapleLib`
- Test projects:
  - `MapleLib.Tests`
  - `UnitTest_MapSimulator`
  - `UnitTest_WzFile`
  - `UnitTest_Perf`
  - `UnitTest_SkillEditor`
  - `UnitTest_WorldMapEditor`
  - `UnitTest_AnimationEditor`
  - `UnitTest_AudioEditor`
  - `UnitTest_MapleGame`
- Platform: Windows
- Current target framework in active projects: `net10.0-windows`

## Environment Requirements
- Visual Studio 2022 (Desktop development with C++)
- .NET SDK supporting `net10.0-windows`
- Git with submodule support
- In the current Codex desktop environment for this repo, `rg` may be present on `PATH` but fail to execute. Prefer PowerShell-based file and text searches unless `rg` is confirmed to work in the current session.

## Setup
```powershell
git submodule update --init --recursive
nuget restore MapleHaSuite.sln
dotnet restore MapleHaSuite.sln
```

## Build
```powershell
dotnet build MapleHaSuite.sln -c Debug
dotnet build MapleHaSuite.sln -c Release
```

For native/C++ coverage (CI parity for mixed-language analysis):
```powershell
msbuild MapleHaSuite.sln /p:Configuration=Release /p:Platform="x64" /p:RestorePackages=false
```

## Test
Run targeted tests for the area you changed first:
```powershell
dotnet test MapleLib.Tests/MapleLib.Tests.csproj
dotnet test UnitTest_MapSimulator/UnitTest_MapSimulator.csproj
dotnet test UnitTest_WzFile/UnitTest_WzFile.csproj
dotnet test UnitTest_Perf/UnitTest_Perf.csproj
```

Notes:
- `UnitTest_WzFile` depends on bundled test assets and can be slower/heavier.
- `UnitTest_Perf` includes benchmark-related code; run when perf-sensitive code changes.

## Code Map
- `HaCreator/`: editor UI, map editing, MapSimulator, AI map editing components
- `HaRepacker/`: WZ/IMG tree editing, packing/unpacking, editor panels
- `HaSharedLibrary/`: shared rendering/audio/UI utilities
- `MapleLib/MapleLib/`: WZ/IMG parsing, crypto, file structures
- `docs/wz-format/`: WZ format and loading references
- `docs/hacreator-harepacker-architecture/`: architecture and IMG filesystem docs

## Working Rules For Agents
- Keep changes minimal and scoped to the request.
- Do not refactor unrelated files in the same pass.
- Avoid broad formatting-only edits.
- Preserve existing WinForms/WPF patterns and project structure.
- Use PowerShell-based searches by default in this repository unless you have already confirmed `rg` executes successfully in the current session.
- When using PowerShell-based search commands, exclude compiled outputs such as `bin/`, `obj/`, and compiled binary files (`.dll`, `.exe`, `.pdb`, `.cache`, `.resources`).
- Preferred PowerShell equivalents:
  - File discovery: `Get-ChildItem -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.Extension -notin '.dll', '.exe', '.pdb', '.cache', '.resources' }`
  - Name filtering: `Get-ChildItem -Recurse -File -Filter <name> | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.Extension -notin '.dll', '.exe', '.pdb', '.cache', '.resources' }`
  - Text search: `Get-ChildItem -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.Extension -notin '.dll', '.exe', '.pdb', '.cache', '.resources' } | Select-String -Pattern <text>`
- Do not change framework/runtime targets or package baselines unless requested.

## MapleLib Safety Contracts

MapleLib enforces library-wide safety contracts; read
`MapleLib/docs/safety-contracts.md` before changing its parsers, serializers
or tree walkers.

- Consume trees through the tolerant surface (`GetChildOrDefault`,
  `GetChildrenOrDefault`, `GetBytesOrEmpty`) instead of casting nodes or
  dereferencing `WzProperties` directly.
- Public parse entry points raise only the documented exception families;
  `MapleLib.Tests/WzMutationContractTests.cs` pins them, so extend it when
  adding an entry point.
- Parse content numbers culture-invariantly through `WzParse` and compose
  export paths only through the escaping helpers. Archive data is data, never
  a command.
- New `WzLib` files start with `#nullable enable`; widen existing files as
  they are touched. The rollout state is tracked in the contracts doc.

## Git
- When committing, include only files added or modified by the agent in this task; do not include unrelated pre-existing uncommitted changes. Every commit must include a detailed commit message body in addition to the title/subject line. The body should explain what changed, why it changed, and important implementation details or tradeoffs. Mention validation or manual verification only when it adds useful context; do not add boilerplate lines such as a build command succeeding with existing warnings or manual UI verification not being run.
- For commits that include `HaCreator/MapSimulator/` changes, prefix the commit subject with `[HaCreator] [MapSimulator] ` (example: `[HaCreator] [MapSimulator] Update minimap render bounds`).
- For commits that include other `HaCreator` changes, prefix the commit subject with `[HaCreator] ` (example: `[HaCreator] Update editor panel layout`).
- For commits that include `HaRepacker` changes, prefix the commit subject with `[HaRepacker] ` (example: `[HaRepacker] Fix IMG node rename validation`).
- For commits that include `MapleGame.Client/` changes, prefix the commit subject with `[MapleGame.Client] ` (example: `[MapleGame.Client] Update client launch dialog`).
- For commits that include `MapleGame.Runtime/` changes, prefix the commit subject with `[MapleGame.Runtime] ` (example: `[MapleGame.Runtime] Fix game state initialization`).
- For commits that include `docs/` changes, prefix the commit subject with `[docs] ` (example: `[docs] Update WZ format overview`).
- For commits made inside MapleLib or any other Git submodule, write the commit subject without a repository tag such as `[MapleLib] `.
- For UI behavior changes, include manual verification steps in your summary.

## High-Risk Areas (Extra Caution)
- WZ parsing/serialization and crypto paths in `MapleLib`
- Packing/extraction flows in `HaCreator/GUI` and `HaRepacker/GUI`
- MapSimulator rendering/input/state code in `HaCreator/MapSimulator`
- File hot-swap and cache lifecycle code

## Documentation Expectations
If behavior changes, update the closest relevant docs:
- WZ internals: `docs/wz-format/`
- Architecture/data flow: `docs/hacreator-harepacker-architecture/`
- Feature plans/design notes: `docs/architecture/`
