# BongoCatChatLog installer (Windows PowerShell 5.1+). ASCII only on purpose:
# PowerShell 5.1 reads BOM-less UTF-8 scripts in the system code page, which breaks non-ASCII strings.
#
# Usage (close Bongo Cat first):
#   powershell -ExecutionPolicy Bypass -File .\install.ps1
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -CorlibSource "D:\...\<SomeGame>_Data\Managed"
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Game "D:\...\BongoCat" -Plugin ".\BongoCatChatLog.dll"
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall
#
# Bongo Cat (Unity 6000.2.8) ships stripped .NET class libraries, which makes BepInEx crash on start.
# This copies the full (unstripped) Windows class libraries that ship with other Unity 6000.x /
# Windows / Mono games into BepInEx\unstripped_corlib and points doorstop at them.
# Nothing third-party is bundled; the files come from your own PC. Source, in this order:
#   1. -CorlibSource <folder>   any game's <Name>_Data\Managed folder (or a folder with the DLLs)
#   2. corlib\ or tools\corlib\ next to this script (DLLs you copied there yourself)
#   3. automatic search of every Steam library: steamapps\common\*\*_Data\Managed
# A source is used only if it passes Test-CorlibSource (full Windows build, same Mono corlib version,
# all DLLs present). Automatic search prefers the Unity version closest to Bongo Cat's.
#
# -Uninstall clears dll_search_path_override in doorstop_config.ini and renames winhttp.dll to
# winhttp.dll.off, so the game starts exactly as without BepInEx. Files are left in place;
# run the installer again to turn everything back on.
param(
    [string]$Game = "",
    [string]$CorlibSource = "",
    [string]$Plugin = (Join-Path $PSScriptRoot "BongoCatChatLog.dll"),
    [switch]$Uninstall
)
$ErrorActionPreference = "Stop"

# Full class libraries to copy. Newtonsoft.Json is included because the game's copy is stripped too:
# with the full System.dll its JObject fails VTable setup (TypeLoadException) and lobby creation and
# invites break. A full Newtonsoft.Json 13.0.x (AssemblyVersion 13.0.0.0) fixes it.
$Libs = "mscorlib","System","System.Core","System.Xml","System.Xml.Linq","System.Configuration",
        "System.Data","System.Numerics","System.Runtime.Serialization","System.Drawing","Mono.Security",
        "netstandard","Newtonsoft.Json"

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
    return $dirs | Sort-Object -Unique | Where-Object { Test-Path $_ }
}

function Find-BongoCat {
    foreach ($d in Get-SteamCommonDirs) {
        $g = Join-Path $d "BongoCat"
        if (Test-Path (Join-Path $g "BongoCat.exe")) { return $g }
    }
    return ""
}

function Test-BytesContain([byte[]]$bytes, [string]$needle) {
    $latin1 = [System.Text.Encoding]::GetEncoding(28591)
    $hay = $latin1.GetString($bytes)
    foreach ($enc in [System.Text.Encoding]::ASCII, [System.Text.Encoding]::Unicode) {
        if ($hay.IndexOf($latin1.GetString($enc.GetBytes($needle)), [System.StringComparison]::Ordinal) -ge 0) { return $true }
    }
    return $false
}

# GUID strings in a mscorlib.dll, minus the fixed COM ones. One of them is Mono's corlib version
# (mono_corlib_version); the runtime only works with a corlib that carries the same value.
function Get-CorlibIds([string]$path) {
    $s = [System.Text.Encoding]::Unicode.GetString([System.IO.File]::ReadAllBytes($path))
    return @([regex]::Matches($s, '[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}') |
             ForEach-Object { $_.Value } | Where-Object { $_ -notlike '*-C000-000000000046' } | Sort-Object -Unique)
}

# Unity version (e.g. 6000.2.8) of the game that owns a <Name>_Data\Managed folder, or "".
function Get-UnityVersion([string]$managed) {
    $root = Split-Path (Split-Path $managed -Parent) -Parent
    $up = Join-Path $root "UnityPlayer.dll"
    if (Test-Path $up) { return [string](Get-Item $up).VersionInfo.FileVersion }
    return ""
}

# Returns "" when $dir is a usable source, otherwise the reason it is not.
function Test-CorlibSource([string]$dir) {
    if (-not (Test-Path $dir -PathType Container)) { return "folder does not exist" }
    $missing = @($Libs | Where-Object { -not (Test-Path (Join-Path $dir "$_.dll")) })
    if ($missing.Count -gt 0) { return "missing: " + (($missing | ForEach-Object { "$_.dll" }) -join ", ") }

    $ms = Get-Item (Join-Path $dir "mscorlib.dll")
    if ($ms.Length -le 4MB) {
        return ("mscorlib.dll is only {0:N1} MB (must be > 4 MB): this is a stripped build" -f ($ms.Length / 1MB))
    }
    if (Test-BytesContain ([System.IO.File]::ReadAllBytes($ms.FullName)) "System.Native") {
        return "mscorlib.dll references System.Native: this is a Linux build, not Windows"
    }
    if ($script:GameCorlibIds.Count -gt 0) {
        $ids = Get-CorlibIds $ms.FullName
        $lack = @($script:GameCorlibIds | Where-Object { $ids -notcontains $_ })
        if ($lack.Count -gt 0) { return "mscorlib.dll is for a different Mono runtime (corlib version $($lack -join ', ') not found)" }
    }

    $nj = Get-Item (Join-Path $dir "Newtonsoft.Json.dll")
    $ver = $nj.VersionInfo.FileVersion
    if (-not $ver) { $ver = [System.Reflection.AssemblyName]::GetAssemblyName($nj.FullName).Version.ToString() }
    if ($ver -notmatch '^13\.0\.') { return "Newtonsoft.Json.dll is version $ver (need 13.0.x)" }
    if ($nj.Length -le 600KB) {
        return ("Newtonsoft.Json.dll is only {0:N0} KB (must be > 600 KB): this is a stripped build" -f ($nj.Length / 1KB))
    }
    return ""
}

