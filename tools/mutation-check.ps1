# Mutation gate (v0.46.0, hardened v0.68.0).
#
# Why: "assert something about source text" guards are only worth their green when
# we have seen them go red. Until now that was a manual habit (each commit message
# says "reverted the old code, N tests went red"). This script makes it rerunnable.
#
# Each mutation is: run a CONTROL GROUP on the unmodified code (must be green) ->
# apply an exact one-off edit -> run the same filter -> a *test assertion* MUST fail
# with a name inside the expected test class -> restore the file and verify its hash.
#
# v0.68.0 (Q10): the old script counted ANY non-zero exit as "killed", so a broken
# toolchain, an unmatched filter or a test-host crash looked like a proven guard.
# Failure classes are now explicit:
#   KILLED       - at least one expected test failed (only this counts as success)
#   SURVIVED     - exit 0: the guard did not notice the regression
#   COMPILE ERROR- the mutation itself is invalid (error CS...) -> fix the registry
#   TOOL ERROR   - control group red, no matching tests, build/host failure,
#                  unrelated test failed, or the file was not restored byte-identically
# A control group that is not green means the result cannot be attributed at all.
#
# Requirements: clean working tree for every file that gets mutated (restore uses
# `git checkout --`, which would discard uncommitted work in that file).
# Usage: pwsh tools/mutation-check.ps1              # all mutations
#        pwsh tools/mutation-check.ps1 -Name notify-rank
#        pwsh tools/mutation-check.ps1 -Changed     # only mutations for files in HEAD^..HEAD
#        pwsh tools/mutation-check.ps1 -Changed -RequireMatch   # zero matches is an error
#        pwsh tools/mutation-check.ps1 -List        # print the registry

param(
    [string]$Name = '',
    [switch]$Changed,
    [switch]$List,
    [int]$Max = 6,
    [switch]$RequireMatch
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
    if ($Changed) {
        # v0.87.0（R23-02）：-RequireMatch 只强制「改了 src/ 的提交必须有注毒覆盖」。
        # 纯测试修复 / 文档 / CI 配置提交本来就没有对应注毒项；对它们要求匹配会让
        # 一切非产品代码提交 CI 必红（实测：f1a4842 只改 KillPlanTests.cs 就被挡）。
        $srcChanged = @($changedFiles | Where-Object { $_ -like 'src/*' })
        if ($RequireMatch -and $srcChanged.Count -gt 0) {
            Write-Output ("mutation-coverage: FAILED - src files changed without a registered mutation: " + ($srcChanged -join ', '))
            exit 2
        }
        Write-Warning "mutation-coverage: skipped (no registered mutation for the files changed in HEAD^..HEAD; NOT verified)"
        exit 0
    }
    Write-Output "unknown mutation: $Name"; exit 2
}
Write-Host ("selected: " + (($selected | ForEach-Object { $_.name }) -join ', '))

function Invoke-TestFilter([string]$filter, [string]$tag) {
    # PS 5.1: with ErrorActionPreference=Stop, `2>&1` turns native stderr into a
    # terminating NativeCommandError before we can read $LASTEXITCODE. A failing test
    # writes to stderr - i.e. the exact case this script wants to observe.
    #
    # The console text is localized and PS 5.1 mis-decodes dotnet's UTF-8 output, so the
    # verdict comes from the TRX file (UTF-8 XML), not from parsing stdout.
    $results = Join-Path ([IO.Path]::GetTempPath()) ("mt-mutation-" + $tag + "-" + [guid]::NewGuid().ToString("N"))
    $trx = Join-Path $results ($tag + ".trx")
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $cli = @('test', $project, '--filter', $filter, '-v', 'q', '--logger', "trx;LogFileName=$tag.trx",
                 '--results-directory', $results)
        $out = & dotnet @cli 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $prev }
    return [pscustomobject]@{ Out = $out; Code = $code; Trx = $trx }
}

function Get-TrxCounts([string]$trxPath) {
    if (-not (Test-Path $trxPath)) { return $null }
    try {
        [xml]$xml = Get-Content -LiteralPath $trxPath -Raw -Encoding UTF8
        $c = $xml.TestRun.ResultSummary.Counters
        return [pscustomobject]@{
            Total  = [int]$c.total
            Passed = [int]$c.passed
            Failed = [int]$c.failed
        }
    }
    catch { return $null }
}

function Get-TrxFailedNames([string]$trxPath) {
    $names = @()
    if (-not (Test-Path $trxPath)) { return $names }
    try {
        [xml]$xml = Get-Content -LiteralPath $trxPath -Raw -Encoding UTF8
        foreach ($r in $xml.TestRun.Results.UnitTestResult) {
            if ($r.outcome -eq 'Failed' -and $r.testName) { $names += [string]$r.testName }
        }
    }
    catch { }
    return $names
}

function Get-ExpectedClass([string]$filter) {
    $m = [regex]::Match($filter, 'FullyQualifiedName~\s*([A-Za-z0-9_.]+)')
    if ($m.Success) { return $m.Groups[1].Value }
    return ''
}

