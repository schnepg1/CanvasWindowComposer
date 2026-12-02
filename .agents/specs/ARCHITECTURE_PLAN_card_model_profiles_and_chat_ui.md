# Architecture Plan — Card-Level Model Profiles & Agent Chat UI

Status: draft for worktree implementation
Target branch: `window_linking_workflows` (verify before merge; do not touch `main`)
Date: 2026-11-30
Supersedes: Phase B of `ARCHITECTURE_PLAN_agent_model_routing_and_team_assembly.md`
Related: `C:\Users\ESCEHA\.agents\teams\models.json` (catalog), `herdr-model-routing` skill

---

## 1. Problem

Two gaps, one root cause: **the card has no model identity, and the only
interaction surface is a raw terminal.**

1. **Model selection is CLI-level only.** `CanvasAnnotation.AgentRole` stores a
   lane id (`codex`, `claude`, `gemini`, `aider`, `opencode`), never a model.
   `HerdrSessions.SupportedAgents` is a hardcoded list of five lanes with fixed
   argv. Nothing in the repo reads `models.json`. So the catalog and the UI
   disagree, and a card cannot express "codex / gpt-6.1-terra / high" or
   "opencode / deepseek-v4.1-flash-free / high".
2. **The only way to talk to an agent is its PTY.** That is correct for
   debugging, wrong for conversation: ANSI noise, no message history, no
   structured tool events, and input is unreliable for at least one lane
   (opencode TUI did not accept `hc send`/`hc keys` in the preflight).

The user wants the model profile stored **on the card** (persisted, not just
chosen inside a running session), and a **chat pane** as an alternative to the
embedded terminal, sharing the same profile/launch plumbing.

---

## 2. Verified facts

### 2.1 Current code (read on 2026-11-30)

| Concern | Current implementation | Consequence |
|---|---|---|
| Lane registry | `HerdrSessions.SupportedAgents` (5 records) | Hardcoded; no catalog link |
| Lane record | `AgentProfile(Id, DisplayName, Subtitle, CandidateExecutables, DefaultArgs, AccentColorHex)` | No model, no chat capability |
| Card identity | `CanvasAnnotation.AgentRole` (string, lane id) | Misnamed; no model field |
| Card validation | `AnnotationDocument.Validate`: `AgentRole` ≤ 80 chars, required for `IsAgentCard()` | New fields must be validated here |
| Launch | `HerdrSessions.StartAgent(AgentProfile, folder, card, ...)` | Prompt sent via `terminal.send`, not argv |
| Argv | `BuildAgentArgs`: per-lane prompt flags; `agy` swaps `--yolo` → `--dangerously-skip-permissions` | Lane-specific logic already exists |
| Labels | `canvas_managed=1`, `canvas_agent=<guid>`, `agent_type=<lane>` | No model/role/project label |
| Runtime | `AgentCardRuntimeCoordinator` → `AgentRuntimeRequest(card, context, AgentProfile, folder, task)` | Profile is a lane, not a model |
| Mission Control | ComboBox over `_herdr.SupportedAgents` | Lane picker only |
| Card menu | `AgentCardContextMenuBuilder` → "Agent Profile" with 5 lanes | Lane picker only |
| Card chrome | `AgentCardLayout` geometry + `AgentCardChromeRenderer` | No model chip |
| Templates | `AgentTemplate.ProfileId` = lane id | Needs model-profile migration |
| Drawer | `AgentSessionDirectoryBuilder` uses `FindAgent(card.AgentRole)` | Shows lane, not model |
| Terminal | `AgentTerminalPane` (WebView2 + `HerdrTerminalConnection`) inside `AgentTerminalOverlayWindow` | Chat must be a sibling pane |
| CLI | `CanvasAgentCliDispatcher`: `skill`, `template`, `card create`, `card set-skills`, `team create` | No model/mode commands |
| Catalog | `C:\Users\ESCEHA\.agents\teams\models.json` (17 profiles, 5 lanes, role defaults) | Unreferenced by the app |

Tests that constrain the design:

- `Tests/HerdrSessionsTests.cs` asserts the five lane ids and `FindAgent("gemini")`.
  → Keep the five `AgentProfile` records; add lanes additively.
- `Tests/AgentCardRefactoringTests.cs` asserts `CycleAgentProfile`/`SetAgentProfile`
  by lane id.
  → Keep those methods working; add model methods next to them.
- `Tests/AgentTemplateStoreTests.cs` / `AgentTemplateInstantiationTests.cs`
  assume `ProfileId` resolves through `FindAgent`.
  → Migrate in one pure function; keep a compatibility path.

### 2.2 CLI capabilities (help output verified today)

