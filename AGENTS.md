# TabDraw — AI 協作與專案交接指南 (AGENTS.md)

> 本文件是 **TabDraw** 專案的「行前須知與現況交接書」。任何新對話或接手開發／測試的 AI 代理，在修改程式碼前請先完整閱讀本文件。

---

## 1. 專案身分與最高守則

- **唯一正式程式碼目錄**：`C:\AI\TabDraw`
  - ⚠️ **切勿修改舊版目錄 `C:\AI\TabDraw_Native`**（該目錄僅為早期歷史原型；使用者桌面捷徑與實機 APK 全部指向 `C:\AI\TabDraw`）。
- **專案目標**：將 Android 平板化身為 Windows 10/11 原生 **Windows Ink 壓感數位板**（支援 Photoshop、PhotoCraft、Patchy 等繪圖軟體，低延遲、1024 階壓感、流暢圓弧）。
- **實測軟硬體環境**：
  - **電腦端**：Windows 11、2560×1600 螢幕、MediaTek Wi-Fi 7 MT7925（支援 2.4GHz 上網 + 5GHz 熱點雙頻併發）。
  - **平板端**：Xiaomi Pad (`25040RP0AG` / `taiko_global`)、Android 16 (API 36) / HyperOS、240Hz 手寫筆取樣。
- **修改原則**：
  - 任何新功能開發（例如實驗藍牙模式、2.4G 去暴衝保護）都**不可破壞**目前已經實測穩定的 **USB 直連**、**5G 熱點直連**、**Wi-Fi 有序 TCP**、**180° 旋轉**與 **17 項回歸測試**。
  - 修改 `TabDraw_Host.cs` 前建議保留 `.bak` 備份；所有改動完成後必須通過 [TabDrawRegressionTest.cs](tests/TabDrawRegressionTest.cs)。

---

## 2. 目前三大連線模式與實測狀態

| 模式 | 傳輸機制 | 目前狀態與實測表現 |
| :--- | :--- | :--- |
| **1. USB 有線直連** | `ADB reverse tcp:9999 tcp:9999` → `127.0.0.1:9999` 有序 `TCP_NODELAY`（免 6 位配對碼）+ 3 秒自動保活看門狗 + ADB 休眠失聯自動重啟 | **穩定可用（零抖動天花板）**。240Hz 壓感流暢、插拔線與平板休眠解鎖後自動救回；插上 USB 連線時也會自動將 6 位配對碼與 5G 熱點資訊同步至平板。 |
| **2. 5GHz 熱點直連** *(主力無線)* | PC 端 WinRT `NetworkOperatorTetheringManager` 一鍵強制 5GHz 熱點 + 內建純 C# QR Code + 平板端遠端呼叫開關 + Android 10+ `WifiNetworkSpecifier` 一鍵彈窗切換 + `192.168.137.x` 網段偵測直連 `192.168.137.1` | **穩定可用（接近有線表現）**。實測數據：`Med=4.13ms \| P95=5.50ms \| Max=8.54ms \| 峰值=252Hz \| Gap=0 \| API 失敗=0`，高速畫圓完全平滑無多邊形。 |
| **3. 一般 Wi-Fi 區網** | 有序 `TCP_NODELAY`（Port 9999）+ 6 位數 PIN 配對碼 + 多網卡 UDP 9998 自動探索 | **不斷筆、零掉包（`Gap=0`）**。但在 2.4GHz 路由器環境會因封包暴衝（`Med=0.18ms / Max=112ms`）導致 Photoshop 合併中間點而出現多邊形（屬於 2.4G 物理限制，尚未實作 2.4G 自動 De-Burst Pacing）。 |

---

## 3. 核心檔案架構地圖

### Windows 電腦端（.NET Framework 4.x / WinForms，零外部依賴）
- **`TabDraw_Host.cs`** → 編譯為 **`TabDraw_Host.exe`**（主控台 GUI）：
  - **輸入引擎**：預設 `[數位筆模式]` 使用 Win32 `CreateSyntheticPointerDevice(PT_PEN)` + `InjectSyntheticPointerInput`（1024 階壓感、傾角、懸浮滑鼠箭頭切換）；另有 `[滑鼠模式]`（`SendInput` + `MOUSEEVENTF_MOVE_NOCOALESCE`）。
  - **網路與安全**：單一 TCP 9999 伺服器同時服務 USB Loopback（免配對）與 Wi-Fi / 5G 熱點（需 6 位 PIN 認證，持久化於 `%LocalAppData%\TabDraw\pairing.pin`）；多網卡 UDP 9998 探索廣播（過濾 Hyper-V/WSL/Docker/VMware 等虛擬網卡，保留實體網卡與 `192.168.137.1` 熱點）。
  - **5G 熱點與 QR Code**：序列化單一工作執行緒佇列（`hotspotWorkerThread` + `hotspotQueue`）呼叫 WinRT 控制熱點，支援平板遠端開／關指令、1.8 秒 5G 射頻暖機延遲、內建純 C# ISO/IEC 18004 QR Code 編碼器（`QrCodeEncoder`，Byte Mode / EC Level M / V1–V10）與單一實例非鎖死高 DPI 視窗 `HotspotQrForm`。
  - **防火牆與重置工具**：啟動檢查 `TabDraw Host TCP 9999` 防火牆規則 + 一鍵 UAC 放行 Private/Public（TCP 9999 & UDP 9998）；CLI 參數 `--reset-config`（GUI 上的「重置首次設定」測試按鈕已依使用者指示移除以保持介面精簡）。
  - **即時診斷**：分別統計「電腦收包間隔」與「平板原始取樣間隔」的 `Med / P95 / Max`、筆畫提筆原因分類、API 錯誤明細與一鍵複製報告。