if (Get-Process -Name BongoCat -ErrorAction SilentlyContinue) {
    Fail "Please close Bongo Cat first."
}

# ---------- Bongo Cat ----------
if (-not $Game) { $Game = Find-BongoCat }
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
$gameManaged = Get-ChildItem (Join-Path $Game "*_Data\Managed") -Directory -ErrorAction SilentlyContinue | Select-Object -First 1
$script:GameCorlibIds = @()
$GameUnity = ""
if ($gameManaged) {
    $GameUnity = Get-UnityVersion $gameManaged.FullName
    $gm = Join-Path $gameManaged.FullName "mscorlib.dll"
    if (Test-Path $gm) { $script:GameCorlibIds = Get-CorlibIds $gm }
}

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

# ---------- Source of the full class libraries ----------
$src = ""
if ($CorlibSource) {
    # 1. Folder given by the user: must pass, otherwise stop and say why.
    $why = Test-CorlibSource $CorlibSource
    if ($why) { Fail "-CorlibSource cannot be used: $CorlibSource`n       Reason: $why" }
    $src = $CorlibSource
    $how = "-CorlibSource"
}
if (-not $src) {
    # 2. DLLs the user copied next to this script.
    foreach ($d in (Join-Path $PSScriptRoot "corlib"), (Join-Path $PSScriptRoot "tools\corlib")) {
        if (-not (Test-Path $d)) { continue }
        $why = Test-CorlibSource $d
        if ($why) { Write-Warning "Skipped $d : $why" } else { $src = $d; $how = "local corlib folder"; break }
    }
}
if (-not $src) {
    # 3. Generic search of all installed Steam games (no game is named on purpose).
    #    Among the folders that pass, prefer the Unity version closest to Bongo Cat's:
    #    same major.minor first, then same major, then anything else; ties by path.
    Write-Host "Searching Steam libraries for full Unity/Mono class libraries..."
    $gameFull = (Resolve-Path $Game).Path.TrimEnd('\')
    $gameParts = $GameUnity.Split('.')
    $found = @()
    foreach ($common in Get-SteamCommonDirs) {
        foreach ($m in Get-ChildItem (Join-Path $common "*\*_Data\Managed") -Directory -ErrorAction SilentlyContinue) {
            if ($m.FullName.StartsWith($gameFull + "\", [System.StringComparison]::OrdinalIgnoreCase)) { continue }
            if (Test-CorlibSource $m.FullName) { continue }
            $u = Get-UnityVersion $m.FullName
            $p = $u.Split('.')
            $rank = 2
            if ($GameUnity -and $u -and $p[0] -eq $gameParts[0]) { $rank = $(if ($p[1] -eq $gameParts[1]) { 0 } else { 1 }) }
            $found += [pscustomobject]@{ Path = $m.FullName; Unity = $u; Rank = $rank }
        }
    }
    $best = $found | Sort-Object Rank, Path | Select-Object -First 1
    if ($best) {
        $src = $best.Path
        $how = "automatic search, Unity $($best.Unity), $($found.Count) usable source(s) found"
    }
}
if (-not $src) {
    Fail ("No usable full .NET class libraries were found.`n`n" +
          "       Bongo Cat ships stripped class libraries, so BepInEx needs full Windows versions of:`n" +
          "         " + (($Libs | ForEach-Object { "$_.dll" }) -join ", ") + "`n" +
          "       Requirements: mscorlib.dll > 4 MB, a Windows build (no 'System.Native') and the same`n" +
          "       Mono corlib version as Bongo Cat's own mscorlib.dll,`n" +
          "       Newtonsoft.Json.dll version 13.0.x and > 600 KB.`n`n" +
          "       Where to get them: another installed game made with Unity 6000.x for Windows using Mono`n" +
          "       (a <Name>_Data\Managed folder that contains all of the files above). Then either:`n" +
          "         - pass that folder:  -CorlibSource `"D:\...\<Name>_Data\Managed`"`n" +
          "         - or copy the DLLs into a 'corlib' folder next to this script.`n" +
          "       Do not use the Linux corlib zip from unity.bepinex.dev (System.Native errors).")
}
Write-Host "Class libraries from ($how): $src" -ForegroundColor Green

# 1. Full (unstripped) Windows class libraries
$corlib = Join-Path $Game "BepInEx\unstripped_corlib"
if (Test-Path $corlib) { Remove-Item $corlib -Recurse -Force }
New-Item -ItemType Directory -Path $corlib | Out-Null
foreach ($l in $Libs) { Copy-Item (Join-Path $src "$l.dll") $corlib }
Write-Host "[1/4] Copied $($Libs.Count) class libraries to $corlib"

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
Write-Host "Done. Start the game, then check BepInEx\LogOutput.log. Join a multiplayer room and press F9."
Write-Host "To disable all mods again: powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall"
