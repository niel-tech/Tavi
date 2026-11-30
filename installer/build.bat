@echo off
setlocal enabledelayedexpansion
REM WiX-Installer für Tavi. Ablauf wie Barcode Carousel: Git-Tag, self-contained Ordner, NetRuntimeFiles.wxs, MSI.
REM Die portable Einzeldatei erzeugt scripts\publish.ps1 nach release\. Dieser Installer packt den Ordner.

echo Building Tavi Installer...
echo.

if not exist "GetVersionFromGit.ps1" (
    if exist "installer\GetVersionFromGit.ps1" (
        cd installer
    )
)

echo [0/5] Extracting version from Git tags...
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "GetVersionFromGit.ps1" -ProjectRoot ".." >nul 2>&1
if errorlevel 1 (
    echo WARNING: Failed to extract version from Git tags. Using fallback version 1.0.0.0
    set PRODUCT_VERSION=1.0.0.0
) else (
    if exist "Version.txt" (
        set PRODUCT_VERSION=
        for /f "usebackq tokens=* delims=" %%i in ("Version.txt") do (
            if "!PRODUCT_VERSION!"=="" set PRODUCT_VERSION=%%i
        )
        for /f "tokens=* delims= " %%a in ("!PRODUCT_VERSION!") do set PRODUCT_VERSION=%%a
        set PRODUCT_VERSION=!PRODUCT_VERSION: =!
        if "!PRODUCT_VERSION!"=="" set PRODUCT_VERSION=1.0.0.0
        echo Extracted version: '!PRODUCT_VERSION!'
    ) else (
        echo WARNING: Version.txt not found, using fallback
        set PRODUCT_VERSION=1.0.0.0
    )
)

set VALID=0
for /f "delims=" %%i in ('powershell.exe -NoProfile -Command "if (('!PRODUCT_VERSION!' -split '\.').Count -eq 4) { Write-Output '1' } else { Write-Output '0' }"') do set VALID=%%i
if "!VALID!"=="1" (
    echo Version format valid: !PRODUCT_VERSION!
) else (
    echo ERROR: Invalid version format: '!PRODUCT_VERSION!'
    echo Expected format: Major.Minor.Build.Revision
    set PRODUCT_VERSION=1.0.0.0
    echo Using fallback version: !PRODUCT_VERSION!
)
echo Using version: !PRODUCT_VERSION!
echo.

cd ..
set "PUBLISH_OUT=%CD%\bin\publish\win-x64"
echo [1/5] Publishing Tavi (self-contained folder, not single-file^)...
echo Publish-Ausgabe: %PUBLISH_OUT%
if exist "%PUBLISH_OUT%" rd /s /q "%PUBLISH_OUT%" 2>nul
dotnet publish src\Tavi.App\Tavi.App.csproj -c Release -r win-x64 ^
  --self-contained true ^
  -o "%PUBLISH_OUT%" ^
  -p:Platform=x64 ^
  -p:PublishSingleFile=false ^
  -p:SelfContained=true ^
  -p:PublishTrimmed=false ^
  -p:WindowsPackageType=None ^
  -p:WindowsAppSDKSelfContained=true ^
  -p:Version=!PRODUCT_VERSION! ^
  -p:AssemblyVersion=!PRODUCT_VERSION! ^
  -p:FileVersion=!PRODUCT_VERSION! ^
  -p:InformationalVersion=!PRODUCT_VERSION!
if errorlevel 1 (
    echo ERROR: Failed to publish Tavi
    exit /b 1
)
if not exist "%PUBLISH_OUT%\Tavi.exe" (
    echo ERROR: Tavi.exe fehlt in "%PUBLISH_OUT%"
    exit /b 1
)
if not exist "%PUBLISH_OUT%\hostfxr.dll" (
    echo ERROR: Self-contained Publish unvollständig: hostfxr.dll fehlt
    exit /b 1
)
if not exist "%PUBLISH_OUT%\coreclr.dll" (
    echo ERROR: Self-contained Publish unvollständig: coreclr.dll fehlt
    exit /b 1
)
if not exist "%PUBLISH_OUT%\App.xbf" (
    echo ERROR: App.xbf fehlt. WinUI startet ohne diese Datei nicht.
    exit /b 1
)
if not exist "%PUBLISH_OUT%\Tavi.pri" (
    echo ERROR: Tavi.pri fehlt. WinUI startet ohne diese Datei nicht.
    exit /b 1
)

echo [2/5] Generating NetRuntimeFiles.wxs...
cd installer
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "GenerateFiles.wxs.ps1" -PublishDir "%PUBLISH_OUT%"
if errorlevel 1 (
    echo ERROR: Failed to generate NetRuntimeFiles.wxs
    exit /b 1
)

echo [3/5] Building WiX Installer...
echo Using version: !PRODUCT_VERSION!

where msbuild.exe >nul 2>&1
if errorlevel 1 (
    if exist "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" (
        set MSBUILD="C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe"
        goto :build_with_msbuild
    )
    if exist "C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" (
        set MSBUILD="C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
        goto :build_with_msbuild
    )
    if exist "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" (
        set MSBUILD="C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"
        goto :build_with_msbuild
    )
    echo ERROR: MSBuild nicht gefunden.
    exit /b 1
) else (
    set MSBUILD=msbuild.exe
)

:build_with_msbuild
%MSBUILD% Tavi.Installer.wixproj /p:Configuration=Release /p:Platform=x64 /p:PublishDir=..\bin\publish\win-x64\ /p:ProductVersion="!PRODUCT_VERSION!" /t:Build /v:minimal
if errorlevel 1 (
    echo ERROR: Failed to build Installer
    exit /b 1
)

echo.
echo ========================================
echo Build erfolgreich!
echo Version: !PRODUCT_VERSION!
echo MSI-Datei: bin\Release\Tavi_v!PRODUCT_VERSION!.msi
echo ========================================
endlocal