function Test-ToolError([string]$out) {
    # Build failure, unmatched filter, host crash or aborted run: none of these is a
    # guard going red. (`error CS` is classified separately as an invalid mutation.)
    return $out -match 'error MSB|No test matches|\u6ca1\u6709\u6d4b\u8bd5\u5339\u914d|Test Run Aborted|\u6d4b\u8bd5\u8fd0\u884c\u5931\u8d25|The test run|MSBUILD : error'
}

$failed = @()
foreach ($m in $selected) {
    # Only the mutated file must be clean: restore uses `git checkout --`, which would
    # discard uncommitted work in THAT file. Unrelated local changes are fine.
    $dirty = git status --porcelain -- $m.File
    if ($dirty) { Write-Output "$($m.File) has uncommitted changes; refusing to mutate it"; exit 2 }

    Write-Host "=== mutation: $($m.Name)  ($($m.File))"
    $path = $m.File

    # Control group: the same filter on unmodified code must be green, otherwise a
    # later failure cannot be attributed to the mutation.
    $control = Invoke-TestFilter $m.Filter 'control'
    $ctlCounts = Get-TrxCounts $control.Trx
    if ($control.Code -ne 0) {
        Write-Host "  TOOL ERROR - control group is red before the mutation (exit $($control.Code))"
        $failed += $m.Name
        continue
    }
    if (-not $ctlCounts -or $ctlCounts.Total -eq 0 -or $ctlCounts.Passed -eq 0 -or $ctlCounts.Failed -ne 0) {
        Write-Host "  TOOL ERROR - control group has no passing, zero-failing test result"
        $failed += $m.Name
        continue
    }

    # v0.85.0：锚点行尾归一化。.gitattributes 统一 LF，但 Windows 工作树可能是 CRLF，
    # 多行锚点会 IndexOf 失配（v0.82 的 CI 实际踩过）。只在内存里归一，写回时还原原行尾。
    $rawText = [IO.File]::ReadAllText((Resolve-Path $path))
    $crlf = $rawText.Contains("`r`n")
    $text = if ($crlf) { $rawText.Replace("`r`n", "`n") } else { $rawText }
    $old = $m.Old.Replace("`r`n", "`n")
    $new = $m.New.Replace("`r`n", "`n")
    $first = $text.IndexOf($old)
    if ($first -lt 0) { Write-Error "anchor not found in $path"; $failed += $m.Name; continue }
    if ($text.IndexOf($old, $first + 1) -ge 0) { Write-Error "anchor is not unique in $path"; $failed += $m.Name; continue }

    $hashBefore = (Get-FileHash -LiteralPath (Resolve-Path $path) -Algorithm SHA256).Hash
    $expectedClass = Get-ExpectedClass $m.Filter

    try {
        $mutated = $text.Replace($old, $new)
        if ($crlf) { $mutated = $mutated.Replace("`n", "`r`n") }
        [IO.File]::WriteAllText((Resolve-Path $path), $mutated, (New-Object System.Text.UTF8Encoding($false)))

        $run = Invoke-TestFilter $m.Filter 'mutated'
        $failedTests = @(Get-TrxFailedNames $run.Trx)
        $runCounts = Get-TrxCounts $run.Trx

        if ($run.Out -match 'error CS\d+') {
            Write-Host "  COMPILE ERROR (mutation is invalid, fix the registry entry)"
            $failed += $m.Name
        } elseif (Test-ToolError $run.Out) {
            Write-Host "  TOOL ERROR - test host/build/filter failed; this is not a killed guard"
            $failed += $m.Name
        } elseif ($run.Code -eq 0) {
            Write-Host "  SURVIVED - the guard did not notice the regression"
            $failed += $m.Name
        } elseif (-not $runCounts -or $runCounts.Total -eq 0) {
            Write-Host "  TOOL ERROR - no test result was produced (filter matched nothing or host aborted)"
            $failed += $m.Name
        } elseif ($failedTests.Count -eq 0) {
            Write-Host "  TOOL ERROR - non-zero exit but no failed test was reported"
            $failed += $m.Name
        } elseif ($expectedClass -and -not ($failedTests | Where-Object { $_.Contains($expectedClass) })) {
            Write-Host ("  TOOL ERROR - tests failed outside the expected class: " + ($failedTests -join ', '))
            $failed += $m.Name
        } else {
            Write-Host ("  killed - expected assertion(s) went red: " + ($failedTests -join ', '))
        }
        if (Test-Path $control.Trx) { Remove-Item (Split-Path $control.Trx) -Recurse -Force -ErrorAction SilentlyContinue }
        if (Test-Path $run.Trx) { Remove-Item (Split-Path $run.Trx) -Recurse -Force -ErrorAction SilentlyContinue }
    }
    finally {
        & git checkout -- $path
        $hashAfter = (Get-FileHash -LiteralPath (Resolve-Path $path) -Algorithm SHA256).Hash
        if ($hashAfter -ne $hashBefore) {
            Write-Host "  TOOL ERROR - file was not restored byte-identically after the mutation"
            $failed += $m.Name
        }
    }
}

if ($failed) {
    Write-Output ("mutation(s) not proven killed: " + ($failed -join ', '))
    exit 1
}
Write-Host "all mutations killed"
