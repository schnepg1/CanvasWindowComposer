# Phase 3 native verification

The return retraction keeps its start at the visible socket while shortening the path over 120 ms. The pill transition still moves the source toward the pill center and fades the socket correction over 240 ms. The regression tests check the projected start and visible path length halfway through a return. [Presentation tests](../../../Tests/AgentCablePresentationTests.cs)

The integration test sends primary button and move messages through the owning WinForms HWND. It verifies one commit across the mixed-DPI seam, rejection at the primary pass's clipped seam pixel, rejection outside every pass, and capture cleanup. The desktop exposed one physical monitor, so the second viewport uses deterministic virtual bounds and DPI. [Native integration tests](../../../Tests/AgentCableOverviewIntegrationTests.cs)

## Release evidence

Both the Phase 3 branch and an isolated checkout at `ffbe3f2fb7af89d68417cd060f573d5132809087` restored locked dependencies and built Release. All runs used `Tools/Run-Tests.ps1` under `Global\CanvasWindowComposer.Tests`.

| Run | Passed | Failed | Evidence |
| --- | ---: | ---: | --- |
| Phase 3 targeted regression | 8 | 0 | [TRX](../../../TestResults/run-20261120-141848-26188/filtered/) |
| Phase 3 focused Release | 205 | 0 | [TRX](../../../TestResults/run-20261120-141928-40876/filtered/) |
| Phase 3 full Release, non-native | 2,099 | 0 | [TRX](../../../TestResults/run-20261120-142236-48716/unit/) |
| Phase 3 full Release, native | 305 | 5 | [TRX](../../../TestResults/run-20261120-142236-48716/native/ESCEHA_DESKTOP-MROPOJ2_2026-11-20_14_23_24_net10.0.trx) |
| `ffbe3f2` full Release, native | 303 | 5 | [TRX](../../../TestResults/baseline-ffbe3f2-20261120-141857/native/ESCEHA_DESKTOP-MROPOJ2_2026-11-20_14_19_38_net10.0.trx) |
| `ffbe3f2` targeted replay of the five additional cases | 5 | 0 | [TRX](../../../TestResults/baseline-ffbe3f2-20261120-141857/comparison/filtered/) |

The five remaining native failures match the earlier exceptions by test case, exact message, and first test-source frame in the review run, the `ffbe3f2` run, and the final branch run. Both native cable integration cases passed. The isolated baseline's non-native phase also recorded a failure in `BackgroundAssetsTests.MultipleVisibleImagesAboveTheBudgetSettleInsteadOfReloadingForever` at line 158 (expected 6, observed 7). The final branch's non-native phase passed that test. [Earlier native exceptions](ARCHITECTURE_PLAN_agent_card_plugs.md#15-implementierungsfreigabe-und-native-baseline-ausnahme) · [Baseline non-native TRX](../../../TestResults/baseline-ffbe3f2-20261120-141857/unit/)

## Five additional failures from the review run

All five cases passed in the fresh `ffbe3f2` full native run, the targeted baseline replay, and the final Phase 3 full native run. The earlier observations remain intermittent. Their cause is unconfirmed. [Review native TRX](../../../TestResults/run-20261120-135844-21140/native/ESCEHA_DESKTOP-MROPOJ2_2026-11-20_13_59_38_net10.0.trx)

| Case | Earlier failure |
| --- | --- |
| `NativeInputFilterProtectsExternalCaptureAndReleasesItOnDisposal` (x64) | Activating the external probe returned false before the test installed input protection. [Assertion](../../../Tests/WindowInteractionNativeTests.cs#L129) |
| `NativeInputFilterProtectsExternalCaptureAndReleasesItOnDisposal` (x86) | The external probe failed the same foreground activation assertion. [Assertion](../../../Tests/WindowInteractionNativeTests.cs#L129) |
| `MouseHookMovesCursorButDoesNotLeakUnscaledMovesToCapturingApp` | The observed mouse hook suppression result was zero. [Assertion](../../../Tests/WindowInteractionNativeTests.cs#L96) |
| `InteractToggleForwardsFirstClickAndArrangeReturnsToCanvas` | Overview interaction was inactive after the first click. [Assertion](../../../Tests/OverviewWindowInteractionIntegrationTests.cs#L89) |
| `TrayRecordingWritesNativeAndCanvasStateAndStopsAfterItsBoundedDuration` | The first recorded snapshot had an empty native windows array. [Assertion](../../../Tests/WindowStateSnapshotTests.cs#L36) |