| Lane | Non-interactive | Streaming | Session resume | Notes |
|---|---|---|---|---|
| `codex` | `codex exec [PROMPT]` | `--json` (JSONL events) | `codex exec resume <SESSION_ID>` / `--last` | `-m/--model`, `-c key=value`, `-C/--cd`, `--skip-git-repo-check`, `-o/--output-last-message` |
| `agy` | `agy --print` / `-p` | `--output-format json\|stream-json` | `--conversation <id>` / `-r`, `--continue` / `-c` | `--input-format stream-json` reads one NDJSON turn per line; `--effort`, `--model`, `--json-schema`, `--print-timeout`; also `agy acp` (stdio JSON-RPC) |
| `opencode` | `opencode run <message>` | `--format json` | `--session <id>`, `--continue` | `-m provider/model`, `--variant`, `--dir`, `--auto`, `--attach` (server), `--interactive` |
| `freebuff` | none | none | `--continue [id]` (interactive only) | `--cwd`, `--trust-agents`; manual model choice |
| `claude` / `aider` | not probed | not probed | not probed | terminal-only until probed |

**Unverified:** the exact JSON event schemas, session-id extraction points, and
whether a prompt can be fed on stdin for every lane. Phase 0 must probe and
record fixtures before adapters are written. Do not code against assumptions.

### 2.3 Hard-won constraints (from the 2026-11-14 preflight)

- Long prompts with quotes **must not** travel through a PowerShell/argv
  boundary; the handover failed with `unexpected argument "(model"`. Prompts go
  on **stdin** (or a brief file + pointer), never inline argv.
- `hc ls --json` does **not** return labels; only `name`, `cwd`, `agent`, `state`.
- opencode's TUI in a herdr terminal rendered but ignored `hc send`/`hc keys`
  (`turn: 0`). This is a direct argument for a non-PTY chat transport.
- `agy` blocks on a first-run trust dialog per folder; answer with
  `hc keys <t> enter`.

---

## 3. Design decisions

### D1 — Two-level identity: lane vs model profile

- **Lane** (`AgentProfile`, existing): executable discovery, default args,
  accent, chat capability. Stays a small, app-owned registry.
- **Model profile** (`ModelProfile`, new): one catalog entry
  (`cli`, `model`, `variant`, `effort`, `tier`, `pinnable`, `quota`,
  `retention`, `roles`). This is what the card stores.

`AgentRole` keeps its current meaning (**lane id**) to avoid breaking
`IsAgentCard()`, `FindAgent`, the drawer, and the five existing tests. A new
`AgentModel` field stores the catalog profile id. Selecting a profile also sets
`AgentRole = profile.Cli` (mapped to an executable lane), so the two can never
disagree.

**Rejected:** repurposing `AgentRole` as a role name. It would require a
migration across the drawer, templates, CLI, and tests, and the team-role work
(Phase C/D of the other plan) is not implemented yet. Add `AgentRoleName` later
if roles become first-class.

### D2 — The catalog is the single source of truth; the app vendors a copy

Load order:

1. `AppConfig.AgentModelCatalogPath` (new config key, default
   `%USERPROFILE%\.agents\teams\models.json`).
2. Embedded resource `Assets/AgentModels/models.json` (vendored copy, always
   present).
3. Minimal built-in fallback (`codex` / `gpt-6.1-sol` / medium) so the app never
   fails to start.

Unknown profile ids are **tolerated, not rewritten**: the card keeps its stored
id, resolution falls back to the lane default, and the UI shows a warning chip.
Never silently mutate persisted user data.

### D3 — One process per card, and the interaction mode is exclusive

`AgentMode` is `Terminal` (default, backward compatible) or `Chat`. A card can
never have both a PTY and a chat process: two agent processes on one card would
duplicate tool side effects and break the `Find` invariant. Switching mode is
allowed only while the session is stopped; the UI offers "Stop and switch".

### D4 — Chat runs the CLI as a direct child process, not through herdr

Rationale:

- `hc` exposes a **PTY screen**, not a pipe. NDJSON through a PTY is polluted by
  echo, line wrapping, and terminal sizing.
- opencode's TUI already ignores `hc` input; `opencode run` is the reliable path.
- Chat needs exit codes, stderr, cancellation, and backpressure — all trivial
  with redirected stdio, all awkward through a terminal multiplexer.

Consequences (must be implemented, not ignored):

- Chat cards do not appear in `hc ls`. `AgentSessionDirectoryBuilder` already
  projects **cards** independently of terminals, so the drawer still lists them.
- Team discovery (other plan, Phase D) must treat the app's chat registry as a
  second presence source. A new `agent list` CLI command (P7) merges both.
- Chat cards cannot be adopted from `hc ls`; they are always app-managed.

**Rejected for now:** ACP (`agy acp`) or `opencode serve` as the transport.
Better long-term (real protocol, tool events), but adds a protocol client and
lifecycle. The `IChatCliAdapter` seam keeps that option open.

### D5 — Chat UI is WPF, not a second WebView2

