# Agent Guide

> [!NOTE]
> The original upstream repository (`oreyg/CanvasWindowComposer`) has been archived. This project is actively maintained and developed on the fork under `schnepg1/CanvasWindowComposer`; all development, branches, and Pull Requests must always target the `schnepg1` repository.

Read this file before working in this repository. It covers how to isolate
concurrent agent work and how to run the build and test suite safely. Domain
rules live in the subsystem guides below; read the one for the area you touch.

## Subsystem guides

| Area | Guide | Scope |
| :--- | :--- | :--- |
| `Source/Application/` | [Source/Application/AGENTS.md](Source/Application/AGENTS.md) | App shell, lifecycle, settings, updates, launch security. |
| `Source/Core/` | [Source/Core/AGENTS.md](Source/Core/AGENTS.md) | Virtual canvas model, window manager, placement planning, preview cache. |
| `Source/Workspace/` | [Source/Workspace/AGENTS.md](Source/Workspace/AGENTS.md) | Saved workspace, placeholders, zones, web resources, persistence. |
| `Source/Overlays/` | [Source/Overlays/AGENTS.md](Source/Overlays/AGENTS.md) | Overview, minimap, search, temporary areas, D3D/DWM presentation. |
| `Source/Backgrounds/` | [Source/Backgrounds/AGENTS.md](Source/Backgrounds/AGENTS.md) | Desktop backgrounds, atomic persistence, per-desktop undo/redo. |
| `Source/System/` | [Source/System/AGENTS.md](Source/System/AGENTS.md) | Win32 interop, input hooks, diagnostics, desktop/screen services. |
| `Source/Artwork/` | [Source/Artwork/AGENTS.md](Source/Artwork/AGENTS.md) | Card and icon artwork, logos, and their caches. |
| `Source/Ai/` | [Source/Ai/AGENTS.md](Source/Ai/AGENTS.md) | Herdr agent sessions, CLI named-pipe IPC, skill library, DPAPI token store. |
| `Modules/CanvasView/` | [Modules/CanvasView/AGENTS.md](Modules/CanvasView/AGENTS.md) | UI-free canvas model, geometry, annotations, zones. |
| `Modules/Kanban/` | [Modules/Kanban/AGENTS.md](Modules/Kanban/AGENTS.md) | UI-free project boards, dependency rules and task lifecycle. |
| `Modules/Ai/` | [Modules/Ai/AGENTS.md](Modules/Ai/AGENTS.md) | UI-free agent/session/model contracts. |
| `Modules/Dictation/` | [Modules/Dictation/AGENTS.md](Modules/Dictation/AGENTS.md) | UI-free dictation state machine, SSE client, server bootstrapper. |
| `Native/` | [Native/AGENTS.md](Native/AGENTS.md) | C++ mouse filter and input host. |
| `Tests/` | [Tests/AGENTS.md](Tests/AGENTS.md) | Test layout, categories, serialized runner, fixtures. |
| `Tools/` | [Tools/AGENTS.md](Tools/AGENTS.md) | Launcher, test runner, performance harness, release scripts. |

Subsystem guides override this file only for their own directory. A nested guide
(for example [Source/Overlays/Overview/AGENTS.md](Source/Overlays/Overview/AGENTS.md))
is more specific still: read it when you work in that folder.

## 1. Mandatory Entrypoint: Phase 0 Reconnaissance & Triage

Before creating worktrees, writing code, or running builds, **every agent must execute Phase 0**:

### Step 1: Codebase Reconnaissance (Read-Only)
- Inspect the repository to locate symbols, callers, interfaces, and existing tests relevant to the user's request.
- Assess architectural layers touched (`Source/` WPF UI, `Modules/`, `Native/` Win32/D3D interop, `Tests/`).
- Check for and adhere to any local `AGENTS.md` present within the subsystem directories you inspect (e.g., `Source/Overlays/Overview/AGENTS.md`).
- **Do not modify code or start builds during reconnaissance.**

