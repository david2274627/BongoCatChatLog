# BongoCatChatLog

Steam 版《Bongo Cat》的 BepInEx 5 插件：把多人連線（Meowtiplayer）的聊天訊息保留下來，放在一個可捲動、可拖曳、可調整大小的聊天室視窗裡。

**純唯讀**：只監聽聊天和房間訊息，不修改任何遊戲數值、點擊數、掉寶、物品或 Steam 庫存，也不送出任何網路訊息。唯一的例外是「斷線自動重新加入」（`[Network] AutoRejoin`）：掉出房間時用遊戲本來的「加入房間」流程重新加入，只會加入，不建房、不邀請、不送訊息。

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

- `F9` 顯示/隱藏（可在設定檔改）
- 拖曳標題列移動、拖右下角調整大小、滑鼠滾輪/捲軸捲動
- **記住視窗**：位置、大小、是否顯示都會存進設定檔，下次開遊戲還原；視窗超出目前畫面時會自動拉回來
- **標題列調整**：「A-」「A+」調整字體（10～24），滑桿調整背景透明度，都會寫回設定檔
- **名字上色**：依 SteamID 從 9 種顏色挑一種（同一個人永遠同色），自己固定黃色、系統訊息灰色；訊息中的 `<b>` 之類字串會原樣顯示，不會被當成格式
- **未讀提示**：視窗隱藏時有新聊天，主貓的右上方會出現「未讀 N」徽章（找不到貓時改放畫面角落）；點徽章或按 `F9` 打開視窗並歸零
- **自動變淡**：滑鼠離開視窗 3 秒後整個視窗變淡（預設 0.3），滑鼠移回來立刻恢復
- 在最底部時自動跟隨新訊息；往上翻時暫停，捲回底部自動恢復（也可按按鈕切換）
- 「複製全部」、「清空」；點一下單則訊息即複製該則（複製的是純文字，不含顏色標記）
- 進出房間時插入分隔線；短時間內（預設 5 秒）連續出現多筆「加入房間」時只保留最後一筆
- 聊天自動存檔到 `BepInEx/logs/ChatHistory_yyyyMMdd.txt`（預設開啟，可用 `WriteToFile = false` 關閉）
- **合併重複訊息**：同一個人重複說同一句話時，視窗只佔一行，顯示起訖時間和次數（不增加未讀）；存檔只寫兩行，中間的重複只在記憶體計次，不寫檔：
  ```
  [03:10:05] 小明: 哈囉
  [03:25:40] 小華: 早安
  [03:10:05 ~ 05:42:18] 小明: 哈囉（共 8,120 次）
  ```
  - 同一句話停了 5 分鐘（`MergeRepeatSeconds`，0 = 不合併）、離開或更換房間、跨日、關閉遊戲時結束，並補寫起訖時間那一行；中間有別人說話也照樣合併
  - 遊戲若當掉，正在重複的那一段只會留下第一行
- **斷線自動重新加入**（預設開啟，`[Network] AutoRejoin`）：自己斷線、遊戲重新加入失敗、Steam 伺服器斷線恢復後不在房間裡時啟動：
  1. 先等遊戲自己重新加入約 5 秒；成功就什麼都不做
  2. 原房間還在就重新加入原房間
  3. 原房間不在了，就找原本同房間的成員（好友的遊戲資訊）現在在哪個房間，加入原成員最多的那個（同樣多時選房主是原成員的）
  4. 都找不到就隔 10、30、60、120 秒、之後每 5 分鐘再試，最多 30 分鐘
  - 自己按離開、被要求離開、被踢或封鎖、房間已關閉、自己加入了別的房間時不會啟動（或立刻停止）；每分鐘最多試 3 次加入
  - Steam 伺服器斷線時本來就不在房間裡，恢復後不會啟動；離開房間超過 10 分鐘，原房間的資料視為過期，不會再用它啟動
  - 放棄（30 分鐘）、按「取消自動重新加入」、自己離開房間時，會清掉記住的原房間和原成員
  - 每一步都會在聊天視窗顯示一行灰色訊息，例如「--- 斷線：房間已不存在（DoesntExist），10 秒後找原成員所在的房間 ---」