The terminal already pays for one WebView2 environment per process. A chat pane
needs text layout, selection, and input — all native WPF strengths. A small,
pure `MarkdownRenderer` (headings, emphasis, inline/fenced code, lists, links)
produces `FlowDocument` blocks and is unit-testable. WebView2 remains the
fallback if rich HTML rendering becomes a requirement.

### D6 — The card stores intent; the terminal may drift

A running CLI can change its own model (`/model`). The app cannot read that
back. Therefore:

- **Chat** cards are authoritative: the app passes `-m`/`--model` on every turn.
- **Terminal** cards show the stored profile as **requested**, not guaranteed.
- The UI labels the difference (`pinned` for chat, `requested` for terminal)
  instead of pretending.

### D7 — Prompts never travel through argv

All chat prompts go over stdin (codex `-`, agy stream-json) or through a brief
file with a short pointer (opencode, if stdin is unsupported). This is enforced
by the adapter contract, not by convention.

---

## 4. Data model

### 4.1 `CanvasAnnotation` additions (`Modules/CanvasView/Annotations.cs`)

```csharp
[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
public string? AgentModel { get; init; }          // catalog profile id, e.g. "arch-terra"

[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
public string? AgentMode { get; init; }           // null/"" = terminal, "chat"

[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
public string? AgentChatSessionId { get; init; }  // opaque lane session/conversation id
```

- Add to the `[JsonConstructor]` parameter list with defaults `""`/`null` so old
  documents deserialize unchanged.
- `AnnotationDocument.Validate`: `AgentModel` ≤ 80 chars, charset
  `[A-Za-z0-9._/-]`; `AgentMode` ∈ {null, "", "terminal", "chat"}; otherwise
  throw `ArgumentException` like the existing field checks.
- `IsAgentCard()` unchanged: still requires `AgentTaskId` + `AgentRole`.
- Persistence size: +~60 bytes per card; well inside
  `AnnotationPersistence.SerializeWithinSizeLimit`.

### 4.2 Catalog types (new `Source/Ai/Models/`)

```csharp
internal sealed record AgentLane(
    string Id, string Executable, bool Pinnable,
    string PromptMode, string VariantSupport, string Quota, string? DefaultModel);

internal sealed record ModelProfile(
    string Id, string Cli, string Model, string? Variant, string? Effort,
    int Tier, bool Pinnable, long Context, string Quota, string Retention,
    IReadOnlyList<string> Roles, string? Notes);

internal sealed record CatalogDiagnostics(
    IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings, string Source);
```

`AgentModelCatalog` (pure, no UI, no process):

```csharp
IReadOnlyList<AgentLane> Lanes { get; }
IReadOnlyList<ModelProfile> Profiles { get; }
ModelProfile? Find(string? profileId);
IReadOnlyList<ModelProfile> ForLane(string laneId);
string? DefaultProfileId(string laneId);      // lanes[lane].default_model, else first profile
string? DefaultForRole(string roleId);        // role_defaults, then role_fallbacks
CatalogDiagnostics Diagnostics { get; }
string SourcePath { get; }
event Action? Changed;                        // raised after a successful reload
void Reload();
```

- Parse with `System.Text.Json`, case-insensitive, comments allowed.
- Duplicate profile ids → first wins + diagnostic.
- Missing `role_defaults` target → diagnostic, no throw.
- Reload policy: on app start, on menu open if the file mtime changed, and on
  `Reload()`. No `FileSystemWatcher` (lifecycle and dispatcher hazards).
- Lane aliases: `agy` → `gemini` executable record; `strata` → `opencode`
  executable record. Keep the alias table in one place.

### 4.3 Resolution helpers (new `Source/Ai/Models/AgentCardSelection.cs`)

```csharp
internal static class AgentCardSelection
{
    // Never throws. Unknown model -> lane default -> catalog default -> built-in.
    public static ModelProfile Resolve(CanvasAnnotation card, AgentModelCatalog catalog);
    public static AgentProfile Lane(CanvasAnnotation card, AgentModelCatalog catalog);
    public static string EffectiveMode(CanvasAnnotation card);       // "terminal" | "chat"
    public static bool IsChatSupported(ModelProfile profile, AgentProfile lane);
}
```

### 4.4 `AgentProfile` extension (`Source/Ai/AgentProfile.cs`)

Add **optional** positional parameters so existing constructor calls compile:

```csharp
internal sealed record AgentProfile(
    string Id, string DisplayName, string Subtitle,
    string[] CandidateExecutables, string[] DefaultArgs, string AccentColorHex,
    string LaneId = "",            // "" -> Id; "gemini" -> "agy"
    bool SupportsChat = false,
    bool ManualModel = false);
```

- `gemini.LaneId = "agy"`, `SupportsChat = true`.
- `codex.LaneId = "codex"`, `SupportsChat = true`.
- `opencode.LaneId = "opencode"`, `SupportsChat = true`.
- `claude` / `aider`: `SupportsChat = false` until probed.
- New `freebuff` record appended: `LaneId = "freebuff"`, `ManualModel = true`,
  `SupportsChat = false`, `DefaultArgs = []`.