### Step 2: Dynamic Blast Radius Assessment
Evaluate the task against these complexity criteria (no hardcoded keywords):
1. **Architectural Footprint**: Does the change span multiple subsystems, modify public interfaces, or touch more than 2–3 files?
2. **Native & Concurrency Risk**: Does it touch unmanaged Win32 handles (HWND, hooks, DWM thumbnails, DirectX), multi-threading dispatchers (`Dispatcher.Invoke`), or shared state?
3. **Verification Friction**: Does verification require running serialized desktop integration suites (`Tools\Run-Tests.ps1` under the machine-wide named mutex) rather than fast in-memory unit tests?
4. **Merge & Regression Hazard**: Is there significant risk of regression or merge conflicts with active target branches (e.g. `window_linking_workflows` or `main`)?

### Step 3: Triage Decision Gate
- **Route A: Solo Execution (`[TRIAGE: SOLO]`):**
  - Triggered **only if all** answers above are **NO**.
  - Execute directly within a single isolated worktree following the standard lifecycle (implement -> test -> review -> merge -> clean).
- **Route B: Multi-Agent Orchestration (`[TRIAGE: MULTI-AGENT]`):**
  - Triggered **if any** answer above is **YES**.
  - Follow the **Mission Orchestrator** protocol in Section 2 below.
  - **Do NOT read `.agents/teams/teams.yaml`, `.agents/teams/workflow.yaml`, or any `.agents/skills/*/SKILL.md` in the orchestrator context** (see Context Hygiene Rule below).

---

## 2. Multi-Agent Team Orchestration & Role Catalog

For complex tasks (`[TRIAGE: MULTI-AGENT]`), work is divided across specialized roles:

| Role | Skill File (For Subagent Only) | Core Mandate |
| :--- | :--- | :--- |
| **Architect** | `.agents/skills/architect-planning/SKILL.md` | Read-only analysis; drafts `ARCHITECTURE_PLAN.md` with atomic checklists and native test requirements. |
| **Programmer** | `.agents/skills/worktree-developer/SKILL.md` | Works in isolated worktree, writes code/tests, builds with locked dependencies, runs serialized tests. |
| **Reviewer** | `.agents/skills/code-reviewer/SKILL.md` | Cold-context review of diff vs. spec; audits WPF dispatcher and Win32 handle safety; renders `APPROVED` or `CHANGES_REQUESTED`. |
| **Merger** | `.agents/skills/branch-merger/SKILL.md` | Verifies reviewer approval, synchronizes target branch, executes merge and post-merge tests under named mutex. |
| **Conflict Resolver** | `.agents/skills/conflict-resolver/SKILL.md` | Exception-handler role; reconciles 3-way git conflicts, rebuilds, tests, and finalizes commit. |
| **Branch Cleaner** | `.agents/skills/worktree-cleaner/SKILL.md` | Verifies running `CanvasDesktop` or `dotnet` processes are stopped before removing worktree and branch. |

**Standard Stage Order:** `Architect -> Programmer <-> Reviewer (until APPROVED) -> Merger (or Conflict Resolver on conflict) -> Branch Cleaner`.

### Environment Adaptation & Context Hygiene

> [!IMPORTANT]
> **Orchestrator Context Hygiene Rule (Strict — Sub-Agent Environments):**
> When acting as **Mission Orchestrator** (e.g., Google Antigravity, OpenCode), you are **FORBIDDEN** from reading `.agents/skills/*/SKILL.md`, `.agents/teams/teams.yaml`, or `.agents/teams/workflow.yaml` yourself. Reading role procedures into the orchestrator bloats your context with implementation details that belong exclusively to each specialist subagent.
>
> Instead, you **MUST**:
> 1. Delegate **every** role in the sequence above via `invoke_subagent` (do not execute role steps directly in the orchestrator unless a tool/environment constraint prevents delegation).
> 2. Include in every subagent's prompt/system prompt:
>    *"Your first action MUST be to read `<exact SKILL.md path from the table above>` and follow all procedures and invariants defined in it."*
> 3. Pass only high-level task context, file paths, commit SHAs, and prior stage outputs/verdicts between subagents — never copy skill instructions into the orchestrator prompt.

