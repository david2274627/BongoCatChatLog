# BongoCatChatLog — notes for Claude Code

**Before starting any work, read `HANDOFF.md` in the repo root** (local file, not committed; listed in
`.git/info/exclude`). Do only what its "current task" section says, and write the report there.

BepInEx 5 plugin for Steam **Bongo Cat** (Irox Games, Unity 6000.2.8, Mono) that keeps multiplayer
chat in a scrollable uGUI window (F9). Spec and product questions are discussed in the Claude project
thread; this repo is where implementation happens. Reply to the user in Traditional Chinese.

## Hard rules
- **Read-only plugin.** Never modify game values, Bongo Count, drops/timers, items, inventory or network
  messages. Only observe chat (lobby chat channel 3) and draw UI / write local text logs.
  There are exactly **two exceptions** (decided by the user), nothing else:
  (a) v0.4.0 type-to-send: only the chat text the user typed in the plugin window, sent through the game's own
  `SteamMultiplayer.SendSpeech`;
  (b) `[Network] AutoRejoin` (v0.2.1): may only **join** a lobby through the game's own join path
  (`LobbyData.Join(lobby, callback)`, same as the friend list's "Join"), plus read-only lookups
  (`LobbyData.RequestData`, `SteamFriends.GetFriendGamePlayed`, `SteamMatchmaking.GetLobbyOwner`).
  Never create lobbies, invite, leave, send chat, or set lobby/member data. Harmony patches on the game's lobby
  flow are prefixes/postfixes that only log or note "voluntary leave"; they never change arguments or skip the original.
- `tools/install.ps1` must stay **ASCII-only** (Windows PowerShell 5.1 reads BOM-less UTF-8 as Big5 and
  fails to parse Chinese strings). Same trap for editing: do not round-trip UTF-8 source files through
  `Get-Content`/`Set-Content` in PowerShell 5.1.
- Do not commit any third-party DLL (game or other games' class libraries). `tools/corlib/*.dll` is ignored.
- **Never name any other game** in committed content (code, comments, README, CLAUDE.md, commit messages,
  PR text). Say "the full class libraries shipped with another Unity 6000.x / Windows / Mono game".
  Taking reusable files from other games on the local PC is fine. A local word list
  `.git/info/forbidden-words` plus local `pre-commit` / `commit-msg` hooks enforce this; add the name of
  any other game you use locally to that list (never to a committed file).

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
  `LobbyData.Current` (static field): `IsValid`, `SteamId`, `MemberCount`, `MaxMembers`, `Members`.
- Raw room messages: `SteamTools.Events.OnLobbyChatMsg` (Heathen.Steamworks, static event,
  `SteamLobbyChatMsgDelegate(LobbyChatMsg)`); `LobbyChatMsg` has `lobby`, `sender` (UserData), `data` (byte[]),
  `Message` (string JSON `{Channel, Message}`). The game's `SteamMultiplayer.OnLobbyChatMsg` switches on
  Channel 2..8 (2 = taps, 3 = chat, ...). The debug log subscribes read-only; channel 3 content is not logged.
  `Events.OnLobbyChatUpdate` (join/leave) exists for v0.3.0.
- **`SteamTools.Events.Init` is `[RuntimeInitializeOnLoadMethod]` and sets every static event (OnLobbyChatMsg,
  OnSteamServersDisconnected, OnLobbyChatUpdate, ...) to null after the first scene loads.** The plugin starts
  earlier, so subscribe only once `SteamMultiplayer.Instance` exists; `DebugLog` also re-checks the backing
  fields by reflection every 2 s and re-subscribes (logs `[WARN]`) if cleared.
- Disconnect-related events: `OnSteamServersDisconnected(EResult)`, `OnSteamServersConnected()`,
  `OnSteamServerConnectFailure(EResult, bool retrying)`, `OnLobbyChatUpdate(LobbyData, UserData, EChatMemberStateChange)`,
  `OnAskedToLeaveLobby(LobbyData)`, `OnLobbyEnterFailed(LobbyData, EChatRoomEnterResponse)`. Game methods (private):
  `MultiplayerLobby.AskedToLeave/OnLobbyEntered(LobbyData)`, `LastLobbyJoin.RejoinCurrentLobby()`.
- Game's own rejoin (`LastLobbyJoin`): on self `Disconnected(4)` it calls `RejoinCurrentLobby()` = `Current.Leave()` +
  `RequestData()`, then `OnLastLobbyInfoReceived` -> static `LobbyData.Join`. On `OnLobbyEnterFailed` it clears the
  rejoin and `PlayerPrefs.DeleteKey("LAST_LOBBY")` — **no retry, no message**. `OnSteamServersConnected` -> `OnReconnect`.
  Private `_awaitingLobbyData` = its rejoin is still waiting for lobby data.
- Leave/join entry points: `LeaveLobby.Leave()` (leave button), `BattleRoyale.EliminateSelf/BattleWon` (mode ends ->
  `Leave()`), `FriendListEntry.Join()`, `JoinRequestJoiner.OnJoinRequest`, `LobbyIdJoin.JoinLobby/TryJoinRandom`,
  `DiscordManager.JoinLobby` (static), `CommandLineJoiner`, `MultiplayerLobby.Create()`.
  `MultiplayerLobby.OnLobbyEntered` leaves again if `KickListContains(Me)` or `IsClosedLobby`.
- Heathen's `OnLobbyDataUpdate` does not pass `m_bSuccess`; to learn whether a lobby still exists, register
  `Steamworks.Callback<LobbyDataUpdate_t>` (success = 0 -> gone). Friends' lobby: `SteamFriends.GetFriendGamePlayed`
  -> `FriendGameInfo_t.m_steamIDLobby` / `m_gameID.AppID()`.
- Main cat: `BongoCat.MainCat.Instance` (public static). The cat is UI: `MainCat._draggable` (`BongoCat.Draggable`)
  holds `_rectTransform`; convert its world corners with `RectTransformUtility.WorldToScreenPoint`.
- Transparent window click-through: `TransparentWindow.MouseOnObject()` uses `EventSystem.RaycastAll`,
  so a uGUI Canvas + GraphicRaycaster is clickable automatically.
- Keys the game already uses (do not use for the plugin): F1, F2, F3, F4, F6, **F8**
  (`MainScreenSetting.Update` -> `ToggleForward()` moves the window to the next monitor and resets other
  players' cat positions), F12 (Steam screenshot), Return, Escape, C, F, M, R, and Ctrl/Shift/Win combos.
  The plugin defaults to F9, migrates a saved F8 to F9 and warns in the log on conflicting keys.
  Full scan of `Input.GetKey*` in Assembly-CSharp (v0.2.0): F1-F4, F6, F8, F12, C, F, M, R, Esc, Return,
  Shift (inventory), and Ctrl/Cmd only in `ScreenshotHelper.IsCopyModifierHeld` (Ctrl+C). F10 is unused,
  so the debug panel key Ctrl+F10 does not conflict.

## Stripping (important)
The game build is heavily stripped:
- `UnityEngine.IMGUIModule`: no `GUILayout`, no `GUI.Window` -> **IMGUI/OnGUI cannot be used**; UI is uGUI.
- Some setters are gone, e.g. `RectTransform.offsetMin/offsetMax` (use `sizeDelta` + `anchoredPosition`).
- Compile against the game's own `BongoCat_Data/Managed` DLLs: a successful build proves the API exists.
- `mscorlib/System/System.Core` are stripped -> BepInEx preloader crashes (`Doorstop.Entrypoint:Start`).
  Fix: `dll_search_path_override = BepInEx\unstripped_corlib` with the **Windows** full class libraries
  shipped with another Unity 6000.x / Windows / Mono game (same Mono runtime, same `mono_corlib_version`
  1A5E0066-58DC-428A-B21C-0AD6CDAE2789).
  The unity.bepinex.dev `6000.2.8.zip` corlib is a **Linux** build (`System.Native` errors) — do not use.
- With the full BCL, the game's stripped `Newtonsoft.Json` 13.0.2 fails (`TypeLoadException: VTable setup
  of type Newtonsoft.Json.Linq.JObject failed`), breaking lobby creation/invites. Copying a full
  Newtonsoft.Json 13.0.x (same AssemblyVersion 13.0.0.0, > 600 KB) into `unstripped_corlib` fixes it:
  **verified on 2026-12-14 (v0.1.1) — lobby creation and friend invites work again.**
- `Application.unityVersion` is stripped (compile error); read `UnityPlayer.dll`'s FileVersion instead.
- `Vector2Int` `==`/`!=` operators are stripped (compile error); compare the ints.
- Emoji do not render in uGUI `Text` even with OS-font fallbacks (user saw only the number) — no emoji in UI.
- **Screen size at plugin Awake is 304x201**, then 2560x1440 (briefly 2576x1479) a few seconds later. Never clamp
  or save layout based on `Screen.width/height` during startup: the plugin waits until the size is unchanged for 1 s,
  clamps without saving, and saves only cached values set by user actions (never reads UI on quit).
- uGUI `Text` has no `<noparse>`: user text is escaped by turning `<` into `<<color=#00000000></color>`
  (`ChatFormat.Escape`), so it never forms a tag and needs no extra glyph.
- `Application.logMessageReceived` is stripped, so Unity logs do not reach `BepInEx/LogOutput.log`;
  read `%USERPROFILE%\AppData\LocalLow\Irox Games\BongoCat\Player.log` for game errors (`[Multiplayer]` lines).

## Source layout
- `Plugin.cs`: config, chat hook, entries, unread count, layout cache + saving (debounced 0.5 s, `[LAYOUT]` log),
  badge-follows-cat, fake messages, diagnostics.
  `SteamEvents.cs`: read-only `SteamTools.Events` subscriptions (re-checked every 2 s) + `Callback<LobbyDataUpdate_t>`,
  forwarded to `DebugLog` and `AutoRejoin`. `NetPatches.cs`: prefixes/postfixes on the game's lobby flow (log, voluntary
  leave, user join, kick list). `AutoRejoin.cs`: rejoin state machine (`[REJOIN]` log + gray chat notices).
  `RejoinPlanner.cs`: pure decision functions (start conditions, room choice, backoff, rate limit) used by self tests 8-9.
  `RepeatMerger.cs`: pure run tracking for repeated messages (self test 10). A repeat only bumps the count and updates
  its window line; ChatHistory gets the first line at once and one `[start ~ end] ... （共 N 次）` line when the run ends
  (gap > `MergeRepeatSeconds`, room change, midnight, quit). Never write to disk per repeat.
  `SelfTest.cs`: one-click self test (partial of Plugin). `ChatWindow.cs`: chat window, title-bar A-/A+/opacity
  slider, auto-fade (CanvasGroup), unread badge. `ChatFormat.cs`: name colors + escaping. `DebugPanel.cs`:
  Ctrl+F10 panel (fake / diagnostics / self test). `DebugLog.cs`: `ChatLogDebug_yyyyMMdd.log`, per-channel stats. `LogCollector.cs`: archives `Player-prev.log`, "collect all logs".
  `UiKit.cs`: shared uGUI builders.
- Debug tools exist only with `[Debug] Enabled = true`. Fake messages go through `AddEntry`/`Append` only —
  never the game's Bus or `SendSpeech` — carry a `[TEST]` prefix and are never written to ChatHistory.

## install.ps1
- Source of the 13 class libraries, in order: `-CorlibSource <folder>` (stop with the reason if it fails
  validation) -> `corlib\` or `tools\corlib\` next to the script -> generic scan of every Steam library's
  `steamapps\common\*\*_Data\Managed` (prefers the Unity version closest to Bongo Cat's). Prints the path used.
- Validation: mscorlib > 4 MB, no `System.Native` string (Linux build), same corlib-version GUID as the
  game's own mscorlib, all 13 DLLs present, Newtonsoft.Json 13.0.x and > 600 KB.
- `-Uninstall` clears `dll_search_path_override` and renames `winhttp.dll` -> `winhttp.dll.off` (files kept).

## Build
```
dotnet build -c Release -p:GameDir="D:\Game\SteamLibrary\steamapps\common\BongoCat"
```
Output `bin/Release/net472/BongoCatChatLog.dll` -> `BepInEx/plugins/`.
The user's PC has no .NET SDK, only VS Build Tools 18: compile with
`...\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe -noconfig -nostdlib+ -target:library -langversion:latest`
referencing `BepInEx\unstripped_corlib\{mscorlib,System,System.Core,netstandard}.dll`, `BepInEx\core\{BepInEx,0Harmony}.dll`
and the same `Managed` DLLs as the csproj.
User's machine: game at `D:\Game\SteamLibrary\steamapps\common\BongoCat`, BepInEx 5.4.23.6.

## Manual test checklist
1. Game starts, skins/count load (no `TypeLoadException` / `System.Native` in Player.log).
2. `LogOutput.log` shows `已掛上聊天事件`.
3. Create lobby -> friends see invite; Player.log has a single `[Multiplayer] Lobby created`.
4. Chat in a room: own + others' messages appear once; scroll-up pauses auto-follow; click copies;
   drag/resize work; F9 toggles.
5. Pressing F9 does not move other players' cats.
6. An old config with `ToggleKey = F8` is changed to F9 on start (log line in `LogOutput.log`).
7. install.ps1 refuses a source with a Linux or stripped mscorlib.
8. Automatic search finds a usable source on this PC and prints the path it used.
9. `git grep -i -w -F -f .git/info/forbidden-words` finds nothing.
10. Debug (`[Debug] Enabled = true`): Ctrl+F10 toggles the panel; fake buttons add `[TEST]` lines locally
    (nothing in Player.log `[Multiplayer]`, no bubble); "加入房間 ×3" collapses to one line; diagnostics
    show corlib from `unstripped_corlib`, hook + patch active; `ChatLogDebug_*.log` has MSG lines without chat text.
11. Window position/size/visibility/font/opacity survive a restart; an off-screen window is pulled back.
12. Names colored per SteamID, own yellow, system gray; `<b>` text shows literally; copy gives plain text.
13. Hidden window + new chat -> badge "未讀 N" at the main cat's top-right; click badge or F9 opens and resets it.
14. Mouse away 3 s -> window fades to 0.3; mouse back -> full opacity at once; FadeDelaySeconds = 0 disables.
15. In a room: `ChatLogDebug` has `[MSG]` lines and a `[STAT]` line per minute; diagnostics "收到 N 則" grows.
16. Debug panel "自動測試" -> "全部執行": all 10 pass, test messages removed afterwards.
17. "收集所有 log" creates `BepInEx/logs/collect_<time>/` with the files listed in the README.
18. Layout: change values, quit normally, check the cfg; restart and compare `[LAYOUT] 套用後的實際值` with the cfg.
19. AutoRejoin: in a room, disable the network adapter ~30-60 s, re-enable -> `[REJOIN]` lines and gray notices;
    the plugin waits ~5 s for the game, then rejoins the old room or a room with the most old members.
    Pressing the game's leave button never triggers it. Diagnostics show the state; "取消自動重新加入" stops it.
20. After leaving a room, diagnostics "最近一分鐘統計" shows 「不在房間裡」.
21. Not in a room for 10+ min, then a Steam disconnect/reconnect -> no rejoin; `[REJOIN] 不啟動：斷線時不在房間裡`.
    Giving up, "取消自動重新加入" and the leave button clear the cached old room and members.
22. `AutoRejoin = false`, restart, disconnect 60-90 s in a room -> no plugin join; diagnostics 「AutoRejoin：關閉」;
    `[REJOIN]` only 「不啟動：AutoRejoin 已關閉」.
23. Same person repeats one sentence -> one window line with a growing count, unread does not grow; `ChatHistory` gets
    one line at the start and one summary line 5 min after the last repeat, or on leaving the room / quitting.