- Append only. Do not reorder; `CycleAgentProfile` and tests depend on order.

---

## 5. Card UX

### 5.1 Context menu (`AgentCardContextMenuBuilder`)

Replace the flat "Agent Profile" submenu with:

```
Model ▸
  Codex
    ✓ GPT-6.1 Sol · high            (tier 3 · chatgpt-pro)
      GPT-6.1 Terra · high          (tier 2 · chatgpt-pro)
      GPT-6.1 Luna · medium         (tier 1 · chatgpt-pro)
  Antigravity
      Gemini 3.8 Flash · high       (tier 2 · google-ai-pro)
      Gemini 3.8 Flash · low        (tier 1 · google-ai-pro)
  OpenCode (free)
      GLM-5.3 Flash · high          (tier 0 · free)
      DeepSeek V4.1 Flash · high
      ...
  Freebuff
      DeepSeek V4.1 Slow            (manual · 12h/day)
  Offline
      Qwen3.8 Flash Next (iq2)
Interaction ▸
  ✓ Terminal
    Chat                            (disabled with reason if unsupported)
```

- Group by `profile.Cli` (lane display name), not by role.
- Disabled items show the reason in the tooltip (not pinnable, chat
  unsupported, catalog missing).
- Selecting a model calls `SetAgentModel(cardId, profileId)` which updates both
  `AgentModel` and `AgentRole` in one `document.Update`.
- Keep a compact "Cycle model" affordance: the avatar click cycles **within the
  current lane** (2–3 items), not across all 17 profiles.
- `SetAgentProfile(cardId, laneId)` stays for compatibility; it maps the lane to
  its default profile.

### 5.2 Card chrome (`AgentCardLayout` + `AgentCardChromeRenderer`)

- Add `ModelChipRect` only when `HasCardControls` and `Card.Height >= 75`, placed
  in the header under the title or replacing the left part of the telemetry row.
  Minimum clickable size stays ≥ 44×20; do not shrink existing controls.
- Render `codex · terra@high` (or `agy · gemini-high`, `opencode · deepseek`)
  with lane accent, plus a `CHAT`/`TTY` badge when `Card.Height >= 105`.
- Truncate with ellipsis; full text in the tooltip.
- No new hit-test path unless the chip is clickable: make it clickable to open
  the model menu (reuse `TryHandleControlClick`).

### 5.3 Mission Control (`MissionControlWindow.ShowAgent`)

- Replace the single ComboBox with a two-column picker: **Lane** (ComboBox over
  `SupportedAgents`) and **Model** (ComboBox over
  `catalog.ForLane(lane)`), or one grouped ComboBox. Keep it one control if the
  grouped list is readable; the model list is 2–11 items per lane.
- Show a details line: `tier 2 · google-ai-pro · vendor-default` and a `manual`
  badge for `freebuff`.
- Add an **Interaction** segmented toggle: `Terminal` / `Chat`; disabled while
  live, with "Stop the agent to switch".
- Launch button text: `Start Gemini 3.8 Flash · Chat`.
- If the catalog is missing/invalid, show a non-blocking banner with the
  diagnostics source and fall back to the built-in profile.

### 5.4 Session drawer (`AgentSessionDirectory`)

- `AgentSessionCardLocation` gains `ModelProfileId` and `Mode`.
- `BuildCardEntry` displays `profile.DisplayName` + model short name; accent
  stays lane-based.
- No grouping change.

---

## 6. Launch plumbing

### 6.1 Request shape

```csharp
internal sealed record AgentRuntimeRequest(
    Guid CardId, AgentPromptContext Context, ModelProfile Profile,
    AgentProfile Lane, string? Folder, string? Task, string Mode);
```

- `OverviewManager.StartCardRuntimeAsync` resolves via
  `AgentCardSelection.Resolve/ Lane`, not `FindAgent(current.AgentRole)`.
- `SubmitAgentTaskAsync` and `ResendAgentContextAsync` do the same; a task sent
  to a chat card routes to the chat transport.

### 6.2 Terminal argv (existing path)

- `HerdrSessions.BuildAgentArgs(AgentProfile lane, string executable, ModelProfile? model, string? prompt)`:
  - `codex`: `-m <model>` + `-c model_reasoning_effort=<effort>` (effort optional).
  - `agy`: `--model <model>` + `--effort <effort>`; keep the existing
    `--yolo` → `--dangerously-skip-permissions` swap.
  - `opencode`: `-m <provider/model>`; **no** `--variant` in the TUI (catalog
    already records `variant_support: run-only`).
  - `freebuff`: no model flag; surface the manual badge.
  - `claude` / `aider`: unchanged.
- Unknown profile → `HerdrException("Unknown model profile …")`, not a silent
  default. The UI resolves before calling, so this only fires on stale data.