- **`Receiver.cs`** → `Receiver_CMD.exe` / `Receiver.exe`（輕量備用終端版）。

### Android 平板端（純 Kotlin，最小依賴：`core-ktx`, `appcompat`, `kotlinx-coroutines-android`）
位於 `app\src\main\kotlin\com\tabdraw\native_client\`：
- **`StylusPacket.kt`**：V2 28-byte Big-Endian 二進位封包（`0xAB 0xCE` + `seq(2B)` + `flag(1B)` + `strokeId(2B)` + `sampleTimeMs(4B)` + `x/y/pressure/tilt(16B)` + `xor(1B)`），Host 端向下相容 V1 22-byte（`0xAB 0xCD`）。
- **`StylusCanvasView.kt`**：啟用 `requestUnbufferedDispatch(SOURCE_STYLUS)`、多點手掌誤觸隔離、1:1 螢幕長寬比計算與防倒角安全邊距。
- **`UdpTransmitter.kt`**：*(歷史命名，實際傳輸為有序 `TCP_NODELAY`)* 雙通道連線管理（`WIFI_TCP` / `USB_TCP`）、64 格保序佇列、UDP 9998 探索監聽、`isDeviceOnHotspotSubnet()` 網段偵測、`last_lan_ip` 獨立保存、`connectingSocket` 即時中斷、`TABDRAW_CMD:*` / `TABDRAW_HOTSPOT*` 協定收發，以及 `resetAllConfig()`。
- **`HotspotDirectConnector.kt`**：Android 10+ (API 29+) `WifiNetworkSpecifier` + `ConnectivityManager.requestNetwork` 5G 熱點直連管理器，跨 `onPause/onResume` 保活，`onDestroy()` 自動釋放恢復家裡 Wi-Fi。
- **`MainActivity.kt`**：`sensorLandscape` 支援 180° 橫向翻轉、`onStart/onStop` 連線生命週期、頂部狀態列（含 `📶 5G 熱點`、`📷 掃碼`、模式切換、設定面板按鈕）、首次啟動熱點提醒與自動開啟掃碼／相機。
- **`SettingsOverlayView.kt`**：可捲動設定面板（模式切換、6 位配對碼、5G 熱點 SSID/密碼、IP/Port、底部「🗑 重置所有設定（恢復首次空白狀態）」）。
- **`app\src\main\AndroidManifest.xml`**：宣告 `sensorLandscape`、`ACCESS_NETWORK_STATE`、`CHANGE_NETWORK_STATE` 及 Android 11+ `<queries>`（`STILL_IMAGE_CAMERA`、`IMAGE_CAPTURE`、`com.xiaomi.scanner`、`com.android.camera`）。

### 自動化測試與報告
- **`tests\TabDrawRegressionTest.cs`**：17 項自動化端到端回歸測試（涵蓋 Manifest 旋轉與 `<queries>`、APK DEX 符號、USB 免配對、長筆與 V1 相容、平板 4ms 取樣統計、過期/重複/跨筆過濾、連線接管隔離、未授權二進位/錯 PIN/未授權 `TABDRAW_CMD` 拒絕、無 1Hz `TABDRAW_HOTSPOT` 洗版、`--reset-config` 首次旗標清理、乾淨關閉）。
- **`測試報告\`**：歷次效能與問題檢測報告存檔。

---

## 4. 通訊協定速查（TCP 9999 / UDP 9998）

- **UDP 9998 探索廣播（PC → 區網 / 熱點網段，1Hz）**：
  - `TABDRAW_HOST:<nicIp>:9999:<w>x<h>:V2`
- **TCP 9999 ASCII 控制列（以 `\n` 結尾，Base64 編碼 UTF-8 避開特殊字元）**：
  - Client → Host：
    - `TABDRAW_AUTH:<6位PIN>:<DeviceModel>`（Wi-Fi / 熱點認證）
    - `TABDRAW_CLIENT:<DeviceModel>:USB`（USB Loopback 回報型號）
    - `TABDRAW_CMD:START_HOTSPOT_5G` / `TABDRAW_CMD:START_HOTSPOT_5G:FIRST`（已認證才允許）
    - `TABDRAW_CMD:STOP_HOTSPOT_5G`（已認證才允許）
  - Host → Client：
    - `TABDRAW_AUTH:OK` / `TABDRAW_AUTH:FAIL`
    - `TABDRAW_HOST:<localIp>:9999:<w>x<h>`
    - `TABDRAW_HOTSPOT:<ssid_b64>:<pass_b64>:<hsIp>:<is5g>:<pin>`（僅於初始認證或內容實質變更時送出）
    - `TABDRAW_HOTSPOT_READY:<ssid_b64>:<pass_b64>:<hsIp>:<is5g>:<pin>`
    - `TABDRAW_HOTSPOT_ERR:<ERR_CODE>`（如 `5G_UNSUPPORTED`, `NO_PROFILE`, `TIMEOUT`, `NOT_ON`）

---

## 5. 編譯、部署與測試指令（必讀避坑）

### 編譯 Windows Host (`TabDraw_Host.exe`)
*(注意：若 `TabDraw_Host.exe` 正在執行會鎖檔，需先關閉舊視窗/系統匣再覆蓋)*
```powershell
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:C:\AI\TabDraw\TabDraw_Host.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll C:\AI\TabDraw\TabDraw_Host.cs
```

### 編譯 Android APK (`TabDraw.apk`)
- ⚠️ **`.\gradlew.bat` 內建 `gradle-wrapper.jar` 損毀（`no main manifest attribute`）**，請直接呼叫本機已安裝的 **Gradle 8.9**（在沙盒環境內可能因 JVM socket 掛起，需於沙盒外執行）：
```powershell
Set-Location C:\AI\TabDraw
& "C:\Users\unfro\.gradle\wrapper\dists\gradle-8.9-bin\extracted\gradle-8.9\bin\gradle.bat" assembleDebug --offline --no-daemon
Copy-Item "C:\AI\TabDraw\app\build\outputs\apk\debug\app-debug.apk" "C:\AI\TabDraw\TabDraw.apk" -Force
```

### 傳送 APK 至小米平板
- ⚠️ 小米 HyperOS 執行 `adb install -r` 常因 10 秒確認彈窗逾時或網路驗證失敗而回報 `INSTALL_FAILED_USER_RESTRICTED`。
- **最穩做法**：直接 `adb push` 到平板 `Download` 資料夾，請使用者於平板「檔案管理 → 下載」點擊更新安裝：
```powershell
$adb = Join-Path $env:LOCALAPPDATA "Android\Sdk\platform-tools\adb.exe"
& $adb push "C:\AI\TabDraw\TabDraw.apk" "/sdcard/Download/TabDraw.apk"
```

### 執行 17 項自動化回歸測試
*(執行前請先關閉正在運行的 `TabDraw_Host.exe`，以免 Port 9999 衝突)*
```powershell
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:$env:TEMP\TabDrawRegTest.exe /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll C:\AI\TabDraw\tests\TabDrawRegressionTest.cs
& $env:TEMP\TabDrawRegTest.exe
```

---

## 6. 已踩過的大坑與開發紅線（切勿重蹈覆轍）

1. **Android 11+ / 16 套件可見度（`<queries>`）**：
   - 不可移除 `AndroidManifest.xml` 的 `<queries>`，也不可用 `intent.resolveActivity(packageManager)` 作為啟動系統相機的前置門檻，否則在 Android 16 上會永遠回傳 `null`。
2. **Android 生命週期與系統彈窗**：
   - `udpTransmitter.start()/stop()` 必須留在 `onStart()` / `onStop()`（且 `onStop()` 在 `waitingRemoteHotspot || hotspotConnector.isActiveOrConnecting` 時不可斷開）；`HotspotDirectConnector` 不可在 `onPause()` 釋放，否則系統跳出 `WifiNetworkSpecifier` 視窗會瞬間切斷連線。
3. **5G 熱點 NAT 陷阱與反覆掃碼迴圈**：
   - 平板掃碼加入 `192.168.137.x` 後，若仍連往舊的 `192.168.0.x`，Windows ICS NAT 會把來源 IP 改寫，導致雙方無法識別已連上熱點。必須透過 `isDeviceOnHotspotSubnet()` 強制直連 `192.168.137.1`，並在 `192.168.137.x` 網段時永不再退回掃碼器。
4. **低記憶體殺背景重開防禦**：
   - 不可將跨 App（跳去相機掃碼再回來）的狀態只存在記憶體變數中；狀態判斷必須依賴磁碟 `SharedPreferences` + 系統即時網卡 IP（`isDeviceOnHotspotSubnet()`）。
5. **5G 熱點開啟暖機與序列佇列**：
   - 不可用 `Interlocked.CompareExchange` 忙碌即丟棄 `START_HOTSPOT_5G` / `STOP_HOTSPOT_5G`（啟動時的 `QueryHotspotStatusAsync` 會吃掉遠端指令）；且新啟動 5G 熱點後須等 `192.168.137.1` 就緒再暖機 ~1.8 秒才送 `TABDRAW_HOTSPOT_READY`。
6. **不可每秒重複推送 `TABDRAW_HOTSPOT`**：
   - 不可在 1Hz `StartBroadcasting` 中重送 `TABDRAW_HOTSPOT:`，且 Android `SettingsOverlayView` 更新欄位前須檢查 `!hasFocus()`，否則會洗掉使用者輸入。
7. **Windows 防火牆 Public Profile**：
   - Windows 行動熱點介面預設為 `Public` 網路，必須透過防火牆規則放行 `TabDraw_Host.exe` 的 `private,public` TCP 9999 / UDP 9998。
8. **Windows Ink `err=87` 與單筆保護**：
   - 不可因單一點 `InjectSyntheticPointerInput` 回傳 `err=87` 就重置 `penInContact`（必須連續 3 次才重置），否則會造成單筆中斷。
9. **WinForms 啟動 `adb start-server` 死結**：
   - 啟動 ADB daemon 必須使用 `UseShellExecute = true, WindowStyle = Hidden`，不可重定向 stdout/stderr（子進程會繼承管道導致 `WaitForExit` 死鎖）。
10. **非鎖死 QR 視窗與高 DPI**：
    - `HotspotQrForm` 必須維持單一實例 Modeless（`Show(this)`）與 `AutoScaleMode.Dpi`，不可改回 `ShowDialog()` 凍結主視窗。

---

## 7. 全新空白「首次狀態」測試重置方式

- **電腦端**：以 `TabDraw_Host.exe --reset-config` 啟動（會刪除 `%LocalAppData%\TabDraw\hotspot_qr_shown.flag`；GUI 測試按鈕已移除）。
- **平板端**：展開右側設定面板，滑到最底部點 **「🗑 重置所有設定（恢復首次空白狀態）」**（會清空 `tabdraw_prefs.xml` 與 `tabdraw_settings.xml` 並重置所有記憶體欄位）。
- **注意**：首次熱點旗標（`hotspot_qr_shown.flag` 與 `hotspot_first_setup_done`）僅在平板真正透過 `192.168.137.x` 通過 TCP 認證後才會寫入。

---

## 8. 已結案實驗與後續可探索方向

- **藍牙傳輸模式（已實機驗證結案，不再投入，程式碼已清除）**：
  - **方案 A（Bluetooth Classic RFCOMM / SPP）**：已實測以零依賴 Winsock `AF_BTH` + SDP 成功連線並傳輸 V2 28-byte 封包（`Gap=0`），但受限於 2.4GHz 頻段與 RFCOMM 協定排程（實測 `Med=0.09ms | P95=46.20ms | Max=270.95ms`，即使關閉平板 Wi-Fi 亦無改善），且抗積壓覆寫中間點會導致畫圓切邊，達不到繪圖所需的零延遲＋圓滑標準。
  - **方案 B（Android `BluetoothHidDevice`）**：已實測可於 Windows 11 成功辨識為原生 `HID-compliant pen`，但撞上 **Android AOSP `btif_hd.cc` 底層硬性互斥（`HID Device` 與 `HID Host` 無法同時啟用）**，啟用後會中斷小米平板自帶藍牙手寫筆感應，且切換 App 即遭系統 `unregisterAppUid` 強制反註冊；故藍牙手寫筆平板架構上無法採用此路線。
  - **定案**：本專案正式主力固定為 **USB 有線直連（~4ms）** 與 **5GHz 獨立熱點直連（~4.1ms）**，搭配一般 Wi-Fi 有序 TCP。
- **2.4GHz 區網防多邊形平滑保護（De-Burst Pacing）**：
  - 針對沒有 5G 網卡的電腦用戶，在偵測到 Wi-Fi 封包暴衝時自動以每 2–3ms 節奏吐點給 Photoshop，防止中間點被合併成多邊形（5G 熱點與 USB 維持 0ms 直通）。
- **QA 流程建議**：使用者偏好在重大改動完成後，派出獨立第三方測試 Agent 進行程式碼審查＋全新空白狀態測試＋回歸驗證，修到完全 PASS 再交由實機驗收。
