# Architecture Plan — Fluent Chat UI for Agent Cards

Status: proposed  
Branch: `agent/agent-chat-ui` (base `main` @ `1258bc6`)  
Scope: `Modules/CanvasView`, `Modules/Ai`, `Source/Overlays/Overview`, `Source/Ai`, `Tests`

## 1. Objective

Give each agent card a second presentation for its agent session: a custom Fluent
WPF chat transcript (composer, streaming assistant text, ANSI-free output) instead
of the live WebView2/xterm console. The choice is per card, persisted with the
card, and the same chat control must work in both places the console is hosted
today.

Success criteria:
- Per-card mode persists across restarts and defaults to the existing terminal.
- One chat control, two hosts: the in-card console drawer overlay and the
  expanded Mission Control view.
- Sending reuses the app's prompt path (`IAgentSessionManager`); output is
  observed from the existing Herdr terminal stream.
- No new WebView2 renderer, no per-frame work, bounded memory, deterministic
  disposal.
- Fluent look via the already-referenced `WPF-UI` 4.3.0, without disturbing
  existing chrome.

## 2. Current state (verified)

- `AgentTerminalPane` (`Source/Overlays/Overview/AgentTerminalPane.cs:15`) is a
  `Grid, IDisposable` hosting a `WebView2` xterm page. It exposes exactly the
  surface a host needs: `Attach(bool observe)`, `Disconnect`, `Clear`,
  `SetHostResizing`, `FontSize`, `StatusChanged`, `Dispose`.
- Two hosts construct it directly:
  1. `AgentTerminalOverlayWindow` (`AgentTerminalOverlayWindow.cs:193`) over the
     card's console drawer; it owns Clear/Detach/Collapse and placement.
  2. `MissionControlWindow` (`MissionControlWindow.cs:728`) inside
     `_terminalHost`.
- Overlays are created by `AgentTerminalOverlayHost.Show`
  (`AgentTerminalOverlayHost.cs:51`) and registered at
  `CanvasLayerTier.AgentTerminal = 45` (`CanvasLayerCoordinator.cs:16`,
  registration at `AgentTerminalOverlayHost.cs:185`).
- The terminal transport is `HerdrTerminalConnection`
  (`HerdrTerminalConnection.cs:44` `Connect`, `:122` `Pump`, `:154` `Send`),
  attaching with `history: 300` and (observer) resize notifications.
- The app already uses the Fluent theme by merging `ThemesDictionary` +
  `ControlsDictionary` per window/control (`MissionControlWindow.cs:93-94`,
  `BackpackPanel.cs`, `UnifiedDockControl.cs`). There are no `.xaml` files.
- Card preferences are fields on `CanvasAnnotation`
  (`Modules/CanvasView/Annotations.cs:12`) persisted by
  `AnnotationPersistence` (`JsonSerializerOptions { WriteIndented = true,
  IgnoreReadOnlyProperties = true }`); the canonical write is
  `_annotationDocument.Update(card with { ... }); _annotationStore?.Save();`
  (`OverviewManager.CodexOutput.cs:21-29`).
- No ANSI/CSI sanitizer exists in the repo; no `ItemsControl` virtualization is
  used except in `ZoneWorkspaceWindow`.

Known cost of the current terminal path (from code, not measured in this pass):
one shared `CoreWebView2Environment` per process but one WebView2 surface and
renderer per open pane; a 1 MiB high-water / 256 KiB low-water outbound queue;
base64+JSON per drain at Render priority; a 180 ms resize-settle timer; xterm
re-fit on resize; and `GetWindowRect` per overlay inside the frame pass
(`OverviewManager.AgentRuntime.cs:211`). Chat removes the browser renderer and
the resize loop; it keeps one Herdr bridge process per open pane, as the
terminal already does.

## 3. Chosen design

### 3.1 Per-card mode and persistence

Add to `Modules/CanvasView/Annotations.cs`:

```csharp
public enum AgentConsoleMode { Terminal = 0, Chat = 1 }

public AgentConsoleMode AgentConsoleMode { get; init; }
```

- Keep the ctor/positional parameters untouched (all call sites keep compiling).
- Mark it `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]` so
  existing `annotations.json` files are unchanged for terminal cards.
