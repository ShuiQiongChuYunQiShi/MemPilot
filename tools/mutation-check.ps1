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
# Requirements: clean working tree (so the restore never loses real work).
# Usage: pwsh tools/mutation-check.ps1            # all mutations
#        pwsh tools/mutation-check.ps1 -Name owner-field

param(
    [string]$Name = ''
)

$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

$dirty = git status --porcelain
if ($dirty) {
    Write-Error "working tree is not clean - commit or stash nothing; mutation-check restores files with git checkout.`n$dirty"
    exit 2
}

$project = 'tests/MemPilot.Tests/MemPilot.Tests.csproj'

# Registry: keep small and high-value. Add an entry only when the guard protects
# something expensive to lose (network, version identity, suspend ownership).
$mutations = @(
    @{
        Name   = 'network-guard'
        File   = 'src/MemPilot.Core/Services/DisposalGuard.cs'
        Old    = 'if (IsNetworkInfra(p.Name))'
        New    = 'if (false && IsNetworkInfra(p.Name))'
        Filter = 'FullyQualifiedName~NetworkInfraProtectionTests'
    },
    @{
        Name   = 'version-provider'
        File   = 'src/MemPilot.Core/Services/UpdateService.cs'
        Old    = 'private const string ProductAssemblyName = "MemPilot";'
        New    = 'private const string ProductAssemblyName = "MemPilotNonexistent";'
        Filter = 'FullyQualifiedName~UpdateServiceTests'
    },
    @{
        Name   = 'suspend-owner'
        File   = 'src/MemPilot.Core/Services/CleanupEngine.cs'
        Old    = 'bool hasOwner = string.Equals(r.Owner, SuspendOwners.Lease, StringComparison.Ordinal);'
        New    = 'bool hasOwner = r.Reason != null && r.Reason.StartsWith(LeaseSuspendReason, StringComparison.Ordinal);'
        Filter = 'FullyQualifiedName~SuspendRegistryRobustnessTests'
    }
)

$selected = if ($Name) { $mutations | Where-Object { $_.Name -eq $Name } } else { $mutations }
if (-not $selected) { Write-Error "unknown mutation: $Name"; exit 2 }

$failed = @()
foreach ($m in $selected) {
    Write-Host "=== mutation: $($m.Name)  ($($m.File))"
    $path = $m.File
    $text = [IO.File]::ReadAllText((Resolve-Path $path))
    $first = $text.IndexOf($m.Old)
    if ($first -lt 0) { Write-Error "anchor not found in $path"; $failed += $m.Name; continue }
    if ($text.IndexOf($m.Old, $first + 1) -ge 0) { Write-Error "anchor is not unique in $path"; $failed += $m.Name; continue }

    try {
        $mutated = $text.Replace($m.Old, $m.New)
        [IO.File]::WriteAllText((Resolve-Path $path), $mutated, (New-Object System.Text.UTF8Encoding($false)))

        $out = & dotnet test $project --filter $m.Filter -v q 2>&1 | Out-String
        $exit = $LASTEXITCODE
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
