# Architect Review — Phase 6 Agent Runtime and Live Context Updates

**Verdict — APPROVED**

**Phase 6 is cleared for isolated Programmer implementation** on `agent_card_plugs_refactoring` in `schnepg1/CanvasWindowComposer`. The approved starting point is Phase 5 merge `2f0a474fe26a43bd51626d7c417a9360f2f62523`. [Phase 6 specification](ARCHITECTURE_PLAN_agent_card_plugs.md#46-phase-6-agent-runtime-integration--live-nachsenden) · [Programmer checklist](ARCHITECTURE_PLAN_agent_card_plugs.md#10-programmer-checkliste-für-phase-6)

## Phase 0 findings

- The Overview and Agent Inspector have independent start routes. The text-card drop stores the raw task and calls `SendPrompt`, which may start a terminal if it finds no live one. The Phase 4 tray release already takes precedence over a body prompt drop. `WorkflowService` handles workflow topology and does not participate in agent prompting. [Overview missions](../../../Source/Overlays/Overview/OverviewManager.Missions.cs) · [Drop routes](../../../Source/Overlays/Overview/OverviewManager.Selection.cs#L168) · [Inspector](../../../Source/Overlays/Overview/MissionControlWindow.cs#L636) · [Herdr sessions](../../../Source/Ai/HerdrSessions.cs#L116) · [Workflow](../../../Source/Workspace/WorkflowService.cs)
- The Phase 4 docking index and Phase 5 `FrozenContext` already define the two Context sources and their lifetimes. Session status comes from a cached Herdr terminal poll. The installed `hc 0.1.20` schema exposes core and terminal identity and structured `terminal.send` over `hc connect`. The CLI's text argument is subject to process limits, and the existing connector provides an implementation starting point for bounded RPC. [Slot model](../../../Modules/CanvasView/AgentCards/AgentPlugModels.cs) · [Snapshot model](../../../Modules/CanvasView/AgentCards/AgentContextSnapshot.cs) · [Host poll](../../../Source/Overlays/Overview/OverviewManager.Missions.cs#L49) · [Connect adapter](../../../Source/Ai/HerdrTerminalConnection.cs#L38)
- The mission render pass already shares card geometry with Overview input. The terminal drawer also uses a native overlay, which can occlude canvas controls. The native window, browser bridge, modal guards and layer registration have existing ownership paths. [Layout](../../../Source/Overlays/Overview/AgentCardLayout.cs) · [Layer](../../../Source/Overlays/Overview/MissionCardLayer.cs) · [Native drawer placement](../../../Source/Overlays/Overview/AgentTerminalOverlayWindow.cs#L287) · [Overview subsystem guide](../../../Source/Overlays/Overview/AGENTS.md)

## Approved decisions and risks

- **Prompt composition.** Resolve current committed text by docked note ID and serialize the saved snapshot without rerunning spatial extraction. Emit both Context sources when present, with the docked note taking precedence in a conflict. Preserve the raw user task in the document. Live updates carry the four context sections and a replacement instruction, so ejecting the last card clears the prior plug context without resubmitting the task. The Brain port supplies a status-only placeholder and preserves the saved selection ID. [Assembler and provider contracts](ARCHITECTURE_PLAN_agent_card_plugs.md#461-prompt-assembler-vertrag--sektions-struktur)
- **Wrong-terminal and duplicate-delivery risk.** Tie the pending context and send acknowledgment to a card and verified Herdr session identity. Send only after user activation. Revalidate core, card labels and terminal identity on the submitting connection. A live resend can never create a terminal. Treat a timeout as unconfirmed, preserve newer edits when an old send completes, and provide explicit feedback before retrying an unconfirmed delivery. No automated retries. [Live state and transport contracts](ARCHITECTURE_PLAN_agent_card_plugs.md#463-live-session-erkennung--nachsende-pille-kontext-geändert--an-agenten-nachsenden)
- **Large payload and readiness risk.** Open the structured transport for full multiline payloads. If a launch prompt cannot safely fit in the profile's Windows argument path, start with profile arguments and dispatch the first message only after verified readiness. Profiles that cannot confirm readiness report nondelivery with task and context retained. Confirm these outcomes with a fake Herdr peer and retain the actual transport limits in the preflight. [Transport limits and startup](ARCHITECTURE_PLAN_agent_card_plugs.md#464-terminal-einspeisung--status-synchronisation)
- **Native interaction and dispatcher risk.** Use the existing telemetry row for the pill and allow the Inspector to present the action at compact size or when the native drawer occludes it. Share layout and availability between paint and hit testing. Dispatch status and document access on the owning UI thread and keep Herdr IO off it. Scope process cancellation to the operation lifetime and reuse existing HWND, focus, and frame scheduling. [Presentation contract](ARCHITECTURE_PLAN_agent_card_plugs.md#463-live-session-erkennung--nachsende-pille-kontext-geändert--an-agenten-nachsenden)

## Verification and handoff

`[TRIAGE: MULTI-AGENT]` applies because implementation crosses CanvasView data, the session backend and WPF/native input. Managed assembly, transport and state tests run first. Desktop verification uses `NativeRendering` and a fake session backend to exercise real Overview and Inspector input and focus. The Programmer must run the focused and full Release suites through `Tools\Run-Tests.ps1` under `Global\CanvasWindowComposer.Tests`. Previous native exceptions require a new explicit Phase 6 acceptance if reproduced. This approval covers the plan. Build, runtime behavior and merge readiness require implementation and cold-context review. [Test matrix](ARCHITECTURE_PLAN_agent_card_plugs.md#465-verifikation--testmatrix) · [Serialized runner](../../../Tools/Run-Tests.ps1#L39)

```yaml
status: "PLAN_READY"
task_id: "agent_card_plugs_phase_6"
target_branch: "agent_card_plugs_refactoring"
plan_path: ".agents/specs/ARCHITECTURE_PLAN_agent_card_plugs.md"
estimated_tasks: 5
requires_native_tests: true
```
