# PowerShell-Script zum Extrahieren der Version aus Git-Tags
# Unterstützt Tags im Format: 
#   - v1.2.3, 1.2.3, v1.2.3.4, 1.2.3.4 (Production)
#   - v2.0.0.0-alpha.0, 2.0.0.0-alpha.1 (Alpha)
#   - v2.0.0.0-beta.0, 2.0.0.0-beta.1 (Beta)
#   - v2.0.0.0-rc.0, 2.0.0.0-rc.1 (Release Candidates)
#   - v2.0.0.0-dev.0, 2.0.0.0-dev.1 (Development)
#   - v2.0.0.0-snapshot.0, 2.0.0.0-snapshot.1 (Snapshot)
# Pre-Release-Versionen werden in WiX-Format konvertiert:
#   - alpha.N → Revision 100 + N
#   - beta.N → Revision 200 + N
#   - rc.N → Revision 300 + N
#   - dev.N → Revision 400 + N
#   - snapshot.N → Revision 500 + N
# Auswahl-Logik:
#   - Bevorzugt immer die höchste Production-Version (ohne Pre-Release-Suffix)
#   - Nur wenn die höchste Pre-Release-Version eine höhere Basis-Version hat als die höchste Production-Version,
#     wird die Pre-Release-Version verwendet
#   - Bei gleicher Basis-Version wird die Production-Version bevorzugt
#   - Beispiele:
#     * 2.0.0.0 (oder 2.0.0) und 2.0.1-RC.0 → 2.0.1-RC.0 (Basis höher)
#     * 2.0.0.0 (oder 2.0.0) und 2.0.0-RC.0, 2.0.0-RC.1, 2.0.0-RC.2 → 2.0.0.0 (Basis gleich, Production bevorzugt)
#     * 2.0.0.0 und 1.9.9-RC.5 → 2.0.0.0 (Basis niedriger, Production bevorzugt)

param(
    [string]$ProjectRoot = "..",
    [string]$OutputFile = "Version.txt"
)

$ErrorActionPreference = "Stop"

# Wechsle zum Projekt-Root (Repository-Root)
$ProjectRoot = [System.IO.Path]::GetFullPath($ProjectRoot)
Push-Location $ProjectRoot

function ConvertToWixVersion {
    param([string]$TagVersion)
    
    # Entferne 'v' Präfix
    $version = $TagVersion.TrimStart('v')
    
    # Prüfe ob es ein Pre-Release-Tag ist (alpha, beta, rc, dev, snapshot)
    # Format: X.Y.Z[-SUFFIX.N] oder X.Y.Z.W[-SUFFIX.N]
    # Unterstützt sowohl Groß- als auch Kleinbuchstaben (RC, rc, Alpha, alpha, etc.)
    if ($version -match '^(\d+\.\d+\.\d+(?:\.\d+)?)-([a-zA-Z]+)\.(\d+)$') {
        $baseVersion = $matches[1]
        $prereleaseType = $matches[2].ToLower()
        $prereleaseNumber = [int]$matches[3]
        
        # Stelle sicher, dass die Basis-Version 4 Teile hat
        $parts = $baseVersion.Split('.')
        if ($parts.Count -eq 3) {
            $baseVersion = "$baseVersion.0"
        }
        
        # Bestimme Basis-Revision basierend auf Pre-Release-Typ
        $revisionBase = switch ($prereleaseType) {
            'alpha' { 100 }
            'beta' { 200 }
            'rc' { 300 }
            'dev' { 400 }
            'snapshot' { 500 }
            default { 
                Write-Warning "Unbekannter Pre-Release-Typ: $prereleaseType. Verwende 100 als Basis."
                100 
            }
        }
        
        # Konvertiere Pre-Release-Nummer in Revision
        $revision = $revisionBase + $prereleaseNumber
        
        # Stelle sicher, dass Revision nicht zu groß wird (max 65534 für WiX)
        if ($revision -gt 65534) {
            Write-Warning "Revision $revision überschreitet WiX-Maximum (65534). Verwende 65534."
            $revision = 65534
        }
        
        # Ersetze die Revision in der Version
        $parts = $baseVersion.Split('.')
        $parts[3] = $revision.ToString()
        
        $wixVersion = $parts -join '.'
        Write-Host "  Pre-Release erkannt: $TagVersion → $wixVersion ($prereleaseType.$prereleaseNumber → Revision $revision)" -ForegroundColor Yellow
        return $wixVersion
    }
    
    # Normale Version (kein Pre-Release)
    $parts = $version.Split('.')
    if ($parts.Count -eq 3) {
        return "$version.0"
    } elseif ($parts.Count -eq 4) {
        return $version
    } else {
        Write-Warning "Ungültiges Versionsformat: $version"
        return $null
    }
}

