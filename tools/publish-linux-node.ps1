# Local build of the Linux compute node binary (v0.79.0).
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish-linux-node.ps1 -Action status
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish-linux-node.ps1 -Action publish [-OutputDir dist/linux-node]
#
# Produces a self-contained single-file ELF for linux-x64 (no .NET runtime needed on the target)
# and prints its size and sha256. ASCII only: safe under Windows PowerShell 5.1 and pwsh.
param(
    [ValidateSet('publish', 'status')]
    [string]$Action = 'status',
    [string]$OutputDir = '',
    [string]$Runtime = 'linux-x64'
)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$proj = 'src/MemPilot.Node/MemPilot.Node.csproj'

if ($Action -eq 'status') {
    if (-not (Test-Path -LiteralPath $proj)) {
        Write-Error "missing project: $proj"
        exit 1
    }
    $text = Get-Content -LiteralPath $proj -Raw
    $m = [regex]::Match($text, '<Version>([^<]+)</Version>')
    $ver = if ($m.Success) { $m.Groups[1].Value.Trim() } else { 'unknown' }
    Write-Output "linux-node project: $proj (version $ver, runtime $Runtime)"
    exit 0
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path (Get-Location) 'dist/linux-node'
}
& dotnet publish $proj -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None `
    -o $OutputDir --nologo
if ($LASTEXITCODE -ne 0) {
    Write-Error ("dotnet publish failed with exit code " + $LASTEXITCODE)
    exit $LASTEXITCODE
}
$built = Join-Path $OutputDir 'MemPilot.Node'
if (-not (Test-Path -LiteralPath $built)) {
    Write-Error ("missing published binary: " + $built)
    exit 1
}
$final = Join-Path $OutputDir 'mempilot'
if ($final -ne $built) {
    Copy-Item -LiteralPath $built -Destination $final -Force
}
$item = Get-Item -LiteralPath $final
$sha = (Get-FileHash -LiteralPath $final -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output ("published " + $final + " (" + $item.Length + " bytes) sha256=" + $sha)
exit 0
