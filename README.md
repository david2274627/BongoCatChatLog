# BongoCatChatLog

Steam 版《Bongo Cat》的 BepInEx 5 插件：把多人連線（Meowtiplayer）的聊天訊息保留下來，放在一個可捲動、可拖曳、可調整大小的聊天室視窗裡。

**純唯讀**：只監聽聊天事件，不修改任何遊戲數值、點擊數、掉寶、物品或 Steam 庫存。

## 為什麼原本的聊天訊息會消失

反編譯 `Assembly-CSharp.dll`（遊戲是 Unity **Mono**）後的聊天流程：

1. 送出：`Vfx.CatSpeech.SendSpeech` → `SteamMultiplayer.SendSpeech(text)` → 以 Steam Lobby Chat 送出 JSON `{Channel:3, Message:text}`。
2. 接收：`SteamMultiplayer.OnLobbyChatMsg` 依 `Channel` 分派，聊天是 channel 3 → `OnChatReceived.Invoke(sender, text)`。
3. 顯示：每隻貓身上的 `CatSpeech.ShowMultiplayerSpeech` 把文字塞進**唯一一個**氣泡 `_speechText.text`，再跑 `DoShowSpeech`。

訊息會不見的原因全部在 `CatSpeech`：

- `DoShowSpeech` 只顯示 **2 秒 + 每字 0.1 秒**（10 個字約 3 秒），之後把氣泡 `SetActive(false)`。
- 每隻貓只有一個氣泡，新訊息直接覆蓋文字，並 `StopAllCoroutines()` 重新計時，前一則就此消失。
- `OnDisable` 會立即隱藏氣泡（貓被隱藏、切換模式時）。
- 遊戲完全沒有存歷史紀錄的資料結構。
- 另外：設定「Mute Chats」開啟時完全不顯示；「Chat Language Filter」開啟時，自己送出被過濾到的句子**不會送出**，只在自己畫面上顯示。

## 插件做法

- **接收**：`SteamMultiplayer.Bus<T>` 內部有私有的 `_globalCallbacks` 清單，每則聊天都會呼叫。插件用反射把自己的 callback 加進 `OnChatReceived` 的清單，不需要 patch 遊戲的接收邏輯。
- **自己送出的訊息**：Harmony Postfix `SteamMultiplayer.SendSpeech` 立即記錄；Steam 回傳給自己的同一則會被去重。
- **視窗**：遊戲出貨時把 Unity IMGUI 精簡掉了（沒有 `GUILayout`、`GUI.Window`，連 `RectTransform.offsetMin` 的 setter 都被移除），所以改用 uGUI 在執行期建立 Canvas。遊戲的透明視窗是用 `EventSystem.RaycastAll` 判斷滑鼠是否在 UI 上來決定要不要點穿，所以滑鼠移到聊天室上就能正常操作。

## 功能

- `F8` 顯示/隱藏（可在設定檔改）
- 拖曳標題列移動、拖右下角調整大小、滑鼠滾輪/捲軸捲動
- 在最底部時自動跟隨新訊息；往上翻時暫停，捲回底部自動恢復（也可按按鈕切換）
- 「複製全部」、「清空」；點一下單則訊息即複製該則
- 進出房間時插入分隔線；短時間內（預設 5 秒）連續出現多筆「加入房間」時只保留最後一筆
- 可選：同步寫入 `BepInEx/logs/ChatHistory_yyyyMMdd.txt`

## 安裝

### 前提：必須另外安裝 PEAK

> ⚠️ **只有 Bongo Cat 是不夠的。** 這款遊戲出貨時把 .NET 系統函式庫精簡掉了，BepInEx 需要的完整版本必須從**另一款你自己已安裝的遊戲**複製過來。安裝腳本預設從 Steam 上的 **PEAK** 取用；本專案和 Release **不會**附帶任何遊戲或 PEAK 的 DLL。
>
> 沒有 PEAK 的話，也可以用其他「**Unity 6 / Windows / Mono**」且 Mono runtime 相同的遊戲（`mono_corlib_version` 為 `1A5E0066-58DC-428A-B21C-0AD6CDAE2789`），用 `-Peak` 指向那款遊戲的資料夾。

### 步驟