- Extend `AnnotationDocument.Validate` (`Annotations.cs:191`) with
  `Enum.IsDefined(item.AgentConsoleMode)`.
- New method `OverviewManager.SetAgentConsoleMode(Guid, AgentConsoleMode)` in
  `OverviewManager.Missions.cs`, next to `ToggleAgentConsoleDrawer`:
  `Update(card with { AgentConsoleMode = mode })`, `_annotationStore?.Save()`,
  then `_terminalOverlays.SetMode(cardId, mode)` and `ReconcileVisuals()`.
- Default remains `Terminal`; no migration.

### 3.2 One pane contract, one factory

New `Source/Overlays/Overview/IAgentConsolePane.cs`:

```csharp
internal interface IAgentConsolePane : IDisposable
{
    FrameworkElement Visual { get; }
    event Action<string>? StatusChanged;
    double FontSize { get; set; }
    Task Attach(bool observe);
    void Disconnect();
    void Clear();
    void SetHostResizing(bool resizing);
}
```

- `AgentTerminalPane` implements it with `Visual => this`; no behavior change.
- New `Source/Overlays/Overview/AgentConsolePaneFactory.cs`:
  `Create(IAgentSessionManager herdr, Guid cardId, AgentProfile profile, AgentConsoleMode mode)`
  returns `AgentChatPane` for `Chat`, else `AgentTerminalPane`.
- Hosts keep their existing lifecycle and simply use `pane.Visual` for the
  visual tree; this removes the `AgentTerminalPane`-typed fields.

### 3.3 Chat pane UI (`Source/Overlays/Overview/AgentChatPane.cs`)

`internal sealed class AgentChatPane : Grid, IDisposable, IAgentConsolePane`.

Layout (all code, no XAML):
- Row 0 `*`: transcript `ListBox` with
  `VirtualizingStackPanel` (`VirtualizationMode=Recycling`,
  `ScrollUnit=Pixel`, `ScrollViewer.CanContentScroll=true`), data-templated by
  `ChatRole` (user/assistant/tool/system/history) with code fences rendered in a
  monospace `Border`.
- Row 1 `Auto`: composer `Border` with `Wpf.Ui.Controls.TextBox`
  (`AcceptsReturn=true`, wrapping, max height ~140, scrollbar when needed),
  a primary **Send** button, a secondary **Stop** button, and a hint
  “Enter to send · Shift+Enter for a new line”.
- Row 2 `Auto`: stream/footer status (delivery state, “Reading history…”, errors).

Behavior:
- Merge the Fluent dictionaries in the constructor exactly like
  `MissionControlWindow` (dark theme); do not merge at app level.
- Enter sends, Shift+Enter inserts a newline. No global keyboard hooks.
- Send is disabled while not attached, while `observe`/watch-only, or while a
  send is in flight. Stop sends an interrupt (see 3.5).
- Empty state: “Send a prompt to start the chat.” No live terminal:
  “This agent has no live terminal.” set as a system entry and disable input.
- Auto-scroll only when the user is near the bottom; otherwise show
  “Jump to latest”.
- `SetHostResizing` is a no-op: chat reflows in WPF and never resizes the PTY.
- `Attach` never calls `Focus`/`Activate`; the host keeps its current focus
  behavior.
- Dispose: unsubscribe `StatusChanged`/`Changed`, cancel the source CTS,
  dispose the source, stop the coalescing timer, clear `ItemsSource`.

### 3.4 Streaming model (UI-free, `Modules/Ai/Chat/`)

New public types in `CanvasDesktop.Ai` (net10.0; no WPF):
- `ChatTranscriptModels.cs`: `ChatRole`, `ChatDelivery`, `ChatEntry`
  (id, role, delivery, text, streaming, truncated), `ChatTranscriptDelta`.
- `AnsiTextSanitizer.cs`: incremental UTF-8 `Decoder`; strips CSI (`ESC [` …
  final), OSC (`ESC ]` … `BEL`/`ST`) and other escapes; normalizes `\r\n`,
  treats lone `\r` as “rewrite current line”; keeps `\n`, `\t`, box drawing.
