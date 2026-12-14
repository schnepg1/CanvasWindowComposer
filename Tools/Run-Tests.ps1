# Machine-wide serialized Canvas test runner split into a fast half and a slow half.
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Filter,
    [string]$Half = 'All',
    [switch]$NoBuild,
    [switch]$Smoke,
    [switch]$NoSmoke,
    [switch]$DryRun,
    [switch]$NoPrompt,
    [switch]$AllowRunningApp,
    [string]$ResultsDirectory,
    [string]$Base,
    [switch]$Changed,
    [string]$Area
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location -LiteralPath $root

# One source of truth: every category in this list is slow; fast is the complement.
$slowCategories = @('NativeRendering', 'NativeParking', 'NativePlacement', 'NativePreview', 'Desktop')
$slowFilter = (@($slowCategories | ForEach-Object { 'Category=' + $_ }) -join '|')
$fastFilter = (@($slowCategories | ForEach-Object { 'Category!=' + $_ }) -join '&')
$skipPreflight = '-p:CanvasSkipTestPreflight=true'

$areaMapPath = Join-Path $PSScriptRoot 'area-map.psd1'
$areaOverridesPath = Join-Path $PSScriptRoot 'area-overrides.psd1'

# Resolves the changed-path base and returns its short hash plus the changed files.
function Resolve-ChangedPaths {
    param([string]$BaseRef)
    if ($BaseRef) {
        $resolved = & git rev-parse --verify --quiet ($BaseRef + '^{commit}') 2>$null
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace(($resolved | Out-String))) {
            Write-Host ("Cannot resolve base '{0}'." -f $BaseRef) -ForegroundColor Red
            exit 2
        }
        $baseCommit = ($resolved | Select-Object -First 1).Trim()
        $baseLabel = "from -Base $BaseRef"
    } else {
        $baseCommit = $null
        $baseCommit = (& git merge-base HEAD main 2>$null)
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace(($baseCommit | Out-String))) {
            Write-Host "Cannot compute merge-base with 'main'; pass -Base <ref>." -ForegroundColor Red
            exit 2
        }
        $baseCommit = ($baseCommit | Select-Object -First 1).Trim()
        $baseLabel = 'merge-base with main'
    }
    $short = ((& git rev-parse --short $baseCommit) | Select-Object -First 1).Trim()
    $paths = @()
    $paths += @(& git diff --name-only --no-renames --diff-filter=ACDMRT $baseCommit --)
    $paths += @(& git ls-files --others --exclude-standard)
    $paths = @($paths | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object { $_.Replace('\', '/') })
    return [pscustomobject]@{ Base = $short; Label = $baseLabel; Paths = $paths }
}

# Maps one repo-relative path to area names. Overrides win over the ancestor-folder walk.
function Get-PathAreas {
    param([string]$Path, [hashtable]$Areas, $Overrides)
    foreach ($key in @($Overrides.Keys)) {
        $value = $Overrides[$key]
        if ($key.EndsWith('/')) {
            $matched = $Path.StartsWith($key, [System.StringComparison]::Ordinal)
        } else {
            $matched = $Path -eq $key
        }
        if ($matched) {
            if ($value -eq '*') {
                return [pscustomobject]@{ Areas = @($Areas.Keys); Shared = $true; All = $true }
            }
            return [pscustomobject]@{ Areas = @($value); Shared = $true; All = $false }
        }
    }
    $segments = $Path.Split('/')
    for ($i = $segments.Length - 1; $i -ge 0; $i--) {
        if ($Areas.ContainsKey($segments[$i])) {
            return [pscustomobject]@{ Areas = @($segments[$i]); Shared = $false; All = $false }
        }
    }
    return [pscustomobject]@{ Areas = @(); Shared = $false; All = $false }
}

$slowTraitPattern = 'Trait\s*\(\s*"Category"\s*,\s*"(?:Native[A-Za-z]*|Desktop)"\s*\)'
$windowSignals = @('.Show(', '.ShowDialog(', '.ShowAt(', 'Application.Run(',
    'OpenAgentTerminalOverlay(', 'ToggleAgentConsoleDrawer(', 'DockAgentTerminalOverlay(')

# Reads one test file and returns its test methods, plus how many Desktop tags it carries.
function Get-TestFileRows {
    param([string]$Path, [string]$Relative)
    $lines = @(Get-Content -LiteralPath $Path)
    $rows = New-Object System.Collections.Generic.List[object]
    $desktopTags = 0
    $namespace = ''
    $className = ''
    $classIsSlow = $false
    $classPendingSlow = $false
    $testPending = $false
    $testIsSlow = $false
    $testLine = 0
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match '^\s*namespace\s+([A-Za-z0-9_.]+)\s*;') { $namespace = $Matches[1]; continue }
        if ($line -match 'Trait\s*\(\s*"Category"\s*,\s*"Desktop"\s*\)') { $desktopTags++ }
        if ($line -match $slowTraitPattern) {
            if ($testPending) { $testIsSlow = $true } else { $classPendingSlow = $true }
            continue
        }
        if ($line -match '^\s*\[(?:Fact|Theory)\b') {
            $testPending = $true
            $testIsSlow = $false
            $testLine = $i + 1
            continue
        }
        # A test class is always declared at column 0; nested helper classes are indented.
        if ($line -match '^(?:public|internal)?\s*(?:static\s+)?(?:sealed\s+)?(?:partial\s+)?(?:abstract\s+)?class\s+([A-Za-z0-9_]+)') {
            $className = $Matches[1]
            $classIsSlow = $classPendingSlow
            $classPendingSlow = $false
            $testPending = $false
            continue
        }
        if ($testPending -and $line -match '^\s*(?:public|private|internal|protected)\s+(?:static\s+)?(?:async\s+)?[\w<>,\.\[\]\?]+\s+([A-Za-z0-9_]+)\s*\(') {
            $method = $Matches[1]
            $body = New-Object System.Collections.Generic.List[string]
            $j = $i
            while ($j -lt $lines.Count) {
                $bodyLine = $lines[$j]
                if ($j -gt $i -and ($bodyLine -match '^    \[' -or $bodyLine -match '^    (?:public|private|internal|protected|static)')) { break }
                $body.Add($bodyLine)
                $j++
            }
            $text = ($body -join "`n")
            $signals = @($windowSignals | Where-Object { $text.Contains($_) })
            $qualified = $className
            if ($namespace) { $qualified = $namespace + '.' + $className }
            $rows.Add([pscustomobject]@{
                File        = $Relative
                Qualified   = $qualified
                Method      = $method
                Line        = $testLine
                ClassIsSlow = $classIsSlow
                MethodIsSlow = $testIsSlow
                Signals     = @($signals)
            })
            $testPending = $false
            $i = $j - 1
            continue
        }
    }
    $rowArray = $rows.ToArray()
    return [pscustomobject]@{ Rows = $rowArray; DesktopTags = $desktopTags }
}

