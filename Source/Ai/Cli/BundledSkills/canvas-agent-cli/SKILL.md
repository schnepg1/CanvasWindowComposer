---
name: Canvas Agent CLI
description: Programmatically inspect and compose Canvas skills, agent templates, agent cards, and mission teams via CanvasDesktop --cli.
category: orchestration
tags: [canvas, cli, orchestration, skills, templates, teams]
---

# Canvas Agent CLI (`CanvasDesktop --cli`)

Use `CanvasDesktop.exe --cli <command> [options]` to inspect and compose skills, agent templates, agent cards, and mission teams in a running `CanvasDesktop` instance.

All commands communicate over the current-user named pipe `CanvasDesktop.AgentCli` using newline-delimited JSON and print a `CliCommandResponse` JSON object to stdout:

```json
{
  "ok": true,
  "data": { ... },
  "error": null
}
```

Exit code is `0` when `"ok": true`, and non-zero (`1`) on error or when `CanvasDesktop` is not running.

## Request / Response Schema

**Request (`CliCommandRequest`):**
```json
{
  "command": "card create",
  "args": {
    "template": "Code Reviewer",
    "x": 200,
    "y": 150
  }
}
```

**Response (`CliCommandResponse`):**
```json
{
  "ok": true,
  "data": {},
  "error": null
}
```

## Commands

### `skill list`
Lists all skills currently indexed in the unified skill library (`SkillLibraryPath`).
```powershell
CanvasDesktop.exe --cli skill list
```

### `skill create`
Creates or updates a local skill in the unified skill library.
Options:
- `--name <name>` (required): Display name of the skill.
- `--description <text>` (required): Concise description of what the skill does.
- `--body <markdown>` (optional): Markdown body of `SKILL.md`.
- `--slug <slug>` (optional): Folder slug override (defaults to normalized `--name`).
- `--tags <a,b>` (optional): Comma-separated tags (or JSON array).
- `--category <cat>` (optional): Optional category string.
```powershell
CanvasDesktop.exe --cli skill create --name "API Reviewer" --description "Reviews REST API contracts." --tags "api,review" --body "# API Reviewer"
```

### `skill import`
Imports external skills from configured CLI roots (`codex`, `claude`, `gemini`, `agents`, `opencode`) or a specific folder.
Options:
- `--folder <path>` (optional): Import a single skill folder containing `SKILL.md`.
```powershell
CanvasDesktop.exe --cli skill import
CanvasDesktop.exe --cli skill import --folder "C:\path\to\my-skill"
```

### `template list`
Lists all saved reusable agent templates in `agent-templates.json`.
```powershell
CanvasDesktop.exe --cli template list
```

### `template create`
Creates or updates a reusable agent template.
Options:
- `--name <name>` (required): Template name.
- `--profile <id>` (optional): Agent CLI profile (`codex`, `claude`, `gemini`, `opencode`, `agy`).
- `--role <text>` (optional): Docked Role note text.
- `--rules <text>` (optional): Docked Rules note text.
- `--skills <a,b>` (optional): Comma-separated skill IDs (or JSON array).
- `--ignore-project-skills` (optional): Opt out of inherited project skills.
- `--ignore-team-skills` (optional): Opt out of inherited team skills.
```powershell
CanvasDesktop.exe --cli template create --name "Code Reviewer" --profile claude --role "Review PR diffs" --skills "code-reviewer"
```

### `card create`
Instantiates a new agent card on the active desktop from a saved template.
Options:
- `--template <name-or-guid>` (required): Template name or GUID.
- `--x <number>` (optional, default `0`): World X coordinate.
- `--y <number>` (optional, default `0`): World Y coordinate.
- `--task <task-id>` (optional): Optional mission/team `AgentTaskId` to join.
```powershell
CanvasDesktop.exe --cli card create --template "Code Reviewer" --x 320 --y 240
```

### `card set-skills`
Updates the `Skills` plug slot on an existing agent card (without triggering live context resend).
Options:
- `--card <guid-or-name>` (required): Agent card GUID or card title.
- `--skills <a,b>` (required): Comma-separated skill IDs (or empty string to clear).
- `--ignore-project-skills <true|false>` (optional): Override project skill opt-out.
- `--ignore-team-skills <true|false>` (optional): Override team skill opt-out.
```powershell
CanvasDesktop.exe --cli card set-skills --card "Code Reviewer" --skills "code-reviewer,win32-audit"
```