- **Debug 工具**（設定檔 `[Debug] Enabled = true` 才會啟用）：
  - `Ctrl+F10` 開關 Debug 面板，有三個分頁：
    - 「假訊息」：產生只存在本機的假訊息（名稱前面有 `[TEST]`，不會送到網路上，也不會寫進 ChatHistory）
    - 「診斷」：診斷資訊（含自動重新加入的狀態、下次重試時間、快取的原成員人數；離開房間後「最近一分鐘統計」顯示「不在房間裡」）、「複製診斷資訊」、「取消自動重新加入」、「收集所有 log」（把 Player.log、Player-prev.log、LogOutput.log、今天的 ChatLogDebug 和 ChatHistory、設定檔、診斷資訊複製到 `BepInEx/logs/collect_<時間>/`，只複製不上傳）
    - 「自動測試」：按「全部執行」自動檢查假訊息、跳脫、加入房間合併、未讀、自動變淡、視窗拉回、設定儲存，以及自動重新加入的選房間和啟動條件（只用假資料，不會真的加入房間）、重複訊息合併，共 10 項，測完自動移除測試訊息
  - 寫入 `BepInEx/logs/ChatLogDebug_yyyyMMdd.log`：
    - `[MSG]` 房間訊息的 Channel、發送者 SteamID、長度（聊天內容不記錄；點擊數 channel 2 只統計，其他 channel 每分鐘最多記 20 則）
    - `[STAT]` 每分鐘各 channel 的則數和 bytes
    - `[NET]` 斷線診斷：Steam 伺服器斷線／連線、自己被踢或離開房間、進入房間失敗、遊戲重新加入房間（記錄離開前的房間）、使用者按離開或自己加入房間
    - `[REJOIN]` 自動重新加入的每一步（和聊天視窗的灰色訊息相同，另外有比較詳細的內部步驟）；找原成員時，每位原成員各一行：SteamID 後 6 碼、名字、所在房間、AppID，以及這個房間的結果（可加入／不存在／別的遊戲／黑名單／就是原房間…）
    - `[LAYOUT]` 視窗位置、大小、字體、透明度的讀取、套用和存檔
    - 掛鉤失敗、錯誤、進出房間
- 啟動時把遊戲的 `Player-prev.log` 存一份到 `BepInEx/logs/game/`（最多 20 份），方便事後查問題

> 0.1.1 以前預設是 `F8`，但 `F8` 是遊戲自己的「切換到下一個螢幕」快捷鍵，按下後其他人的貓貓位置會被重設。0.1.2 起預設改成 `F9`；舊設定檔裡的 `F8` 會在啟動時自動改成 `F9`。

## 安裝

### 前提：需要另一款遊戲附的完整版系統函式庫

> ⚠️ **只有 Bongo Cat 是不夠的。** 這款遊戲出貨時把 .NET 系統函式庫精簡掉了，BepInEx 需要的完整版本必須從**你電腦上另一款已安裝的遊戲**取得：也就是其他使用 **Unity 6000.x、Windows、Mono** 的遊戲所附的完整版函式庫（在那款遊戲的 `<名稱>_Data\Managed` 資料夾裡）。
>
> 本專案和 Release **不會**附帶任何遊戲的 DLL。安裝腳本會自動在你的 Steam 遊戲庫裡找符合條件的資料夾，也可以自己指定。

需要的檔案（13 個）：`mscorlib`、`System`、`System.Core`、`System.Xml`、`System.Xml.Linq`、`System.Configuration`、`System.Data`、`System.Numerics`、`System.Runtime.Serialization`、`System.Drawing`、`Mono.Security`、`netstandard`、`Newtonsoft.Json`（都是 `.dll`）。

來源必須符合以下條件，否則安裝腳本會跳過（如果是你用 `-CorlibSource` 指定的資料夾，會停止並說明原因）：

- `mscorlib.dll` 大於 4 MB（太小代表是精簡過的版本）
- `mscorlib.dll` 裡沒有 `System.Native` 字串（有的話是 Linux 版）
- `mscorlib.dll` 的 Mono corlib 版本和 Bongo Cat 自己的相同（Mono runtime 必須一致）
- 13 個檔案都存在；`Newtonsoft.Json.dll` 的版本是 13.0.x，而且大於 600 KB（精簡過的大約只有 380 KB）

### 步驟

