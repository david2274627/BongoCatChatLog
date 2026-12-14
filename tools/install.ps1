# Bongo Cat 聊天紀錄插件安裝腳本（Windows PowerShell）
# 用法：在 PowerShell 執行
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Game "D:\...\BongoCat" -Peak "D:\...\PEAK" -Plugin ".\BongoCatChatLog.dll"
#
# Bongo Cat (Unity 6000.2.8) 出貨時把 mscorlib 等系統函式庫精簡過，BepInEx 會一啟動就當掉。
# 這個腳本從同樣是 Unity 6 / Windows / Mono 的遊戲（例如 PEAK）複製完整版系統函式庫，
# 放到 BepInEx\unstripped_corlib，並設定 doorstop 優先讀取那裡。
param(
    [string]$Game = "D:\Game\SteamLibrary\steamapps\common\BongoCat",
    [string]$Peak = "D:\Game\SteamLibrary\steamapps\common\PEAK",
    [string]$Plugin = (Join-Path $PSScriptRoot "BongoCatChatLog.dll")
)
$ErrorActionPreference = "Stop"

if (Get-Process -Name BongoCat -ErrorAction SilentlyContinue) {
    throw "請先關閉 Bongo Cat 再執行。"
}
if (-not (Test-Path "$Game\BongoCat.exe")) { throw "找不到 $Game\BongoCat.exe" }
$src = Get-ChildItem "$Peak\*_Data\Managed" -Directory | Select-Object -First 1
if (-not $src) { throw "找不到 $Peak 的 Managed 資料夾" }

# 1. 完整版系統函式庫
$corlib = Join-Path $Game "BepInEx\unstripped_corlib"
if (Test-Path $corlib) { Remove-Item $corlib -Recurse -Force }
New-Item -ItemType Directory -Path $corlib | Out-Null
$libs = "mscorlib","System","System.Core","System.Xml","System.Xml.Linq","System.Configuration",
        "System.Data","System.Numerics","System.Runtime.Serialization","System.Drawing","Mono.Security","netstandard"
foreach ($l in $libs) {
    $f = Join-Path $src.FullName "$l.dll"
    if (Test-Path $f) { Copy-Item $f $corlib } else { Write-Warning "來源缺少 $l.dll（略過）" }
}
Write-Host "已複製完整版系統函式庫到 $corlib"

# 2. doorstop 設定
$ini = Join-Path $Game "doorstop_config.ini"
$text = Get-Content $ini -Raw -Encoding UTF8
$text = [regex]::Replace($text, '(?m)^dll_search_path_override\s*=.*$', 'dll_search_path_override = BepInEx\unstripped_corlib')
Set-Content $ini $text -Encoding UTF8 -NoNewline
Write-Host "已設定 doorstop_config.ini"

# 3. 啟用 BepInEx（若先前把 winhttp.dll 改名停用）
$off = Join-Path $Game "winhttp.dll.off"
if ((Test-Path $off) -and -not (Test-Path "$Game\winhttp.dll")) { Rename-Item $off "winhttp.dll"; Write-Host "已重新啟用 winhttp.dll" }

# 4. 安裝插件
$plugins = Join-Path $Game "BepInEx\plugins"
New-Item -ItemType Directory -Path $plugins -Force | Out-Null
if (Test-Path $Plugin) { Copy-Item $Plugin $plugins -Force; Write-Host "已安裝插件到 $plugins" }
else { Write-Warning "找不到插件 $Plugin，只完成 BepInEx 修正" }

Write-Host "`n完成。開遊戲後檢查 $Game\BepInEx\LogOutput.log，進多人房間按 F8。"
Write-Host "要停用：把 winhttp.dll 改名為 winhttp.dll.off"
