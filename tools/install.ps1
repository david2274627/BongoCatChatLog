# BongoCatChatLog installer (Windows PowerShell 5.1+). ASCII only on purpose:
# PowerShell 5.1 reads BOM-less UTF-8 scripts in the system code page, which breaks non-ASCII strings.
#
# Usage (close Bongo Cat first):
#   powershell -ExecutionPolicy Bypass -File .\install.ps1
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Game "D:\...\BongoCat" -Peak "D:\...\PEAK" -Plugin ".\BongoCatChatLog.dll"
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall
#
# Bongo Cat (Unity 6000.2.8) ships a stripped mscorlib, which makes BepInEx crash on start.
# This copies the full Windows class libraries from another Unity 6 / Windows / Mono game (PEAK)
# into BepInEx\unstripped_corlib and points doorstop at them. PEAK must be installed separately.
#
# -Uninstall clears dll_search_path_override in doorstop_config.ini and renames winhttp.dll to
# winhttp.dll.off, so the game starts exactly as without BepInEx. Files are left in place;
# run the installer again to turn everything back on.
param(
    [string]$Game = "",
    [string]$Peak = "",
    [string]$Plugin = (Join-Path $PSScriptRoot "BongoCatChatLog.dll"),
    [switch]$Uninstall
)
$ErrorActionPreference = "Stop"

function Fail([string]$msg) {
    Write-Host ""
    Write-Host "ERROR: $msg" -ForegroundColor Red
    Write-Host ""
    exit 1
}