- **Single-Agent Environments (Windsurf, Claude Code without subagents, Cursor, Aider):**
  Only when subagent delegation is unavailable may the primary agent read the relevant `.agents/skills/<role>/SKILL.md` on demand as it enters each stage sequentially:
  1. Produce `ARCHITECTURE_PLAN.md` and pause for user review.
  2. Implement and test within an isolated worktree.
  3. Generate a formal self-audit diff review before touching the merge step.
  4. Perform clean post-merge cleanup.

---

## 3. Parallel agents: use a git worktree

Never let two agents build or test in the same working copy. `bin/`, `obj/`,
`TestResults/` and the launcher's publish directories are shared state; concurrent
`dotnet build` or `dotnet test` runs there fail with file locks and stale binaries.

Each agent gets its own worktree and branch:

```powershell
# from the primary checkout
git worktree list
git worktree add "..\CanvasWindowComposer-<task>" -b "agent/<task>" HEAD
```

Then run every command inside that worktree. Do not edit or test the primary
checkout while another agent is using it.

Rules:

- One agent per worktree. Do not share a worktree between sessions.
- New untracked files (local config, logs) are not copied into a new worktree.
- Native and smoke tests still share the logged-in Windows desktop across
  worktrees. Run them through `Tools\Run-Tests.ps1`; it serializes runs with a
  machine-wide mutex.
- Finish by committing on the agent branch, then remove the worktree:
  `git worktree remove "..\CanvasWindowComposer-<task>"`. The branch remains.
- Never run `git worktree remove` while a process is still running from it.

## 4. Testing overview

Preferred entry point (works from any worktree):

```powershell
Tests\run_tests.bat -Configuration Release
# or directly
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release
```

The runner splits the suite into a fast half and a slow half. The fast half needs
only `dotnet`: no window, no app instance, no mutex, no preflight. The slow half
puts a window on screen or starts the app; it runs under a machine-wide named
mutex with Canvas closed. A full run does both, fast first, and proves that both
halves cover every discovered test. Each run writes to
`TestResults\run-<timestamp>-<pid>\` with `fast` and `slow` result folders.

Never run two slow test runs concurrently, and never bypass the mutex with direct
`dotnet test` while another run is active. `-Half Fast` is safe while Canvas is
open; it still shares `bin/` and `obj/`, so run one test run per worktree.

### Choosing the test scope

- Run `Tools\Run-Tests.ps1 -Changed` for an edit inside one area.
- Add `-Half Fast` to run only the fast half while Canvas stays open.
- Reserve the full suite for before a merge into `main`, and only with Patrick's approval.
- Use `-DryRun` to see what a run would do without running it, and `-Area <name>` to run one area.

Test layout, categories, runner switches, and fixture-path rules are documented
in [Tests/AGENTS.md](Tests/AGENTS.md). Read it before adding or moving tests.

## 5. Build and launch

```powershell
dotnet restore CanvasDesktop.slnx --locked-mode
dotnet build CanvasDesktop.slnx -c Release --no-restore
```

`CanvasDesktop.slnx` is the only build entry point. `global.json` pins the .NET 10
SDK feature band, and `Directory.Build.props` enables locked-mode restore and
NuGet audit warnings-as-errors. Keep every `packages.lock.json` in sync when you
intentionally change packages.

`Start-Canvas.cmd` builds from source, publishes to `publish-workspace` and
launches the app. Options: `--build`, `--diagnose`, `--no-launch`, `--no-dialog`,
`--no-select`. Exit a running instance through the tray menu before rebuilding.
Launcher, packaging and harness details are in [Tools/AGENTS.md](Tools/AGENTS.md).