1. 下載 [BepInEx 5.4.x x64](https://github.com/BepInEx/BepInEx/releases)（`BepInEx_win_x64_5.4.23.x.zip`），解壓到遊戲資料夾（和 `BongoCat.exe` 同一層），先開一次遊戲再關掉，讓它產生 `BepInEx/plugins`、`BepInEx/config`。
2. 從 [Releases](https://github.com/david2274627/BongoCatChatLog/releases) 下載 zip，解壓後讓 `BongoCatChatLog.dll` 和 `install.ps1` 放在同一個資料夾。
3. **關閉遊戲**，在該資料夾開 PowerShell 執行：

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1
   ```

   腳本依照下面的順序找函式庫來源，並會顯示實際使用的路徑：

   1. `-CorlibSource <資料夾>`：你指定的資料夾，可以是任何一款遊戲的 `<名稱>_Data\Managed`
   2. 腳本旁邊的 `corlib\`（或 `tools\corlib\`）：你自己把 13 個 DLL 複製進去
   3. 自動搜尋：掃描所有 Steam 遊戲庫的 `steamapps\common\*\*_Data\Managed`；有多個符合時，優先選 Unity 版本最接近 Bongo Cat 的

   例如手動指定：

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -CorlibSource "D:\SteamLibrary\steamapps\common\<某款遊戲>\<某款遊戲>_Data\Managed"
   ```

   Bongo Cat 不在預設的 Steam 遊戲庫時，加上 `-Game "D:\...\steamapps\common\BongoCat"`。

4. 開遊戲、進入多人房間，按 `F9`。

### 解除安裝 / 暫時停用

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall
```

會把 `doorstop_config.ini` 的 `dll_search_path_override` 清空，並把 `winhttp.dll` 改名為 `winhttp.dll.off`，遊戲就會和沒裝 BepInEx 時一樣啟動。檔案不會刪除；想重新啟用，再執行一次不加 `-Uninstall` 的指令即可。

### install.ps1 做了什麼（為什麼需要完整版函式庫）

**這款遊戲（Unity 6000.2.8）的 `mscorlib.dll` 被精簡過，只裝 BepInEx 會讓遊戲一啟動就當掉**（`Player.log` 停在 `Doorstop.Entrypoint:Start`）。需要補上 **Windows 版**的完整系統函式庫：

- 把上面 13 個完整版 DLL 複製到 `BepInEx\unstripped_corlib\`，並把 `doorstop_config.ini` 的 `dll_search_path_override` 指向那裡。只要 Mono runtime 和 corlib 版本相同，BepInEx 所需的 API 就全部存在。
- **一併複製 `Newtonsoft.Json.dll`**：遊戲內建的 Newtonsoft.Json 13.0.2 也被精簡過。改用完整版 `System.dll` 之後，精簡版的 Newtonsoft.Json 會在載入 `JObject` 時失敗（`TypeLoadException: VTable setup of type Newtonsoft.Json.Linq.JObject failed`），結果**建立房間、邀請朋友都會失敗**（`Player.log` 會出現多次 `[Multiplayer] Lobby created` 加上這個例外）。換成同為 13.0.x（AssemblyVersion 13.0.0.0）的完整版後，建立房間和邀請都已實測恢復正常。
- ⚠️ 不要用 unity.bepinex.dev/corlibs 的 6000.2.8.zip：那份是 **Linux** 版（會出現 `DllNotFoundException: System.Native`，遊戲讀不到 Steam 資料）。
- 若 `winhttp.dll` 先前被改名停用，會自動改回來；最後把插件複製到 `BepInEx\plugins\`。

## 建置

需要 .NET SDK 6 以上。

```powershell
dotnet build -c Release -p:GameDir="C:\Program Files (x86)\Steam\steamapps\common\BongoCat"
```

`GameDir` 預設是 Steam 預設路徑，可在 `BongoCatChatLog.csproj` 修改。專案會直接參考遊戲的 `BongoCat_Data/Managed` 與 `BepInEx/core` 裡的 DLL（不會複製進輸出）。

## 設定檔

位置：遊戲資料夾裡的 `BepInEx\config\local.bongocat.chatlog.cfg`

這個檔案要**先裝好插件並開過一次遊戲**才會產生。修改時請先關閉遊戲，存檔後下次啟動生效（用 BepInEx ConfigurationManager 之類的工具可在遊戲中即時修改）。

| 區段 | 名稱 | 預設 | 說明 |
|---|---|---|---|
| UI | ToggleKey | F9 | 顯示/隱藏聊天紀錄視窗的快捷鍵。**不要用遊戲已佔用的鍵**：F1、F2、F3、F4、F6、F8、F12（Steam 截圖）、Enter、Esc、C、F、M、R，以及 Ctrl、Shift、Win 組合鍵；設成這些鍵時 `LogOutput.log` 會出現警告。舊設定的 `F8` 會自動改成 `F9` |
| UI | ShowOnStart | false | 遊戲啟動時一律顯示視窗（`false` 時依 `WindowVisible` 還原上次的狀態） |
| UI | WindowVisible | false | 上次關閉時視窗是否顯示（自動記錄） |
| UI | WindowX / WindowY | 40 / 40 | 視窗左上角距離畫面左邊／上方的像素（自動記錄） |
| UI | WindowW / WindowH | 420 / 320 | 視窗寬高（自動記錄；最小 260 × 160） |
| UI | FontSize | 14 | 訊息字體大小（10～24；標題列 A- / A+ 會改這個值） |
| UI | BackgroundOpacity | 0.75 | 視窗背景不透明度（0.1～1；標題列滑桿會改這個值） |
| UI | FadeDelaySeconds | 3 | 滑鼠離開視窗幾秒後變淡（0～60，0 = 不變淡） |
| UI | FadedOpacity | 0.3 | 變淡後整個視窗的透明度（0～1） |
| UI | BadgeAnchor | Cat | 未讀徽章的位置：`Cat` = 主貓的右上方，`Corner` = 畫面角落（`BadgeCorner`） |
| UI | BadgeCorner | TopRight | `Corner` 時的角落：`TopLeft`、`TopRight`、`BottomLeft`、`BottomRight` |
| UI | BadgeOffsetX / BadgeOffsetY | 16 / 16 | `Cat`：離貓右上角往右／往上的距離（可為負數）；`Corner`：離畫面邊緣的距離（像素） |
| Log | MaxMessagesInMemory | 5000 | 記憶體中最多保留幾則訊息（0 = 不限制） |
| Log | WriteToFile | true | 同步寫入 `BepInEx\logs\ChatHistory_yyyyMMdd.txt`。舊版（預設 `false`）產生的設定檔會保留原值，升級後要自己改成 `true` |
| Log | ApplyGameLanguageFilter | true | 遊戲設定開啟髒話過濾（Chat Language Filter）時，紀錄也套用同一個過濾 |
| Log | MergeJoinSeconds | 5 | 幾秒內連續出現多筆「加入房間」時只保留最後一筆（0～60，0 = 不合併） |
| Log | MergeRepeatSeconds | 300 | 同一個人重複說同一句話時合併成一行；停了幾秒沒再出現就算結束（0～3600，0 = 不合併） |
| Network | AutoRejoin | true | 非自願掉出房間時自動重新加入（見「功能」）。只會加入房間，不建房、不邀請、不送訊息 |
| Debug | Enabled | false | 開啟 Debug 工具（`Ctrl+F10` 面板、`ChatLogDebug_yyyyMMdd.log`、收集 log、自動測試） |

視窗位置、大小、顯示狀態、字體和透明度是插件自動寫回的；手動修改這幾項時請先關閉遊戲，否則可能被覆蓋。

## 測試斷線自動重新加入

模擬斷線的方法：Windows「設定」→「網路和網際網路」→「進階網路設定」，在使用中的網路卡按「停用」，等指定的秒數後再按「啟用」。也可以用系統管理員 PowerShell（介面名稱用 `Get-NetAdapter` 查）：

```powershell
Disable-NetAdapter -Name "乙太網路" -Confirm:$false; Start-Sleep 75; Enable-NetAdapter -Name "乙太網路"
```

結果看聊天視窗的灰色訊息、Debug 面板「診斷」分頁，和 `BepInEx/logs/ChatLogDebug_yyyyMMdd.log` 的 `[REJOIN]` 行（需要 `[Debug] Enabled = true`）。

1. **一般斷線**：在 3 人以上的房間停用網路卡 60～90 秒再啟用 → 遊戲自己回到房間（插件只記 log），或出現「已自動重新加入原本的房間」。
2. **原房間消失**：房間只留自己和 1 位好友；自己斷網後請朋友離開並開新房，再恢復網路 → 「已自動加入 某某 所在的房間」。
3. **停止**：重試中按「取消自動重新加入」，或自己從好友清單加入別的房間 → 「停止自動重新加入：…」。
4. **不在房間時不啟動**：離開房間後等 10 分鐘以上，斷網再恢復 → 沒有任何自動加入；`[REJOIN]` 只有「不啟動：斷線時不在房間裡」或「不啟動：沒有原本房間的資料」。
5. **AutoRejoin = false**：關閉遊戲，把設定檔 `[Network] AutoRejoin` 改成 `false`，重開遊戲，在房間裡斷網 60～90 秒再恢復 → 不會有任何自動加入（遊戲自己的重新加入照常），診斷頁顯示「AutoRejoin：關閉」，`[REJOIN]` 只記「不啟動：AutoRejoin 已關閉」。測完改回 `true`。

## 已知限制 / 待測

- 若要暫時停用所有模組，執行 `install.ps1 -Uninstall`（或手動把遊戲資料夾的 `winhttp.dll` 改名）。
- 如果 `BepInEx/LogOutput.log` 出現「找不到 Bus<string>._globalCallbacks」，代表遊戲更新改了結構。
- 遊戲的 Unity log 不會進 `BepInEx/LogOutput.log`（`Application.logMessageReceived` 被精簡掉了）；遊戲本身的錯誤請看 `%USERPROFILE%\AppData\LocalLow\Irox Games\BongoCat\Player.log`。
- 中文字型使用系統字型（微軟正黑體 → 微軟雅黑 → Arial）。
- macOS/Linux 版遊戲用不同的點穿判斷，聊天室視窗可能無法點擊（只支援 Windows）。
