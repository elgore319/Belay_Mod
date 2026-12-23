# Crew Dev Tools installer (team only). Copies CrewDevTools.dll from this folder into
# BepInEx\plugins\CrewDevTools next to Crew. Started by "Install Crew Dev Tools.bat" / "Uninstall Crew Dev Tools.bat".
# Not part of Crew releases. Works with Windows PowerShell 5.1.
param(
    [switch]$Uninstall,
    [string]$GameDir = ""
)

$ErrorActionPreference = "Stop"
$AppId   = "3195790"
$GameExe = "White Knuckle.exe"
$Here    = Split-Path -Parent $MyInvocation.MyCommand.Path
$Dll     = Join-Path $Here "CrewDevTools.dll"

function Say($msg, $color = "Gray") { Write-Host $msg -ForegroundColor $color }

function Test-GameDir($dir) {
    return ($dir -and (Test-Path -LiteralPath (Join-Path $dir $GameExe)))
}

function Get-SteamRoots {
    $roots = @()
    foreach ($key in @("HKCU:\Software\Valve\Steam", "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam", "HKLM:\SOFTWARE\Valve\Steam")) {
        try {
            $p = Get-ItemProperty -Path $key -ErrorAction Stop
            foreach ($name in @("SteamPath", "InstallPath")) {
                if ($p.$name) { $roots += ($p.$name -replace "/", "\") }
            }
        } catch { }
    }
    $roots += "${env:ProgramFiles(x86)}\Steam"
    return $roots | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -Unique
}

function Get-SteamLibraries {
    $libs = @()
    foreach ($root in Get-SteamRoots) {
        $libs += $root
        $vdf = Join-Path $root "steamapps\libraryfolders.vdf"
        if (Test-Path -LiteralPath $vdf) {
            foreach ($line in Get-Content -LiteralPath $vdf) {
                if ($line -match '^\s*"path"\s*"(.+)"\s*$') {
                    $libs += ($Matches[1] -replace '\\\\', '\')
                }
            }
        }
    }
    # Common spots on other drives, in case Steam's registry entry is missing.
    foreach ($drive in [System.IO.DriveInfo]::GetDrives()) {
        if ($drive.DriveType -eq "Fixed" -and $drive.IsReady) {
            $libs += (Join-Path $drive.RootDirectory.FullName "SteamLibrary")
            $libs += (Join-Path $drive.RootDirectory.FullName "Steam")
        }
    }
    return $libs | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -Unique
}

function Find-GameDir {
    foreach ($lib in Get-SteamLibraries) {
        $manifest = Join-Path $lib "steamapps\appmanifest_$AppId.acf"
        if (Test-Path -LiteralPath $manifest) {
            $installdir = "White Knuckle"
            foreach ($line in Get-Content -LiteralPath $manifest) {
                if ($line -match '^\s*"installdir"\s*"(.+)"\s*$') { $installdir = $Matches[1] }
            }
            $dir = Join-Path $lib "steamapps\common\$installdir"
            if (Test-GameDir $dir) { return $dir }
        }
        $dir = Join-Path $lib "steamapps\common\White Knuckle"
        if (Test-GameDir $dir) { return $dir }
    }
    return $null
}

function Ask-GameDir {
    Say ""
    Say "I couldn't find White Knuckle automatically." "Yellow"
    Say "In Steam: right-click White Knuckle > Manage > Browse local files, then copy that folder's path."
    while ($true) {
        $dir = (Read-Host "Paste the game folder path here (or leave empty to cancel)").Trim('"', ' ')
        if (-not $dir) { return $null }
        if (Test-GameDir $dir) { return $dir }
        Say "That folder doesn't have $GameExe in it. Try again." "Yellow"
    }
}

if (-not (Test-GameDir $GameDir)) { $GameDir = Find-GameDir }
if (-not $GameDir) { $GameDir = Ask-GameDir }
if (-not $GameDir) { Say "Cancelled." "Yellow"; exit 1 }
Say "White Knuckle: $GameDir"

$plugins = Join-Path $GameDir "BepInEx\plugins"
$target  = Join-Path $plugins "CrewDevTools"

if (Get-Process -Name "White Knuckle" -ErrorAction SilentlyContinue) {
    Say "Close White Knuckle first, then run this again." "Red"
    exit 1
}

if ($Uninstall) {
    if (Test-Path -LiteralPath $target) {
        Remove-Item -LiteralPath $target -Recurse -Force
        Say "Crew Dev Tools removed." "Green"
    } else {
        Say "Crew Dev Tools wasn't installed."
    }
    exit 0
}

if (-not (Test-Path -LiteralPath (Join-Path $plugins "Belay\Belay.dll"))) {
    Say "Crew isn't installed in this game (BepInEx\plugins\Belay\Belay.dll is missing). Install Crew first." "Red"
    exit 1
}
if (-not (Test-Path -LiteralPath $Dll)) {
    Say "CrewDevTools.dll isn't next to this installer." "Red"
    exit 1
}

New-Item -ItemType Directory -Force -Path $target | Out-Null
Copy-Item -LiteralPath $Dll -Destination (Join-Path $target "CrewDevTools.dll") -Force
Say "Crew Dev Tools installed to $target" "Green"
Say "Start the game and tick 'Dev menu' at the bottom left of the main menu, then press Ctrl + Shift + F9."
