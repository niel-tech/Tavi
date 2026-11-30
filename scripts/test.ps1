# Runs the unit and non-interactive Windows tests. Exit code 0 only if every selected test passes.
# Interactive native tests (Category=Interactive) need a real desktop session and are opt-in: pass -Interactive.
# Usage: pwsh scripts\test.ps1 [-Interactive]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$Interactive
)

. (Join-Path $PSScriptRoot 'common.ps1')

$resultsDir = Join-Path $script:ArtifactsDir 'test-results'
$testArgs = @('test', $script:SolutionPath, '-c', $Configuration, '-p:Platform=x64', '--nologo', '--results-directory', $resultsDir,
              '--logger', 'trx;LogFilePrefix=tavi')
if (-not $Interactive) { $testArgs += @('--filter', 'Category!=Interactive') }

Invoke-Checked dotnet $testArgs
Write-Host "Tests passed. TRX results: $resultsDir" -ForegroundColor Green