- Labels: add `model=<profile-id>` and `mode=terminal` to
  `terminal.run` and `BuildRunArgs`. Keep the existing three labels.
- Prompt still goes through `terminal.send`, never argv.

### 6.3 Permission safety (must be explicit)

`DefaultArgs` currently auto-approve everywhere (`--dangerously-bypass-approvals-and-sandbox`,
`--dangerously-skip-permissions`, `--yolo`, `--yes`, `--auto`). That contradicts
the routing skill's rule ("full auto-approve only inside `agent/<task>` git
worktrees").

- Add `AgentLaunchSafety.PermissionsFor(lane, folder, settings)`:
  - worktree under `agent/*` → keep the lane's autonomy flag;
  - otherwise → strip it and return a warning.
- `GitWorktreeHelper` already exists; reuse its detection with a cache.
- New config `AgentAutoApproveOutsideWorktree` (default `false`) and a
  per-launch "Allow full autonomy here" checkbox in Mission Control.
- This is a behavior change; call it out in the PR description and tests.

---

## 7. Chat transport

### 7.1 Components

```
AgentChatSession (orchestrates)
 ├─ IChatCliAdapter (per lane: argv, stdin framing, event parsing)
 ├─ ChatProcessRunner (ProcessStartInfo, stdio, kill-tree, timeouts)
 ├─ ChatTranscriptStore (JSONL on disk, capped, replay)
 └─ events: MessageStarted/Delta/Completed, ToolActivity, StateChanged, Exited
```

`AgentChatSession` API:

```csharp
Task StartAsync(ModelProfile profile, AgentProfile lane, string folder,
                IReadOnlyDictionary<string,string>? env, CancellationToken ct);
Task SendAsync(string text, CancellationToken ct);
Task CancelTurnAsync(CancellationToken ct);
Task StopAsync(CancellationToken ct);
ChatTranscript Transcript { get; }
ChatSessionState State { get; }   // Idle, Starting, Streaming, WaitingForTool, Stopped, Failed
```

### 7.2 Adapters

| Lane | Strategy | First turn | Continuation |
|---|---|---|---|
| `agy` | long-lived NDJSON process | `agy --print --input-format stream-json --output-format stream-json --model <m> --effort <e> --dangerously-skip-permissions` then write one turn | same process; on restart `--conversation <id>` |
| `codex` | one process per turn | `codex exec --json -m <m> -c model_reasoning_effort=<e> -C <folder> --skip-git-repo-check -` (prompt on stdin) | `codex exec resume <sessionId> --json … -` |
| `opencode` | one process per turn | `opencode run --format json -m <provider/model> [--variant <v>] --dir <folder> --auto` | `--session <sessionId>` |
| `freebuff` | unsupported | — | — |

Rules:

- Prompt on stdin where supported; otherwise brief file + short pointer.
- Capture the session/conversation id from the event stream and persist it on
  the card (`AgentChatSessionId`) so the transcript can resume after a restart.
- Parse line-delimited JSON with a max line length (1 MB) and ignore unknown
  event types (forward compatibility).
- Never block the UI thread; parse on a background task, marshal batches to the
  dispatcher (same batching discipline as `AgentTerminalPane`).
- Cancellation: try the lane's cancel message if one exists; otherwise
  `Kill(entireProcessTree: true)` and mark the turn `Aborted`. Resume on the
  next turn.

### 7.3 Transcript persistence

- Path: `%LOCALAPPDATA%\CanvasWindowComposer\Agents\chat\<cardId>.jsonl`.
- One JSON object per message/event; append-only; rotate at 5 MB (keep the last
  file as `.1`).
- Load the last 200 messages on pane open; the in-memory list is capped at 500
  messages / 2 MB.
- The transcript is **not** part of `AnnotationDocument` (no canvas sync, no
  undo, no size-limit pressure).

### 7.4 Chat and team discovery

- Chat sessions are app-managed, so `hc ls` cannot see them.
- Add `AgentChatRegistry` (in-memory, per process) with card id, profile, mode,
  state, folder, and session id.
- New CLI command `agent list` merges `HerdrSessions.ListSessions` + the registry
  and returns `cardId, name, lane, model, mode, live, folder, state`. The
  orchestrator prompt points at it instead of raw `hc ls` when chat peers matter.
- The drawer merges cards (already) + terminals (already) + chat registry (new).

---

## 8. Chat UI

### 8.1 `AgentChatPane` (new, WPF)

Layout:

```
┌ header: model chip · state · [Stop] [Clear] [Copy transcript] ┐
│ transcript (virtualized ItemsControl / ListBox)                │
│   user bubble (right, accent)                                  │
│   agent bubble (left, surface) + markdown + tool rows          │
│   streaming caret / "thinking…"                                │
├ composer: multiline TextBox · [Send] · hint "Enter sends"      ┤
└ status: "Streaming… 12s" / "Stopped" / error                   ┘
```

