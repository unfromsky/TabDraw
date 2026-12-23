# TabDraw 手寫筆卡頓與圓弧變折線｜檢測報告與 AI 修改指引

2026-12-15（台灣）　·　專案 `C:\AI\TabDraw`　·　基準提交 `6f6c9c6`

**優先調查平板筆跡送到 Windows 後，繪圖程式實際收到多少個點，以及這些點是否均勻到達。** 同一款軟體用實體滑鼠流暢，改用 TabDraw 就卡頓。這讓 TabDraw 的輸入路徑成為第一個值得測試的環節。現有證據還無法定位是哪一段丟點或延遲。

本報告依據使用者實測回饋、原始碼、專案內 EXE 與 APK 的靜態檢查，以及電腦上的軟體設定和既有日誌。檢查時接收程式未執行，未同步錄製筆跡、封包或應用程式事件。以下沒有實測出的端到端延遲、掉包率或有效取樣率。此次只新增報告。

## 1. 可直接交給修改程式的 AI

> 請先讀完整份報告，在 `C:\AI\TabDraw` 改善快速畫圓變多邊形、筆跡跟不上筆尖的問題。保留小畫家目前的流暢度，以及多螢幕定位、懸浮、下筆、提筆和自動連線。先確認使用者實際啟動的 EXE 路徑及輸入模式，因為電腦有兩個同名版本。
>
> 第一輪只改 Windows GUI 接收端。沿用目前的平板 APK 和 22 位元組封包，保留原始模式作為對照，加入診斷計數和可切換的滑鼠事件合併測試。若實際使用的版本已有 Windows Ink，先分開測試現成的筆模式和滑鼠模式。請勿同時送出兩種輸入，也不要直接覆蓋另一份專案。
>
> 依第 5 節進行對照。交付原始碼差異、可回復的測試版、建置方式、量測結果與未驗證項目。無法取得實機資料時，請標明待實測，並保留可供使用者重現的測試步驟。後續是否修改 Android、封包或補點演算法，由量測結果決定。

## 2. 使用者實測與軟體環境

| 軟體 | 實體滑鼠 | TabDraw 手寫筆 | 調查重點 |
|---|---|---|---|
| Windows 小畫家 | 順暢 | 還算順暢 | 保留為回歸測試基準 |
| PhotoCraft 0.24.6 | 順暢 | 很卡，快速畫圓會有折線感 | 區分顯示延遲與筆刷曲線處理 |
| Patchy 1.54 | 順暢 | 很卡，快速畫圓會有折線感 | 相同簡單筆刷下比較兩種輸入 |
| Photopea 網頁版 | 順暢 | 會卡，但比上述兩款桌面軟體好 | 記錄瀏覽器及版本，考慮瀏覽器事件合併 |

使用者確認以 `TabDraw_Host.exe` 啟動。尚待確認完整路徑、平板實際安裝的 APK、畫布尺寸與縮放比例，以及提筆兩秒後的最終線條。這些回饋來自日常使用，尚未在固定條件下重測。

### 兩個同名接收端

| 項目 | 本次工作目錄 | 另一套可參考的實作 |
|---|---|---|
| 路徑 | `C:\AI\TabDraw\TabDraw_Host.exe` | `C:\AI\TabDraw_Native\TabDraw_Host.exe` |
| 檔案大小 | 19,456 bytes | 25,600 bytes |
| 控制台特徵 | 桌面「TabDraw (介面版)」指向這裡，沒有 Ink 選項 | 有「啟用 Windows Ink 原生數位筆」勾選框 |
| Windows 輸出 | 僅模擬滑鼠 | 支援合成筆及滑鼠備援，須確認實際啟用模式 |
| 各目錄內附 APK | 佇列上限 4 個封包 | 佇列上限 512 個封包，有請求即時派送觸控事件 |

接收端執行時，可在 PowerShell 用 `Get-Process -Name TabDraw_Host | Select-Object Id,Path` 確認。若有兩個程序，先查明何者成功綁定 UDP 9999。兩套內附 APK 的雜湊不同，不能從 Windows 捷徑推定平板版本。測試時每次只執行一套接收端。

