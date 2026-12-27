# Architecture Plan: split the test suite into a fast half and a slow half

Task: `test_split` · Target: `main` at `186ba83` · Planning only, no edits/builds/tests performed.

## 1. Scope

Split the `dotnet` test suite into two named halves that are always run by the full
run, while keeping every existing switch working.

- **Fast**: needs only `dotnet`; no visible window, no app instance, no mutex, no preflight.
- **Slow**: puts a window on screen or starts the app; serialized under the existing
  machine-wide mutex with Canvas closed.

Only `Tools/Run-Tests.ps1`, `Tools/AGENTS.md`, `Tests/AGENTS.md`, root `AGENTS.md`
and `[Trait]` attributes in `Tests/**/*.cs` change. No production code, no project
file, no `area-map.psd1`/`area-overrides.psd1`, no CI workflow change (CI's
unfiltered `dotnet test CanvasDesktop.slnx` still runs every test).

## 2. How a test is marked (decision 1)

A new xUnit category: **`Category=Desktop`**. It joins the four existing
`Native*` categories as a slow category. Fast is the complement.

- One source of truth: `$slowCategories = @('NativeRendering','NativeParking','NativePlacement','NativePreview','Desktop')`.
- Both filters are generated from that one array, so they cannot drift apart:
  - `$fastFilter = 'Category!=NativeRendering&Category!=NativeParking&Category!=NativePlacement&Category!=NativePreview&Category!=Desktop'`
  - `$slowFilter = 'Category=NativeRendering|Category=NativeParking|Category=NativePlacement|Category=NativePreview|Category=Desktop'`
- VSTest semantics make this an exact partition: a test with no `Category` trait
  matches every `!=` clause (fast); a test with a slow trait matches the slow union
  and fails at least one `!=` clause. There is no third state.

Why a trait, not a folder rule or computed list: VSTest can filter traits; class
lists are already derived from source for `-Changed`/`-Area`; a folder rule would
break the "group tests by subsystem" layout in `Tests/AGENTS.md`; a pure computed
list would have no reviewable opt-out and would silently mis-handle edge cases.

Why it cannot drift silently:

1. **Static guard** `Assert-FastSlowClassification` in `Run-Tests.ps1` scans every
   test method on every non-`-Filter` run (including `-DryRun`). It fails closed
   (exit 2) if a method whose body contains a window/app signal is not tagged
   `Desktop` or `Native*`. Signals: `.Show(`, `.ShowDialog(`, `.ShowAt(`,
   `Application.Run(`, `OpenAgentTerminalOverlay(`, `ToggleAgentConsoleDrawer(`,
   `DockAgentTerminalOverlay(`. Method-level and class-level tags are both accepted.
2. **Countable full-run proof** (section 6) fails the run if discovered tests !=
   fast + slow.
3. `Tests/AGENTS.md` states the rule for new tests, so the guard's failure is
   actionable.

## 3. The explicit question: non-Native tests that show a window

Today's split is only "four `Native*` categories vs everything else", so a test
that shows a WPF/WinForms window without a `Native*` trait lands in the fast half.
The design finds them two ways:

- The static guard's window/app signal scan (above).
- A one-time source audit of all 270 non-native test files, done in this planning
  step (result: 19 tags, section 8).

They are reclassified `Category=Desktop` and move to the slow half. Any future
window test without the trait fails `Assert-FastSlowClassification` before tests run.

## 4. The new switch (decision 2)

