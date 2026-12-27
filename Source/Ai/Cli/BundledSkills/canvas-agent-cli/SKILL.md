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
List regular projects on the active desktop, their board id, folder, status counts, and Ready tasks. Read-only.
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
- `--project <zone-id|folder>` (required on first claim; the link records it for later verbs).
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