### 本機觀察

- **PhotoCraft** 的 GPU 加速已開，平板輸入選為 Windows Ink，低延遲繪圖關閉。既有日誌出現 55.9 至 211.0 毫秒的個別慢幀，無法證明發生在畫圓時，也不能據此推算平均 FPS。官方修正 [#23767](https://github.com/storytold/photocraft/pull/23767) 涉及快速筆畫的曲線插值，合併時間晚於 [0.24.6 發布](https://github.com/storytold/photocraft/releases/tag/v0.24.6)。這可能放大點距過大的問題。
- **Patchy** 儲存的設定為 6 px 硬圓筆刷、平滑 0%、噴槍關閉。官方曾處理[快速筆畫變直線的問題 #165](https://github.com/SethRobinson/Patchy/issues/165)，[1.14 版本紀錄](https://github.com/SethRobinson/Patchy/blob/main/RELEASE-HISTORY.md)已列出改善。不能直接認定 1.54 有相同缺陷。
- **Photopea** 只取得使用者回饋。瀏覽器可合併移動事件，網頁是否取回歷史點仍未知。測試頁收到的事件數只能代表該頁，不能當成 Photopea 筆刷實際處理的點數。

## 3. 已確認的程式行為與待驗證風險

下表針對 `C:\AI\TabDraw`。Kotlin 檔案位於 `app/src/main/kotlin/com/tabdraw/native_client/`。行號以本次基準提交為準，修改後請依方法名稱定位。

| 位置 | 已確認的行為 | 需要驗證的影響 |
|---|---|---|
| [StylusCanvasView.kt](../app/src/main/kotlin/com/tabdraw/native_client/StylusCanvasView.kt#L233) 第 233–270 行 | `processTouchBatch` 依序讀取歷史點和當前點，逐點送出。未請求 `requestUnbufferedDispatch` | 同一次回呼可能連送多點。檢查取樣時間與送出時間是否集中 |
| [StylusPacket.kt](../app/src/main/kotlin/com/tabdraw/native_client/StylusPacket.kt#L75) 第 75–93 行 | 序號在入佇列前產生，封包沒有原始取樣時間 | 單看接收端序號缺口無法區分平板佇列淘汰、傳送失敗、網路遺失或亂序 |
| [UdpTransmitter.kt](../app/src/main/kotlin/com/tabdraw/native_client/UdpTransmitter.kt#L215) 第 48、88–90、215–245 行 | 佇列滿時移除最舊封包，未保護下筆或提筆。`trySend` 內部捕捉例外，外層仍更新 Hz | 可能丟點或遺失狀態。平板 Hz 不能證明傳送成功 |
| [TabDraw_Host.cs](../TabDraw_Host.cs#L480) 第 480–501、576–590 行 | GUI 通過長度、標頭及 XOR 檢查後先計數，再呼叫 `MoveCursor`。未檢查序號，計數包含懸浮 | GUI Hz 是有效收包數，無法代表 Windows 輸入成功數、軟體用於畫線的點數或畫面 FPS |
| [TabDraw_Host.cs](../TabDraw_Host.cs#L510) 第 510–551 行 | 每包呼叫一次 `SendInput`，使用絕對座標和虛擬桌面旗標，沒設 `MOUSEEVENTF_MOVE_NOCOALESCE`，忽略回傳值 | Windows 預設可合併 `WM_MOUSEMOVE`。實際合併程度與目標程式取樣方式待測 |
| [TabDraw_Host.cs](../TabDraw_Host.cs#L488) 第 488–498 行 | 壓感僅更新控制台。傳入 `MoveCursor` 的只有座標與狀態，沒有輸出原生筆壓或傾角 | PhotoCraft 即使已選 Windows Ink，這個版本仍只傳滑鼠事件。缺少壓感本身不等於卡頓的原因 |

**另一套 Native 版本也需要量測。** `C:\AI\TabDraw_Native\TabDraw_Host.cs` 第 732–736 行選擇輸入模式，第 828 行未檢查 `InjectSyntheticPointerInput` 的結果，第 914 行未檢查 `SendInput` 的結果。若當時已在筆模式，滑鼠的防合併旗標不會直接改變該路徑。

### 封包相容性

UDP 9999 傳筆跡，9998 用於自動探索。現有二進位格式為大端序 22 bytes，以實作為準，部分舊註解寫成 20 bytes。

| 位元組偏移 | 內容 |
|---|---|
| 0–1、2–3、4 | 標頭 `AB CD`、16 位元循環序號、狀態 |
| 5–8、9–12、13–16、17–20 | 四個 float32，依序為正規化 X、Y、壓感、傾角 |
| 21 | 前 21 個位元組的 XOR |

狀態 0、1、2、3 依序為懸浮、下筆、移動、提筆。Native 另有 4 表示離開懸浮範圍。測試混用版本時要檢查狀態 4 的處理。第一輪不更改封包。

## 4. 建議修改順序

### 第一輪　先量測，再單獨比較滑鼠事件合併

1. **加入低負擔的診斷。** 在接收、呼叫輸入 API 前後用 `Stopwatch.GetTimestamp()` 記時。每秒彙整一次，避免逐點寫檔或更新 UI。將懸浮和落筆統計分開，僅計算同一筆連續移動間隔，排除提筆停頓。
2. **記錄有效收包、序號缺口、重複、亂序、輸入嘗試、成功與失敗。** 處理序號 65535 回到 0 和平板重連。先觀察亂序，在基準測試中保留原本的處理順序。每次送 1 個輸入時，`SendInput` 回傳 1 才算成功。失敗時立即記錄可取得的錯誤碼。計算收包間隔的中位數、P95、最大值和 API 耗時。P95 表示 95% 的觀測值不超過該值。
3. **保留 A 原始滑鼠模式，新增 B 防合併模式。** B 只在落筆移動時追加 `MOUSEEVENTF_MOVE_NOCOALESCE = 0x2000`，其他座標映射及按鍵狀態維持一致。它只針對 Windows 的 `WM_MOUSEMOVE`，無法保證應用程式逐點繪製。若增加積壓或延遲，允許立即切回 A。
4. **加上獨立測試視窗或測試頁。** 比較接收端輸出和測試視窗觀察到的移動數、點距及間隔。網頁可在支援時分別記錄 `pointermove` 和 `getCoalescedEvents()`，避免把外層事件與其樣本重複相加。API 成功只代表系統接受輸入。

### 第二輪　依結果選擇下一步

| 觀察到的結果 | 優先行動 |
|---|---|
| A 與 B 收包相近，B 的圓弧較完整且延遲沒有增加 | 保留 B，分別驗證三款目標軟體，保留 A 作為相容選項 |
| 收包穩定，A、B 都卡，或需要壓感 | 以同一 APK 對照 C 原生筆模式。先參考現有 Native 的 `PT_PEN` 實作，檢查建立裝置與每次注入結果，記錄實際模式。切換前結束當前筆畫，失敗時清楚提示備援狀態 |
| 接收端出現成串封包、長間隔或序號缺口 | 在 Android 分別統計取樣、入列、淘汰與實際送出。比較 `requestUnbufferedDispatch` 開關，保留歷史點。依量測限制積壓時間，優先保留下筆和提筆並維持順序，避免直接把佇列放大到 512 |
| 提筆後線條圓滑，只有繪製時落後 | 優先查輸入積壓、畫布重繪與顯示同步。PhotoCraft 可另做低延遲繪圖開關測試，重啟後比較，記錄是否畫面撕裂 |
| 只有特定程式提筆後仍呈折線 | 固定輸入模式，對照該程式的筆刷、縮放、平滑和版本。最後才評估可關閉的曲線插值，並用尖角、短筆畫和小字檢查失真 |

若需新增取樣時間，優先在兩端各自記錄同一序號，再比較各自的相鄰時間差。未同步的兩台裝置時鐘不能直接相減求單向延遲。若擴充封包，須有版本識別和舊格式相容測試。先避免固定等待或強制補成 240 Hz，以免引入額外延遲。

## 5. 實機重測與驗收

以下是建議的測試條件，並非本次已取得的數值。

1. 使用同一台電腦、螢幕、平板、Wi-Fi 與 APK。記錄實際 EXE 完整路徑、模式、平板型號、系統、軟體版本、螢幕更新率與縮放。一次只改一個變因。
2. 四款軟體各使用相近的空白畫布，例如 1920 × 1080、100% 縮放、單圖層、6 px 硬圓筆刷。各軟體若無對應選項就記錄差異。首輪維持各自原設定，測試中不要同時調整平滑、GPU 或版本。
3. 每款依序測實體滑鼠、A、B、可用時的 C。每組畫約 400 px 直徑的快圓與慢圓各 5 次，快圓約半秒一圈，慢圓約兩秒一圈，再畫連續 S 線、尖角、短線及小字。各模式重測時交換順序，減少暖機效應。
4. 分開記錄「繪製中有無停頓、筆尖與線條是否拉開」及「提筆兩秒後是否仍有明顯直線段」。保留相同縮放下的最終截圖。有同步錄影才填筆尖到畫面的延遲，沒有資料填「未量測」。
5. 另測懸浮不落墨、下筆第一點、提筆無拖線、取消手勢、快速連點、斷線重連、模式切換與多螢幕邊界。檢查滑鼠鍵不會卡住，原生筆模式另測壓感與重複落墨。

### 結果表範本

每個軟體及模式各填一列。實體滑鼠不經 TabDraw，對應欄位填「不適用」。

| 軟體／模式 | 快圓有折角次數／5 | 慢圓有折角次數／5 | 繪製中卡頓或延遲 | 落筆收包／秒 | 收包間隔 P95／最大 ms | 序號缺口／亂序 | 輸入失敗／嘗試 | 截圖或備註 |
|---|---|---|---|---|---|---|---|---|
| 待實測 | — | — | — | — | — | — | — | — |

**建議驗收原則**　相較原始 A 模式，PhotoCraft、Patchy、Photopea 的快速畫圓折角次數及繪製中卡頓應減少，小畫家不應退步。若只有部分軟體改善，逐一列明。測試中應無卡鍵、重複落墨、提筆拖線或未說明的輸入失敗。若只提高控制台 Hz，或讓最終圓弧變順卻明顯增加跟筆延遲，仍需繼續排查。

## 6. 技術依據與版本辨識

- [Microsoft MOUSEINPUT](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-mouseinput) 說明滑鼠移動合併與旗標範圍。[SendInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput) 說明成功數與失敗限制。
- [Microsoft InjectSyntheticPointerInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-injectsyntheticpointerinput) 與 [POINTER_PEN_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-pointer_pen_info) 說明原生筆注入、壓感和傾角欄位。
- [Android MotionEvent](https://developer.android.com/reference/android/view/MotionEvent) 說明批次取樣與歷史時間。[MDN getCoalescedEvents](https://developer.mozilla.org/en-US/docs/Web/API/PointerEvent/getCoalescedEvents) 說明合併事件的讀取方式。
- [PhotoCraft 低延遲繪圖設計 #5274](https://github.com/storytold/photocraft/pull/5274) 說明顯示同步、重啟生效與畫面撕裂的取捨。

### 本次檢查的檔案 SHA-256

可用 PowerShell 的 `Get-FileHash` 比對。以下僅表示電腦上存放的檔案，不代表當次測試實際執行或平板已安裝的版本。

| 檔案 | SHA-256 |
|---|---|
| `TabDraw\TabDraw_Host.exe` | `3157675DFC7089F1C08D03812E3B6FA747EF4877EBEDEABD82ED6C4FF2D30BFC` |
| `TabDraw\TabDraw.apk` | `F4CDBBA7B92A97F6D19906610369232348B287E09EE6D9E8B9214B2A4BDABB4A` |
| `TabDraw_Native\TabDraw_Host.exe` | `BAC687896F995651148DFE6EC299B3E8925BB9BF93D152B96E03B3E2C6910B09` |
| `TabDraw_Native\TabDraw.apk` | `64C42972B884660AB99F6E48A3B29E6606CCAB714CAE989A6B65B04BA33D4FCA` |
