# Modules/Dictation — Agent Guide

UI-free speech-to-text dictation module: explicit recording state machine,
local transcription HTTP/SSE client, text-span reconciliation, and server
process bootstrapping. Read [../../AGENTS.md](../../AGENTS.md) first.

## Contents

| Files | Responsibility |
| :--- | :--- |
| `DictationSessionController.cs` | Thread-safe state machine (`Idle` → `Starting` → `Recording` → `Finalizing` → `Idle`), FIFO SSE buffering, and non-blocking abort cleanup. |
| `IDictationClient.cs`, `LocalTranscriptionClient.cs` | HTTP/SSE transcription client protocol (`IDictationClient`, `IDictationStream`). |
| `SseEventParser.cs`, `DictationTextSpan.cs` | Server-Sent Events parser and editor span tracking. |
| `IServerBootstrapper.cs`, `ProcessServerBootstrapper.cs` | Local transcription server launch validation and process lifecycle. |
| `DictationModels.cs`, `DictationDefaults.cs`, `DictationBootOptions.cs` | Immutable snapshots, state/event models, and boot options. |

## Namespace

`CanvasDesktop.Dictation`.

## Rules

- **No UI, no Win32, no app references.** Targets `net10.0`, not
  `net10.0-windows`; must not reference WPF, WinForms, or `Source/`. Editor
  integration uses callbacks (`Func<DictationEditorSnapshot>`) and events.
- **Preserve state-machine and generation invariants.** Transitions in
  `DictationSessionController` are serialized under `_gate` with generation
  tracking (`_sessionGeneration`) so stale async callbacks and abort cleanups
  cannot corrupt a newer session.
- **Honour cancellation and keep abort cleanup non-blocking.** Pass
  `CancellationToken` through `IDictationClient` and `IServerBootstrapper`, and
  avoid blocking UI/caller threads when cancelling an active recording.

## Verification

Covered by the standalone test project `Tests/Dictation/CanvasDesktop.Dictation.Tests.csproj`
(excluded from `Tests/CanvasDesktop.Tests.csproj`). Run via `dotnet test` or
`Tools\Run-Tests.ps1`. See [../../Tests/AGENTS.md](../../Tests/AGENTS.md).
