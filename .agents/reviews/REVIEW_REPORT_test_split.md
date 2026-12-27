# Code Review Report

- **Task ID**: `test_split`
- **Branch**: `main`
- **Commit under review**: `5fbc77c` (`feat(tools): split the test suite into fast and slow halves`)
- **Baseline**: `186ba83`
- **Iteration**: 1
- **Verdict**: `APPROVED`

## Summary

The change splits the runner into a fast and a slow half. It adds a
`Category=Desktop` trait (26 tags across 16 test files, 19 from the plan plus 7 the
guard found), derives both VSTest filters from one `$slowCategories` list, adds the
`-Half All|Fast|Slow` switch with the documented config-error paths, generalises
`Get-AreaSelection` to per-class `HasFast`/`HasSlow`, adds a fail-closed
classification guard, and adds a countable discovery+TRX coverage proof for the
full run. Three `AGENTS.md` files are updated. No production code and no test body
changed; the diff is restricted to `Tools/Run-Tests.ps1`, `Tools/AGENTS.md`,
`Tests/AGENTS.md`, root `AGENTS.md`, and `[Trait]` lines in `Tests/**/*.cs`.

The core mechanics are correct: the `!=` fast filter and the `=` slow union are an
exact partition, the `-Changed`/`-Area` union fixes the mixed-Native drop, and a
coverage mismatch fails the run (exit 1). I found no Blocker and no Major. The
residual findings are Minor/Nit and fall inside the owner-accepted risks (the
helper-based `Render` window, and the coverage proof needing an unapproved full
run). A real full run is still required to confirm the coverage proof against live
`--list-tests` output; that is an accepted risk, not a defect in the diff.

I executed nothing: no `Tools/Run-Tests.ps1`, no `dotnet`, no app, no testhost, no
test run, no worktree. I only read files and ran read-only `git`/`rg`.

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Minor | `AGENTS.md` | 136-141 | "The fast half needs only `dotnet`: no window…" and "Each run writes … with `fast` and `slow` result folders" are not exactly true. `Tests/Application/SettingsWindowTests` and `Tests/Workspace/WorkspaceApplicationSettingsTests` are fast/untagged but call `WorkspaceViewTests.Render`, which does `window.Show()` (offscreen). `-Filter` writes a `filtered` folder, not `fast`/`slow`. (The `Render` show is the accepted risk.) | Say "no *visible* window" (as `Tests/AGENTS.md` already does) and scope the `fast`/`slow` folders to full/selection runs. |
| Minor | `Tools/Run-Tests.ps1` | 86-88 | The guard word list omits native/indirect show signals: `ShowWindow(`, `SetWindowPos`/`SWP_SHOWWINDOW`, `CreateWindowEx`, and helper paths like `WorkspaceViewTests.Render`. Every current `ShowWindow`/`CreateWindowEx`/`SetWindowPos` use is in a `Native*`-tagged test, so nothing is misclassified today, but a future untagged test using these would slip into fast. | Optionally add `ShowWindow(`, `ShowWindowAsync(`, `CreateWindowEx(`, and `SWP_SHOWWINDOW`/`SetWindowPos` to `$windowSignals`, or tag the two `Render` callers `Desktop`. Do not weaken the guard. |
| Minor | `Tools/Run-Tests.ps1` | 544-557, 597-603 | The coverage proof is only dry-run verified. It assumes `--list-tests` prints names indented 4 spaces, starts them with `CanvasDesktop.`, and pre-enumerates `[Theory]` rows to match TRX `testName` (`Foo(arg: False)`). Pre-enumeration defaults to true in the VSTest adapter, so this should hold, but it is not proven live. | Accepted risk: confirm `Coverage proof: OK` with one full run once approved. No code change required to merge. |
| Minor | `Tools/Run-Tests.ps1` | 585-590 | The slow phase is hardcoded to `Tests\CanvasDesktop.Tests.csproj`, while discovery and the fast phase cover the whole solution (which also has `Tests/Ai/Module` and `Tests/Dictation` test projects). A future slow-tagged test in a subproject would be discovered, excluded from fast, and not run in slow. No such test exists today, and a full run would catch it via the coverage proof; a `-Area`/`-Changed` run would not. | Note the limitation, or generalise the slow invocation if a module test ever needs a slow tag. |
| Minor | `Tools/Run-Tests.ps1` | 571 (and 475) | The fast phase always prints "Mutex: not taken for this phase; Canvas may stay open." In a full run (or a selection that includes slow classes) the mutex is already held and the preflight already required Canvas closed, so the line is misleading. It is correct only for a true fast-only run. | Emit that line only when `-Half Fast`/no needMutex, or reword it to "fast phase itself takes no window". |
| Nit | `Tools/Run-Tests.ps1` | 3-17 | `[string]$Half` is inserted after `-Filter`, shifting the positional index of every later parameter. No caller in the tree passes positionals (`run_tests.bat` forwards `%*` of named switches), so nothing breaks. | Optional: append `$Half` after `$Area` for stable positional binding. |
| Nit | `Tools/Run-Tests.ps1` | 421 | `Selected classes: 214 (187 fast, 56 slow)` can sum above 214 because mixed fast/slow classes are counted in both sets. Not wrong, but easy to misread. | Optional: label them "fast-set/slow-set classes". |
| Nit | `Tools/Run-Tests.ps1` | 203 | The guard's OK line says "{1} slow tags" but `{1}` is the Desktop-trait count only (Native tags are not counted). | Optional: say "Desktop tags" or count all slow tags. |

No Blockers, no Majors.

## Answers to the Review Questions

