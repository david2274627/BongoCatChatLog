# BongoCatChatLog — notes for Claude Code

BepInEx 5 plugin for Steam **Bongo Cat** (Irox Games, Unity 6000.2.8, Mono) that keeps multiplayer
chat in a scrollable uGUI window (F8). Spec and product questions are discussed in the Claude project
thread; this repo is where implementation happens. Reply to the user in Traditional Chinese.

## Hard rules
- **Read-only plugin.** Never modify game values, Bongo Count, drops/timers, items, inventory or network
  messages. Only observe chat (lobby chat channel 3) and draw UI / write local text logs.
- `tools/install.ps1` must stay **ASCII-only** (Windows PowerShell 5.1 reads BOM-less UTF-8 as Big5 and
  fails to parse Chinese strings).
- Do not commit game DLLs or PEAK DLLs (copyrighted / third-party). Reference them from the user's install.

## Game internals (from decompiling Assembly-CSharp)
- Receive: `SteamMultiplayer.OnLobbyChatMsg` parses JSON `{Channel, Message}`; channel 3 = chat ->
  `SteamMultiplayer.OnChatReceived` (`Bus<string>`). The bus has a private
  `List<Action<CSteamID,string>> _globalCallbacks`; the plugin adds itself there by reflection.
- Send: `SteamMultiplayer.SendSpeech(text)` (Harmony postfix records own messages; Steam echoes them
  back, de-duplicated via a 10 s pending list).
- Why bubbles vanish: `Vfx.CatSpeech.DoShowSpeech` hides after `2s + 0.1s * length`; one bubble per cat,
  new message overwrites (`StopAllCoroutines`). No history in the game.
- Settings that matter: `SettingsManager.MuteChats`, `ChatLanguageFilter` (filtered own messages are
  not sent at all, only shown locally).
- Lobby: `MultiplayerLobby.Create/Invite`, `Steam.SteamRichPresence` sets `connect` rich presence.
- Transparent window click-through: `TransparentWindow.MouseOnObject()` uses `EventSystem.RaycastAll`,
  so a uGUI Canvas + GraphicRaycaster is clickable automatically.

## Stripping (important)
The game build is heavily stripped:
- `UnityEngine.IMGUIModule`: no `GUILayout`, no `GUI.Window` -> **IMGUI/OnGUI cannot be used**; UI is uGUI.
- Some setters are gone, e.g. `RectTransform.offsetMin/offsetMax` (use `sizeDelta` + `anchoredPosition`).
- Compile against the game's own `BongoCat_Data/Managed` DLLs: a successful build proves the API exists.
- `mscorlib/System/System.Core` are stripped -> BepInEx preloader crashes (`Doorstop.Entrypoint:Start`).
  Fix: `dll_search_path_override = BepInEx\unstripped_corlib` with **Windows** full BCL copied from PEAK
  (same Mono runtime, same `mono_corlib_version` 1A5E0066-58DC-428A-B21C-0AD6CDAE2789).
  The unity.bepinex.dev `6000.2.8.zip` corlib is a **Linux** build (`System.Native` errors) — do not use.
- With the full BCL, the game's stripped `Newtonsoft.Json` 13.0.2 fails (`TypeLoadException: VTable setup
  of type Newtonsoft.Json.Linq.JObject failed`), breaking lobby creation/invites. PEAK's unstripped
  Newtonsoft.Json 13.0.2 (same AssemblyVersion 13.0.0.0) is copied too.
- `Application.logMessageReceived` is stripped, so Unity logs do not reach `BepInEx/LogOutput.log`;
  read `%USERPROFILE%\AppData\LocalLow\Irox Games\BongoCat\Player.log` for game errors (`[Multiplayer]` lines).

## Build
```
dotnet build -c Release -p:GameDir="D:\Game\SteamLibrary\steamapps\common\BongoCat"
```
Output `bin/Release/net472/BongoCatChatLog.dll` -> `BepInEx/plugins/`.
The user's PC has no .NET SDK, only VS Build Tools 18: compile with
`...\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe -noconfig -nostdlib+ -target:library -langversion:latest`
referencing `BepInEx\unstripped_corlib\{mscorlib,System,System.Core,netstandard}.dll`, `BepInEx\core\{BepInEx,0Harmony}.dll`
and the same `Managed` DLLs as the csproj.
`tools/install.ps1` auto-detects Bongo Cat / PEAK from Steam `libraryfolders.vdf`; `-Uninstall` clears
`dll_search_path_override` and renames `winhttp.dll` -> `winhttp.dll.off` (files are kept).
User's machine: game at `D:\Game\SteamLibrary\steamapps\common\BongoCat`, PEAK at
`D:\Game\SteamLibrary\steamapps\common\PEAK`, BepInEx 5.4.23.6.

## Manual test checklist
1. Game starts, skins/count load (no `TypeLoadException` / `System.Native` in Player.log).
2. `LogOutput.log` shows `已掛上聊天事件`.
3. Create lobby -> friends see invite; Player.log has a single `[Multiplayer] Lobby created`.
4. Chat in a room: own + others' messages appear once; scroll-up pauses auto-follow; click copies;
   drag/resize work; F8 toggles.