$script:testIndexCache = @{}

# Indexes every test method under the given roots. Cached per root set for one run.
function Get-TestIndex {
    param([string[]]$Roots)
    $key = ($Roots -join ';')
    if ($script:testIndexCache.ContainsKey($key)) { return $script:testIndexCache[$key] }
    $rows = New-Object System.Collections.Generic.List[object]
    $files = New-Object System.Collections.Generic.HashSet[string]
    $desktopTags = 0
    foreach ($testRoot in $Roots) {
        if (-not (Test-Path -LiteralPath $testRoot)) { continue }
        $sourceFiles = Get-ChildItem -LiteralPath $testRoot -Filter *.cs -Recurse -File
        foreach ($file in $sourceFiles) {
            if ($file.FullName -match '[\\/](bin|obj)[\\/]') { continue }
            $relative = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
            $fileIndex = Get-TestFileRows -Path $file.FullName -Relative $relative
            $desktopTags += $fileIndex.DesktopTags
            if ($fileIndex.Rows.Count -eq 0) { continue }
            [void]$files.Add($relative)
            foreach ($row in $fileIndex.Rows) { $rows.Add($row) }
        }
    }
    $index = [pscustomobject]@{
        Rows        = $rows.ToArray()
        FileCount   = $files.Count
        DesktopTags = $desktopTags
    }
    $script:testIndexCache[$key] = $index
    return $index
}