Exact switch: **`-Half`**, manual parameter (not `ValidateSet`, so bad values use
the script's exit-2 path), values `All` (default), `Fast`, `Slow`.

```powershell
[string]$Half = 'All'
```

Rules:

| Invocation | Effect |
| :--- | :--- |
| no `-Half` / `-Half All` | full run: fast phase then slow phase (today's behaviour plus split) |
| `-Half Fast` | fast phase only; no mutex, no preflight; Canvas may stay open |
| `-Half Slow` | slow phase only; machine-wide mutex + preflight; Canvas closed |
| `-Half` + `-Changed` / `-Area` / `-DryRun` | allowed; acts on the selected classes |
| `-Filter` + `-Half Fast`/`-Slow` | error, exit 2 (`-Filter` is a raw single-phase override) |
| `-Smoke` + `-Half Fast` | error, exit 2 (smoke launches/kills Canvas) |

Literal output.

Full run, fast phase:

```text
=== Fast tests (no window, no app instance) ===
Filter: Category!=NativeRendering&Category!=NativeParking&Category!=NativePlacement&Category!=NativePreview&Category!=Desktop
Reason: full suite (fast half)
Mutex: not taken for this phase; Canvas may stay open.
dotnet test CanvasDesktop.slnx -c Release --no-build --nologo --filter <fastFilter> --results-directory <run>\fast --logger trx -p:CanvasSkipTestPreflight=true
```

Full run, slow phase:

```text
=== Slow tests (on screen; app closed, serialized) ===
Filter: Category=NativeRendering|Category=NativeParking|Category=NativePlacement|Category=NativePreview|Category=Desktop
Reason: full suite (slow half)
Mutex: machine-wide; preflight: Canvas must be closed.
dotnet test Tests\CanvasDesktop.Tests.csproj -c Release --no-build --nologo --filter <slowFilter> --results-directory <run>\slow --logger trx -p:CanvasSkipTestPreflight=true
```

`-Half Fast` alone prints the fast block plus:

```text
Mutex: not taken; preflight: skipped; safe to run while Canvas is open.
```

`-Half Slow` alone prints the slow block plus:

```text
Waiting for other Canvas test runs on this machine...
```

Config errors (exit 2):

```text
Unknown half 'foo'. Known halves: All, Fast, Slow.
-Filter cannot be combined with -Half Fast or -Half Slow.
-Smoke requires the slow half; remove -Half Fast or add -Half Slow.
```

## 5. Existing phases (decision 3)

Kept as exactly two phases, same order, same commands:

- **Fast = the old unit phase**, still `dotnet test CanvasDesktop.slnx`, still the
  whole solution, filter widened with `&Category!=Desktop`.
- **Slow = the old native phase**, still `dotnet test Tests\CanvasDesktop.Tests.csproj`,
  filter widened with `|Category=Desktop`.

Not split further, not reordered. Result directories become `fast` and `slow`
(no external consumer; CI does not read them). `-Smoke` stays after the slow phase.

## 6. Full-run coverage proof (decision 5)

Only for a full run (no `-Filter`, no `-Changed`/`-Area`), under the mutex, after
build:

1. Discovery: `dotnet test CanvasDesktop.slnx -c <cfg> --no-build --list-tests -p:CanvasSkipTestPreflight=true`
   → parse the discovered test names into `$discovered` (fail closed / exit 2 if the
   count cannot be parsed; never print a fake OK).
2. Run fast and slow with TRX loggers; parse `UnitTestResult/@testName` from both.
3. Assert `fast ∩ slow = ∅` and `fast ∪ slow = discovered`; this is countable and
   also catches a duplicate.
4. Print exactly:

```text
Coverage: discovered 1234; fast 1180; slow 54; total 1234; overlap 0; missing 0.
Coverage proof: OK (every discovered test ran exactly once).
```

On mismatch:

```text
Coverage proof: FAILED (discovered 1234; fast 1180; slow 53; overlap 0; missing 1).
  Missing: CanvasDesktop.Tests.ExampleTests.SomeCase
```

and exit 1 (adds `coverage proof` to `$failures`). Discovery is skipped in
`-Half Fast`/`-Half Slow` and in `-DryRun`; those runs print only their phase counts.

Guard output:

```text
Classification guard: OK (282 test files; 19 slow tags).
```

On failure:

```text
Classification guard: FAILED - these tests show a window but are not tagged Category=Desktop:
  Tests/Path/File.cs :: MethodName
Tag them [Trait("Category","Desktop")] or make the test window-free.
```

Exit 2 before the mutex; no test runs.

## 7. `-Changed` / `-Area` reaching both halves (decision 4)

`Get-AreaSelection` already derives classes from test source. It is generalized to
return, per selected class: `HasFast` (at least one test method without a slow tag)
and `HasSlow` (a `Native*` or `Desktop` tag on the class or any method).

- Fast filter for selection: `(<fastFilter>)&(<selected classes>)`.
- Slow filter for selection: `(<slowFilter>)&(<selected classes>)`.
- Both filters use the selected-class union; the category clauses do the partition.
  This also fixes the existing selective-run gap where untagged methods in a
  mixed-Native file could be dropped: they now run in the fast half.
- Skip fast only when no selected class `HasFast`; skip slow only when no selected
  class `HasSlow`. Print:

```text
Selected classes: 24 (18 fast, 6 slow)
Skipping fast phase: no fast tests selected.
Skipping slow phase: no slow tests selected (no selected test class has a Native* or Desktop trait).
```

`-Half Fast` with a selection runs only the fast filter; `-Half Slow` only the slow
filter. `-Changed`/`-Area` therefore reach both halves when the half is `All`.

## 8. Reclassified tags (every changed tag, decision 3)

19 tags. Class-level = one tag on the class; method-level = one tag per named method.
All add `[Trait("Category","Desktop")]` in repo style (after `[Fact]`, or after
`[Collection]` before the class).

| # | File | Tag | Reason |
| :-- | :--- | :--- | :--- |
| 1 | `Tests/Application/TutorialTourPanelTests.cs` | class | `panel.Show()` on a `TopMost` Form at default location. |
| 2 | `Tests/CanvasView/AnnotationTextReviewRegressionTests.cs` | class | 7 of 9 tests call `AnnotationTextEditor.Show()`; the rest share the same window harness. |
| 3 | `Tests/Overlays/AnnotationDictationTests.cs` | class | 5 of 6 tests call `AnnotationTextEditor.Show()`; the rest share the editor harness. |
| 4 | `Tests/Workspace/WebResourceUiTests.cs` | class | all tests show a `WorkspaceInteractionDialogs` window (`ShowDialog`/`Render`→`Show`). |
| 5 | `Tests/Workspace/WorkspaceViewTests.cs` | class | 12 of 16 tests show a window (`ShowDialog`, `Render`→`Show`, `ShowAt`, two at screen (10,20)). |
| 6 | `Tests/Ai/AgentCardTests.cs` | `AgentCardInteraction_DoesNotLaunchDetachedPopupWindow_AndHandlesInPlaceControls` | `ToggleAgentConsoleDrawer` opens the terminal overlay window. |
| 7 | `Tests/Ai/AgentTerminalOverlayTests.cs` | `OverviewManager_ToggleAgentConsoleDrawer_OpensAndClosesActiveTerminalOverlay` | opens the overlay window. |
| 8 | same | `OverviewManager_CloseMissions_CleansUpAllActiveOverlays` | opens then closes the overlay window. |
| 9 | same | `OverviewManager_StopAgentSession_WithFoldedOutTerminal_DisconnectsCleanlyWithoutCrashing` | opens the overlay window. |
| 10 | same | `OverviewManager_DockAgentTerminalOverlay_ClosesCompactOverlayWithoutChangingHeight` | `OpenAgentTerminalOverlay` shows the overlay. |
| 11 | same | `AgentTerminalOverlayHost_AssignsTheRuntimeStateProvider` | `host.Show(cardId)` shows the overlay. |
| 12 | `Tests/Application/ApplicationErrorDialogTests.cs` | `DetailsAreSelectableAndCopyButtonCopiesEntireReportOrAllowsRetry` | `dialog.Show()` on a Form. |
| 13 | `Tests/CanvasView/UiBugsAndShapesTests.cs` | `PlaceholderFormDoubleClickCallsWorkspaceOpen` | real `PlaceholderForm.ShowAt`. |
| 14 | same | `PlaceholderFormHasOnlyTitleAndLargePathRows` | real `PlaceholderForm.ShowAt`. |
| 15 | same | `PlaceholderActivatesAndItsPathSupportsDoubleClick` | real `PlaceholderForm.ShowAt`. |
| 16 | `Tests/Overlays/OverviewCardImageQueueTests.cs` | `OverviewImagesAreBoundedCachedForPanningAndTextRowsFitTheirContent` | `PlaceholderForm.ShowAt`. |
| 17 | `Tests/Workspace/PlaceholderIconRenderingTests.cs` | `CloseUpFolderUsesADpiSizedIconAboveItsTitleAndOverviewCachesOnlyText` | `PlaceholderForm.ShowAt`. |
| 18 | `Tests/Workspace/WorkspaceLaunchFeedbackTests.cs` | `ProgressIsVisibleInNativeAndCachedCardsAndClearsAfterOpening` | `PlaceholderForm.ShowAt`. |
| 19 | `Tests/Workspace/WorkspaceTests.cs` | `PlaceholderRendersItsTitleAndTarget` | `PlaceholderForm.Show()`. |

No test loses an existing `[Fact]`/`[Theory]`; only tags are added. The `Native*`
classes and their tests are untouched. Offscreen `ShowAt`/`Show` tests are tagged
slow on purpose: "if the evidence is thin, put it in the slow half", and a real
top-level window still exists.

## 9. Fast-half safety (decision 6)

- `-Half Fast` takes **no mutex** and runs **no preflight**; it passes
  `-p:CanvasSkipTestPreflight=true` so the MSBuild preflight target inside
  `dotnet test` also stays off. Canvas may remain open.
- Why safe: the fast filter excludes every slow category and every test that the
  guard found to show a window or open an overlay; the remaining tests only use
  `dotnet`, in-memory fakes, temp files, hidden `HwndSource` handles and dispatcher
  threads, and already pass in today's unit phase in about a second.
- `-Half All` / `-Half Slow`: unchanged machine-wide `Global\CanvasWindowComposer.Tests`
  mutex, unchanged `Test-Preflight.ps1`, Canvas must be closed.
- `-Smoke` is refused with `-Half Fast` because it launches and kills Canvas.
- One run per worktree still applies (shared `bin/`/`obj/`); concurrent fast runs in
  different worktrees are safe because they do not touch the desktop.

## 10. Edge cases (decision 7)

- Empty half (no selected `HasFast`/`HasSlow`): print the skip line, run the other
  half, exit 0. Both empty: two skip lines, `All requested tests passed.`, exit 0.
- `-Half Fast` / `-Half Slow` select exactly one half; `-Filter` stays one raw phase.
- Exit codes: 0 = requested tests passed or nothing selected; 1 = build/test failure
  or failed coverage proof; 2 = config error (bad `-Half`, `-Filter`+`-Half`,
  `-Smoke`+`-Fast`, unknown area, unresolvable base, guard failure).
- `-DryRun` (no mutex, no tests) prints: build command unless `-NoBuild`; the
  selected phase header(s), literal `Filter:`, `Reason:`, `dotnet test ...` command,
  and the mutex/preflight note; for a full run also
  `Coverage: would discover, run fast+slow, and require fast+slow == discovered.`;
  then `Dry run: no tests were started.` and exit 0.
- A test carrying both a `Native*` and `Desktop` tag is slow once: excluded from
  fast, included in slow. A new non-slow category (e.g. `Flaky`) defaults to fast;
  only `Native*` and `Desktop` are slow.

## 11. File-by-file impact

| File | Change |
| :--- | :--- |
| `Tools/Run-Tests.ps1` | Add `-Half` and validation; derive `$fastFilter`/`$slowFilter` from `$slowCategories`; generalize `Get-AreaSelection` to `HasFast`/`HasSlow` and union class filters; gate mutex/preflight on slow; add fast/slow phase execution, guard, discovery+TRX coverage proof, dry-run output and exit codes. |
| `Tools/AGENTS.md` | Switch table: `-Half`; note `-Half Fast` needs no mutex/preflight; slow categories list. |
| `Tests/AGENTS.md` | New "Fast and slow halves" section: `Category=Desktop`, guard rule for new window tests, `-Half Fast` safety. |
| `AGENTS.md` | Section 4: fast phase before slow phase; `-Half Fast` may run with Canvas open; full run still runs everything. |
| 13 test files in section 8 | Add `[Trait("Category","Desktop")]` only. |
| `Tools/area-map.psd1`, `area-overrides.psd1` | No change. |
| `.github/workflows/windows.yml` | No change (unfiltered full run covers all). |

## 12. Atomic tasks

1. Add the 19 `Desktop` tags from section 8 (class- or method-level as listed).
2. Replace the two filter constants in `Tools/Run-Tests.ps1` with `$slowCategories`
   and derived `$fastFilter`/`$slowFilter`; add `-Half` + config-error paths (exit 2).
3. Refactor `Get-AreaSelection` into a source index that reports per class
   `HasFast`/`HasSlow` and per method window signals; keep existing qualified-name
   derivation and the 24,000-character filter guard.
4. Add `Assert-FastSlowClassification` and call it on every non-`-Filter` run
   (including `-DryRun`), before the mutex; literal output and exit 2.
5. Gate mutex + preflight + smoke on the slow phase; implement fast/slow execution
   for `All`/`Fast`/`Slow`, including the literal headers, filters, skips and
   results directories `fast`/`slow`.
6. Wire `-Changed`/`-Area` to the `HasFast`/`HasSlow` class sets with the union
   class filter on both category filters; update the selected-classes line.
7. Add full-run discovery (`--list-tests --no-build -p:CanvasSkipTestPreflight=true`)
   and TRX parsing; print the countable coverage proof and fail (exit 1) on mismatch.
8. Extend `-DryRun` to print the selected half plan, safety notes, guard result and
   the coverage line without taking the mutex or running tests.
9. Update the three `AGENTS.md` files.
10. Verify (no execution in this planning step): `-DryRun` for all combos
    (`All`, `Fast`, `Slow`, `-Changed -Half Fast`, `-Area Core -Half Slow`,
    `-Filter`+`-Half` error, `-Smoke`+`-Fast` error), then one full `-NoPrompt`
    run under the mutex confirming `Coverage proof: OK`, plus a `-Changed` run on a
    UI file to confirm both halves are reachable.

## 13. Verification commands (for the implementation stage)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -DryRun
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -DryRun -Half Fast
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -DryRun -Half Slow
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -DryRun -Changed -Base HEAD~1 -Half Fast
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -DryRun -Area Core -Half Slow
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoPrompt
```

Do not run any of these during this planning step.

```yaml
status: "PLAN_READY"
task_id: "test_split"
target_branch: "main"
plan_path: ".agents/specs/ARCHITECTURE_PLAN_test_split.md"
estimated_tasks: 10
requires_native_tests: true
```
