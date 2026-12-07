# Modules/CanvasView — Agent Guide

The UI-free canvas model shared by the app and its tests. Read
[../../AGENTS.md](../../AGENTS.md) first.

## Contents

| Files | Responsibility |
| :--- | :--- |
| `CanvasViewTransform.cs` | World↔screen projection, the single source of camera math. |
| `CanvasComposer.cs`, `CanvasSelection.cs`, `SelectionGeometry.cs` | Composition and selection. |
| `Annotations.cs`, `AnnotationClipboard.cs`, `AnnotationCanvasTool.cs` | Annotation model and clipboard format. |
| `CanvasToolController.cs`, `ConnectionCanvasTool.cs` | Tool state machine. |
| `TeamPodLayout.cs`, `TeamTelemetry.cs`, `TeamTelemetryJson.cs` | Team/agent presentation data. |
| `TeamTelemetryConfig.cs`, `WindowsNativeTelemetryProvider.cs` | Team telemetry contracts, config reader and the file-watching provider. |
| `Assets/team_architecture_cvl.json` | Shipped CVL template, embedded as `CanvasDesktop.TeamPod.json`. Never reference `.agents/` from here. |
| `TutorialLayout.cs`, `TutorialTour.cs`, `WorkflowGraph.cs`, `WorkflowLayoutEngine.cs` | Layout models. |
| `AgentCards/` | Agent card contracts and layout. |
| `DissolutionEffect.cs`, `CanvasHistoryOrder.cs` | Visual state helpers. |

## Rules

- **No UI, no Win32, no app references.** This project must not reference
  `System.Windows.Forms`, `System.Windows`, `Windows.Win32`, `Source/` or the app
  project. It targets `net10.0`, not `net10.0-windows`.
- **Pure functions where possible.** Layout and projection code takes values and
  returns values; it must be testable without a desktop or a dispatcher.
- **No ambient state.** Time, randomness and screen size are parameters. The app
  supplies them.
- **Namespace is `CanvasDesktop.CanvasView`.** The app imports it globally; the
  module must not import `CanvasDesktop` app namespaces.
- **Clipboard and persistence formats are contracts.** Changing
  `AnnotationClipboard.DataFormat` or the team telemetry JSON breaks compatibility
  with saved data and running instances; change the version, not the meaning.

## Verification

Covered by `Tests/CanvasView/` in the main test project and by
`Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj` for telemetry contracts. See
[../../Tests/AGENTS.md](../../Tests/AGENTS.md).