# Fails closed (exit 2) when a test that shows a window has no slow tag.
function Assert-FastSlowClassification {
    $index = Get-TestIndex -Roots @((Join-Path $root 'Tests'))
    $violations = @($index.Rows | Where-Object {
            $_.Signals.Count -gt 0 -and -not ($_.ClassIsSlow -or $_.MethodIsSlow)
        })
    if ($violations.Count -gt 0) {
        Write-Host 'Classification guard: FAILED - these tests show a window but are not tagged Category=Desktop:' -ForegroundColor Red
        foreach ($violation in $violations) {
            Write-Host ('  {0} :: {1}' -f $violation.File, $violation.Method) -ForegroundColor Red
        }
        Write-Host 'Tag them [Trait("Category","Desktop")] or make the test window-free.' -ForegroundColor Red
        exit 2
    }
    Write-Host ('Classification guard: OK ({0} test files; {1} slow tags).' -f $index.FileCount, $index.DesktopTags) -ForegroundColor DarkGray
}

# Derives test classes for the area folders and which half each class belongs to.
function Get-AreaSelection {
    param([string[]]$AreaNames, [hashtable]$Areas)
    $map = @{}
    foreach ($areaName in $AreaNames) {
        foreach ($folder in @($Areas[$areaName]['Tests'])) {
            if (-not (Test-Path -LiteralPath $folder)) { continue }
            $index = Get-TestIndex -Roots @((Join-Path $root $folder))
            foreach ($row in $index.Rows) {
                if (-not $map.ContainsKey($row.Qualified)) {
                    $map[$row.Qualified] = [pscustomobject]@{ Name = $row.Qualified; HasFast = $false; HasSlow = $false }
                }
                $entry = $map[$row.Qualified]
                if ($row.ClassIsSlow -or $row.MethodIsSlow) { $entry.HasSlow = $true } else { $entry.HasFast = $true }
            }
        }
    }
    return [pscustomobject]@{
        Classes = @($map.Keys | Sort-Object | ForEach-Object { $map[$_] })
        Fast    = @($map.Keys | Where-Object { $map[$_].HasFast } | Sort-Object)
        Slow    = @($map.Keys | Where-Object { $map[$_].HasSlow } | Sort-Object)
    }
}

# Builds "(category filter)&(FullyQualifiedName~A.|FullyQualifiedName~B.)".
function New-CombinedFilter {
    param([string]$BaseFilter, [string[]]$Classes)
    $clauses = @($Classes | ForEach-Object { 'FullyQualifiedName~' + $_ + '.' })
    return '(' + $BaseFilter + ')&(' + ($clauses -join '|') + ')'
}

function Invoke-DotNet([string[]]$Arguments) {
    Write-Host ('dotnet ' + ($Arguments -join ' ')) -ForegroundColor Cyan
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & dotnet @Arguments
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
    if ($code -ne 0) { throw "dotnet failed with exit code $code." }
}

# Runs dotnet and returns its output instead of streaming it.
function Invoke-DotNetCapture([string[]]$Arguments) {
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $output = @(& dotnet @Arguments 2>&1 | ForEach-Object { $_.ToString() })
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
    return [pscustomobject]@{ ExitCode = $code; Lines = $output }
}

