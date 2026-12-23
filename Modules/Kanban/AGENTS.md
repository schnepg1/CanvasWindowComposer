# Modules/Kanban — Agent Guide

UI-free project board schema, lifecycle rules and aggregate operations. Read
[../../AGENTS.md](../../AGENTS.md) first.

## Contents

| Files | Responsibility |
| :--- | :--- |
| `KanbanModels.cs` | Versioned persistence schema, detached views and result contracts. |
| `KanbanRules.cs` | Validation, normalization, dependency DAG and manual transitions. |
| `KanbanBoardService.cs` | Atomic task create, edit and delete operations on one board. |
| `KanbanInlineLayout.cs` | Zone size threshold, inline board layout and task hit testing. |
| `KanbanCardTransfer.cs` | Pure text mapping between canvas text cards and task cards. |

## Rules

- **No UI, OS or app references.** This project targets `net10.0` and references
  only the .NET base library. Do not reference WPF, WinForms, Win32, `Source/`,
  CanvasView, Ai, agent runtimes or external packages.
- **Version persisted contracts.** `KanbanBoard.SchemaVersion` and stable status
  names are compatibility boundaries. Add explicit migrations for schema changes;
  never repurpose task fields as execution metadata.
- **Deterministic operations.** IDs and time are supplied by callers. Dependency
  traversal is iterative and ordering uses stable ordinal ID tie-breaking.
- **Mutations are atomic.** Validate the complete replacement aggregate before
  changing the persisted board. Public consumers receive detached views, never
  mutable persistence objects.

## Verification

Covered by `Tests/Kanban/` and Workspace adapter/persistence tests in the main
suite. Run tests through `Tools/Run-Tests.ps1`; see
[../../Tests/AGENTS.md](../../Tests/AGENTS.md).