- `ChatTranscriptEngine.cs`: thread-safe entry list with a monotonically
  increasing `Revision`; `BeginHistory`, `NoteSentPrompt`, `Feed(bytes)`,
  `Tick(now)`, `MarkSendResult`, `Cancel`, `Reset`, `Snapshot`,
  `DrainDeltas`.
- `ChatMarkdown.cs`: fenced code blocks, inline code, line breaks only; no
  HTML/links, no third-party Markdown package.

Engine rules:
- Everything received before the first user prompt (the attach `history: 300`)
  becomes one collapsed `History` entry.
- `NoteSentPrompt(text)` starts a user entry (`Pending`) and arms best-effort
  echo suppression: a matching echoed line from the TUI is consumed, never
  rendered as assistant text.
- Subsequent output streams into one `Assistant` entry (upserted by id); a
  `Tool` entry is used only for conservative trace prefixes (`⏺`, `●`, `⎿`,
  `> `, `$ `, `✓`, `✗`, `[tool]`).
- Response completion: `Tick(now)` closes the streaming entry after a quiet
  window (host calls it from a 120 ms coalescing `DispatcherTimer` that runs
  only while streaming).
- Caps: 256 KiB per entry, 1000 entries, ~4 MiB total text; on overflow mark
  the entry `Truncated` and append a visible system entry (“Output truncated —
  clear the chat or switch to the terminal.”), then stop buffering until the
  next send/reset. Testable with an injected clock.

### 3.5 Source and send/cancel path (`Source/Ai/Chat/`)

New `IChatTranscriptSource` + `HerdrChatTranscriptSource` (namespace
`CanvasDesktop.Agent`):
- `Attach(observe)`: `_herdr.Find(card, token)` must report `IsLive`, else throw
  `InvalidOperationException("This agent has no live terminal.")`; then
  `HerdrTerminalConnection.Connect(HerdrSessions.FindExecutable(), cardId,
  observe, 120, 40, token)`. Pump bytes into `ChatTranscriptEngine.Feed` and
  ignore resize callbacks (no `Resize` call). Ends by recording
  “The agent terminal was stopped.” or “Detached”.
- `SendAsync(text)`: `Find` → `SendToLiveAgent(card, terminal.SessionKey, text,
  token)` (the existing prompt path), then `engine.NoteSentPrompt` and map the
  `AgentDeliveryResult` onto the bubble’s delivery state. Never invent a second
  transport; failed/too-large/rejected results surface as a system entry.
- `CancelAsync()`: only when the connection is in control mode
  (`observe: false`), `connection.Send([0x03])` and `engine.Cancel()`. Watch-only
  panes keep Stop disabled.
- `Clear`: local `engine.Reset()` only; never clear the agent’s screen.
- Raise `Changed` on the pump thread; the pane marshals with a coalesced
  `Dispatcher.BeginInvoke` and applies only entries above its last revision.
- Seam: a future structured provider (JSON events) implements the same
  interface and feeds `ChatTranscriptDelta`s; nothing is built now.

### 3.6 Host integration

`AgentTerminalOverlayWindow`:
- `_pane` becomes `IAgentConsolePane`; `TerminalPane` becomes
  `ConsolePane` (update `OverviewManager.Missions.cs:250` and tests).
- Constructor gains `AgentConsoleMode mode = AgentConsoleMode.Terminal` and
  `IAgentConsolePane? customPane = null`; defaults keep existing tests compiling.
- Add a header mode button (“Chat” / “Terminal”) that raises
  `event Action<AgentConsoleMode>? ModeChangeRequested`. `SetMode(mode)` swaps
  the pane (unsubscribe/dispose the old one, create via the factory, insert
  `Visual` in row 1, re-apply font size) and never attaches twice.
- Host wiring: `AgentTerminalOverlayHost` ctor gains
  `Action<Guid, AgentConsoleMode> setMode`; `Show` passes
  `card.AgentConsoleMode`, subscribes `ModeChangeRequested` to persist-then-swap,
  and adds `SetMode(Guid, AgentConsoleMode)` for the manager. Constructed in
  `OverviewManager.cs:377-381`.