# Runs dotnet test --list-tests with pinned en-US locale for the child process only.
function Invoke-DotNetDiscovery([string[]]$Arguments) {
    $previous = $ErrorActionPreference
    $oldLang = $env:DOTNET_CLI_UI_LANGUAGE
    $oldVsLang = $env:VSLANG
    try {
        $ErrorActionPreference = 'Continue'
        $env:DOTNET_CLI_UI_LANGUAGE = 'en-US'
        $env:VSLANG = '1033'
        $output = @(& dotnet @Arguments 2>&1 | ForEach-Object { $_.ToString() })
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
        if ($null -ne $oldLang) { $env:DOTNET_CLI_UI_LANGUAGE = $oldLang } else { Remove-Item Env:DOTNET_CLI_UI_LANGUAGE -ErrorAction SilentlyContinue }
        if ($null -ne $oldVsLang) { $env:VSLANG = $oldVsLang } else { Remove-Item Env:VSLANG -ErrorAction SilentlyContinue }
    }
    return [pscustomobject]@{ ExitCode = $code; Lines = $output }
}

# Parses "The following Tests are available:" blocks from --list-tests output.
# Fails loudly if the header is missing (locale mismatch) or the set is empty.
function Get-DiscoveredTests {
    param([string[]]$Lines)
    $names = New-Object System.Collections.Generic.HashSet[string]
    $inList = $false
    $headerFound = $false
    foreach ($line in $Lines) {
        if ($line -match 'The following Tests are available:') {
            $inList = $true
            $headerFound = $true
            continue
        }
        if (-not $inList) { continue }
        if ($line -match '^\s{4}\S') {
            $name = $line.Trim()
            if ($name -match '^CanvasDesktop\.[A-Za-z0-9_.]+') { [void]$names.Add($name) }
        }
    }
    if (-not $headerFound) {
        throw 'Test discovery output does not contain the expected header "The following Tests are available:". The test runner locale may not be pinned to en-US.'
    }
    if ($names.Count -eq 0) {
        throw 'Test discovery returned an empty test set; the coverage proof cannot run.'
    }
    return @($names)
}

# Reads every UnitTestResult/@testName from the TRX files of one results directory.
function Get-TrxTestNames {
    param([string]$Directory)
    $names = New-Object System.Collections.Generic.HashSet[string]
    if (-not (Test-Path -LiteralPath $Directory)) { return @() }
    foreach ($file in @(Get-ChildItem -LiteralPath $Directory -Filter *.trx -File -Recurse)) {
        try { [xml]$document = Get-Content -LiteralPath $file.FullName -Raw } catch { continue }
        foreach ($result in @($document.TestRun.Results.UnitTestResult)) {
            if ($result -and $result.testName) { [void]$names.Add([string]$result.testName) }
        }
    }
    return @($names)
}

# Countable proof that the fast and slow halves cover every discovered test exactly once.
function Test-CoverageProof {
    param([string[]]$Discovered, [string]$FastDirectory, [string]$SlowDirectory)
    $discoveredSet = New-Object System.Collections.Generic.HashSet[string]
    foreach ($name in $Discovered) { [void]$discoveredSet.Add($name) }
    $fast = @(Get-TrxTestNames -Directory $FastDirectory)
    $slow = @(Get-TrxTestNames -Directory $SlowDirectory)
    $fastSet = New-Object System.Collections.Generic.HashSet[string]
    $slowSet = New-Object System.Collections.Generic.HashSet[string]
    foreach ($name in $fast) { [void]$fastSet.Add($name) }
    foreach ($name in $slow) { [void]$slowSet.Add($name) }
    $overlap = @($fastSet | Where-Object { $slowSet.Contains($_) })
    $union = New-Object System.Collections.Generic.HashSet[string]
    foreach ($name in $fastSet) { [void]$union.Add($name) }
    foreach ($name in $slowSet) { [void]$union.Add($name) }
    $missing = @($discoveredSet | Where-Object { -not $union.Contains($_) })
    $unexpected = @($union | Where-Object { -not $discoveredSet.Contains($_) })

    if ($overlap.Count -eq 0 -and $missing.Count -eq 0 -and $union.Count -eq $discoveredSet.Count) {
        Write-Host ('Coverage: discovered {0}; fast {1}; slow {2}; total {3}; overlap 0; missing 0.' -f
            $discoveredSet.Count, $fastSet.Count, $slowSet.Count, $union.Count) -ForegroundColor Green
        Write-Host 'Coverage proof: OK (every discovered test ran exactly once).' -ForegroundColor Green
        return $true
    }

    Write-Host ('Coverage proof: FAILED (discovered {0}; fast {1}; slow {2}; overlap {3}; missing {4}).' -f
        $discoveredSet.Count, $fastSet.Count, $slowSet.Count, $overlap.Count, $missing.Count) -ForegroundColor Red
    foreach ($name in ($missing | Sort-Object)) { Write-Host ('  Missing: ' + $name) -ForegroundColor Red }
    foreach ($name in ($overlap | Sort-Object)) { Write-Host ('  Duplicate: ' + $name) -ForegroundColor Red }
    foreach ($name in ($unexpected | Sort-Object)) { Write-Host ('  Unexpected: ' + $name) -ForegroundColor Red }
    return $false
}

