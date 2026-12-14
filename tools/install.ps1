# BongoCatChatLog installer (Windows PowerShell 5.1+). ASCII only on purpose:
# PowerShell 5.1 reads BOM-less UTF-8 scripts in the system code page, which breaks non-ASCII strings.
#
# Usage (close Bongo Cat first):
#   powershell -ExecutionPolicy Bypass -File .\install.ps1
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Game "D:\...\BongoCat" -Peak "D:\...\PEAK" -Plugin ".\BongoCatChatLog.dll"
#
# Bongo Cat (Unity 6000.2.8) ships a stripped mscorlib, which makes BepInEx crash on start.
# This copies the full Windows class libraries from another Unity 6 / Windows / Mono game (PEAK)
# into BepInEx\unstripped_corlib and points doorstop at them.
param(
    [string]$Game = "D:\Game\SteamLibrary\steamapps\common\BongoCat",
    [string]$Peak = "D:\Game\SteamLibrary\steamapps\common\PEAK",
    [string]$Plugin = (Join-Path $PSScriptRoot "BongoCatChatLog.dll")
)
$ErrorActionPreference = "Stop"

if (Get-Process -Name BongoCat -ErrorAction SilentlyContinue) {
    throw "Please close Bongo Cat first."
}
if (-not (Test-Path (Join-Path $Game "BongoCat.exe"))) { throw "BongoCat.exe not found in: $Game" }
$src = Get-ChildItem (Join-Path $Peak "*_Data\Managed") -Directory -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $src) { throw "Managed folder not found in: $Peak" }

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
$ini = Join-Path $Game "doorstop_config.ini"
$text = [System.IO.File]::ReadAllText($ini)
$text = [regex]::Replace($text, '(?m)^dll_search_path_override\s*=.*$', 'dll_search_path_override = BepInEx\unstripped_corlib')
[System.IO.File]::WriteAllText($ini, $text)
Write-Host "[2/4] Updated doorstop_config.ini"

# 3. Re-enable BepInEx if winhttp.dll was renamed
$off = Join-Path $Game "winhttp.dll.off"
if ((Test-Path $off) -and -not (Test-Path (Join-Path $Game "winhttp.dll"))) {
    Rename-Item $off "winhttp.dll"
    Write-Host "[3/4] Re-enabled winhttp.dll"
} else {
    Write-Host "[3/4] winhttp.dll already enabled"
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
Write-Host "To disable all mods: rename winhttp.dll to winhttp.dll.off"