- `MarkdownRenderer` (pure): headings, bold/italic, inline code, fenced code
  (monospace + copy), bullet/numbered lists, links (open browser with
  confirmation). Everything else is escaped text.
- Streaming: coalesce deltas on a 50 ms dispatcher timer; append to the last
  agent message; auto-scroll only when the user is at the bottom.
- Keyboard: Enter sends, Shift+Enter newline, Esc cancels the current turn,
  Ctrl+L clears the view (not the transcript).
- Accessibility: automation names for composer/send/stop; focus returns to the
  composer after send.
- Empty state: shows the resolved profile, lane, folder, and a hint to start.

### 8.2 Hosting

- Keep `AgentTerminalOverlayWindow` (tests reference it) and add:
  ```csharp
  public AgentChatPane? ChatPane { get; }
  public void SetPane(AgentInteractionPane pane); // terminal or chat
  ```
  Better: introduce `IAgentInteractionPane` implemented by both
  `AgentTerminalPane` and `AgentChatPane`; the window hosts a `ContentControl`.
- Mission Control's `_terminalHost` hosts the same interface.
- Placement, layering, clamp hooks, and the drawer geometry are reused
  unchanged (AGENTS.md Rule 1: no ad-hoc topmost windows).
- Card menu "Toggle In-Canvas Console" becomes "Open Terminal" / "Open Chat"
  depending on mode; both open the same overlay with the right pane.

### 8.3 Mode switching

- Switching `Terminal → Chat` or `Chat → Terminal` requires a stopped session.
- The menu item is disabled while live with "Stop the agent to switch".
- On switch, keep `AgentModel`; clear `AgentChatSessionId` only when the lane
  changes (a codex session id is meaningless to agy).

---

## 9. CLI and templates

### 9.1 CLI commands (`CanvasAgentCliDispatcher`)

Add:

```
models list
card set-model --card <id-or-name> --model <profile-id>
card set-mode  --card <id-or-name> --mode terminal|chat
card create    --template <name-or-id> [--model <profile-id>] [--mode terminal|chat]
agent list
```

- `models list` returns lanes, profiles, role defaults, diagnostics, and the
  catalog source path. This is how an orchestrator discovers the whitelist
  without reading a file path from prose.
- `card set-model` validates the id against the catalog; unknown → `Ok:false`
  with the valid lane list.
- Update `FormatUsage()` and the bundled `canvas-agent-cli` skill.

### 9.2 Templates

- `AgentTemplate.ProfileId` becomes a **model profile id**.
- `AgentTemplateStore.Save` resolves via `AgentModelCatalog`:
  - lane id → lane default profile (legacy templates keep working);
  - profile id → itself;
  - unknown → reject with a clear message.
- `AgentTemplateCardFactory` writes `AgentModel` + `AgentRole`.
- `template create --profile <id>` accepts both forms during the transition.
- Add `AgentTemplate.Mode` (`terminal` default) so a template can create a chat
  card.

---

## 10. Task breakdown

Each task is atomic, has a file manifest, and is unit-testable unless marked.
No native tests are required for P1–P5. P6 touches overlay placement; run the
existing native suites through `Tools\Run-Tests.ps1` under the named mutex.

### Phase P0 — Capability probe (blocking)

- **P0.1** Probe `agy --print --output-format stream-json --input-format stream-json`
  with one turn and one continuation; record exact input/output lines.
  Deliverable: `.agents/specs/probes/agent-chat-agy.md` + fixture
  `Tests/Fixtures/chat/agy-*.ndjson`.
- **P0.2** Probe `codex exec --json` first turn + `codex exec resume <id> --json`;
  record event types and session-id location. Same deliverables for `codex`.
- **P0.3** Probe `opencode run --format json` first turn + `--session <id>`;
  verify whether the prompt can be sent on stdin; record events. Same for
  `opencode`.
- **P0.4** Probe `claude`/`aider` non-interactive modes only if the user wants
  them chat-capable; otherwise mark unsupported.
- Exit criterion: for each lane, a fixture that the adapter test can parse
  without network access.

### Phase P1 — Catalog (pure)

- **P1.1** `AgentLane`, `ModelProfile`, `CatalogDiagnostics` records.
  Files: `Source/Ai/Models/AgentModelModels.cs`.
- **P1.2** `AgentModelCatalog` load/parse/index/validate/reload + diagnostics.
  Files: `Source/Ai/Models/AgentModelCatalog.cs`.
  Tests: `Tests/AgentModelCatalogTests.cs` — valid file, missing file,
  malformed JSON, duplicate ids, unknown role default, lane alias, mtime reload.
- **P1.3** Vendor the catalog: `Assets/AgentModels/models.json` + csproj
  `Content` copy + `EmbeddedResource` fallback.
  Files: `CanvasDesktop.csproj`, `Assets/AgentModels/models.json`.
- **P1.4** `AgentCardSelection` resolve/lane/mode/chat-supported helpers.
  Tests: `Tests/AgentCardSelectionTests.cs` — legacy lane-only card, explicit
  profile, unknown profile, freebuff manual, chat-unsupported lane.