function GetVersionSortKey {
    param([string]$Version)
    
    $parts = $Version.Split('.')
    if ($parts.Count -ge 4) {
        return [int]$parts[0] * 1000000 + 
               [int]$parts[1] * 10000 + 
               [int]$parts[2] * 1000 + 
               [int]$parts[3]
    } elseif ($parts.Count -eq 3) {
        return [int]$parts[0] * 1000000 + 
               [int]$parts[1] * 10000 + 
               [int]$parts[2] * 1000
    }
    return 0
}

function GetBaseVersion {
    param([string]$TagVersion)
    
    # Entferne 'v' Präfix
    $version = $TagVersion.TrimStart('v')
    
    # Prüfe ob es ein Pre-Release-Tag ist
    if ($version -match '^(\d+\.\d+\.\d+(?:\.\d+)?)-([a-zA-Z]+)\.(\d+)$') {
        $baseVersion = $matches[1]
        # Stelle sicher, dass die Basis-Version 4 Teile hat
        $parts = $baseVersion.Split('.')
        if ($parts.Count -eq 3) {
            return "$baseVersion.0"
        }
        return $baseVersion
    }
    
    # Normale Version (kein Pre-Release)
    $parts = $version.Split('.')
    if ($parts.Count -eq 3) {
        return "$version.0"
    } elseif ($parts.Count -eq 4) {
        return $version
    }
    return $null
}