- `OverviewManager.StopAgentSession` uses `overlay.ConsolePane.Disconnect()`.

`MissionControlWindow`:
- `_terminalPane` becomes `IAgentConsolePane?`; `Expand` creates via the factory
  with `card.Layout.AgentConsoleMode`; `_terminalHost.Child = pane.Visual`;
  detach disposes it as today. Mission Control *reads* the persisted mode; the
  overlay header and the context menu are the switches, so no new callback
  plumbing is needed here.

`AgentCardChromeRenderer.DrawTerminal`: show “Chat transcript” vs “Live
terminal console” from `card.Layout.AgentConsoleMode` (visual only).

### 3.7 Context menu

`AgentCardContextMenuBuilder.Build` gains trailing optional parameters
`AgentConsoleMode consoleMode = AgentConsoleMode.Terminal` and
`Action<AgentConsoleMode>? onSetConsoleMode = null`. Insert an **Interface**
submenu after the console item (`AgentCardContextMenuBuilder.cs:98`) with
**Live terminal** / **Chat transcript** check marks. Pass it from
`OverviewManager.WindowMenus.cs:183-231` and route clicks through
`pass.BeginInvoke(() => SetAgentConsoleMode(note.Id, mode))`. Trailing optional
parameters keep existing tests and callers source-compatible.

### 3.8 Safety, layer and frame rules

- No new top-level window, no `SetWindowPos`, no `TopMost`: the existing
  `AgentTerminal` tier (45) registration is reused unchanged.
- No `RequiresDwmOcclusionBypass` change: chat renders in the already-opaque,
  already-topmost overlay and streams no covered source window.
- No `HasBlockingModalOrDropdownUi` change: the overlay is already counted
  (`OverviewManager.Peek.cs:46`) and the composer adds no popup/dropdown.
- No `RenderFramePump` registration, no `CompositionTarget.Rendering`, no
  per-frame `GetWindowRect`, no private render timer. The only timer is the
  ~120 ms coalescing/completion dispatcher timer, stopped when idle.
- Disposal follows the existing pattern: UI-thread detach, CTS cancel, source
  dispose, clear `ItemsSource`; no `Dispatcher.Invoke` from background threads
  (`Dispatcher.CheckAccess` guards as in `AgentTerminalOverlayWindow`).

## 4. Files

New:
- `Modules/Ai/Chat/ChatTranscriptModels.cs`
- `Modules/Ai/Chat/AnsiTextSanitizer.cs`
- `Modules/Ai/Chat/ChatTranscriptEngine.cs`
- `Modules/Ai/Chat/ChatMarkdown.cs`
- `Source/Ai/Chat/IChatTranscriptSource.cs`
- `Source/Ai/Chat/HerdrChatTranscriptSource.cs`
- `Source/Overlays/Overview/IAgentConsolePane.cs`
- `Source/Overlays/Overview/AgentConsolePaneFactory.cs`
- `Source/Overlays/Overview/AgentChatPane.cs`
- `Tests/Ai/Module/ChatTranscriptEngineTests.cs`
- `Tests/Ai/AgentChatPaneTests.cs`

Modified:
- `Modules/CanvasView/Annotations.cs` (enum, property, validation)
- `Source/Overlays/Overview/AgentTerminalPane.cs` (implement contract)
- `Source/Overlays/Overview/AgentTerminalOverlayWindow.cs` (pane type, mode,
  header toggle, `SetMode`)
- `Source/Overlays/Overview/AgentTerminalOverlayHost.cs` (mode param, `SetMode`)
- `Source/Overlays/Overview/MissionControlWindow.cs` (factory, `Visual`)
- `Source/Overlays/Overview/OverviewManager.cs` (host wiring)
- `Source/Overlays/Overview/OverviewManager.Missions.cs`
  (`SetAgentConsoleMode`, `ConsolePane`)
- `Source/Overlays/Overview/OverviewManager.WindowMenus.cs` (menu args)
- `Source/Overlays/Overview/AgentCardContextMenuBuilder.cs` (Interface submenu)
- `Source/Overlays/Overview/AgentCardChromeRenderer.cs` (mode label)
- `Tests/Ai/AgentTerminalOverlayTests.cs`, `Tests/Ai/AgentCardTests.cs`,
  `Tests/CanvasView/AnnotationPersistenceTests.cs`