$validHalves = @('All', 'Fast', 'Slow')
$canonicalHalf = @($validHalves | Where-Object { $_ -eq $Half })
if ($canonicalHalf.Count -eq 0) {
    Write-Host ("Unknown half '{0}'. Known halves: All, Fast, Slow." -f $Half) -ForegroundColor Red
    exit 2
}
$Half = $canonicalHalf[0]

if ([string]::IsNullOrWhiteSpace($ResultsDirectory)) {
    $ResultsDirectory = Join-Path $root ('TestResults\run-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
} else {
    $ResultsDirectory = [IO.Path]::GetFullPath($ResultsDirectory)
}

$selectionMode = [bool]($Changed -or $Area)
# Only an unfiltered -Half All run discovers tests and proves coverage.
$fullRun = -not $Filter -and -not $selectionMode -and $Half -eq 'All'
$smokeRequested = [bool]($Smoke -and -not $NoSmoke)

if ($Filter -and $Half -ne 'All') {
    Write-Host '-Filter cannot be combined with -Half Fast or -Half Slow.' -ForegroundColor Red
    exit 2
}
if ($smokeRequested -and $Half -eq 'Fast') {
    Write-Host '-Smoke requires the slow half; remove -Half Fast or add -Half Slow.' -ForegroundColor Red
    exit 2
}
if ($Filter -and ($Changed -or $Area)) {
    Write-Host '-Filter cannot be combined with -Changed or -Area.' -ForegroundColor Red
    exit 2
}
if ($Changed -and $Area) {
    Write-Host '-Changed and -Area are mutually exclusive.' -ForegroundColor Red
    exit 2
}
if ($Base -and -not $Changed) {
    Write-Host '-Base requires -Changed.' -ForegroundColor Red
    exit 2
}

$areaTable = $null
if ($selectionMode) {
    $areaTable = (Import-PowerShellDataFile -LiteralPath $areaMapPath).Areas
}
if ($Area -and -not $areaTable.ContainsKey($Area)) {
    $known = (@($areaTable.Keys) | Sort-Object) -join ', '
    Write-Host (("Unknown area '{0}'. Known areas: {1}." -f $Area, $known)) -ForegroundColor Red
    exit 2
}

$fastClasses = @()
$slowClasses = @()
$fastCombined = $null
$slowCombined = $null

if ($Changed) {
    $overrides = Import-PowerShellDataFile -LiteralPath $areaOverridesPath
    $resolved = Resolve-ChangedPaths -BaseRef $Base
    Write-Host "`n=== Changed-path selection ===" -ForegroundColor Green
    Write-Host ('Base: {0} ({1})' -f $resolved.Base, $resolved.Label)
    if ($resolved.Paths.Count -eq 0) {
        Write-Host ('No changed files relative to {0}; nothing to run.' -f $resolved.Base)
        exit 0
    }
    $selectedAreas = New-Object System.Collections.Generic.List[string]
    foreach ($path in $resolved.Paths) {
        $mapped = Get-PathAreas -Path $path -Areas $areaTable -Overrides $overrides
        if ($mapped.Shared -and $mapped.All) {
            Write-Host ('Changed: {0} -> all areas (shared override)' -f $path)
        } elseif ($mapped.Shared) {
            Write-Host ('Changed: {0} -> {1} (shared override)' -f $path, ($mapped.Areas -join ', '))
        } elseif ($mapped.Areas.Count -eq 0) {
            Write-Host ('Changed: {0} -> no area' -f $path)
        } else {
            Write-Host ('Changed: {0} -> {1}' -f $path, ($mapped.Areas -join ', '))
        }
        foreach ($selected in $mapped.Areas) {
            if (-not $selectedAreas.Contains($selected)) { $selectedAreas.Add($selected) }
        }
    }
    if ($selectedAreas.Count -eq 0) {
        Write-Host ('No selected areas: {0} changed file(s) are outside every known area; nothing to run.' -f $resolved.Paths.Count)
        exit 0
    }
    Write-Host ('Selected areas: {0}' -f ($selectedAreas -join ', '))
    $selection = Get-AreaSelection -AreaNames $selectedAreas.ToArray() -Areas $areaTable
} elseif ($Area) {
    Write-Host "`n=== Area selection ===" -ForegroundColor Green
    Write-Host ('Selected area: {0}' -f $Area)
    $selection = Get-AreaSelection -AreaNames @($Area) -Areas $areaTable
}

if ($selectionMode) {
    $fastClasses = @($selection.Fast)
    $slowClasses = @($selection.Slow)
    Write-Host ('Selected classes: {0} ({1} fast, {2} slow)' -f $selection.Classes.Count, $fastClasses.Count, $slowClasses.Count)
    if ($fastClasses.Count -gt 0) {
        $fastCombined = New-CombinedFilter -BaseFilter $fastFilter -Classes $fastClasses
    }
    if ($slowClasses.Count -gt 0) {
        $slowCombined = New-CombinedFilter -BaseFilter $slowFilter -Classes $slowClasses
    }
    foreach ($combined in @($fastCombined, $slowCombined)) {
        if ($combined -and $combined.Length -gt 24000) {
            Write-Host 'Selected filter exceeds 24,000 characters; narrow the change set or pass -Area.' -ForegroundColor Red
            exit 2
        }
    }
}

$fastAllowed = ($Half -ne 'Slow')
$slowAllowed = ($Half -ne 'Fast')
$fastSkipped = $fastAllowed -and $selectionMode -and ($fastClasses.Count -eq 0)
$slowSkipped = $slowAllowed -and $selectionMode -and ($slowClasses.Count -eq 0)
$runFast = $fastAllowed -and -not $fastSkipped
$runSlow = $slowAllowed -and -not $slowSkipped

$fastEffective = $fastFilter
if ($selectionMode) { $fastEffective = $fastCombined }
$slowEffective = $slowFilter
if ($selectionMode) { $slowEffective = $slowCombined }

$fastReason = 'full suite (fast half)'
if ($selectionMode) { $fastReason = ('{0} selected fast test classes' -f $fastClasses.Count) }
$slowReason = 'full suite (slow half)'
if ($selectionMode) { $slowReason = ('{0} selected slow test classes' -f $slowClasses.Count) }

if (-not $Filter) {
    Assert-FastSlowClassification
}

if ($DryRun) {
    if ($NoBuild) {
        Write-Host 'Skipping build: -NoBuild.'
    } else {
        Write-Host ('dotnet ' + (@('build', 'CanvasDesktop.slnx', '-c', $Configuration, '--nologo') -join ' '))
    }
    if ($Filter) {
        $filteredResults = Join-Path $ResultsDirectory 'filtered'
        Write-Host ('Filter: {0}' -f $Filter)
        Write-Host 'Reason: explicit -Filter'
        Write-Host ('dotnet ' + (@('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
            '--filter', $Filter, '--results-directory', $filteredResults, '--logger', 'trx', $skipPreflight) -join ' '))
    } else {
        if ($runFast) {
            $fastResults = Join-Path $ResultsDirectory 'fast'
            Write-Host "`n=== Fast tests (no window, no app instance) ===" -ForegroundColor Green
            Write-Host ('Filter: {0}' -f $fastEffective)
            Write-Host ('Reason: {0}' -f $fastReason)
            Write-Host 'Mutex: not taken for this phase; Canvas may stay open.'
            Write-Host ('dotnet ' + (@('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
                '--filter', $fastEffective, '--results-directory', $fastResults, '--logger', 'trx', $skipPreflight) -join ' '))
            if ($Half -eq 'Fast') {
                Write-Host 'Mutex: not taken; preflight: skipped; safe to run while Canvas is open.'
            }
        } elseif ($fastSkipped) {
            Write-Host 'Skipping fast phase: no fast tests selected.'
        }

        if ($runSlow) {
            $slowResults = Join-Path $ResultsDirectory 'slow'
            Write-Host "`n=== Slow tests (on screen; app closed, serialized) ===" -ForegroundColor Green
            Write-Host ('Filter: {0}' -f $slowEffective)
            Write-Host ('Reason: {0}' -f $slowReason)
            Write-Host 'Mutex: machine-wide; preflight: Canvas must be closed.'
            Write-Host ('dotnet ' + (@('test', 'Tests\CanvasDesktop.Tests.csproj', '-c', $Configuration, '--no-build', '--nologo',
                '--filter', $slowEffective, '--results-directory', $slowResults, '--logger', 'trx', $skipPreflight) -join ' '))
        } elseif ($slowSkipped) {
            Write-Host 'Skipping slow phase: no slow tests selected (no selected test class has a Native* or Desktop trait).'
        }

        if ($fullRun) {
            Write-Host 'Coverage: would discover, run fast+slow, and require fast+slow == discovered.'
        }
    }

    if ($smokeRequested) {
        Write-Host "`n=== Smoke test (AutoHotkey) ===" -ForegroundColor Green
        Write-Host 'Smoke: would run Tests\smoke_test.ahk.'
    }

    Write-Host 'Dry run: no tests were started.'
    exit 0
}

$mutex = $null
$acquired = $false
$failures = @()
$started = Get-Date
try {
    $needMutex = $runSlow -or $smokeRequested
    if ($needMutex) {
        try {
            $mutex = New-Object System.Threading.Mutex($false, 'Global\CanvasWindowComposer.Tests')
        } catch {
            $mutex = New-Object System.Threading.Mutex($false, 'Local\CanvasWindowComposer.Tests')
        }
        Write-Host 'Waiting for other Canvas test runs on this machine...' -ForegroundColor DarkGray
        try {
            $acquired = $mutex.WaitOne([TimeSpan]::FromMinutes(60))
        } catch [System.Threading.AbandonedMutexException] {
            $acquired = $true
        }
        if (-not $acquired) { throw 'Timed out waiting for another Canvas test run on this machine.' }

        if (-not $AllowRunningApp) {
            $preflight = Join-Path $PSScriptRoot 'Test-Preflight.ps1'
            $preflightArgs = @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $preflight)
            if ($NoPrompt) { $preflightArgs += @('-Mode', 'Fail') }
            & powershell.exe @preflightArgs
            if ($LASTEXITCODE -ne 0) { throw 'CanvasDesktop is running. Close it and run the tests again.' }
        }
    }

    if (-not $NoBuild) {
        Invoke-DotNet @('build', 'CanvasDesktop.slnx', '-c', $Configuration, '--nologo')
    }

    $discovered = @()
    if ($fullRun) {
        Write-Host "`n=== Test discovery (coverage proof) ===" -ForegroundColor Green
        $discovery = Invoke-DotNetDiscovery @('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
            '--list-tests', $skipPreflight)
        if ($discovery.ExitCode -ne 0) {
            throw 'Test discovery failed with exit code {0}; the coverage proof cannot run.' -f $discovery.ExitCode
        }
        $discovered = @(Get-DiscoveredTests -Lines $discovery.Lines)
        Write-Host ('Discovered: {0} tests' -f $discovered.Count)
    }

    if ($Filter) {
        $filteredResults = Join-Path $ResultsDirectory 'filtered'
        try {
            Invoke-DotNet @('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
                '--filter', $Filter, '--results-directory', $filteredResults, '--logger', 'trx', $skipPreflight)
        } catch { $failures += 'filtered tests' }
    } else {
        if ($runFast) {
            $fastResults = Join-Path $ResultsDirectory 'fast'
            Write-Host "`n=== Fast tests (no window, no app instance) ===" -ForegroundColor Green
            Write-Host ('Filter: {0}' -f $fastEffective)
            Write-Host ('Reason: {0}' -f $fastReason)
            Write-Host 'Mutex: not taken for this phase; Canvas may stay open.'
            if ($Half -eq 'Fast') {
                Write-Host 'Mutex: not taken; preflight: skipped; safe to run while Canvas is open.'
            }
            try {
                Invoke-DotNet @('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
                    '--filter', $fastEffective, '--results-directory', $fastResults, '--logger', 'trx', $skipPreflight)
            } catch { $failures += 'fast tests' }
        } elseif ($fastSkipped) {
            Write-Host 'Skipping fast phase: no fast tests selected.'
        }

        if ($runSlow) {
            $slowResults = Join-Path $ResultsDirectory 'slow'
            Write-Host "`n=== Slow tests (on screen; app closed, serialized) ===" -ForegroundColor Green
            Write-Host ('Filter: {0}' -f $slowEffective)
            Write-Host ('Reason: {0}' -f $slowReason)
            try {
                Invoke-DotNet @('test', 'Tests\CanvasDesktop.Tests.csproj', '-c', $Configuration, '--no-build', '--nologo',
                    '--filter', $slowEffective, '--results-directory', $slowResults, '--logger', 'trx', $skipPreflight)
            } catch { $failures += 'slow tests' }
        } elseif ($slowSkipped) {
            Write-Host 'Skipping slow phase: no slow tests selected (no selected test class has a Native* or Desktop trait).'
        }
    }

    if ($fullRun) {
        $fastResults = Join-Path $ResultsDirectory 'fast'
        $slowResults = Join-Path $ResultsDirectory 'slow'
        if (-not (Test-CoverageProof -Discovered $discovered -FastDirectory $fastResults -SlowDirectory $slowResults)) {
            $failures += 'coverage proof'
        }
    }

    $autoHotkey = 'C:\Program Files\AutoHotkey\v2\AutoHotkey64.exe'
    if ($smokeRequested) {
        if (-not (Test-Path -LiteralPath $autoHotkey)) {
            Write-Warning 'AutoHotkey v2 was not found; skipping the smoke test.'
        } else {
            Write-Host "`n=== Smoke test (AutoHotkey) ===" -ForegroundColor Green
            $smokeLog = Join-Path $root 'Tests\smoke_test.log'
            if (Test-Path -LiteralPath $smokeLog) { Remove-Item -LiteralPath $smokeLog -Force }
            & $autoHotkey (Join-Path $root 'Tests\smoke_test.ahk')
            $smokeExit = $LASTEXITCODE
            if (Test-Path -LiteralPath $smokeLog) { Get-Content -LiteralPath $smokeLog }
            if ($smokeExit -ne 0) { $failures += 'smoke test' }
        }
    }
} catch {
    $failures += $_.Exception.Message
} finally {
    if ($acquired) { $mutex.ReleaseMutex() }
    if ($mutex) { $mutex.Dispose() }
}

$elapsed = (Get-Date) - $started
Write-Host "`nResults: $ResultsDirectory" -ForegroundColor Cyan
Write-Host ('Elapsed: {0:hh\:mm\:ss}' -f $elapsed) -ForegroundColor Cyan
if ($failures.Count -gt 0) {
    Write-Host ('FAILED: ' + ($failures -join '; ')) -ForegroundColor Red
    exit 1
}
Write-Host 'All requested tests passed.' -ForegroundColor Green
exit 0