# All "steamapps\common" folders of every Steam library on this PC.
function Get-SteamCommonDirs {
    $dirs = New-Object System.Collections.Generic.List[string]
    $roots = @()
    foreach ($key in "HKCU:\Software\Valve\Steam", "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam") {
        $p = Get-ItemProperty $key -ErrorAction SilentlyContinue
        if ($p.SteamPath) { $roots += $p.SteamPath }
        if ($p.InstallPath) { $roots += $p.InstallPath }
    }
    $roots += "C:\Program Files (x86)\Steam"
    foreach ($r in $roots) {
        $vdf = Join-Path $r "steamapps\libraryfolders.vdf"
        if (Test-Path $vdf) {
            foreach ($m in [regex]::Matches([System.IO.File]::ReadAllText($vdf), '"path"\s+"([^"]+)"')) {
                $dirs.Add((Join-Path ($m.Groups[1].Value -replace '\\\\', '\') "steamapps\common"))
            }
        }
        $dirs.Add((Join-Path $r "steamapps\common"))
    }
    $dirs.Add("D:\Game\SteamLibrary\steamapps\common")
    return $dirs | Sort-Object -Unique | Where-Object { Test-Path $_ }
}

function Find-SteamGame([string]$folder, [string]$exe) {
    foreach ($d in Get-SteamCommonDirs) {
        $g = Join-Path $d $folder
        if (Test-Path (Join-Path $g $exe)) { return $g }
    }
    return ""
}

if (Get-Process -Name BongoCat -ErrorAction SilentlyContinue) {
    Fail "Please close Bongo Cat first."
}

# ---------- Bongo Cat ----------
if (-not $Game) { $Game = Find-SteamGame "BongoCat" "BongoCat.exe" }
if (-not $Game -or -not (Test-Path (Join-Path $Game "BongoCat.exe"))) {
    Fail ("BongoCat.exe not found" + $(if ($Game) { " in: $Game" } else { " in any Steam library." }) +
          "`n       Pass the game folder:  -Game `"D:\...\steamapps\common\BongoCat`"")
}
$ini = Join-Path $Game "doorstop_config.ini"
if (-not (Test-Path $ini)) {
    Fail ("doorstop_config.ini not found in: $Game`n" +
          "       Install BepInEx 5 x64 first: extract BepInEx_win_x64_5.4.23.x.zip next to BongoCat.exe,`n" +
          "       start the game once, close it, then run this script again.")
}
Write-Host "Bongo Cat: $Game"

function Set-SearchPathOverride([string]$value) {
    $text = [System.IO.File]::ReadAllText($ini)
    if (-not [regex]::IsMatch($text, '(?m)^dll_search_path_override\s*=')) {
        Fail "doorstop_config.ini has no 'dll_search_path_override' line (unexpected BepInEx/doorstop version): $ini"
    }
    $text = [regex]::Replace($text, '(?m)^dll_search_path_override\s*=.*$', "dll_search_path_override = $value")
    [System.IO.File]::WriteAllText($ini, $text)
}

# ---------- Uninstall ----------
if ($Uninstall) {
    Set-SearchPathOverride ""
    Write-Host "[1/2] Cleared dll_search_path_override in doorstop_config.ini"

    $on = Join-Path $Game "winhttp.dll"
    $off = Join-Path $Game "winhttp.dll.off"
    if (Test-Path $on) {
        if (Test-Path $off) { Remove-Item $off -Force }
        Rename-Item $on "winhttp.dll.off"
        Write-Host "[2/2] Renamed winhttp.dll to winhttp.dll.off (BepInEx disabled)"
    } else {
        Write-Host "[2/2] winhttp.dll already disabled"
    }

    Write-Host ""
    Write-Host "Done. Bongo Cat will now start without BepInEx or any plugin."
    Write-Host "Left in place (delete by hand if you want them gone):"
    Write-Host "  $(Join-Path $Game 'BepInEx\unstripped_corlib')"
    Write-Host "  $(Join-Path $Game 'BepInEx\plugins\BongoCatChatLog.dll')"
    Write-Host "Run this script again without -Uninstall to turn it back on."
    exit 0
}

# ---------- PEAK (source of the full class libraries) ----------
if (-not $Peak) { $Peak = Find-SteamGame "PEAK" "PEAK.exe" }
$src = $null
if ($Peak) {
    $src = Get-ChildItem (Join-Path $Peak "*_Data\Managed") -Directory -ErrorAction SilentlyContinue |
           Where-Object { Test-Path (Join-Path $_.FullName "mscorlib.dll") } | Select-Object -First 1
}
if (-not $src) {
    $where = $(if ($Peak) { "in: $Peak" } else { "in any Steam library" })
    Fail ("PEAK was not found $where`n`n" +
          "       This installer needs the full (unstripped) Windows .NET class libraries, which Bongo Cat`n" +
          "       does not ship. They are copied from PEAK (Steam), a separate game you must install yourself.`n" +
          "       Any other Unity 6 / Windows / Mono game with the same Mono runtime also works.`n`n" +
          "       - Install PEAK from Steam, then run this script again, or`n" +
          "       - pass the folder explicitly:  -Peak `"D:\...\steamapps\common\PEAK`"`n" +
          "         (the folder that contains <Name>_Data\Managed\mscorlib.dll)")
}
Write-Host "Class libraries from: $($src.FullName)"

# 1. Full (unstripped) Windows class libraries
$corlib = Join-Path $Game "BepInEx\unstripped_corlib"
if (Test-Path $corlib) { Remove-Item $corlib -Recurse -Force }
New-Item -ItemType Directory -Path $corlib | Out-Null
$libs = "mscorlib","System","System.Core","System.Xml","System.Xml.Linq","System.Configuration",
        "System.Data","System.Numerics","System.Runtime.Serialization","System.Drawing","Mono.Security","netstandard",
        # Newtonsoft.Json 13.0.2 in the game is stripped too; with the full System.dll its JObject fails
        # VTable setup (TypeLoadException) and lobby creation/invites break. PEAK ships the same 13.0.2 unstripped.
        "Newtonsoft.Json"
foreach ($l in $libs) {
    $f = Join-Path $src.FullName "$l.dll"
    if (Test-Path $f) { Copy-Item $f $corlib } else { Write-Warning "Missing in source, skipped: $l.dll" }
}
Write-Host "[1/4] Copied full class libraries to $corlib"

# 2. doorstop config
Set-SearchPathOverride "BepInEx\unstripped_corlib"
Write-Host "[2/4] Updated doorstop_config.ini"

# 3. Re-enable BepInEx if winhttp.dll was renamed
$off = Join-Path $Game "winhttp.dll.off"
if ((Test-Path $off) -and -not (Test-Path (Join-Path $Game "winhttp.dll"))) {
    Rename-Item $off "winhttp.dll"
    Write-Host "[3/4] Re-enabled winhttp.dll"
} elseif (Test-Path (Join-Path $Game "winhttp.dll")) {
    Write-Host "[3/4] winhttp.dll already enabled"
} else {
    Write-Warning "[3/4] winhttp.dll not found: BepInEx is not installed in $Game"
}

# 4. Install plugin
$plugins = Join-Path $Game "BepInEx\plugins"
New-Item -ItemType Directory -Path $plugins -Force | Out-Null
if (Test-Path $Plugin) {
    Copy-Item $Plugin $plugins -Force
    Write-Host "[4/4] Installed plugin to $plugins"
} else {
    Write-Warning "Plugin not found: $Plugin (BepInEx fix done, plugin skipped)"
}

Write-Host ""
Write-Host "Done. Start the game, then check BepInEx\LogOutput.log. Join a multiplayer room and press F8."
Write-Host "To disable all mods again: powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall"