### `team create`
Creates a new Mission/Team zone on the active desktop and populates it with cards from the specified templates.
Options:
- `--name <name>` (required): Team / Mission name.
- `--templates <a,b>` (optional): Comma-separated template names or GUIDs (or JSON array).
- `--x <number>` (optional): World X anchor (defaults to viewport center).
- `--y <number>` (optional): World Y anchor (defaults to viewport center).
- `--skills <a,b>` (optional): Team-level inherited skill IDs.
- `--ignore-project-skills` (optional): Opt the team out of project-level skills.
```powershell
CanvasDesktop.exe --cli team create --name "Release Squad" --templates "Architect,Code Reviewer" --skills "git-workflow"
```

## Kanban agent orchestration

Workers move their own Kanban cards over the same pipe. `Running` is an agent-execution state: the manual UI cannot enter or leave it, but the privileged `kanban` verbs can. The board task status is always authoritative; the sidecar link only records agent/session/worktree metadata.

**Project targeting (`--project`):** pass the regular project zone id OR the canonical main-repo `ProjectFolderPath`. A `team create` mission/pod creates a **mission zone** that Kanban project listing excludes — do not pass a worker's linked `agent/<task>` worktree path as `--project`; that path is sidecar metadata, not the project identity. Resolve the regular zone with `kanban boards`.

### `kanban boards`
List regular projects on the active desktop with their board id, canonical folder, and status counts (including the `ready` count). Read-only; fetch the actual Ready tasks with `kanban list --status ready`.
```powershell
CanvasDesktop.exe --cli kanban boards
```

### `kanban list`
List one board's tasks (dependencies, unmet prerequisites, timestamps) joined to agent links.
Options:
- `--project <zone-id|main-repo-folder>` (required).
- `--status <backlog|ready|running|review|done|blocked|archived>` (optional filter).
```powershell
CanvasDesktop.exe --cli kanban list --project "G:\Coding\Projects\Canvas\CanvasWindowComposer" --status ready
```

### `kanban claim`
Privileged `Ready -> Running`. Re-checks that every prerequisite is Done, then upserts the agent link. The live session and worktree/branch are resolved host-side from the worker card; workers do not assert session-core/address/created ids.
Options:
- `--task <id>` (required).
- `--project <zone-id|canonical-main-folder>` (required for claim: claim always creates the link, and later `move`/`link`/`send-home` infer the project from that link when `--project` is omitted).
- `--card <id-or-name>` (worker agent card).
- `--worktree <path>`, `--branch <name>`, `--template <id>`, `--role <programmer|reviewer|merger>`, `--note <text>` (optional overrides/metadata).
```powershell
CanvasDesktop.exe --cli kanban claim --task <task-guid> --project <zone-guid> --card <worker-card> --worktree "G:\wt\agent-task" --branch "agent/task" --role programmer
```
A failed claim (unmet prerequisites, invalid transition, project not found) returns `"ok": false` with a user-safe message.

### `kanban move`
Move a task. Execution-owned pairs route to the privileged API (`Ready->Running`, `Running->Review`, `Running->Blocked`, `Review->Running`); everything else uses the normal manual move (notably `Review->Done` after approval+merge, and `Review/Blocked->Ready`).
Options:
- `--task <id>` (required), `--status <review|blocked|ready|done|running>` (required).
- `--project <zone-id|folder>` (optional; inferred from the existing link when omitted).
- `--card <id-or-name>`, `--note <text>` (optional).
```powershell
CanvasDesktop.exe --cli kanban move --task <task-guid> --status review --note "Implemented; fast tests green."
```
If the response error says the change is **"in memory; not saved"** (`PersistenceFailed`), the move and any `Changed` notification already happened — retry/alert rather than assuming a rollback. `ProjectNotFound` means the zone/folder is not an active regular project (mission zones and linked worktree paths are not projects).