- **P1.5** `AppConfig.AgentModelCatalogPath` + `AgentAutoApproveOutsideWorktree`
  keys with defaults; config test.

### Phase P2 — Card model data and migration

- **P2.1** Add `AgentModel`, `AgentMode`, `AgentChatSessionId` to
  `CanvasAnnotation` (properties, JSON ctor, validation).
  Files: `Modules/CanvasView/Annotations.cs`.
  Tests: `Tests/CanvasAnnotationTests.cs` (round-trip, defaults, invalid values).
- **P2.2** Migration helpers: `AgentCardMigration.Normalize(card, catalog)` and
  `AgentTemplateMigration.Normalize(template, catalog)`.
  Files: `Source/Ai/Models/AgentCardMigration.cs`.
  Tests: lane → default profile, profile → itself, unknown → unchanged + warning,
  idempotence.
- **P2.3** Apply migration on document load and template load (one call site
  each). Files: `Source/Overlays/Overview/AnnotationPersistence.cs`,
  `Source/Ai/AgentTemplateStore.cs`.

### Phase P3 — Selection UX

- **P3.1** `AgentCardController.SetAgentModel` + lane-default behavior for
  `SetAgentProfile`; avatar click cycles within the lane.
  Files: `Source/Overlays/Overview/AgentCardController.cs`.
  Tests: extend `Tests/AgentCardRefactoringTests.cs`.
- **P3.2** Context menu: grouped Model submenu + Interaction submenu + disabled
  reasons. Files: `Source/Overlays/Overview/AgentCardContextMenuBuilder.cs`,
  `Source/Overlays/Overview/OverviewManager.WindowMenus.cs`.
- **P3.3** Card layout + chrome: model chip and mode badge.
  Files: `Source/Overlays/Overview/AgentCardLayout.cs`,
  `Source/Overlays/Overview/AgentCardChromeRenderer.cs`.
  Tests: layout geometry, chip hit-test, compact card unchanged.
- **P3.4** Mission Control: lane/model picker, details line, interaction toggle,
  launch label, catalog diagnostics banner.
  Files: `Source/Overlays/Overview/MissionControlWindow.cs`.
- **P3.5** Drawer: model + mode in `AgentSessionCardLocation`/`AgentSessionEntry`.
  Files: `Source/Ai/AgentSessionDirectory.cs`, drawer view.
  Tests: `Tests/AgentSessionDirectoryTests.cs`.

### Phase P4 — Launch plumbing

- **P4.1** `AgentProfile` optional fields (`LaneId`, `SupportsChat`,
  `ManualModel`) + `freebuff` record; append-only.
  Files: `Source/Ai/AgentProfile.cs`, `Source/Ai/HerdrSessions.cs`.
  Tests: extend `Tests/HerdrSessionsTests.cs`.
- **P4.2** `BuildAgentArgs(lane, executable, ModelProfile?, prompt)` per lane;
  unknown profile throws. Tests: argv per lane, agy yolo swap preserved,
  opencode no variant, freebuff no model flag.
- **P4.3** `StartAgent`/`BuildRunArgs` accept `ModelProfile?`; add
  `model=`/`mode=` labels. Tests: label payload, existing labels unchanged.
- **P4.4** `AgentRuntimeRequest` carries `ModelProfile` + `Lane` + `Mode`;
  `OverviewManager` resolves via `AgentCardSelection`.
  Files: `Source/Ai/AgentCardRuntimeCoordinator.cs`,
  `Source/Overlays/Overview/OverviewManager.AgentRuntime.cs`.
  Tests: `Tests/AgentRuntimeOverviewIntegrationTests.cs`.
- **P4.5** `AgentLaunchSafety` + config + Mission Control autonomy checkbox.
  Tests: worktree detection, flag stripping, warning text.

### Phase P5 — Chat transport

- **P5.1** `ChatTranscript`, `ChatMessage`, `ChatSessionState`,
  `IAgentInteractionPane` contracts.
- **P5.2** `ChatProcessRunner`: no shell, `ArgumentList`, redirected stdio,
  kill-tree on dispose, timeouts, max line length.
  Tests: fake process harness (no real CLI) for framing, exit, timeout, kill.
- **P5.3** `IChatCliAdapter` + `AgyChatAdapter` against P0.1 fixtures.
- **P5.4** `CodexChatAdapter` against P0.2 fixtures.
- **P5.5** `OpencodeChatAdapter` against P0.3 fixtures.
- **P5.6** `AgentChatSession`: start/send/cancel/stop, session-id persistence,
  transcript append, error mapping. Tests: state machine, cancellation,
  restart/resume, unknown events ignored.
- **P5.7** `AgentChatRegistry` + merge into the drawer and `agent list`.

### Phase P6 — Chat UI

