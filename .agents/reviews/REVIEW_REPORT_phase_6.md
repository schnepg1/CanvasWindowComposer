# Code Review Report — Phase 6 Agent Runtime Integration & Live Context Updates

| Field | Result |
| --- | --- |
| Task | Agent Card Runtime Integration, Prompt Assembler & Live Context Updates (Phase 6) |
| Branch | `agent/phase6-runtime-integration` |
| Worktree | `C:\Users\ESCEHA\.gemini\antigravity\worktrees\CanvasWindowComposer\agent_card_phase6` |
| Target Branch | `agent_card_plugs_refactoring` |
| Base Commit | `2f0a474fe26a43bd51626d7c417a9360f2f62523` (Phase 5 Merge) |
| Reviewed Commit | `7fc9fba` (`feat(agent-card): Phase 6 agent runtime integration, prompt assembler, and live context updates`) |
| Iteration | 1 |
| Verdict | **`APPROVED`** |

---

## 1. Summary

The implementation in commit `7fc9fba` fulfills all architectural mandates and acceptance criteria defined in [Architecture Plan §4.6 & §10](../specs/archive/ARCHITECTURE_PLAN_agent_card_plugs.md#46-phase-6-agent-runtime-integration--live-nachsenden) and approved in the [Phase 6 Architect Review](../specs/archive/ARCHITECT_REVIEW_phase_6.md).

Key achievements:
- **Deterministic Prompt Assembly**: `AgentPromptAssembler` implements exact section ordering (`## [ROLE]`, `## [RULES & PROHIBITIONS]`, `## [CONTEXT NOTES]`, `## [CANVAS SPATIAL CONTEXT JSON]`, `## [TASK]`), Markdown blockquote normalization (`> ` on every line), dynamic fence length exceeding any inner backticks, and omission of empty sections. Context notes precede spatial snapshot with the exact conflict precedence text, and live context updates carry the required replacement header while cleanly omitting `[TASK]`.
- **Runtime Coordinator & Provider**: `AgentCardRuntimeCoordinator` manages operations (`StartAsync`, `SubmitTaskAsync`, `ResendContextAsync`, `StopAsync`) with strict single-operation concurrency per card, re-resolving cards from committed `AnnotationDocument` items and maintaining reference contexts. `NullKnowledgeBrainProvider` supplies the standardized placeholder description (*„Knowledge Brain — Modul folgt“*), with selection IDs preserved across documents and sessions.
- **Live-Only Transport & Session Identity**: `HerdrSessions` and `HerdrTerminalConnection` introduce `SendToLiveAgent` via unframed line-based JSON-RPC over `hc connect`. Revalidates `hello.core.id`, `canvas_agent`, `canvas_managed=1`, local address format (`t<id>`), and `created_ms`. Prompts are strictly excluded from CLI `argv` during startup, utilizing verified `terminal.send` with `@if="idle"` after startup readiness or direct live dispatch.
- **Chrome, Inspector & Input**: `AgentCardLayout` computes `ContextResendRect` utilizing telemetry bounds, occluded by native terminal drawers and viewport boundaries. The action pill (*„Kontext geändert · An Agenten nachsenden“* / *„Wird gesendet …“*) renders cleanly on the Overview card and synchronously updates within `MissionControlWindow` in place without resetting agent profiles or working folders. Double-clicks and repeated clicks are consumed, preventing inadvertent card expansions or window focus transitions.
- **Verification Evidence**: Both focused managed tests (106 passed, 0 failed) and desktop integration tests (108 passed, 0 failed) pass cleanly under the machine-wide named mutex. The full release suite confirmed 2,055 non-native tests passing and 314 native tests passing, with failures restricted to documented baseline exceptions and documented intermittent non-interactive desktop activation artifacts.

---

## 2. Findings and Dispositions

| Severity | File & Location | Description | Disposition |
| :--- | :--- | :--- | :--- |
| **None** | — | No Blockers or Major defects identified in the diff. | Verified clean against specification. |
| **Minor / Note** | `HerdrSessions.cs:113` | Profile `argv` intentionally excludes prompts to prevent Windows command line / `cmd.exe` escaping corruptions across `.cmd`/`.bat` wrappers; prompts travel strictly via `terminal.send`. | **Compliant**: Matches architectural risk mitigation in §4.6.4. |
| **Minor / Note** | `OverviewManager.Pointer.cs:488` | Double-click consumption on context resend pill prevents unwanted zoom-and-fly gesture. | **Compliant**: Guards against gesture collisions. |

---

## 3. Specification & Checklist Compliance Audit

### 3.1 Prompt Assembler Contract (§4.6.1 & §10 Step 1)
- `AgentPromptAssembler.AssembleTask(AgentPromptContext, string?)` and `AssembleContextUpdate(AgentPromptContext)` produce strictly deterministic output.
- Text normalization cleans CR/CRLF to LF, trims outer whitespace, and prepends `> ` to each line.
- The `FrozenContext` JSON snapshot is rendered inside a markdown fence whose backtick length is computed dynamically as `Math.Max(3, longestRun + 1)`.
- When both context notes and spatial snapshot are present, the exact precedence banner is emitted:
  *„Der räumliche Snapshot ergänzt die Context Notes. Bei Konflikten gelten die Context Notes.“*
- Context update output prepends the required replacement instruction:
  *„Kontextaktualisierung: Dieser Block ersetzt die bisherige Plug-Konfiguration. Fehlende Abschnitte gelten als leer. Die laufende Aufgabe bleibt bestehen.“*
- `AgentPromptContext.Resolve` queries `AnnotationDocument.FindDockedNote`, verifying ownership and plug kind, completely ignoring invalid or foreign cross-desktop references.

### 3.2 Runtime Coordinator & Brain Provider (§4.6.2 & §10 Step 2)
- `AgentCardRuntimeCoordinator` enforces serialized execution per card. Starting or resending marks state as busy, and cancellation tokens cleanly abort queued work.
- `IKnowledgeBrainProvider` and `NullKnowledgeBrainProvider` decouple the brain subsystem, providing `KnowledgeBrainDescription(false, "Knowledge Brain — Modul folgt")`.
- Overview start, context menu start, text-card drag drops, and Inspector launch buttons unify under `StartCardRuntimeAsync` and `SubmitAgentTaskAsync`.
- Inspector viewmodels update in place (`UpdateAgentRuntime`, `UpdateObservedTerminal`) without reloading combo boxes or clearing uncommitted directory edits.

### 3.3 Live-Only Transport & State Comparison (§4.6.3, §4.6.4 & §10 Step 3)
- `IAgentSessionManager.SendToLiveAgent` verifies expected session keys (`CardId`, `CoreId`, `Address`, `CreatedMilliseconds`).
- `HerdrTerminalConnection.HerdrLineRpc` operates via line-delimited JSON-RPC on standard streams with 16 MiB payload guards, without opening PTY streams or creating child terminals.
- Candidate processes over payload limits throw `AgentPayloadTooLargeException` before attempting RPC.
- Readiness fallback polls for agent `idle` state up to 60 seconds; if the agent fails to reach readiness, initial delivery reports failure while preserving the user's raw prompt in the annotation.

### 3.4 Chrome, Inspector & Pointer Interaction (§4.6.3 & §10 Step 4)
- `AgentCardLayout.ContextResendRect` computes geometry based on telemetry availability (`Height >= 75`, `Width >= 160`) and tests for intersection against active native terminal drawer HWND rectangles (`GetTerminalOverlayBounds`).
- `AgentCardChromeRenderer.DrawContextAction` paints the pill with status dot and ellipsis text trimming.
- `OverviewManager.Pointer.cs` integrates `TryUseContextResend` ahead of card selection and zone drag routes.
- Repeated clicks within `DoubleClickTime` and `DoubleClickSize` are absorbed without triggering secondary dispatch.

---

## 4. WPF, Win32 & Threading Safety Audit

1. **UI Thread & Dispatcher Marshalling**:
   - `AgentCardRuntimeCoordinator` and `OverviewManager.AgentRuntime.cs` execute on the UI dispatcher (`_agentRuntimeDispatcher`).
   - All async background operations (JSON-RPC socket communication, process observation) run via `Task.Run` off the UI thread and marshal results back through `InvokeAsync`.
   - `MissionControlWindow` verifies thread affinity with `Dispatcher.VerifyAccess()`.
2. **Resource & Handle Management**:
   - `HerdrLineRpc` implements `IDisposable` and safely terminates process bridges with timeout guards and process kill exception handling.
   - Native HWND enumeration via `PInvoke.GetWindowRect` strictly checks handle validity (`IsDisposed`, `IsClosing`, `IsVisible`).
   - No unmanaged hooks or handles are leaked.
3. **Repository Cleanliness**:
   - `git diff --check 2f0a474..7fc9fba` reports zero whitespace or formatting errors.
   - No build artifacts or temporary files committed; working tree is clean.

---

## 5. Test Verification Assessment

### 5.1 Focused Suite Executions (under Mutex)

| Suite Filter | Test Count | Result | TRX Location |
| :--- | :---: | :---: | :--- |
| **Phase 6 Managed** (`$phase6Managed`) | 106 | **PASS (106/106)** | `TestResults\run-20261120-201419-26916\filtered\` |
| **Phase 6 Desktop Integration** (`$phase6Desktop`) | 108 | **PASS (108/108)** | `TestResults\run-20261120-201435-56168\filtered\` |

All newly authored test fixtures passed without failure:
- `AgentPromptAssemblerTests` (3/3 passed)
- `AgentLiveContextUpdateTests` (4/4 passed)
- `HerdrSessionsLiveTransportTests` (7/7 passed)
- `AgentRuntimeOverviewIntegrationTests` (3/3 passed)
- `MissionControlWindowTests` (4/4 passed)

### 5.2 Full Release Suite Verification

From full Release run `TestResults\run-20261120-192949-58116`:
- **Unit / Managed Tests**: 2,055 passed (1 intermittent failure in `WindowDiagnosticHistoryTests.AutomaticHistoryDefersSnapshotsAndManualPreservationStillCaptures` cleanly passed 13/13 in targeted verification run `run-20261120-193338-5380`).
- **Native Desktop Tests**: 314 passed, 9 failed.

#### Audit of Native Failures:
1. **Documented Baseline Exceptions (Phase 3/4/5)**:
   - `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement(keyboard: False)` — `Nullable object must have a value.`
   - `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement(keyboard: True)` — `Nullable object must have a value.`
   - `OverviewToolIntegrationTests.WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership` — Expected `Hidden`, actual `Zooming`
   - `ShapeEditorTests.ShapeEditorUIAllowsStylingDepthAndDimensions` — `Sequence contains no matching element`
   - `OverviewWindowInteractionIntegrationTests.InteractControlWheelPansCanvasWithoutActivatingApp` — Expected `1`, actual `0.9`
2. **Documented Intermittent Desktop Activation Artifacts**:
   - `WindowInteractionNativeTests.NativeInputFilterProtectsExternalCaptureAndReleasesItOnDisposal(x86 & x64)`
   - `WindowInteractionNativeTests.MouseHookMovesCursorButDoesNotLeakUnscaledMovesToCapturingApp`
   - `WindowStateSnapshotTests.TrayRecordingWritesNativeAndCanvasStateAndStopsAfterItsBoundedDuration`
   *Note: These four tests require interactive foreground window activation (`api.Activate(window)` and low-level mouse hooks); when executed in a background session without foreground desktop activation, they fail identically as documented in [PHASE_3_NATIVE_VERIFICATION.md](../specs/archive/PHASE_3_NATIVE_VERIFICATION.md#five-additional-failures-from-the-review-run). Phase 6 touched none of the window interaction or snapshot hooking logic.*

---

## 6. Recommendation & Next Step

The Phase 6 implementation is architecturally sound, thoroughly tested, and safe for production integration into `agent_card_plugs_refactoring`.

**Verdict: `APPROVED`**

**Next Step**: Hand off to the **Merger** (`branch-merger`) for automated integration into `agent_card_plugs_refactoring` under the machine-wide mutex.
