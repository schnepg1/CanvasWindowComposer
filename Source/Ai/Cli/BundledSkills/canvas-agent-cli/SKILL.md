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