try {
    # Prüfe ob Git verfügbar ist
    $gitVersion = git --version 2>&1
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Git ist nicht verfügbar oder nicht im PATH"
        exit 1
    }

    # Hole alle Tags (inkl. Pre-Release-Tags)
    # Unterstützt: v1.2.3, 1.2.3, v1.2.3.4, 1.2.3.4
    # sowie: v2.0.0.0-alpha.0, v2.0.0.0-beta.1, v2.0.0.0-rc.0, v2.0.0.0-RC.0, v2.0.0.0-dev.0, v2.0.0.0-snapshot.0
    $allTags = git tag -l 2>&1
    $tags = $allTags | Where-Object { 
        # Production-Versionen: v1.2.3 oder v1.2.3.4
        $_ -match '^v?\d+\.\d+\.\d+(\.\d+)?$' -or
        # Pre-Release-Versionen: v1.2.3-alpha.0, v1.2.3-beta.1, v1.2.3-RC.0, etc. (Groß- und Kleinbuchstaben)
        $_ -match '^v?\d+\.\d+\.\d+(\.\d+)?-[a-zA-Z]+\.\d+$'
    }
    
    if ($tags.Count -eq 0) {
        Write-Warning "Keine Version-Tags gefunden. Verwende Fallback-Version 1.0.0.0"
        $version = "1.0.0.0"
    } else {
        # Trenne Production- und Pre-Release-Tags
        $productionTags = @()
        $prereleaseTags = @()
        
        foreach ($tag in $tags) {
            $versionWithoutPrefix = $tag.TrimStart('v')
            if ($versionWithoutPrefix -match '^(\d+\.\d+\.\d+(?:\.\d+)?)-([a-zA-Z]+)\.(\d+)$') {
                $prereleaseTags += $tag
            } else {
                $productionTags += $tag
            }
        }
        
        # Finde die höchste Production-Version
        $highestProductionVersion = $null
        $highestProductionTag = $null
        $highestProductionSortKey = 0
        
        foreach ($tag in $productionTags) {
            $wixVersion = ConvertToWixVersion $tag
            if ($wixVersion -ne $null) {
                $sortKey = GetVersionSortKey $wixVersion
                if ($sortKey -gt $highestProductionSortKey) {
                    $highestProductionSortKey = $sortKey
                    $highestProductionVersion = $wixVersion
                    $highestProductionTag = $tag
                }
            }
        }
        
        # Finde die höchste Pre-Release-Version
        $highestPrereleaseVersion = $null
        $highestPrereleaseTag = $null
        $highestPrereleaseSortKey = 0
        $highestPrereleaseBaseVersion = $null
        
        foreach ($tag in $prereleaseTags) {
            $wixVersion = ConvertToWixVersion $tag
            if ($wixVersion -ne $null) {
                $sortKey = GetVersionSortKey $wixVersion
                if ($sortKey -gt $highestPrereleaseSortKey) {
                    $highestPrereleaseSortKey = $sortKey
                    $highestPrereleaseVersion = $wixVersion
                    $highestPrereleaseTag = $tag
                    $highestPrereleaseBaseVersion = GetBaseVersion $tag
                }
            }
        }
        
        # Entscheide: Pre-Release nur verwenden, wenn Basis höher als Production
        if ($highestProductionVersion -ne $null -and $highestPrereleaseVersion -ne $null) {
            $productionBaseSortKey = GetVersionSortKey $highestProductionVersion
            $prereleaseBaseSortKey = GetVersionSortKey $highestPrereleaseBaseVersion
            
            if ($prereleaseBaseSortKey -gt $productionBaseSortKey) {
                # Pre-Release-Basis ist höher → nimm Pre-Release
                $version = $highestPrereleaseVersion
                Write-Host "  Original Tag: $highestPrereleaseTag (Pre-Release, Basis höher als Production)" -ForegroundColor Cyan
            } else {
                # Production ist höher oder gleich → nimm Production (Production wird bei gleicher Basis bevorzugt)
                $version = $highestProductionVersion
                Write-Host "  Original Tag: $highestProductionTag (Production bevorzugt)" -ForegroundColor Cyan
            }
        } elseif ($highestProductionVersion -ne $null) {
            # Nur Production vorhanden
            $version = $highestProductionVersion
            Write-Host "  Original Tag: $highestProductionTag" -ForegroundColor Cyan
        } elseif ($highestPrereleaseVersion -ne $null) {
            # Nur Pre-Release vorhanden
            $version = $highestPrereleaseVersion
            Write-Host "  Original Tag: $highestPrereleaseTag (Pre-Release, keine Production vorhanden)" -ForegroundColor Cyan
        } else {
            Write-Warning "Keine gültigen Version-Tags gefunden. Verwende Fallback-Version 1.0.0.0"
            $version = "1.0.0.0"
        }
    }
    
    Write-Host "Gefundene Version aus Git-Tags: $version" -ForegroundColor Green
    
    # Schreibe Version in Datei (für build.bat)
    # Verwende UTF8 ohne BOM und stelle sicher, dass es ein String ist
    $outputPath = Join-Path $PSScriptRoot $OutputFile
    $versionString = $version.ToString().Trim()
    
    # Schreibe Version ohne Zeilenumbrüche (nur die Version, nichts anderes)
    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    [System.IO.File]::WriteAllText($outputPath, $versionString, $utf8NoBom)
    
    Write-Host "  Version geschrieben nach: $outputPath" -ForegroundColor Cyan
    
    # Gib Version auch als Output zurück (für direkte Verwendung)
    Write-Output $versionString
    
} catch {
    Write-Error "Fehler beim Extrahieren der Version: $_"
    exit 1
} finally {
    Pop-Location
}
