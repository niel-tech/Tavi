# PowerShell-Script zum Generieren von NetRuntimeFiles.wxs ohne heat.exe
# Generiert WiX-Komponenten für alle Dateien im net10.0/win-x64 Verzeichnis
# Alternative zu heat.exe (deprecated in WiX v7)

param(
    [string]$PublishDir = "..\bin\publish\win-x64",
    [string]$OutputFile = "NetRuntimeFiles.wxs"
)

$ErrorActionPreference = "Stop"

Write-Host "Generating $OutputFile from $PublishDir..." -ForegroundColor Cyan

# Prüfe ob Verzeichnis existiert
if (-not (Test-Path $PublishDir)) {
    Write-Error "Directory not found: $PublishDir"
    exit 1
}

# Normalisiere Pfad
$PublishDir = [System.IO.Path]::GetFullPath($PublishDir)
$OutputPath = Join-Path $PSScriptRoot $OutputFile

# Tavi.exe steht in Product.wxs. pdb-Dateien gehören nicht in die MSI.
# Sprachordner behalten ihren Namen: WinUI und .NET laden Ressourcen über genau diesen Pfad.
$files = Get-ChildItem -Path $PublishDir -File -Recurse | Where-Object {
    $rel = $_.FullName.Substring($PublishDir.Length + 1)
    if ($rel -match '(?i)^runtimes\\' -and $rel -notmatch '(?i)^runtimes\\win') {
        return $false
    }
    if ($_.Name -ieq 'Tavi.exe' -or $_.Extension -eq '.pdb') {
        return $false
    }
    return $true
}

Write-Host "Found $($files.Count) files to include" -ForegroundColor Green

# Sammle alle Verzeichnisse, die erstellt werden müssen
$directories = @{}
$components = @{}
$componentRefs = @()

