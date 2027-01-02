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
#        pwsh tools/mutation-check.ps1 -ShardIndex 0 -ShardCount 4   # deterministic slice (v0.105.0 S7)

param(
    [string]$Name = '',
    [switch]$Changed,
    [switch]$List,
    [int]$Max = 6,
    [switch]$RequireMatch,
    [int]$ShardIndex = -1,
    [int]$ShardCount = 1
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

# v0.105.0 (S7): optional shard slice for running the full registry in parallel across
# isolated git worktrees (each worktree builds its own baseline and only mutates the
# files assigned to its index). Deterministic modulo over registry order.
if ($ShardCount -lt 1) { Write-Output "-ShardCount must be >= 1"; exit 2 }
if ($ShardCount -gt 1) {
    if ($ShardIndex -lt 0 -or $ShardIndex -ge $ShardCount) {
        Write-Output ("invalid -ShardIndex {0} for -ShardCount {1}" -f $ShardIndex, $ShardCount); exit 2
    }
    $all = @($selected)
    $selected = @(for ($i = 0; $i -lt $all.Count; $i++) {
        if (($i % $ShardCount) -eq $ShardIndex) { $all[$i] }
    })
    Write-Host ("shard {0}/{1}: {2} mutations" -f $ShardIndex, $ShardCount, $selected.Count)
}

function Resolve-MutationBuild([string]$file) {
    # v0.105.0 (S7): rebuild only the mutated project, then copy its fresh outputs into the
    # test bin (tests themselves do not change). Non-src mutations (tools/docs) need no build.
    $testBin = Join-Path (Get-Location) 'tests/MemPilot.Tests/bin/Release/net10.0-windows'
    if ($file -like 'src/MemPilot.Contracts/*') {
        # v0.106.0：共享库（net10.0）被 Core/Node 引用——不映射的话变异不会被编译，注毒假 SURVIVED。
        return [pscustomobject]@{
            Project = 'src/MemPilot.Contracts/MemPilot.Contracts.csproj'
            OutDir  = 'src/MemPilot.Contracts/bin/Release/net10.0'
            Files   = @('MemPilot.Contracts.dll', 'MemPilot.Contracts.pdb')
            TestBin = $testBin
        }
    }
    if ($file -like 'src/MemPilot.Core/*') {
        return [pscustomobject]@{
            Project = 'src/MemPilot.Core/MemPilot.Core.csproj'
            OutDir  = 'src/MemPilot.Core/bin/Release/net10.0-windows'
            Files   = @('MemPilot.Core.dll', 'MemPilot.Core.pdb')
            TestBin = $testBin
        }
    }
    if ($file -like 'src/MemPilot.Node/*') {
        return [pscustomobject]@{
            Project = 'src/MemPilot.Node/MemPilot.Node.csproj'
            OutDir  = 'src/MemPilot.Node/bin/Release/net10.0'
            Files   = @('MemPilot.Node.dll', 'MemPilot.Node.pdb')
            TestBin = $testBin
        }
    }
    if ($file -like 'src/MemPilot.App/*') {
        return [pscustomobject]@{
            Project = 'src/MemPilot.App/MemPilot.App.csproj'
            OutDir  = 'src/MemPilot.App/bin/Release/net10.0-windows'
            Files   = @('MemPilot.dll', 'MemPilot.pdb', 'MemPilot.exe', 'MemPilot.Core.dll', 'MemPilot.Core.pdb')
            TestBin = $testBin
        }
    }
    return $null
}

function Invoke-TestFilter([string]$filter, [string]$tag, [switch]$SkipBuild, [string]$File = '') {
    # PS 5.1: with ErrorActionPreference=Stop, `2>&1` turns native stderr into a
    # terminating NativeCommandError before we can read $LASTEXITCODE. A failing test
    # writes to stderr - i.e. the exact case this script wants to observe.
    #
    # The console text is localized and PS 5.1 mis-decodes dotnet's UTF-8 output, so the
    # verdict comes from the TRX file (UTF-8 XML), not from parsing stdout.
    #
    # v0.105.0 (S7): split build and test so a mutation only pays incremental compile
    # + test-host startup (--no-build); control groups reuse one pre-built baseline.
    $results = Join-Path ([IO.Path]::GetTempPath()) ("mt-mutation-" + $tag + "-" + [guid]::NewGuid().ToString("N"))
    $trx = Join-Path $results ($tag + ".trx")
    $restore = @()
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if (-not $SkipBuild) {
            $info = if ($File) { Resolve-MutationBuild $File } else { $null }
            if ($info) {
                $buildCli = @('build', $info.Project, '-c', 'Release', '--nologo', '-v', 'q', '--no-restore')
                $buildOut = & dotnet @buildCli 2>&1 | Out-String
                if ($LASTEXITCODE -ne 0) {
                    return [pscustomobject]@{ Out = $buildOut; Code = $LASTEXITCODE; Trx = $trx }
                }
                foreach ($f in $info.Files) {
                    $srcFile = Join-Path $info.OutDir $f
                    $dstFile = Join-Path $info.TestBin $f
                    if (Test-Path -LiteralPath $srcFile) {
                        $backup = "$dstFile.mutation-backup"
                        $had = Test-Path -LiteralPath $dstFile
                        if ($had) { Copy-Item -LiteralPath $dstFile -Destination $backup -Force }
                        Copy-Item -LiteralPath $srcFile -Destination $dstFile -Force
                        $restore += [pscustomobject]@{ Dst = $dstFile; Backup = $backup; Had = $had }
                        # v0.107.1：复制必须字节一致——文件被锁/复制失败时若静默继续，
                        # 测试跑的是旧 DLL → 假 SURVIVED（与 control 缓存放大同一类假失败）。
                        if ((Get-FileHash -LiteralPath $srcFile -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $dstFile -Algorithm SHA256).Hash) {
                            return [pscustomobject]@{ Out = "TOOL ERROR - failed to stage mutated assembly $f"; Code = -1; Trx = $trx }
                        }
                    }
                }
            } elseif (-not $File) {
                $buildCli = @('build', $project, '-c', 'Release', '--nologo', '-v', 'q', '--no-restore')
                $buildOut = & dotnet @buildCli 2>&1 | Out-String
                if ($LASTEXITCODE -ne 0) {
                    return [pscustomobject]@{ Out = $buildOut; Code = $LASTEXITCODE; Trx = $trx }
                }
            }
        }
        $cli = @('test', $project, '--filter', $filter, '-c', 'Release', '-v', 'q', '--no-build', '--no-restore',
                 '--logger', "trx;LogFileName=$tag.trx", '--results-directory', $results)
        $out = & dotnet @cli 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally {
        foreach ($r in $restore) {
            try {
                if ($r.Had -and (Test-Path -LiteralPath $r.Backup)) {
                    Copy-Item -LiteralPath $r.Backup -Destination $r.Dst -Force
                    Remove-Item -LiteralPath $r.Backup -Force -ErrorAction SilentlyContinue
                }
            } catch { }
        }
        $ErrorActionPreference = $prev
    }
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

$sw = [System.Diagnostics.Stopwatch]::StartNew()
$failed = @()
$testBin = Join-Path (Get-Location) 'tests/MemPilot.Tests/bin/Release/net10.0-windows'
if (Test-Path $testBin) {
    Get-ChildItem -Path $testBin -Filter '*.mutation-backup' -ErrorAction SilentlyContinue | ForEach-Object {
        $dst = $_.FullName -replace '\.mutation-backup$', ''
        Copy-Item -LiteralPath $_.FullName -Destination $dst -Force
        Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
    }
}
if ($selected.Count -gt 0) {
    Write-Host "building baseline test project..."
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $baselineOut = & dotnet build $project -c Release --nologo -v q --no-restore -t:Rebuild 2>&1 | Out-String
    $baselineCode = $LASTEXITCODE
    $ErrorActionPreference = $prevEap
    if ($baselineCode -ne 0) {
        Write-Output "TOOL ERROR - baseline build failed before any mutation"
        Write-Output $baselineOut
        exit 2
    }
}
$controlCache = @{}
foreach ($m in $selected) {
    # Only the mutated file must be clean: restore uses `git checkout --`, which would
    # discard uncommitted work in THAT file. Unrelated local changes are fine.
    $dirty = git status --porcelain -- $m.File
    if ($dirty) { Write-Output "$($m.File) has uncommitted changes; refusing to mutate it"; exit 2 }

    Write-Host "=== mutation: $($m.Name)  ($($m.File))"
    $path = $m.File

    # Control group: the same filter on unmodified code must be green, otherwise a
    # later failure cannot be attributed to the mutation. v0.105.0: cache per filter
    # (73 unique filters across 179 mutations) against the single baseline build.
    $ctl = $controlCache[$m.Filter]
    if (-not $ctl) {
        # v0.107.1：control 必须"有效且全绿"才进缓存；异常结果（testhost 瞬态故障 /
        # 无结果 / 非零退出）不缓存并重试一次——2027-01-02 发布实测：一次 control 异常
        # 被缓存后，同 filter 的 4 个变异体全部报 not proven killed（把单次瞬态放大成 4 个假失败）。
        $ctlValid = $false
        for ($attempt = 1; $attempt -le 2; $attempt++) {
            $control = Invoke-TestFilter $m.Filter 'control' -SkipBuild
            $ctlCounts = Get-TrxCounts $control.Trx
            $ctl = [pscustomobject]@{
                Code   = $control.Code
                Total  = if ($ctlCounts) { $ctlCounts.Total } else { 0 }
                Passed = if ($ctlCounts) { $ctlCounts.Passed } else { 0 }
                Failed = if ($ctlCounts) { $ctlCounts.Failed } else { 0 }
            }
            if (Test-Path $control.Trx) { Remove-Item (Split-Path $control.Trx) -Recurse -Force -ErrorAction SilentlyContinue }
            $ctlValid = ($ctl.Code -eq 0 -and $ctl.Total -gt 0 -and $ctl.Passed -gt 0 -and $ctl.Failed -eq 0)
            if ($ctlValid) { break }
            Write-Host ("  control group attempt {0}/2 invalid (exit {1}, total {2}, passed {3}, failed {4})" -f $attempt, $ctl.Code, $ctl.Total, $ctl.Passed, $ctl.Failed)
        }
        if ($ctlValid) { $controlCache[$m.Filter] = $ctl }
    }
    if ($ctl.Code -ne 0) {
        Write-Host "  TOOL ERROR - control group is red before the mutation (exit $($ctl.Code))"
        $failed += $m.Name
        continue
    }
    if ($ctl.Total -eq 0 -or $ctl.Passed -eq 0 -or $ctl.Failed -ne 0) {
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

        $run = Invoke-TestFilter $m.Filter 'mutated' -File $path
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
    Write-Host ("elapsed: {0:N1}s" -f $sw.Elapsed.TotalSeconds)
    exit 1
}
Write-Host "all mutations killed"
Write-Host ("elapsed: {0:N1}s" -f $sw.Elapsed.TotalSeconds)
