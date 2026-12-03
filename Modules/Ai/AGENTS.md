# Modules/Ai — Agent Guide

UI-free AI provider contracts: ChatGPT account/OAuth state, streaming composer
events and the provider abstraction. Read [../../AGENTS.md](../../AGENTS.md) first.

## Contents

| Files | Responsibility |
| :--- | :--- |
| `Contracts.cs` | Provider interfaces and request/response models. |
| `OpenAiCanvasComposerProvider.cs` | Composer provider implementation. |
| `ComposerEventStream.cs` | Streaming event parsing. |
| `ChatGptOAuth.cs`, `ChatGptAccounts.cs`, `ChatGptState.cs`, `ChatGptErrors.cs` | Account and token state. |
| `LoopbackOAuthBrowser.cs` | Loopback redirect handling. |
| `BoundedHttp.cs` | Size/time-bounded HTTP. |

## Rules

- **No UI, no Win32, no app references.** Targets `net10.0`; must not reference
  WPF, WinForms or `Source/`.
- **Namespace is `CanvasDesktop.Ai`.** Do not move app-side agent code into this
  namespace: `Source/Ai/` uses `CanvasDesktop.Agent` precisely because
  `IAgentSessionManager` and other names would otherwise collide across
  assemblies.
- **Secrets never leave the process.** Tokens live in memory or the protected
  store; never log, persist in plain text, or include them in an exception
  message.
- **All HTTP is bounded.** Use `BoundedHttp` so a stalled provider cannot hang the
  app or grow an unbounded buffer.
- **Cancellation is honoured.** Every awaitable accepts a `CancellationToken` and
  propagates it; swallowing cancellation turns a cancelled request into a hang.

## Verification

Covered by `Tests/Ai/Module/CanvasDesktop.Ai.Tests.csproj`, which compiles the two
`Source/Workspace` telemetry files by link. That project targets `net10.0`, so
anything you reference from those files must stay platform-neutral. See
[../../Tests/AGENTS.md](../../Tests/AGENTS.md).