# Erste Runde: Sammle Verzeichnisse und Dateien
$files | ForEach-Object {
    $relativePath = $_.FullName.Substring($PublishDir.Length + 1)
    $relativeDir = Split-Path $relativePath -Parent
    
    # Sammle Verzeichnisse. Die Namen bleiben unverändert, damit Ressourcenpfade stimmen.
    if ($relativeDir -and $relativeDir -ne '.') {
        $dirParts = $relativeDir.Split('\')
        $currentPath = ""
        foreach ($part in $dirParts) {
            $mappedPart = $part
            if ($currentPath) {
                $currentPath = "$currentPath\$mappedPart"
            } else {
                $currentPath = $mappedPart
            }
            if (-not $directories.ContainsKey($currentPath)) {
                $normalizedDirPath = $currentPath.ToLower().Replace('\', '/')
                $hash = [System.Security.Cryptography.MD5]::Create().ComputeHash([System.Text.Encoding]::UTF8.GetBytes("dir-$normalizedDirPath"))
                $hashStr = [BitConverter]::ToString($hash).Replace("-", "")
                $dirId = "dir" + $hashStr.Substring(0, 30)
                $directories[$currentPath] = @{
                    DirId = $dirId
                    Path = $currentPath
                    ParentPath = Split-Path $currentPath -Parent
                }
            }
        }
    }
    
    # Sammle Dateien
    $normalizedPath = $relativePath.ToLower().Replace('\', '/')
    $hash = [System.Security.Cryptography.MD5]::Create().ComputeHash([System.Text.Encoding]::UTF8.GetBytes($normalizedPath))
    $hashStr = [BitConverter]::ToString($hash).Replace("-", "")
    
    $componentId = "cmp" + $hashStr.Substring(0, 30)
    $fileId = "fil" + $hashStr.Substring(0, 30)
    # GUID basierend auf Hash für Reproduzierbarkeit (Namespace UUID v5)
    $guidBytes = [System.Security.Cryptography.MD5]::Create().ComputeHash([System.Text.Encoding]::UTF8.GetBytes("guid-$normalizedPath"))
    $guidBytes[6] = ($guidBytes[6] -band 0x0F) -bor 0x50  # Version 5
    $guidBytes[8] = ($guidBytes[8] -band 0x3F) -bor 0x80  # Variant
    $guid = [System.Guid]::new($guidBytes)
    
    $installDir = $relativeDir
    
    $components[$relativePath] = @{
        ComponentId = $componentId
        FileId = $fileId
        Guid = $guid
        RelativePath = $relativePath
        Directory = $installDir
    }
    
    $componentRefs += $componentId
}

# Generiere XML mit Verzeichnisstruktur
$sb = New-Object System.Text.StringBuilder
$sb.AppendLine('<?xml version="1.0" encoding="utf-8"?>') | Out-Null
$sb.AppendLine('<Wix xmlns="http://schemas.microsoft.com/wix/2006/wi">') | Out-Null
$sb.AppendLine('    <Fragment>') | Out-Null
$sb.AppendLine('        <DirectoryRef Id="INSTALLFOLDER">') | Out-Null

# Gruppiere Dateien nach Verzeichnis
$filesByDir = @{}
foreach ($comp in $components.Values) {
    $dirKey = if ($comp.Directory) { $comp.Directory } else { "" }
    if (-not $filesByDir.ContainsKey($dirKey)) {
        $filesByDir[$dirKey] = @()
    }
    $filesByDir[$dirKey] += $comp
}

# Erstelle rekursive Funktion zum Erstellen der Verzeichnisstruktur
function Write-DirectoryTree {
    param(
        [string]$DirPath,
        [hashtable]$Dirs,
        [hashtable]$FilesByDir,
        [System.Text.StringBuilder]$StringBuilder,
        [int]$IndentLevel = 3
    )
    
    $indent = " " * ($IndentLevel * 4)
    
    # Finde alle Unterverzeichnisse dieses Verzeichnisses
    $childDirs = $Dirs.Values | Where-Object { 
        if ($DirPath -eq "") {
            $_.ParentPath -eq $null -or $_.ParentPath -eq ""
        } else {
            $_.ParentPath -eq $DirPath
        }
    } | Sort-Object { $_.Path }
    
    # Finde alle Dateien in diesem Verzeichnis
    $dirKey = if ($DirPath -and $DirPath -ne '.') { $DirPath } else { "" }
    $filesInDir = if ($FilesByDir.ContainsKey($dirKey)) { $FilesByDir[$dirKey] } else { @() }
    
    # Wenn es Unterverzeichnisse oder Dateien gibt
    if ($childDirs.Count -gt 0 -or $filesInDir.Count -gt 0) {
        # Öffne Directory-Tag (nur wenn nicht Root)
        if ($DirPath -and $DirPath -ne '.') {
            $dir = $Dirs[$DirPath]
            $dirName = Split-Path $DirPath -Leaf
            $StringBuilder.AppendLine("$indent<Directory Id=`"$($dir.DirId)`" Name=`"$dirName`">") | Out-Null
            $indentLevel++
            $indent = " " * ($IndentLevel * 4)
        }
        
        # Schreibe Dateien in diesem Verzeichnis
        foreach ($comp in $filesInDir) {
            $escapedPath = $comp.RelativePath.Replace('\', '\\')
            $StringBuilder.AppendLine("$indent<Component Id=`"$($comp.ComponentId)`" Guid=`"{$($comp.Guid)}`">") | Out-Null
            $StringBuilder.AppendLine("$indent    <File Id=`"$($comp.FileId)`" KeyPath=`"yes`" Source=`"`$(var.PublishDir)\$escapedPath`" />") | Out-Null
            $StringBuilder.AppendLine("$indent</Component>") | Out-Null
        }
        
        # Rekursiv für Unterverzeichnisse
        foreach ($childDir in $childDirs) {
            Write-DirectoryTree -DirPath $childDir.Path -Dirs $Dirs -FilesByDir $FilesByDir -StringBuilder $StringBuilder -IndentLevel $indentLevel
        }
        
        # Schließe Directory-Tag (nur wenn nicht Root)
        if ($DirPath -and $DirPath -ne '.') {
            $indentLevel--
            $indent = " " * ($IndentLevel * 4)
            $StringBuilder.AppendLine("$indent</Directory>") | Out-Null
        }
    }
}

# Erstelle Verzeichnisstruktur rekursiv
Write-DirectoryTree -DirPath "" -Dirs $directories -FilesByDir $filesByDir -StringBuilder $sb

$sb.AppendLine('        </DirectoryRef>') | Out-Null
$sb.AppendLine('    </Fragment>') | Out-Null
$sb.AppendLine('    <Fragment>') | Out-Null
$sb.AppendLine('        <ComponentGroup Id="NetRuntimeFiles">') | Out-Null

foreach ($ref in $componentRefs) {
    $sb.AppendLine("            <ComponentRef Id=`"$ref`" />") | Out-Null
}

$sb.AppendLine('        </ComponentGroup>') | Out-Null
$sb.AppendLine('    </Fragment>') | Out-Null
$sb.AppendLine('</Wix>') | Out-Null

# Schreibe Datei
$sb.ToString() | Out-File -FilePath $OutputPath -Encoding UTF8

Write-Host "Successfully generated $OutputFile" -ForegroundColor Green
Write-Host "Output: $OutputPath" -ForegroundColor Green

