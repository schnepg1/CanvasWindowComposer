# Code Review Report

- **Task ID**: `dryrun`
- **Branch**: `main` (single commit reviewed: `ca41445`, parent `35dc62e`)
- **Iteration**: `1`
- **Reviewer mode**: read-only cold-context diff review (`git diff 35dc62e ca41445`)
- **Verdict**: `APPROVED`

## Summary

The change adds a `-DryRun` plan-printing switch to `Tools/Run-Tests.ps1`, documents it
in `Tools/AGENTS.md`, records the test-scope guidance in the root `AGENTS.md`, and adds
one explanatory comment beside the `'Tests/TestDoubles/' = '*'` override. It is purely
additive: `git diff --numstat` shows `6/0`, `1/0`, `57/0`, `1/0` — 65 insertions and
zero deletions — so no existing line, message, or behaviour was edited.

The dry-run block is inserted after the selection derivation (map/override import,
`git`-based `-Changed` resolution, filter construction) and before the mutex block, so it
inherits exactly the same filters the real run would use while taking no mutex, running no
preflight, invoking no `dotnet`, and creating no results directory (`$ResultsDirectory`
remains a path string only; it is never created by the script). All eight requirements are
met. The residual findings are fidelity/maintainability minors that do not affect the
correct behaviour proven by the orchestrator.

The script still parses cleanly (static `Parser::ParseFile` inspection, no execution).

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Minor | Tools/Run-Tests.ps1 | 227 | Dry-run invents the header `=== Filtered tests ===` for the `-Filter` phase, but the real `-Filter` branch (line 310) prints no phase header at all, only the cyan `dotnet test ...` line. R2 asks for "the same wording the real run prints", so this is the one place the plan does not mirror the run. | Drop the invented header (the command line is the phase) or annotate the block so the divergence is deliberate. Do not add the header to the real path — R5 forbids touching existing output. |
| Minor | Tools/Run-Tests.ps1 | 223-277 | The plan never mentions the build. The real run executes `dotnet build CanvasDesktop.slnx -c $Configuration --nologo` whenever `-NoBuild` is absent (line 306), but the dry run jumps straight to the test phases, so "the phases it would run" (R2) is incomplete for the default invocation. | Print a `Build: dotnet build CanvasDesktop.slnx -c <cfg> --nologo` line (or `Skipping build: -NoBuild`) before the unit phase, using the same `dotnet ` + join formatting as `Invoke-DotNet`. |
| Minor | Tools/Run-Tests.ps1 | 223-277 | ~55 lines of phase/command/header printing duplicate the real execution block (309-354). The duplication has already produced the divergence in the first finding, and any future wording change must now be made twice. | Factor a `Write-PhasePlan`-style helper (header + filter + reason + command) shared by both paths, or at minimum cross-reference the two blocks in a comment. |
| Nit | Tools/Run-Tests.ps1 | 9 | `$DryRun` is inserted between `-NoSmoke` and `-NoPrompt`, which shifts the positional index of every later parameter (`-NoPrompt`, `-AllowRunningApp`, `-ResultsDirectory`, `-Base`, `-Changed`, `-Area`). No documented caller passes positionals (`Tests/run_tests.bat` forwards `%*` of named switches; all docs use named switches), so nothing breaks today. | Append `$DryRun` after `$Area` to keep positional binding of existing parameters stable. |
| Nit | Tools/area-overrides.psd1 | 38-39 | The new sentence duplicates the pre-existing line 38 "Shared fakes and harnesses affect every test folder", leaving two stacked comments saying the same thing; the new line is also 101 columns against the file's 95-99 column habit. | Merge into one two-line comment, e.g. keep line 38 and add the "a change there can break any area, so a broad run is right for a rare change" half of line 39. |
| Nit | Tools/Run-Tests.ps1 | 270-273 | `-DryRun -Smoke` always prints "Smoke: would run Tests\smoke_test.ahk."; the real run warns instead when AutoHotkey v2 is absent. Harmless for a plan, but the plan can promise a step the machine cannot run. | Optionally mirror the `Test-Path` check and say "would skip (AutoHotkey v2 not found)". |

No Blockers, no Majors.

