# Restores and builds Tavi.sln for x64. Exit code 0 on success, nonzero on any failure.
# Usage: pwsh scripts\build.ps1 [-Configuration Debug|Release]
param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release')

. (Join-Path $PSScriptRoot 'common.ps1')
Assert-TaviNotRunning

Invoke-Checked dotnet @('restore', $script:SolutionPath, '--nologo')
Invoke-Checked dotnet @('build', $script:SolutionPath, '-c', $Configuration, '-p:Platform=x64', '--no-restore', '--nologo', '-v', 'minimal')
Write-Host "Build succeeded: $Configuration|x64 ($script:SolutionPath)" -ForegroundColor Green