### `kanban link`
Upsert session/worktree/branch/role/status/note onto the existing link without a board move. At least one of `--task` or `--card` is required; the link must already exist from `kanban claim` (there is no `--project` on this verb).
Options: `--task <id>` or `--card <id-or-name>`; optional `--worktree`, `--branch`, `--template`, `--role`, `--status`, `--note`.
```powershell
CanvasDesktop.exe --cli kanban link --task <task-guid> --role reviewer --status review
```

### `kanban send-home`
Stop the worker's live agent session and mark its link `sent-home`. Default `--cleanup keep` performs no file or branch deletion.
Options:
- `--card <id-or-name>` (required).
- `--cleanup <keep|worktree|all>` (default `keep`). In this build, `worktree`/`all` report `confirmationRequired: true` with a warning: git worktree/branch removal and the dirty/unpushed safety gate arrive in a later phase; **no worktree or branch is deleted now**.
- `--force` (parsed; reserved for the later dirty/unpushed confirmation gate).
```powershell
CanvasDesktop.exe --cli kanban send-home --card <worker-card>
```

### Lifecycle summary
Orchestrator selects dependency-ready Ready tasks (`kanban boards`/`kanban list`), spawns isolated `agent/<task>` workers, and each worker runs `kanban claim` (`Ready->Running`), implements + fast-tests, then `kanban move --status review` (`Running->Review`). Reviewer changes-requested returns `Review->Running` (privileged re-claim); approval + merge completes `Review->Done` via the manual path. Failure/blocked goes `Running->Blocked`; releasing a claim without handoff is `Running->Blocked` then manual `Blocked->Ready` (there is no direct `Running->Ready`).

---

## Kanban orchestration playbook (Ready → worker delegation)

Step-by-step runbook for an **orchestrator agent** that delegates dependency-ready tasks to isolated worker agents, and for the **programmer / reviewer / merger workers** it launches. The verb reference above is the contract; this section is the workflow.

### v1 boundary (read first)

- The orchestrator is an agent (or human) **outside** the Canvas app. It creates git worktrees and launches background workers through herdr/`hc` (or manual terminals). In v1 there is **no C# in-app `hc`/`Process` worker spawner** and **no new inline-canvas per-card button/hit-region UI** (`KanbanInlineAction`, `ProjectKanbanLayer`, `KanbanBoardDragTool`, `ZoneUi` click routing). The named-pipe CLI plus this bundled skill is the control plane; open boards refresh from `KanbanService.Changed`.
- `kanban send-home` is the safe P2 stub: it stops the live session and marks the link, but `--cleanup worktree|all` deletes **no** worktree/branch and returns `confirmationRequired: true` even with `--force`. Real cleanup, the dirty/unpushed safety planner, and the agent-card button/dialog are a later phase (P4). Do not run destructive `git worktree remove` / `git branch -D` unless the orchestrator/user explicitly directs it.
- There is no persisted template↔zone map and no schema/FK change in v1. Set up templates/teams/cards/skills with the existing verbs (`template create`, `team create`, `card create`, `card set-skills`, `skill create`); the claim sidecar link carries per-task template/role/worktree/branch.

### Orchestrator runbook

1. **Discover regular projects.** Run `kanban boards`. Each row gives `projectId` (the regular zone id), `name`, `folder` (the canonical main-repo `ProjectFolderPath`), `boardId`, and counts (`total`, `ready`, `running`, `review`, `done`, `blocked`). A `team create` pod is a **mission zone** and is excluded here — if your orchestrator pod was created with `team create`, do not use that mission zone id; target the regular project zone that owns the board.
2. **Select dependency-ready Ready tasks.** For each project with `ready > 0`, run `kanban list --project <projectId|folder> --status ready`. Pick tasks whose `unmetDependencyIds` is empty. The server re-validates dependencies at claim time, so a task can still be rejected if a prerequisite reopened after it became Ready. Each task's `link` (when present) shows its current worktree/branch/template/role/status.
3. **Isolate one worktree per task.** From the zone's canonical `folder` (the main repository), create a linked worktree on a new branch, for example:
   ```powershell
   git -C "<main-repo-folder>" worktree add "..\CanvasWindowComposer-agent-<task-slug>" -b "agent/<task-slug>" HEAD
   ```
   Never reuse the main checkout, another agent's worktree, or a `team create` mission folder. The linked `agent/<task>` path is execution metadata for the claim link — it is **not** the project identity.