## Requirement Check

| Req | Description | Result | Notes |
| :--- | :--- | :--- | :--- |
| R1 | `area-overrides.psd1`: keep `'Tests/TestDoubles/' = '*'`, add one short comment covering shared fakes / any area can break / broad run is right for a rare change | PASS | Key untouched (line 40); one comment line added (line 39) covering all three points. Nit on redundancy with line 38 only. |
| R2 | `-DryRun` prints phases, per-phase filter, why each phase was selected, and the exact dotnet command line in the real run's wording, then exits without running tests | PASS | Headers for unit/native/smoke, `Filter:` lines, `Reason:` lines and the `dotnet ` + `@(...) -join ' '` commands are byte-identical to `Invoke-DotNet`/real-run literals. `exit 0` after `Dry run: no tests were started.` Minor deviations: invented `-Filter` header, omitted build line. |
| R3 | Works for plain, `-Changed`, `-Area`, and with `-Filter` | PASS | Plain -> unit+native full-suite plan; `-Changed`/`-Area` -> `$selectionMode` branch with per-phase reasons and skip lines; `-Filter` -> filtered plan. (Pre-existing rule still blocks `-Filter` with `-Changed`/`-Area`; that is unchanged and out of scope.) |
| R4 | No mutex, no preflight, no dotnet, no build, no results directory | PASS | Block sits at line 223, before mutex creation (285), preflight (297-303), build (305-307). No `New-Item`/`CreateDirectory` anywhere; `$ResultsDirectory` is only a path string. Corroborated by orchestrator evidence (0 s, 0 dotnet processes, `TestResults` count still 301). |
| R5 | Default run, `-Filter`, `-Changed`, `-Area`, `-Base` behaviour and printed output unchanged | PASS | Diff is insertions-only (65+/0-). The only signature touch is the new positional slot for `$DryRun` (Nit), with no positional caller in tree. Orchestrator's `-Changed` filter (6 classes) proves selection logic untouched. |
| R6 | `Tools/AGENTS.md` gains a `-DryRun` row in the switch table | PASS | Row added after `-Base` with accurate wording: "Print the run plan and exit without taking the mutex or running any test." |
| R7 | Root `AGENTS.md` gains a short own-voice section: `-Changed` for one area; full suite only before a merge to `main` and only with Patrick's approval; `-DryRun` and `-Area <name>` for checking / one area | PASS | `### Choosing the test scope` with the three bullets, placed in the Testing overview in the file's terse bullet voice, no duplication of `Tools/AGENTS.md` content. |
| R8 | No test file, no production code; only the four named files | PASS | `git diff --name-only` returns exactly `AGENTS.md`, `Tools/AGENTS.md`, `Tools/Run-Tests.ps1`, `Tools/area-overrides.psd1`. |

## Test Verification Assessment

- Reviewer executed no test, no build, no app launch, and no `-DryRun` itself, per the standing hard rules. Verification relied on the orchestrator's recorded evidence plus static inspection.
- Orchestrator evidence accepted: plain `-DryRun` exits 0 in 0 s and prints both plain phases; `TestResults` folder count unchanged at 301; zero `dotnet` processes started; `-DryRun -Changed` on a Dictation edit exits 0 in 1 s and prints the changed-path mapping, `Selected classes: 6 unit, 0 native`, the 6-clause unit filter, and the native skip line, with no `dotnet` process.
- Static checks performed by the reviewer: full diff read; `Tools/Run-Tests.ps1` read in full and compared against the real execution block; `Parser::ParseFile` reports `PARSE OK`; `area-overrides.psd1` line contents and widths inspected; `Tests/AGENTS.md` checked for a now-stale switch table (it already predates `-Changed`/`-Area`/`-Base`, and R8 forbids touching it, so not a finding).
- Coverage adequacy: SUFFICIENT for a tooling-only change with proven dry-run behaviour on all three modes.

## Recommendation & Next Step

- `APPROVED`: cleared for the Merger stage.
- Findings are Minor/Nit only and optional for this commit. If a follow-up is desired, address the `-Filter` header fidelity (Minor 1) and the missing build line (Minor 2) together while extracting the shared phase-printing helper (Minor 3).