- **P6.1** `MarkdownRenderer` (pure) + tests (escaping, code fences, links).
- **P6.2** `AgentChatPane` (transcript, streaming, composer, keyboard,
  accessibility) + view-model tests (no HWND).
- **P6.3** `IAgentInteractionPane` implementation for `AgentTerminalPane`;
  overlay window hosts either pane; Mission Control inline host generalized.
  Files: `Source/Overlays/Overview/AgentTerminalOverlayWindow.cs`,
  `Source/Overlays/Overview/MissionControlWindow.cs`.
- **P6.4** Mode switch flow (stop → switch → restart) + menu enablement.
- **P6.5** Native smoke: run `Tests/AgentTerminalOverlayTests.cs` and the
  placement suite through `Tools\Run-Tests.ps1` (serialized mutex).

### Phase P7 — CLI, templates, docs

- **P7.1** `models list`, `card set-model`, `card set-mode`, `agent list`;
  usage text + `Tests/CanvasAgentCliTests.cs`.
- **P7.2** `card create --model/--mode`; `template create --profile` migration;
  `AgentTemplate.Mode`; store/factory tests.
- **P7.3** Update bundled `canvas-agent-cli` skill with the new commands.
- **P7.4** Update `ARCHITECTURE_PLAN_agent_model_routing_and_team_assembly.md`
  status (Phase A done, Phase B superseded by this plan, eval cancelled) and
  add a pointer to this file.
- **P7.5** Fix the mojibake in
  `C:\Users\ESCEHA\.agents\skills\herdr-model-routing\SKILL.md` (arrows and
  quotes) — user-owned file, do not reformat the rest.

### Phase P8 — Rollout

- **P8.1** Full non-native suite via `Tests\run_tests.bat -Configuration Release`.
- **P8.2** Manual smoke: one terminal card + one chat card on the same lane;
  verify model chip, mode badge, stop/switch, transcript persistence across
  restart.
- **P8.3** Review report in `.agents/reviews/`.

---

## 11. Test strategy

Fast unit tests (no native, no network, no real CLI):

- Catalog parsing, diagnostics, reload, aliases.
- Selection/migration/idempotence.
- Argv per lane/model/mode; label payloads; unknown profile rejection.
- Chat adapters against recorded NDJSON fixtures (P0).
- Chat session state machine, cancellation, transcript rotation.
- Markdown renderer and chat view-model.
- CLI parsing/dispatch.

Native tests only where placement/overlay changes: existing
`AgentTerminalOverlayTests` and the placement suites, always through
`Tools\Run-Tests.ps1` under the machine-wide mutex, with Canvas closed.

No test may require a logged-in CLI or network. Fixtures are checked in.

---

## 12. Invariants

- One agent process per card; terminal and chat are mutually exclusive.
- The catalog is the only source of model ids; no model id is hardcoded in C#
  except the built-in fallback.
- Unknown profile ids are preserved and resolved with a warning, never rewritten.
- Prompts never travel through argv.
- Auto-approve flags are stripped outside `agent/*` worktrees by default.
- Chat transcripts live outside `AnnotationDocument`.
- Card selection changes are single `document.Update` calls (undoable).
- No new top-level windows; reuse `AgentTerminalOverlayWindow` and the layer
  coordinator.

---

## 13. Risks

| Risk | Mitigation |
|---|---|
| Event schemas differ from assumptions | P0 fixtures are a hard gate before P5 |
| `codex exec` may not accept the interactive autonomy flag | Probe; use `--sandbox`/config equivalents; fail closed |
| `opencode run` prompt on argv quoting | Brief file + pointer, or stdin if supported |
| Chat sessions invisible to `hc ls` | `AgentChatRegistry` + `agent list`; document the limitation |
| Two sources of truth drift again | P1.3 vendored copy + test asserting every lane/profile resolves |
| Terminal model drift | Label it "requested"; chat is authoritative |
| Transcript growth | 5 MB rotation, 500-message memory cap |
| Overlay regressions | Reuse placement; native suite under mutex |
| Legacy templates/cards | Pure migration + idempotence tests |

---

## 14. Open questions

1. **Chat host**: direct child process (recommended, D4) vs. ACP/`opencode serve`
   vs. herdr-hosted with a bridge. The adapter seam allows changing later, but
   the choice determines whether chat cards appear in `hc ls`.
2. **Chat UI tech**: WPF + `MarkdownRenderer` (recommended) vs. a second
   WebView2. WPF is cheaper and accessible; WebView2 renders richer markdown.
3. **Permission default**: strip auto-approve outside worktrees (recommended) or
   keep the current always-autonomous behavior. This changes existing launches.
4. **Mode switching**: require stop (recommended) or allow a live switch by
   killing and restarting automatically.
5. **Scope**: should `claude`/`aider` become chat-capable, or stay terminal-only?
6. **freebuff**: keep it selectable as a terminal card with a manual-model badge,
   or hide it from the model menu until it has a pinnable model?
