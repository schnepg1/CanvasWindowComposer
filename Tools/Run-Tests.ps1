# Machine-wide serialized Canvas test runner.
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Filter,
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

$nativeFilter = 'Category=NativeRendering|Category=NativeParking|Category=NativePlacement|Category=NativePreview'
$unitFilter = 'Category!=NativeRendering&Category!=NativeParking&Category!=NativePlacement&Category!=NativePreview'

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

# Reads the mapped test folders from source and derives qualified test class names.
function Get-AreaSelection {
    param([string[]]$AreaNames, [hashtable]$Areas)
    $unit = New-Object System.Collections.Generic.HashSet[string]
    $native = New-Object System.Collections.Generic.HashSet[string]
    foreach ($areaName in $AreaNames) {
        foreach ($folder in @($Areas[$areaName]['Tests'])) {
            if (-not (Test-Path -LiteralPath $folder)) { continue }
            $files = Get-ChildItem -LiteralPath $folder -Filter *.cs -Recurse -File
            foreach ($file in $files) {
                if ($file.FullName -match '[\\/](bin|obj)[\\/]') { continue }
                $lines = Get-Content -LiteralPath $file.FullName
                if (-not ($lines | Select-String -Pattern '^\s*\[(Fact|Theory)\b')) { continue }
                $nsMatch = $lines | Select-String -Pattern '^namespace\s+([A-Za-z0-9_.]+)\s*;' | Select-Object -First 1
                if (-not $nsMatch) { continue }
                $ns = $nsMatch.Matches[0].Groups[1].Value
                $isNative = [bool]($lines | Select-String -Pattern 'Trait\("Category"\s*,\s*"Native')
                foreach ($classMatch in ($lines | Select-String -Pattern '^(?:public|internal)\s+(?:[A-Za-z]+\s+)*class\s+([A-Za-z0-9_]+)')) {
                    $qualified = $ns + '.' + $classMatch.Matches[0].Groups[1].Value
                    [void]$unit.Add($qualified)
                    if ($isNative) { [void]$native.Add($qualified) }
                }
            }
        }
    }
    return [pscustomobject]@{
        Unit   = @($unit | Sort-Object)
        Native = @($native | Sort-Object)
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

if ([string]::IsNullOrWhiteSpace($ResultsDirectory)) {
    $ResultsDirectory = Join-Path $root ('TestResults\run-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
} else {
    $ResultsDirectory = [IO.Path]::GetFullPath($ResultsDirectory)
}

$selectionMode = [bool]($Changed -or $Area)
$unitClasses = @()
$nativeClasses = @()
$unitCombined = $null
$nativeCombined = $null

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
    Write-Host ("Unknown area '{0}'. Known areas: {1}." -f $Area, $known) -ForegroundColor Red
    exit 2
}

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
    $unitClasses = @($selection.Unit)
    $nativeClasses = @($selection.Native)
    Write-Host ('Selected classes: {0} unit, {1} native' -f $unitClasses.Count, $nativeClasses.Count)
    if ($unitClasses.Count -gt 0) {
        $unitCombined = New-CombinedFilter -BaseFilter $unitFilter -Classes $unitClasses
    }
    if ($nativeClasses.Count -gt 0) {
        $nativeCombined = New-CombinedFilter -BaseFilter $nativeFilter -Classes $nativeClasses
    }
    foreach ($combined in @($unitCombined, $nativeCombined)) {
        if ($combined -and $combined.Length -gt 24000) {
            Write-Host 'Selected filter exceeds 24,000 characters; narrow the change set or pass -Area.' -ForegroundColor Red
            exit 2
        }
    }
}

if ($DryRun) {
    if ($NoBuild) {
        Write-Host 'Skipping build: -NoBuild.'
    } else {
        Write-Host ('dotnet ' + (@('build', 'CanvasDesktop.slnx', '-c', $Configuration, '--nologo') -join ' '))
    }
    $skipPreflight = '-p:CanvasSkipTestPreflight=true'
    if ($Filter) {
        $filteredResults = Join-Path $ResultsDirectory 'filtered'
        Write-Host ('Filter: {0}' -f $Filter)
        Write-Host 'Reason: explicit -Filter'
        Write-Host ('dotnet ' + (@('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
            '--filter', $Filter, '--results-directory', $filteredResults, '--logger', 'trx', $skipPreflight) -join ' '))
    } elseif ($selectionMode) {
        if ($unitClasses.Count -gt 0) {
            $unitResults = Join-Path $ResultsDirectory 'unit'
            Write-Host "`n=== Unit tests (native categories excluded) ===" -ForegroundColor Green
            Write-Host ('Filter: {0}' -f $unitCombined)
            Write-Host ('Reason: {0} selected unit test classes' -f $unitClasses.Count)
            Write-Host ('dotnet ' + (@('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
                '--filter', $unitCombined, '--results-directory', $unitResults, '--logger', 'trx', $skipPreflight) -join ' '))
        } else {
            Write-Host 'Skipping unit phase: no unit tests selected.'
        }

        if ($nativeClasses.Count -gt 0) {
            $nativeResults = Join-Path $ResultsDirectory 'native'
            Write-Host "`n=== Native desktop tests (serialized) ===" -ForegroundColor Green
            Write-Host ('Filter: {0}' -f $nativeCombined)
            Write-Host ('Reason: {0} selected native test classes' -f $nativeClasses.Count)
            Write-Host ('dotnet ' + (@('test', 'Tests\CanvasDesktop.Tests.csproj', '-c', $Configuration, '--no-build', '--nologo',
                '--filter', $nativeCombined, '--results-directory', $nativeResults, '--logger', 'trx', $skipPreflight) -join ' '))
        } else {
            Write-Host 'Skipping native phase: no native tests selected (no selected test class has a Native* trait).'
        }
    } else {
        $unitResults = Join-Path $ResultsDirectory 'unit'
        Write-Host "`n=== Unit tests (native categories excluded) ===" -ForegroundColor Green
        Write-Host ('Filter: {0}' -f $unitFilter)
        Write-Host 'Reason: full suite'
        Write-Host ('dotnet ' + (@('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
            '--filter', $unitFilter, '--results-directory', $unitResults, '--logger', 'trx', $skipPreflight) -join ' '))

        $nativeResults = Join-Path $ResultsDirectory 'native'
        Write-Host "`n=== Native desktop tests (serialized) ===" -ForegroundColor Green
        Write-Host ('Filter: {0}' -f $nativeFilter)
        Write-Host 'Reason: full suite'
        Write-Host ('dotnet ' + (@('test', 'Tests\CanvasDesktop.Tests.csproj', '-c', $Configuration, '--no-build', '--nologo',
            '--filter', $nativeFilter, '--results-directory', $nativeResults, '--logger', 'trx', $skipPreflight) -join ' '))
    }

    if ($Smoke -and -not $NoSmoke) {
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

    if (-not $NoBuild) {
        Invoke-DotNet @('build', 'CanvasDesktop.slnx', '-c', $Configuration, '--nologo')
    }

    $skipPreflight = '-p:CanvasSkipTestPreflight=true'
    if ($Filter) {
        $filteredResults = Join-Path $ResultsDirectory 'filtered'
        try {
            Invoke-DotNet @('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
                '--filter', $Filter, '--results-directory', $filteredResults, '--logger', 'trx', $skipPreflight)
        } catch { $failures += 'filtered tests' }
    } else {
        if ($selectionMode) {
            $unitResults = Join-Path $ResultsDirectory 'unit'
            if ($unitClasses.Count -gt 0) {
                Write-Host "`n=== Unit tests (native categories excluded) ===" -ForegroundColor Green
                try {
                    Invoke-DotNet @('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
                        '--filter', $unitCombined, '--results-directory', $unitResults, '--logger', 'trx', $skipPreflight)
                } catch { $failures += 'unit tests' }
            } else {
                Write-Host 'Skipping unit phase: no unit tests selected.'
            }

            $nativeResults = Join-Path $ResultsDirectory 'native'
            if ($nativeClasses.Count -gt 0) {
                Write-Host "`n=== Native desktop tests (serialized) ===" -ForegroundColor Green
                try {
                    Invoke-DotNet @('test', 'Tests\CanvasDesktop.Tests.csproj', '-c', $Configuration, '--no-build', '--nologo',
                        '--filter', $nativeCombined, '--results-directory', $nativeResults, '--logger', 'trx', $skipPreflight)
                } catch { $failures += 'native tests' }
            } else {
                Write-Host 'Skipping native phase: no native tests selected (no selected test class has a Native* trait).'
            }
        } else {
            $unitResults = Join-Path $ResultsDirectory 'unit'
            Write-Host "`n=== Unit tests (native categories excluded) ===" -ForegroundColor Green
            try {
                Invoke-DotNet @('test', 'CanvasDesktop.slnx', '-c', $Configuration, '--no-build', '--nologo',
                    '--filter', $unitFilter, '--results-directory', $unitResults, '--logger', 'trx', $skipPreflight)
            } catch { $failures += 'unit tests' }

            $nativeResults = Join-Path $ResultsDirectory 'native'
            Write-Host "`n=== Native desktop tests (serialized) ===" -ForegroundColor Green
            try {
                Invoke-DotNet @('test', 'Tests\CanvasDesktop.Tests.csproj', '-c', $Configuration, '--no-build', '--nologo',
                    '--filter', $nativeFilter, '--results-directory', $nativeResults, '--logger', 'trx', $skipPreflight)
            } catch { $failures += 'native tests' }
        }
    }

    $autoHotkey = 'C:\Program Files\AutoHotkey\v2\AutoHotkey64.exe'
    if ($Smoke -and -not $NoSmoke) {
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
