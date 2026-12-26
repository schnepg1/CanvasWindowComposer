# AI Mission Control: Multi-Agent Spatial Telemetry & Orchestration Engine

> **CanvasWindowComposer as an AI Operating System & Live Mission Deck**  
> *Transforming autonomous coding agents into real-time, visual spatial workflows on your desktop canvas.*

---

## 1. Executive Overview

**AI Mission Control** is a vendor-neutral, multi-agent software engineering rig and real-time visual telemetry engine integrated directly into **CanvasWindowComposer**.

Historically, when autonomous coding agents (such as Google Antigravity, Gemini CLI, Claude Code, Windsurf/Codium, or OpenCode) work on complex features, their internal progress—planning, editing, testing under locks, reviewing diffs, and resolving merge conflicts—remains trapped inside text chat windows and terminal logs.

AI Mission Control bridges this gap by turning your infinite spatial desktop into an **active mission control deck**:

1. **Autonomous Team Orchestration**: Deconstructs complex user requests into specialized agent roles with strict context boundaries, peer review loops, and isolated git worktrees.
2. **Invisible Real-Time Telemetry**: Captures tool execution and agent lifecycle transitions in real time without requiring the model to waste tokens or call special status tools.
3. **Dynamic Canvas Materialization**: Materializes task-specific visual team pods on the desktop canvas with animated HUD glows (Cyan for Working, Amber for Testing, Emerald Green for Done, Orange for Blocked, Red for Error) and Fluent status/detail pills.
4. **Persistent Spatial Control & Grouped Movement**: Lets users find a pod in the project navigator, drag its frame to move all role cards and connectors in one undoable operation, and persist positions across app restarts.
5. **Universal & Config-Driven**: Decoupled from .NET/WPF specifics, operating out of the box across any language or framework (Python, Node.js, Rust, Go, Java, or C#) with zero external NuGet dependencies.

The delivered task-pod implementation was merged in [PR #33](https://github.com/schnepg1/CanvasWindowComposer/pull/33).
For a shorter operational runbook, see [Agent team pods](team-pods.md).
For deep multi-agent coordination theory, topology trade-offs, and the learning module architecture, see [AI Agent Orchestration Theory](ai-agents-orchestration-theory.md).

---

## 2. End-to-End System Architecture

```mermaid
flowchart TD
    subgraph AgentEnvironment ["1. Agent Harness (Antigravity / Windsurf / Claude Code / CLI)"]
        User(["User Prompt"]) --> Triage{"Phase 0 Triage"}
        Triage -->|Solo Task| Solo["Solo Worktree Developer"]
        Triage -->|Complex Task| Orch["Mission Orchestrator"]
        Orch --> Roles["Sub-Agent Team\n(Architect, Programmer, Reviewer, Merger, Cleaner)"]
    end

    subgraph TelemetryPipeline ["2. Lifecycle Telemetry & Bus"]
        Roles -->|Tool Calls & Stop| HookRunner["Hook Runner"]
        ConfigHooks[".agents/hooks.json"] -.->|Configures| HookRunner
        HookRunner -->|PreToolUse / Stop| HookScript[".agents/scripts/telemetry-hook.cmd\ntelemetry-hook.ps1"]
        TeamsConfig[".agents/teams/teams.yaml"] -.->|Regex & Mutex Config| HookScript
        HookScript -->|Set-TeamTelemetry.ps1| StateFile[".agents/teams/state.json\nAppData/CanvasWindowComposer/.../state.json"]
    end

    subgraph CanvasHost ["3. CanvasWindowComposer Desktop Runtime"]
        StateFile -->|Dual Watcher + 300ms Mutex Probe| TelemetryProvider["WindowsNativeTelemetryProvider"]
        ConfigReader["TeamTelemetryConfig (teams.yaml)"] -.->|Disables Polling if Mutex is Null| TelemetryProvider
        TelemetryProvider -->|TelemetryUpdated Event| OverviewMgr["OverviewManager"]
        OverviewMgr -->|Auto-Reconcile or Toolbelt Toggle| PodService["TeamPodService / SectorManager"]
        PodService --> Layout["TeamPodLayout + CanvasComposer"]
        Layout --> Zone["WorkspaceZone: AI Mission Control: task name"]
        Layout --> Cards["CanvasAnnotation Cards & Connectors"]
        TelemetryProvider --> Painter["CanvasAnnotationLayer + Fluent Badge"]
        Painter --> GlowShader["Animated Glow Shaders & Status Pills"]
    end
```

The host targets .NET 10 on Windows and uses WPF-UI. The Canvas runtime consumes external agent telemetry and manages the visual desktop environment.

---

## 3. The 7-Role Multi-Agent Team Rig

For non-trivial features, the system splits engineering labor across specialized roles defined in [`.agents/skills/`](../.agents/skills/) and [`.agents/teams/teams.yaml`](../.agents/teams/teams.yaml). Each role operates with isolated context to eliminate confirmation bias and context rot:

```mermaid
sequenceDiagram
    autonumber
    actor User
    participant Orch as Mission Orchestrator
    participant Arch as System Architect
    participant Prog as Worktree Programmer
    participant Rev as Quality Reviewer
    participant Merge as Branch Merger
    participant Res as Conflict Resolver
    participant Clean as Branch Cleaner

    User->>Orch: User Feature Request
    Note over Orch: Phase 0 Triage: [TRIAGE: MULTI-AGENT]

    %% Planning
    Orch->>Arch: 1. Request Architecture Plan
    Note over Arch: Read-Only Reconnaissance<br/>Evaluates Threading & Locks
    Arch-->>Orch: Returns ARCHITECTURE_PLAN.md

    %% Dev & Review
    rect rgb(240, 248, 255)
    Note over Orch,Rev: Development & Peer Review Loop
    Orch->>Prog: 2. Dispatch Spec & Tasks
    Note over Prog: Creates ..\CanvasWindowComposer-<task><br/>Writes Code & Tests under Mutex
    Prog-->>Orch: Implementation Complete (Commit)

    Orch->>Rev: 3. Cold-Context Review (Diff vs Spec)
    Note over Rev: Audits Threading, Leaks & Coverage
    alt Changes Requested
        Rev-->>Orch: VERDICT: CHANGES_REQUESTED
        Orch->>Prog: Forward Remediation Checklist
    else Approved
        Rev-->>Orch: VERDICT: APPROVED
    end
    end

    %% Merge & Hygiene
    rect rgb(245, 255, 245)
    Note over Orch,Clean: Integration & Worktree Cleanup
    Orch->>Merge: 4. Merge Agent Branch into Target
    alt Git Conflict Detected
        Merge-->>Orch: Merge Conflict!
        Orch->>Res: Intervene: Resolve 3-Way Conflicts
        Res-->>Orch: Conflicts Reconciled & Tests Pass
    else Clean Merge
        Merge-->>Orch: Merge Successful
    end
    Orch->>Clean: 5. Hygiene Check & Worktree Removal
    Note over Clean: Verifies No Process Locks<br/>Prunes Temporary Worktree
    Clean-->>Orch: Worktree Pruned
    end

    Orch->>User: Feature Delivered & Cleaned
```

### Role Matrix

| Role | Responsibility | Skill Folder | Safety Constraints |
| :--- | :--- | :--- | :--- |
| **Mission Orchestrator** | Team coordinator, task router, triage gatekeeper | *Entry Agent* | Never modifies code directly. Enforces transitions. |
| **System Architect** | Reconnaissance, technical spec, atomic checklists | [`.agents/skills/architect-planning`](../.agents/skills/architect-planning) | Read-only codebase access. No builds or edits. |
| **Worktree Programmer** | Isolated production code & test implementation | [`.agents/skills/worktree-developer`](../.agents/skills/worktree-developer) | Always executes in `..\CanvasWindowComposer-<task>`. Runs serialized tests. |
| **Quality Reviewer** | Blind diff review vs spec, handles & threading audit | [`.agents/skills/code-reviewer`](../.agents/skills/code-reviewer) | Fresh, unpolluted context. Re-runs tests under named mutex. |
| **Branch Merger** | Verifies approvals, fast-forwards/merges branch | [`.agents/skills/branch-merger`](../.agents/skills/branch-merger) | Re-runs full test suite post-merge. Escalates conflicts. |
| **Conflict Resolver** | Reconciles 3-way conflicts, restores invariants | [`.agents/skills/conflict-resolver`](../.agents/skills/conflict-resolver) | Preserves upstream intent while keeping new feature additions. |
| **Branch Cleaner** | Prunes worktree directory and local branch | [`.agents/skills/worktree-cleaner`](../.agents/skills/worktree-cleaner) | Verifies no `dotnet` or `CanvasDesktop` locks exist before removal. |

---

## 4. Autonomous Telemetry & Lifecycle Hooks

To eliminate token waste and manual status reporting, agent activities are tracked through transparent lifecycle hooks:

### A. The Hook Configuration
Defined in [`.agents/hooks.json`](../.agents/hooks.json):
```json
{
  "hooks": [
    {
      "name": "Canvas Team Telemetry - PreToolUse",
      "event": "PreToolUse",
      "command": "cmd.exe /c \"%~dp0scripts\\telemetry-hook.cmd\" PreToolUse"
    },
    {
      "name": "Canvas Team Telemetry - Stop",
      "event": "Stop",
      "command": "cmd.exe /c \"%~dp0scripts\\telemetry-hook.cmd\" Stop"
    }
  ]
}
```

### B. Hook Protocol & Stream Safety
The Antigravity hook runner communicates with `.agents/scripts/telemetry-hook.cmd` via stdin and stdout.
* **PreToolUse Protocol**: The hook runner expects `{"decision":"allow"}` on stdout. Any syntax error or unexpected text printed to stdout causes hook runner deserialization crashes.
* **Batch Wrapper (`telemetry-hook.cmd`)**: Invokes PowerShell with `-NoProfile -NonInteractive -File` to prevent shell variable expansion of `$s`.
* **Tool Deduction**:
  * Running test commands (`Run-Tests`, `dotnet test`, `pytest`, `npm test`, `cargo test`) $\to$ marks **Programmer** and **Reviewer** as **Testing**.
  * Editing `ARCHITECTURE_PLAN.md` $\to$ marks **Architect** as **Working**.
  * Editing source code $\to$ marks **Programmer** as **Working**.
  * Reading files / reviewing diffs $\to$ marks **Reviewer** as **Working**.
  * Running `git merge` $\to$ marks **Merger** as **Working**.
  * Running `git worktree remove` $\to$ marks **Cleaner** as **Working**.
  * Agent finishes invocation (`Stop` event) $\to$ marks working roles as **Done**.

---

## 5. Multi-Tenant Task Pods, Stable Placement, Group Movement & Undo

AI Mission Control supports multi-task concurrency across parallel agent teams:

### A. Task-Scoped State Schema
In `.agents/teams/state.json`:
```json
{
  "activeTaskId": "window_linking_42",
  "teams": {
    "window_linking_42": {
      "name": "Feature: Window Linking",
      "taskId": "window_linking_42",
      "activeRole": "programmer",
      "status": "Active",
      "roles": {
        "architect": { "state": "Done", "detail": "Spec approved" },
        "programmer": { "state": "Working", "detail": "Editing WindowManager.cs" },
        "reviewer": { "state": "Idle", "detail": "" }
      }
    }
  },
  "roles": {
    "programmer": { "state": "Working", "detail": "Editing WindowManager.cs" }
  }
}
```

### B. Cross-Worktree Rendezvous Hub
Sub-agents often execute inside separate worktrees (`..\CanvasWindowComposer-<task>`). To ensure the primary host application captures events from external worktrees:
* `telemetry-hook.ps1` dual-writes to the local workspace and `%APPDATA%\CanvasWindowComposer\Teams\state.json`.
* `WindowsNativeTelemetryProvider.cs` watches both local and AppData directories simultaneously.
* `Set-TeamTelemetry.ps1` locks updates with a named mutex (`Local\CanvasWindowComposer.Telemetry.<hash>`) and uses atomic temporary-file replacement.

### C. Move, Undo, and Persist the Whole Container
Open the interactive canvas and locate the mission-control area in the project navigator:
* **Group Movement**: Dragging the zone's outlined header moves role cards, connectors, and member windows together in a single undoable transaction.
* **Undo & Redo**: Fully restores the group bounds and annotations.
* **Persistence**: Task identity keeps cards linked across restarts:
  * `workspace.json`: stores frame bounds and `AgentTaskId`.
  * `annotations.json`: stores card/connector bounds, `AgentTaskId`, and `AgentRole`.

---

## 6. Config-Driven & Multi-Language Design

The system is decoupled from WPF/.NET specifics, making it universal for any repository:

### A. Zero-Overhead Hardware Mutex Configuration
In `.agents/teams/teams.yaml`:
```yaml
telemetry:
  # Optional: Named OS mutex for desktop tests (null/omitted disables polling timer completely)
  mutex_name: "Global\\CanvasWindowComposer.Tests"
  # Custom or universal test runner regex
  test_command_pattern: "Run-Tests|dotnet test|pytest|npm test|cargo test|go test|mvn test"
  # Active CVL visualization template
  cvl_template: "Modules/CanvasView/Assets/team_architecture_cvl.json"
```
* **Desktop Repos**: Polls the named mutex every 300ms to detect hardware test runs.
* **Web / Python / Rust Repos**: When `mutex_name` is omitted or null, `_pollTimer` is **completely null**, creating **zero background thread wakeups and zero polling overhead**.

### B. Universal Test Runner Detection
`telemetry-hook.ps1` automatically detects test executions across:
* **Python**: `pytest`, `python -m unittest`
* **Node.js**: `npm test`, `yarn test`, `pnpm test`
* **Rust**: `cargo test`
* **Go**: `go test`
* **Java**: `mvn test`, `gradle test`, `gradlew test`
* **.NET**: `dotnet test`, `Run-Tests.ps1`

### C. Zero NuGet Dependencies
The configuration model and the native provider live in `Modules/CanvasView` (`TeamTelemetryConfig.cs`, `WindowsNativeTelemetryProvider.cs`), and the CVL template ships there as `Assets/team_architecture_cvl.json`, compiled in as `CanvasDesktop.TeamPod.json`. The app therefore builds and loads its template without reading the `.agents/` rig directory. The provider still discovers agent-written `state.json` files at runtime; that file, not the rig, is the telemetry input. Configuration reading is implemented using pure BCL regex line parsing. It introduces zero NuGet dependencies and preserves `packages.lock.json` locked-mode compilation in CI.

---

## 7. Canvas Spatial User Interface

### A. The Toolbelt Context Menu Toggle
Users can toggle the AI Operations area directly from the Canvas Toolbelt:
1. Click the **"..." (More actions)** button on the floating toolbelt.
2. Select **"AI Teams Mission Control"** (with compose glyph and checkmark).
3. **Toggled ON**: Instantiates the visual pod and **smoothly centers/fits the camera** to it (`NavigateToCamera`). It remains persistent and will never randomly vanish.
4. **Toggled OFF**: Hides/cleans pod annotations and zones from the workspace.

### B. Live HUD Glow Shaders & Fluent Status Pills

Each card carries an animated HUD glow and Fluent status badge:

| State | Status Pill | HUD Glow Color | RGB Hex | Meaning |
| :--- | :--- | :--- | :--- | :--- |
| **Idle** | Gray pill | *None* | `#94A3B8` | Registered role has no active report. |
| **Working** | Cyan pill | Cyan / Sky Blue | `#38BDF8` | Agent is actively planning, writing code, or executing tools. |
| **Testing** | Amber pill | Amber / Orange | `#F59E0B` | Agent is running the test suite or holding the test mutex. |
| **Blocked** | Orange pill | Vivid Orange | `#FB923C` | Agent is paused waiting for peer review or user confirmation. |
| **Done** | Green pill | Emerald Green | `#10B981` | Phase or task successfully completed. |
| **Error** | Red pill | Crimson Red | `#EF4444` | Build failure, test failure, or merge conflict. |

---

## 8. Quickstart Guide: Adding Mission Control to Any Project

To enable AI Mission Control in a new project (e.g. `MyNextJsApp` or `FastApiBackend`):

1. **Keep CanvasWindowComposer running**.
2. **Copy `.agents/`**: Copy the `.agents/` folder into your project root.
3. **Configure `teams.yaml`**:
   ```yaml
   telemetry:
     mutex_name: null  # No Windows desktop mutex required
     test_command_pattern: "pytest|npm test"
   ```
4. **Run Cross-Tool Symlinks**:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .agents\scripts\setup-agent-links.ps1
   ```
5. **Start Coding**: Launch your preferred agent (Antigravity, Windsurf, Claude Code, Cursor).
6. **Open Canvas**: In CanvasWindowComposer, click **`...` $\to$ `AI Teams Mission Control`** to watch your AI team collaborate in real time!

---

## 9. Verification and Delivery Record

[PR #33](https://github.com/schnepg1/CanvasWindowComposer/pull/33) and subsequent orchestration enhancements delivered:

| Verification Component | Status | Details |
| :--- | :--- | :--- |
| **Locked Restore & Windows Build** | **Passed** | 0 warnings, 0 errors with locked-mode restore (`CanvasDesktop.slnx`). |
| **Headless AI & Telemetry Suite** | **Passed** | 93 tests passed covering concurrent writers, UTF-8 limits, and atomic replacement. |
| **Config-Driven Mutex Tests** | **Passed** | Tests verify `_pollTimer` disabled when mutex is null; custom mutex support verified. |
| **Visual Pod & Badge Tests** | **Passed** | Tests verify stable IDs, bound connectors, and Fluent badge state rendering. |
| **Multi-Language Regex Tests** | **Passed** | Verified matching for `pytest`, `npm test`, `cargo test`, `go test`, `mvn test`, `dotnet test`. |

---

## 10. Conversation continuity roadmap

| Phase | Deliverable |
| --- | --- |
| 1–2 | Preserve history and resume a specific provider session on its own card. |
| 3–4 | Card and project history, search, rename, pin, archive and restore. |
| 5 | Extend discovery and exact-session resume to Claude Code and Gemini CLI. |
| 6 | Review and export messages, branch a conversation, and prepare a reviewed handoff for another agent. |
| 7 | **PLANNING ONLY** — manager orbs. Stop after design review materials. |

### Phase 5 and 6 usage

Open **Chat history → Project history** on a supported agent card. The list includes eligible cards in the same project folder on the current desktop. Search by title, card name, message text or exact session ID. Use **Read** to inspect saved text, export Markdown or edit a handoff. **Copy handoff** includes the source card and session ID. Paste it into the receiving card and review before sending. The draft uses local excerpts from the opening request and recent exchange. No model runs to summarize it.

| Provider | Session source | Resume | Branch |
| --- | --- | --- | --- |
| Codex | Card-local SQLite index and paginated thread history | Exact ID | Native fork |
| OpenCode | Card-local SQLite sessions and text parts | Exact ID | Native fork |
| Claude Code | Project JSONL with matching working directory | Exact ID | Native fork |
| Gemini CLI | Project-matched JSON or JSONL in the isolated Gemini home | Exact ID | Use an edited handoff in a new chat |

Use **Branch** to continue independently on the original card without replaying its task. Stop a running agent on that card before switching. Restore archived discussions before resuming. Antigravity and Gemini CLI use separate histories. Provider cleanup or format changes can limit what remains readable. Export important discussions before removing the source. Provider formats are described in [Claude Code session management](https://code.claude.com/docs/en/how-claude-code-works), [Gemini CLI session management](https://geminicli.com/docs/cli/session-management/) and [Gemini's recording service](https://github.com/google-gemini/gemini-cli/blob/main/packages/core/src/services/chatRecordingService.ts).

## 11. Phase 7 — Project Manager and General Manager orbs [PLANNING ONLY]

> **STOP. This is the final phase.** Prepare the design for user review only. The examples, prototype ideas and checks below describe a possible future implementation. Do not build, enable, launch or delegate implementation of any orb, manager, microphone or routing feature without a separate explicit request after review.

**Design proposal following persistent card conversations and project history.** Give each enabled project one persistent manager. The long-term goal is to let you talk to a single General Manager across projects while keeping every underlying discussion reachable. Timings and distances below are prototype values.

### The experience

Pan into a product launch project. Once the view settles, a small plume of smoke gathers beside the pointer. Point at a cluster of notes, move onto the orb and hold. Two symbols unfold around it. Choose the microphone and ask “What’s blocking these items?” The draft shows the recipient, the question and the selected notes. Adjust the circle before sending.

The Project Manager finds that Design is waiting on Engineering. It shows the two source cards and offers to ask Engineering. A reply arrives in the same discussion even if you have switched projects. Later, ask the General Manager “Which launches need a decision from me?” Each answer links to the responsible project and the original question.

### One visible orb, distinct identities

- **Enable per project.** Offer “Enable Project Manager” on a project zone. Choose an existing agent card or create one. Save the stable project ID, manager card ID and selected conversation ID. A second view of that project reuses the same manager. Offer explicit relinking for a missing card, changed provider or moved folder. Never silently substitute the latest thread.
- **General Manager.** Give the workspace an optional manager with its own conversation. Show it when summoned or zoomed out beyond a single project. Let the user lock it in place while visiting projects, then return to automatic scope. Show one orb at a time. Label its identity and destination on hover and in every draft.
- **Arrival.** After the viewport center settles inside an enabled project for about 800 ms, bring its manager into view. Ignore fast flyovers, camera animation and temporary areas. Prefer the deepest eligible project in nested zones. Keep the current selection on ambiguous overlap or offer a choice. Delay departure briefly to prevent flicker at boundaries.
- **Continuity.** Freeze the recipient during a hold, draft, recording or context selection. Preserve drafts by identity, keep active work running offscreen and route replies to their originating thread. Entering a zone alone starts no model, microphone, capture or paid work.

### Motion and interaction

| Moment | Proposed behavior |
| --- | --- |
| Following | A translucent, slowly curling smoky halo trails a compact luminous core. Ease toward a point about 72 screen pixels from the pointer at normal DPI. Prefer open space away from text, handles and menus. Flip sides near edges and fade or park when no safe position exists. |
| Approaching | When the cursor moves deliberately toward the orb, stop following so the user can catch it. Only the visible core accepts input. Smoke is click-through. Suspend pursuit during drags, selection, drawing, panning and text entry. |
| Hovering | Occasionally curl a wisp toward the pointer, form a tiny orbit or briefly split and reunite. Randomize the visual response with a cooldown. Keep the hit target still. Play never selects an action or moves the pointer. |
| Holding | Hold the core for roughly 350 ms. Show a progress ring, then fan out exactly two labeled icons, **Text** and **Mic**. Release over a target to select it or release on the core to leave the choices open. Escape or an outside click cancels. A short click or keyboard shortcut opens the same choices. |
| Speaking or typing | Text opens a focused composer. Mic explicitly starts dictation with a visible listening state, Stop and Cancel. Show an editable transcript and require Send. If dictation is unavailable, keep the text draft usable. |
| Awaiting a decision | A quiet pulse indicates outstanding requests. Open the conversation to inspect them. Never chase the pointer more aggressively or interrupt another interaction. |

Offer a stationary dock, reduced motion, accessible labels and a per-project hide switch. Reuse Canvas layer ordering and frame scheduling. Stop animation when hidden or settled. Test screen edges, mixed DPI, fast pointer reversals and normal clicks near the orb.

### What each manager knows

Use the zone tree to suggest a reporting structure. Store confirmed relationships separately so moving a rectangle cannot silently change authority. Departments are optional. Small projects can route directly to specialists.

| Level | Default knowledge | What travels upward |
| --- | --- | --- |
| General Manager | Enabled project directory, managers, objectives, last update and allowed capabilities | Cross-project conflicts, priorities and decisions requiring the user |
| Project Manager | Project brief, approved decisions, department briefs, owners, dependencies and linked work | Milestones, risks, requests and links to supporting evidence |
| Department lead | Team responsibilities, constraints, outstanding work and relevant shared decisions | Trade-offs, blockers and recommendations |
| Specialist card | Assigned task, explicit context, relevant sources and its own thread | Result, evidence, uncertainty or a focused question |

Give each entity a stable ID, one accountable parent where applicable, a short description of what it can do and a list of permitted actions. A directory answers “who can help?” without copying every conversation. Keep summaries dated, attributed and linked to sources. Mark stale information. Retrieve deeper detail only when needed and permitted. Knowing a child exists grants no automatic access to its files or chats.

**Downward requests.** Propose an owner, outcome, scope and deadline. Show the proposed handoff before sending in the pilot. Pass only selected evidence and granted capabilities. Check the relevant authorization before changing another project, contacting someone externally or taking an irreversible action.

**Upward requests.** A specialist can ask its parent for a decision with the blocker, options, recommended choice and source links. Resolve it at the lowest authorized level. Escalate unresolved issues one level at a time. Return the decision down the same path and notify affected siblings through their common manager. Batch routine updates into a digest.

Track each request with a durable ID, parent request, originating thread, destination, status and expiry. Reject cycles and duplicate deliveries. Limit hops, time and spend. Show pending, acknowledged, blocked, completed and cancelled states. Reopening Canvas restores the trail without resending work. Let the user inspect, redirect or cancel a handoff.

### Context radius — point here, then ask

1. Remember the last canvas location before the pointer moves onto the orb. Anchor the circle there in world coordinates, or use an explicit selection. Show a scope preview in the composer. The orb can move without moving the circle.
2. Reuse `AgentContextRadiusSession`, `AgentContextRadiusOverlay` and `AgentContextExtractor.Capture`. Keep the existing adjustable radius and preview the included free notes, placeholder metadata, zones and connecting arrows. Continue excluding generated answers, hidden notes and inventory items from implicit capture.
3. Intersect the circle with the active project and permitted sources. Indicate excluded neighboring items and allow explicit additions where authorized. A nearby agent contributes its identity and shared brief only. Reading its transcript or the contents of a linked file is a separate choice.
4. On confirmation, freeze the selected items, source IDs, capture time and scope for that turn. Show what each delegate would receive. Offer refresh when sources change. A moving mouse never streams context to a model.

### Review packet for the owner — no implementation authorized

**Recommended first experience.** Start with one explicitly enabled project and one visible orb. Offer the General Manager by keyboard or deliberate selection. Zooming out can reveal an invitation to switch. Keep the current recipient until the user accepts. No voice wake word or passive listening. The initial pilot would stop at a draft whenever an agent proposes a handoff.

| Review question | Proposed default | Alternative to compare |
| --- | --- | --- |
| When should the orb appear? | After 800 ms in a settled project, with 350 ms grace on exit | Stationary at the project label until summoned |
| How should it feel? | Soft smoke with a crisp 32 DIP core, 44 DIP acquisition area and a 48 DIP clear zone around the cursor during pursuit | Quiet static dot with a focus outline |
| Who receives a draft? | Lock the visible manager and show its name, project and thread above the draft | Let the user retarget after previewing scope changes |
| What does the General Manager remember? | Decisions, owners, deadlines and dated summaries for opted-in projects | Directory only, with on-demand summaries |
| How much autonomy? | Preview every outgoing request and its evidence | Later allow reversible, budgeted requests inside one project |
| What interrupts the user? | Explicit decision requests and deadlines chosen by the user | A digest only |

**Interaction states for a future prototype**

1. **Hidden → arriving.** Resolve the viewport center on the current desktop. Cancel the dwell timer if navigation resumes. A visible sliver of a second zone cannot take over. Falling back to an unassigned area reveals no private project summary.
2. **Following → targetable.** Choose the least obstructed position around the cursor. Keep the core stationary as the pointer approaches. Expand the hit area only once the user deliberately enters the core. Maintain reachability of both icons at monitor edges. The glow remains click-through.
3. **Targetable → choosing.** Pointer down freezes position. Hold completion opens a two-item fan. A drag away before completion cancels without sending. On touch or keyboard, offer equivalent labeled actions. Playful hover is suppressed during capture and for reduced motion.
4. **Choosing → composing.** Freeze project, thread and world anchor. Recording requires Mic activation. Stop produces editable text. Cancel discards the recording. Lost focus or a desktop switch stops recording and keeps any already reviewed text local. A changed project or missing owner blocks Send until reviewed.
5. **Composing → awaiting reply.** Show recipient, input, estimated context size and source chips. Remove individual sources before sending. A network timeout changes the state to delivery unknown. Check the original request before retrying. Never infer success from a disappearing terminal.
6. **Reply → idle.** Keep output in the original conversation. Show a discreet indicator elsewhere. Opening the reply can navigate to the original project only on request. Parking or hiding the orb leaves the agent and its history intact.

**Proposed information boundaries**

- A manager binding refers to a workspace, stable project ID, card ID, provider and thread. An orb is a view of that binding. Reassigning a manager would preserve the old history and offer a reviewed brief. Changing a card provider would require explicit relinking.
- The directory stores identity, responsibility, parent, availability and capability. The brief records objective, decision, owner, due date, evidence link and last update. A handoff carries an immutable request ID, recipient, reply path, permitted scope, expiry and remaining budget. No credentials, full transcripts or raw audio belong in the directory.
- For a cross-project question, the General Manager first identifies eligible projects, then requests scoped answers from their managers. Each response names the source and age. Conflicting claims remain visible. Missing or restricted projects are marked unavailable without revealing their contents.
- For a blocker, the specialist asks the department lead. The lead can resolve within authority or escalate to the Project Manager. Only cross-project issues or decisions reserved for the user travel higher. Return the decision to the originating task with one linked record. Denied or cancelled requests stop downstream work where possible and report any completed effects.
- Pilot limits for review are one accountable parent, at most three downward hops, two simultaneous child requests and no automatic retries of uncertain actions. Reject a route containing its own request ID. Distinguish overdue, waiting on a person, offline and failed. On restart, reconcile pending requests before issuing new ones.

**Design review exercise.** Walk through two adjacent projects and a nested department. Point at a boundary note, ask by voice, switch desktops during dictation, return and remove one source. Route the remaining question down to a specialist. Escalate an unresolved choice, disconnect the worker, then restore it. Review which manager is visible, which context was shared, whether the task was delivered twice and where the decision appears. Repeat with motion disabled and keyboard only.

**Approval gate.** Review the defaults above, especially automatic appearance, the scope of shared memory and delegated authority. Approval of this plan alone initiates no development. A separate implementation request would specify which of the future stages below may begin.

### Proposed future checks for review only

- **7A · Presence prototype.** Use a simulated manager. Test dwell, overlapping zones, catching the orb, click-through, playful hover and keyboard access. Verify zero provider activity on arrival and no idle rendering loop.
- **7B · One real project.** Connect Text and Mic to the same manager thread through existing card resume and dictation. Verify restart continuity, cancelled recording, missing provider and project changes while composing.
- **7C · Spatial context.** Add preview, adjustment, exclusions and explicit snapshot confirmation. Test a circle crossing two project boundaries and verify the submitted sources match the preview.
- **7D · Two-way delegation.** Pilot one project, two departments and a specialist. Route a blocker up and a decision back down. Restart mid-request and verify exactly one delivery, visible attribution and cancellation.
- **7E · General Manager.** Opt two projects into one workspace manager. Ask one question across both, inspect dated sources, open the owning cards and verify an excluded third project remains inaccessible.

**First usability decision.** Compare automatic following with a stationary orb that wakes on approach. Measure accidental clicks, time to reach Text or Mic and whether users can identify the recipient before sending. Keep both modes available during the pilot.

---

*Document Author: Antigravity Mission Orchestration Rig*  
*Target Branch: `main`*  
*Repository: `schnepg1/CanvasWindowComposer`*