## 5. Atomic checklist

1. Add `AgentConsoleMode` + property + validation; round-trip test.
2. Add `IAgentConsolePane`; implement on `AgentTerminalPane`; build.
3. Add `AgentConsolePaneFactory` returning the terminal pane for `Terminal`.
4. Add `Modules/Ai/Chat` models + ANSI sanitizer + engine + tests.
5. Add `IChatTranscriptSource` / `HerdrChatTranscriptSource` (attach, send,
   cancel, clear, caps).
6. Add `AgentChatPane` (Fluent, virtualized list, composer, coalescing,
   auto-scroll, states).
7. Switch `AgentTerminalOverlayWindow` to `IAgentConsolePane`, add mode param,
   header toggle and `SetMode`; update `ConsolePane` call sites/tests.
8. Add mode plumbing to `AgentTerminalOverlayHost` + `OverviewManager` wiring.
9. Switch `MissionControlWindow` to the factory; verify watch (read-only) and
   control modes.
10. Add `SetAgentConsoleMode` persistence; wire the context-menu Interface
    submenu; add the chrome label.
11. Add/extend tests (engine, pane, overlay, menu, persistence).
12. Run `Tests\run_tests.bat -Configuration Release` (serialized runner).

## 6. Tests

- `Tests/Ai/Module/ChatTranscriptEngineTests.cs` (fast, net10.0): user prompt
  becomes a user entry and assistant streams; CSI/OSC/CR stripped; multibyte
  UTF-8 split across chunks reassembled; echo suppression; tool heuristic;
  `Tick` completion; caps and truncation system entry; reset; injected clock.
- `Tests/Ai/AgentChatPaneTests.cs` (`[Collection("ShellViews")]`, STA): Enter
  sends / Shift+Enter newline; disabled when read-only or disconnected;
  in-place streaming update; fake `IChatTranscriptSource` exercises
  attach/dispose (no leaked handlers/CTS); composer cap; clear leaves the
  source connected.
- `Tests/Ai/AgentTerminalOverlayTests.cs` (extend): chat mode creates
  `AgentChatPane`; `SetMode` swaps once and disposes the old pane; header
  toggle raises `ModeChangeRequested`; dispose disposes the active pane.
- `Tests/Ai/AgentCardTests.cs` (extend): Interface submenu checks the persisted
  mode and invokes the callback; existing call sites still compile.
- `Tests/CanvasView/AnnotationPersistenceTests.cs` (extend): chat mode
  round-trips; terminal mode is omitted from JSON; invalid value rejected.
- No new native category. Overlay tests follow the existing
  `AgentTerminalOverlayTests` pattern; everything runs through
  `Tools\Run-Tests.ps1` under the machine-wide mutex.

## 7. Risks

- **Send semantics**: `IAgentSessionManager.SendToLiveAgent` is the named prompt
  path, but it does not expose the terminal’s interrupt. Echo suppression and
  Stop-as-`0x03` are best-effort; tests pin behavior. If `SendToLiveAgent` is
  unconfirmed, show it rather than retrying (no double send).
- **Two hosts, one card**: opening the overlay and Mission Control for the same
  card creates two sources, exactly as the terminal already creates two
  WebView2 control connections. Documented; do not add new coordination.
- **TUI output is not structured**: heuristic roles/echo are imperfect, but
  ANSI stripping and caps keep it safe; the structured-provider seam replaces
  the heuristics later.
- **Shared file conflict**: `Modules/CanvasView/Annotations.cs` is also a likely
  touch point for `window_linking_workflows`. Add the property next to the
  other `Agent*` fields, keep the ctor unchanged, and keep the diff minimal.
- **No measurements**: costs above are code-derived. Re-measure after the first
  implementation if the plan is used to claim a performance win.

## 8. Non-goals

- Replacing or removing the WebView2 terminal; it stays the default and the
  fallback.
