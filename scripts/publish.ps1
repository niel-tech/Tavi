# Publishes Tavi as one self-contained win-x64 executable under release\.
# The version is the last git tag, converted the same way as installer\GetVersionFromGit.ps1.
# Without a version tag the fallback is 1.0.0.0. Exit code 0 only if the single file is produced and checks pass.
param([ValidateSet('Release')][string]$Configuration = 'Release')

. (Join-Path $PSScriptRoot 'common.ps1')
Assert-TaviNotRunning

$installer = Join-Path $script:TaviRoot 'installer'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $installer 'GetVersionFromGit.ps1') -ProjectRoot $script:TaviRoot
if ($LASTEXITCODE -ne 0) { throw 'Could not read the release version from git tags.' }
$version = (Get-Content -Raw -Path (Join-Path $installer 'Version.txt')).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "Release version '$version' is not a four-part number." }

$app = Join-Path $script:TaviRoot 'src\Tavi.App\Tavi.App.csproj'
$stage = Join-Path $script:ArtifactsDir 'stage\single'
$releaseDir = Join-Path $script:TaviRoot 'release'
$exe = Join-Path $releaseDir 'Tavi.exe'
$hashFile = "$exe.sha256"

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage, $releaseDir | Out-Null

# One file named Tavi.exe. WinUI loads Tavi.pri from the running file name, so the publish output is not renamed.
# The runtime, native Windows App SDK libraries and the WinUI xbf/pri files are packed in and extracted on start.
$publishArgs = @(
    'publish', $app, '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true',
    '-p:Platform=x64', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:IncludeAllContentForSelfExtract=true', '-p:EnableCompressionInSingleFile=true',
    '-p:WindowsPackageType=None', '-p:WindowsAppSDKSelfContained=true', '-p:EnableMsixTooling=true',
    '-p:DebugType=none', '-p:DebugSymbols=false',
    "-p:Version=$version", "-p:AssemblyVersion=$version", "-p:FileVersion=$version", "-p:InformationalVersion=$version",
    '--nologo', '-o', $stage
)
Invoke-Checked dotnet $publishArgs

$published = Join-Path $stage 'Tavi.exe'
if (-not (Test-Path $published)) { throw "Single-file publish did not produce Tavi.exe in $stage." }
$leftovers = Get-ChildItem $stage -File | Where-Object { $_.Name -ne 'Tavi.exe' }
if ($leftovers) {
    $names = ($leftovers | ForEach-Object Name) -join ', '
    throw "Single-file publish left files beside Tavi.exe ($names). The portable release would not be one file."
}

Copy-Item $published $exe -Force
Copy-Item (Join-Path $script:TaviRoot 'THIRD-PARTY-NOTICES.txt') (Join-Path $releaseDir 'THIRD-PARTY-NOTICES.txt') -Force
$hash = (Get-FileHash -Algorithm SHA256 -Path $exe).Hash
Set-Content -Path $hashFile -Value "$hash  Tavi.exe" -Encoding ascii
Remove-Item (Join-Path $releaseDir "Tavi-$version-win-x64.exe"), (Join-Path $releaseDir "Tavi-$version-win-x64.exe.sha256") -Force -ErrorAction SilentlyContinue
$oldBundle = Join-Path $releaseDir "Tavi-$version-win-x64"
if (Test-Path $oldBundle) { Remove-Item $oldBundle -Recurse -Force }

Write-Host "Published: $exe" -ForegroundColor Green
Write-Host "Version:   $version" -ForegroundColor Green
Write-Host "SHA256:    $hash" -ForegroundColor Green
Write-Host "Hash file: $hashFile"
