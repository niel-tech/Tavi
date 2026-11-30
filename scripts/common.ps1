# Shared helpers for the Tavi build scripts. Dot-source this file; do not run it directly.

$ErrorActionPreference = 'Stop'
$script:TaviRoot = Split-Path -Parent $PSScriptRoot
$script:ArtifactsDir = Join-Path $script:TaviRoot 'artifacts'

# Runs a native command and turns a nonzero exit code into a terminating error, so every script exits nonzero on failure.
function Invoke-Checked {
    param([Parameter(Mandatory)][string]$FilePath, [Parameter(Mandatory)][string[]]$Arguments)
    Write-Host ">> $FilePath $($Arguments -join ' ')" -ForegroundColor DarkGray
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "'$FilePath' failed with exit code $LASTEXITCODE." }
}

# Building while Tavi.exe runs fails with locked DLLs in bin\x64 (MSB3026), so stop early with a clear message.
function Assert-TaviNotRunning {
    if (Get-Process -Name Tavi -ErrorAction SilentlyContinue) {
        throw 'Tavi.exe is running. Close Tavi (tray menu > Exit) before building, otherwise output files are locked.'
    }
}

# The solution must be built for x64 explicitly: Tavi.App only declares the x64 platform.
$script:SolutionPath = Join-Path $script:TaviRoot 'Tavi.sln'