1. **Does a full run still run every test?** Yes, by construction. `$fastFilter`
   (`Category!=…` for each slow category) and `$slowFilter` (`Category=…|…`) are an
   exact partition derived from the single `$slowCategories` array; an untagged
   test matches every `!=` clause, and a slow-tagged test matches the slow union and
   fails at least one `!=` clause. `$fullRun` is true only for no-`-Filter`,
   no-`-Changed`/`-Area`, `-Half All`. It runs `--list-tests` on the solution,
   parses `UnitTestResult/@testName` from both `fast/` and `slow/` TRX folders, and
   `Test-CoverageProof` fails on overlap, missing, or an unexpected result; a
   failure appends `coverage proof` to `$failures` and exits 1. Discovery failure or
   an empty discovery throws and exits 1 (never a fake OK). The discovery/TRX
   name-matching assumptions are only dry-run verified (accepted risk above).

2. **Do `-Filter`, `-Changed`, `-Area`, `-DryRun`, and the no-argument run still
   work?** Yes. `-Filter` stays a raw single phase on the whole solution with the
   mutex/preflight unchanged; it is refused only with `-Half Fast|Slow`. The
   no-argument (and `-Half All`) run prints fast then slow. `-DryRun` prints the
   selected phase(s), filter, reason, command and mutex note, plus the coverage line
   for a full run, and exits 0 without a mutex or `dotnet`. `Get-AreaSelection` now
   returns `HasFast`/`HasSlow` per class; both filters are built from the union of
   selected classes, so `-Changed`/`-Area` reach both halves, and untagged methods in
   a mixed Native file (e.g. `CanvasAnnotationRenderingTests`) run fast while the
   tagged ones run slow. Confirmed by reading the code and the `-Area CanvasView`
   dry-run evidence (32 fast / 19 slow classes).

3. **Is any test behaviour changed, or any production code?** No. `git diff
   --stat 186ba83 5fbc77c` touches only the three `AGENTS.md` files, `Tools/Run-Tests.ps1`,
   and 16 `Tests/**/*.cs` files, each adding only `[Trait("Category","Desktop")]`
   (class- or method-level). No `Source/` or `Modules/` file changed, and no test
   body/assertion changed; `[Fact]`/`[Theory]` are untouched.

4. **Can the fast half show a window or start an app?** It cannot start the app
   (the only `Process.Start(CanvasDesktop.exe)` is in the Native-tagged
   `WindowInteractionNativeTests`). It can create an offscreen top-level WPF window:
   `Tests/Application/SettingsWindowTests` (`:146,:148,:510,:512`) and
   `Tests/Workspace/WorkspaceApplicationSettingsTests` (`:88`) are untagged but call
   `WorkspaceViewTests.Render`, which sets the window beyond `VirtualScreen` and
   calls `Show()`. This is exactly the accepted `Render` risk. All direct
   `.Show(`/`.ShowDialog(`/`.ShowAt(`/`Application.Run(`/agent-overlay uses are in
   slow-tagged methods or classes; the only word-list gaps (`ShowWindow`,
   `CreateWindowEx`, `SetWindowPos`, `WindowInteropHelper.Handle`) are currently used
   only by `Native*`-tagged tests.

5. **Is it correct on Windows PowerShell 5.1?** The constructs used are 5.1-safe
   (`List[object]`, `HashSet[string]`, `[pscustomobject]`, `-match`/`$Matches`,
   `Get-ChildItem -File`, `Import-PowerShellDataFile`, `exit` inside a function). The
   filters are passed as individual array elements to `& dotnet @Arguments`, so the
   `&`/`|` are not shell-parsed. Exit codes are 0 (ok/empty), 1 (build/test/coverage
   failure), 2 (bad `-Half`, `-Filter`+`-Half`, `-Smoke`+`-Half Fast`, unknown area,
   unresolvable base, guard failure, >24,000-char combined filter). The 24,000-char
   guard runs for both the fast and slow combined filters. The discovery parse keys
   on a 4-space indent and a `CanvasDesktop.` prefix (fragile to CLI output changes),
   and `-Half` shifts positional parameters — both noted as Minor/Nit.

6. **Are the three `AGENTS.md` edits accurate?** Substantially yes. `Tools/AGENTS.md`
   and `Tests/AGENTS.md` match the code (switch, slow categories, guard rule, mutex
   behaviour). Two small imprecisions are noted: root `AGENTS.md` says "no window"
   (offscreen `Render` shows a window) and that every run writes `fast`/`slow`
   folders (`-Filter` writes `filtered`), and `Tools/AGENTS.md` says "the full run
   keeps the mutex" (a `-Half All -Changed` run selecting only fast classes takes no
   mutex).

## Test Verification Assessment

- Reviewer executed: nothing (hard limits) — no `Run-Tests.ps1`, no `dotnet`, no
  `CanvasDesktop`/`testhost`, no test run, no worktree.
- Dry-run evidence (`cwc-split-dryrun-evidence.txt`, 9 scenarios: full, `Fast`,
  `Slow`, `-Area`, `-Changed -Half Fast`, unknown half, `-Filter`+`-Half`,
  `-Smoke`+`-Fast`, `-Filter`): consistent with the code read here.
- Classification guard: consistent with the tree (all direct window signals are
  tagged; 26 Desktop tags).
- Coverage proof: logic reviewed and correct; live `--list-tests`/TRX matching is
  NOT proven (full run not approved) — accepted risk.
- Unit/native test execution: not run by this review (prohibited). Full-run coverage
  adequacy must be confirmed by one approved `-Half All` run.

## Recommendation & Next Step

- `APPROVED`: no Blocker or Major. Minor/Nit items are optional follow-ups; the
  guard must stay strict and must not be weakened.
- Proceed to the Merger stage. Before relying on the coverage proof, schedule one
  full `-Half All` run (with the owner's approval) to confirm
  `Coverage proof: OK (every discovered test ran exactly once).`

VERDICT: APPROVED