1. 下載 [BepInEx 5.4.x x64](https://github.com/BepInEx/BepInEx/releases)（`BepInEx_win_x64_5.4.23.x.zip`），解壓到遊戲資料夾（和 `BongoCat.exe` 同一層），先開一次遊戲再關掉，讓它產生 `BepInEx/plugins`、`BepInEx/config`。
2. 從 [Releases](https://github.com/david2274627/BongoCatChatLog/releases) 下載 zip，解壓後把 `BongoCatChatLog.dll` 和 `install.ps1` 放在同一個資料夾。
3. **關閉遊戲**，在該資料夾開 PowerShell 執行：

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1
   ```

   腳本會從所有 Steam 遊戲庫自動找 Bongo Cat 和 PEAK；找不到時會顯示錯誤並說明原因，也可以手動指定：

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Game "D:\SteamLibrary\steamapps\common\BongoCat" -Peak "D:\SteamLibrary\steamapps\common\PEAK"
   ```

4. 開遊戲、進入多人房間，按 `F8`。

### 解除安裝 / 暫時停用

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall
```

會把 `doorstop_config.ini` 的 `dll_search_path_override` 清空，並把 `winhttp.dll` 改名為 `winhttp.dll.off`，遊戲就會和沒裝 BepInEx 時一樣啟動。檔案不會刪除；想重新啟用，再執行一次不加 `-Uninstall` 的指令即可。

### install.ps1 做了什麼（為什麼需要 PEAK）

**這款遊戲（Unity 6000.2.8）的 `mscorlib.dll` 被精簡過，只裝 BepInEx 會讓遊戲一啟動就當掉**（`Player.log` 停在 `Doorstop.Entrypoint:Start`）。需要補上 **Windows 版**的完整系統函式庫：

- 從 PEAK 的 `PEAK_Data\Managed` 複製 `mscorlib`、`System`、`System.Core`、`System.Xml`… 等完整版 DLL 到 `BepInEx\unstripped_corlib\`，並把 `doorstop_config.ini` 的 `dll_search_path_override` 指向那裡。兩款遊戲的 Mono runtime 與 `mono_corlib_version` 相同，BepInEx 所需的 API 全部存在。
- **一併複製 `Newtonsoft.Json.dll`**：遊戲內建的 Newtonsoft.Json 13.0.2 也被精簡過。改用完整版 `System.dll` 之後，精簡版的 Newtonsoft.Json 會在載入 `JObject` 時失敗（`TypeLoadException: VTable setup of type Newtonsoft.Json.Linq.JObject failed`），結果**建立房間、邀請朋友都會失敗**（`Player.log` 會出現多次 `[Multiplayer] Lobby created` 加上這個例外）。PEAK 附的是同版本（13.0.2，AssemblyVersion 13.0.0.0）的完整版，換上後即可正常運作。
- ⚠️ 不要用 unity.bepinex.dev/corlibs 的 6000.2.8.zip：那份是 **Linux** 版（會出現 `DllNotFoundException: System.Native`，遊戲讀不到 Steam 資料）。
- 若 `winhttp.dll` 先前被改名停用，會自動改回來；最後把插件複製到 `BepInEx\plugins\`。

## 建置

需要 .NET SDK 6 以上。

```powershell
dotnet build -c Release -p:GameDir="C:\Program Files (x86)\Steam\steamapps\common\BongoCat"
```

`GameDir` 預設是 Steam 預設路徑，可在 `BongoCatChatLog.csproj` 修改。專案會直接參考遊戲的 `BongoCat_Data/Managed` 與 `BepInEx/core` 裡的 DLL（不會複製進輸出）。

## 設定檔 `BepInEx/config/local.bongocat.chatlog.cfg`

| 區段 | 名稱 | 預設 | 說明 |
|---|---|---|---|
| UI | ToggleKey | F8 | 顯示/隱藏快捷鍵 |
| UI | ShowOnStart | false | 啟動時就顯示 |
| UI | BackgroundOpacity | 0.75 | 背景不透明度 |
| Log | MaxMessagesInMemory | 5000 | 最多保留幾則（0 = 不限） |
| Log | WriteToFile | false | 寫入 ChatHistory 文字檔 |
| Log | ApplyGameLanguageFilter | true | 遊戲開啟髒話過濾時，紀錄也套用 |
| Log | MergeJoinSeconds | 5 | 幾秒內連續的「加入房間」只保留最後一筆（0 = 不合併） |

## 已知限制 / 待測

- 若要暫時停用所有模組，執行 `install.ps1 -Uninstall`（或手動把遊戲資料夾的 `winhttp.dll` 改名）。
- 如果 `BepInEx/LogOutput.log` 出現「找不到 Bus<string>._globalCallbacks」，代表遊戲更新改了結構。
- 遊戲的 Unity log 不會進 `BepInEx/LogOutput.log`（`Application.logMessageReceived` 被精簡掉了）；遊戲本身的錯誤請看 `%USERPROFILE%\AppData\LocalLow\Irox Games\BongoCat\Player.log`。
- 中文字型使用系統字型（微軟正黑體 → 微軟雅黑 → Arial）。
- macOS/Linux 版遊戲用不同的點穿判斷，聊天室視窗可能無法點擊（只支援 Windows）。