4. **Launch one background worker per task via herdr/`hc`.** Generic shape:
   ```
   hc run --bg --name kanban-<task-slug> --cwd <worktree> --label role=programmer --label model=<model> <worker-cli> <prompt>
   ```
   `<worker-cli>` is the worker agent command (for example `command-code`, `claude`, `codex`, or another supported CLI). Pass the claim context in the prompt/environment so the worker does not guess: regular `--project` (zone id or canonical main folder), `--task`, `--card`, `--worktree`, `--branch agent/<task-slug>`, `--role programmer`, and `--template` if used. The C# app does **not** spawn `hc` in v1; if `hc` is unavailable, perform the same isolation/launch manually in a terminal and hand the worker the claim command.
5. **Track through the link.** The claim response returns the sidecar `link` (task ↔ card/session/worktree/branch/role/status). Poll `kanban boards` / `kanban list` for status as workers move cards. Do not edit board JSON or the sidecar file by hand.

### Worker runbook (programmer)

1. Read this skill and the task description. Use the `--project`, `--task`, `--card`, `--worktree`, `--branch`, `--role` (and optional `--template`) values the orchestrator provided.
2. **Claim** (`Ready -> Running` and create the link):
   ```powershell
   CanvasDesktop.exe --cli kanban claim --task <id> --project <zoneId|canonical-main-folder> --card <cardIdOrName> --worktree "<worktree>" --branch "agent/<task-slug>" --role programmer
   ```
   `--project` is required for claim and must be the **regular** project zone id or its canonical main-repo folder — never your linked `agent/<task>` worktree path and never a mission/pod zone. On success the task is `Running`; the response includes the persisted `link` and `linkSaved`. If claim fails (unmet prerequisites, invalid transition, `ProjectNotFound`), report the message back and do not start editing.
3. **Implement and verify** inside your isolated worktree. Build and run the fast checks only (for example `Tools\Run-Tests.ps1 -Half Fast` or the repo's documented fast build/test). Do not run the full/slow/native/Desktop suite, the machine mutex, or close the running Canvas instance unless explicitly instructed.
4. **Handoff to review** (`Running -> Review`):
   ```powershell
   CanvasDesktop.exe --cli kanban move --task <id> --status review --note "Implemented; fast tests green."
   ```
   If the error says the change is **"in memory; not saved"** (`PersistenceFailed`), the in-memory move and any board refresh already happened — retry the save or alert the orchestrator; do not assume a rollback or redo the work.

### Reviewer / merger handoff

- **Changes requested:** move `Review -> Running` (privileged re-claim):
  ```powershell
  CanvasDesktop.exe --cli kanban move --task <id> --status running --note "changes requested: <what to fix>"
  ```
  The programmer addresses the feedback and moves back to `review`.
- **Approved + merged:** complete `Review -> Done` through the **normal manual** move (this transition is already legal; it is not a privileged/execution hop and there is no separate Merge status in v1):
  ```powershell
  CanvasDesktop.exe --cli kanban move --task <id> --status done --note "approved and merged"
  ```
- **Blocked:** `Running -> Blocked` is privileged (`kanban move --status blocked`). There is no direct `Running -> Ready` release; to return a claim to the queue go `Running -> Blocked` then the manual `Blocked -> Ready` (`kanban move --status ready`).
- **Send home:** `kanban send-home --card <idOrName>` stops the live session and marks the link `sent-home`. `--cleanup worktree|all` is a non-destructive stub in this build (see the v1 boundary).

### Project scoping and the mission trap

`team create` / pod zones are mission zones (`AgentTaskId` set, `IsMission` true) and are excluded by project lookup, so the orchestrator pod is never the board-owning project. Always pass the **regular** project zone id or its canonical main-repo `ProjectFolderPath` via `--project`. The per-task linked worktree (`agent/<task>`) is sidecar metadata stored on the claim link; passing that worktree path as `--project` resolves to no regular zone and returns `ProjectNotFound`. Resolve the correct zone id/folder with `kanban boards`.