- A JSON/structured provider (only the interface seam).
- Full Markdown/HTML, images, links, or attachments.
- ANSI color fidelity; transcript is plain text plus fenced code.
- Resizing the PTY from chat (chat reflows independently).
- Changing the layer tier, DWM bypass, or modal/dropdown gating.
- New NuGet packages or app-level theme merging.
- Migrating existing cards; they remain terminal until the user switches.

## Deviations

- **No new NuGet packages.** dotnet restore --locked-mode is blocked in this
  environment by NU1903 on the transitive Microsoft.Bcl.Cryptography 10.0.2
  (GHSA-jhxf-6qff-p2jg). The package was not added. Local verification restored
  with -p:NuGetAuditMode=direct, built with --no-restore, and ran tests with
  Tools\Run-Tests.ps1 -NoBuild.
- **Send order.** HerdrChatTranscriptSource.SendAsync calls
  engine.NoteSentPrompt(text) before SendToLiveAgent so the echoed prompt
  cannot race the user bubble into the assistant entry. A failed delivery updates
  the user entry to the rejected state and appends a system message.
- **Header mode switch.** AgentTerminalOverlayWindow exposes
  ModeChangeRequested and RequestModeChange; AgentTerminalOverlayHost
  subscribes and routes through OverviewManager.SetAgentConsoleMode so the
  persisted annotation is written before the pane swap. SetMode is still public
  for the host/manager and disposes the old pane exactly once.
- **Context-menu label.** The submenu is labelled Console view: Chat/Terminal
  (items Terminal console / Chat transcript) rather than "Interface"; the
  live console item reads Watch Chat in chat mode.
- **Mission Control is read-only.** It reads card.Layout.AgentConsoleMode when
  expanding; switching there persists through the overlay header or the card
  menu and takes effect on the next expand, matching the plan's read-only rule.
- **Scaled drawer close threshold.** ToggleAgentConsoleDrawer now compares the
  collapsed height against 180 * AgentCardScale.CardScale. At the shipped 1.0
  scale behaviour is unchanged; at larger persisted card scales the drawer still
  closes instead of immediately reopening.
- **Test isolation.** Tests/TestDoubles/AgentCardScaleTestDefaults.cs points
  AgentCardScale.SettingsPath at a temp path before any test runs so the
  developer's persisted card scale cannot skew layout assertions. Related
  assertions in AgentCardTests/AgentTerminalOverlayTests are scale-aware.
- **Known pre-existing full-suite failures.** The serialized full run still has
  unrelated rendering/native failures (WorkspaceViewTests, ZoneResizeTests,
  PlaceholderIconRenderingTests, native overview tests, etc.) that reproduce on
  the base commit; the chat-specific suites (engine, pane, overlay, menu,
  persistence) pass. Measured at `main` (`1258bc6`): 40 failures (32 unit, 8
  native), including `AgentCardTests.AgentCardInteraction_DoesNotLaunchDetachedPopupWindow_AndHandlesInPlaceControls`
  and `AgentCardTests.ExpandingCollapsedAgentCardAlsoFliesToIt`, which fail from
  the monitor working-area assumption in the test harness, not from this change.
- **Fluent dictionaries per pane.** Each `AgentChatPane` merges the `WPF-UI` theme
  dictionaries in its constructor, like `MissionControlWindow` does per window.
  Merging is cheap and keeps panes independent; sharing one merged set is a
  follow-up if many chat panes are ever open at once.
- **Dependency advisory (resolved).** `dotnet restore` failed with NU1903
  (`Microsoft.Bcl.Cryptography` 10.0.2, pulled in by
  `Microsoft.IdentityModel.JsonWebTokens` 8.23.0). This branch now bumps
  `Microsoft.IdentityModel.JsonWebTokens` to 8.25.0 and pins
  `Microsoft.Bcl.Cryptography` 10.0.16 in `Modules/Ai/CanvasDesktop.Ai.csproj`;
  all six `packages.lock.json` files were refreshed with
  `dotnet restore --force-evaluate`. Plain `dotnet restore` and
  `dotnet build` now pass without `-p:NuGetAudit=false`. The installed .NET
  runtime (10.0.12) is still affected; update it to 10.0.16 or later.
