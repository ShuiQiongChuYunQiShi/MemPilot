# Mutation gate (v0.46.0): proves the key guards actually fail on the old code.
#
# Why: "assert something about source text" guards are only worth their green when
# we have seen them go red. Until now that was a manual habit (each commit message
# says "reverted the old code, N tests went red"). This script makes it rerunnable.
#
# Each mutation is: apply an exact one-off edit -> run the named tests -> they MUST
# fail -> restore the file with `git checkout --`. A mutation that still passes is
# reported as SURVIVED (the guard is fake green).
#
# Requirements: clean working tree for every file that gets mutated (restore uses
# `git checkout --`, which would discard uncommitted work in that file).
# Usage: pwsh tools/mutation-check.ps1              # all mutations
#        pwsh tools/mutation-check.ps1 -Name notify-rank
#        pwsh tools/mutation-check.ps1 -Changed     # only mutations for files in HEAD^..HEAD
#        pwsh tools/mutation-check.ps1 -List        # print the registry

param(
    [string]$Name = '',
    [switch]$Changed,
    [switch]$List,
    [int]$Max = 6
)

$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

$project = 'tests/MemPilot.Tests/MemPilot.Tests.csproj'

# Registry lives in tools/mutation-registry.json so this script and the
# completeness guard (tests/MemPilot.Tests/MutationRegistryTests.cs) read one source.
$registryPath = Join-Path $PSScriptRoot 'mutation-registry.json'
if (-not (Test-Path $registryPath)) { Write-Output "missing registry: $registryPath"; exit 2 }
$mutations = @((Get-Content -LiteralPath $registryPath -Raw -Encoding UTF8 | ConvertFrom-Json).mutations)
if ($mutations.Count -eq 0) { Write-Output "registry is empty"; exit 2 }

if ($List) {
    $mutations | ForEach-Object { "{0}`t{1}`t{2}" -f $_.name, $_.category, $_.file }
    exit 0
}

$selected = if ($Name) {
    @($mutations | Where-Object { $_.name -eq $Name })
} elseif ($Changed) {
    $changedFiles = @(git diff --name-only HEAD^ HEAD)
    if ($LASTEXITCODE -ne 0) { Write-Output "git diff HEAD^ HEAD failed"; exit 2 }
    @($mutations | Where-Object { $changedFiles -contains $_.file } | Select-Object -First $Max)
} else {
    @($mutations)
}
if (-not $selected) {
    if ($Changed) { Write-Host "no registered mutation for the files changed in HEAD^..HEAD - nothing to do"; exit 0 }
    Write-Output "unknown mutation: $Name"; exit 2
}
Write-Host ("selected: " + (($selected | ForEach-Object { $_.name }) -join ', '))

$failed = @()
foreach ($m in $selected) {
    # Only the mutated file must be clean: restore uses `git checkout --`, which would
    # discard uncommitted work in THAT file. Unrelated local changes are fine.
    $dirty = git status --porcelain -- $m.File
    if ($dirty) { Write-Output "$($m.File) has uncommitted changes; refusing to mutate it"; exit 2 }

    Write-Host "=== mutation: $($m.Name)  ($($m.File))"
    $path = $m.File
    $text = [IO.File]::ReadAllText((Resolve-Path $path))
    $first = $text.IndexOf($m.Old)
    if ($first -lt 0) { Write-Error "anchor not found in $path"; $failed += $m.Name; continue }
    if ($text.IndexOf($m.Old, $first + 1) -ge 0) { Write-Error "anchor is not unique in $path"; $failed += $m.Name; continue }

    try {
        $mutated = $text.Replace($m.Old, $m.New)
        [IO.File]::WriteAllText((Resolve-Path $path), $mutated, (New-Object System.Text.UTF8Encoding($false)))

        # PS 5.1: with ErrorActionPreference=Stop, `2>&1` turns native stderr into a
        # terminating error before we can read $LASTEXITCODE. A failing test writes to
        # stderr - i.e. the exact case this script wants to observe. So relax it here.
        $prev = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $out = & dotnet test $project --filter $m.Filter -v q 2>&1 | Out-String
            $exit = $LASTEXITCODE
        }
        finally { $ErrorActionPreference = $prev }
        if ($out -match 'error CS') {
            Write-Host "  COMPILE ERROR (mutation is invalid, fix the registry entry)"
            $failed += $m.Name
        } elseif ($exit -eq 0) {
            Write-Host "  SURVIVED - the guard did not notice the regression"
            $failed += $m.Name
        } else {
            Write-Host "  killed - tests went red as expected"
        }
    }
    finally {
        & git checkout -- $path
    }
}

if ($failed) {
    Write-Error ("mutation(s) not killed: " + ($failed -join ', '))
    exit 1
}
Write-Host "all mutations killed"
