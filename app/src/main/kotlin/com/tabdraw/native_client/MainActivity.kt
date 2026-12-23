package com.tabdraw.native_client

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.content.res.Configuration
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.hardware.display.DisplayManager
import android.net.ConnectivityManager
import android.net.Network
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.widget.*
import androidx.appcompat.app.AppCompatActivity

/**
 * MainActivity (V2):
 * - 頂部控制列：顯示 USB / Wi-Fi TCP 連線與配對狀態、一鍵切換 Wi-Fi / USB、開啟設定面板
 * - 支援 sensorLandscape 左右 180° 橫向翻轉並透過 DisplayListener 維持沉浸全螢幕
 */
class MainActivity : AppCompatActivity() {

    private lateinit var canvasView: StylusCanvasView
    private lateinit var udpTransmitter: UdpTransmitter
    private lateinit var hotspotConnector: HotspotDirectConnector
    private lateinit var settingsOverlay: SettingsOverlayView
    private lateinit var statusBadgeText: TextView
    private lateinit var hotspotQuickBtn: TextView
    private lateinit var scanQrBtn: TextView
    private lateinit var quickModeBtn: TextView
    private lateinit var panelBtn: TextView

    private lateinit var wifiModeBg: GradientDrawable
    private lateinit var usbModeBg: GradientDrawable
    private lateinit var hotspotIdleBg: GradientDrawable
    private lateinit var hotspotConnectingBg: GradientDrawable
    private lateinit var hotspotConnectedBg: GradientDrawable
    private var lastRenderedMode: UdpTransmitter.TransportMode? = null
    private var lastRenderedHotspotState: HotspotDirectConnector.State? = null
    private var lastRenderedWaitingRemote: Boolean = false
    private var lastRenderedOnHotspotTcp: Boolean = false
    @Volatile private var waitingRemoteHotspot: Boolean = false
    private var remoteHotspotTimeoutRunnable: Runnable? = null
    private var pendingCameraRunnable: Runnable? = null
    private var defaultNetworkCallback: ConnectivityManager.NetworkCallback? = null
    private var displayManager: DisplayManager? = null
    private var lastDisplayRotation: Int = -1

    private val displayListener = object : DisplayManager.DisplayListener {
        override fun onDisplayAdded(displayId: Int) {}
        override fun onDisplayRemoved(displayId: Int) {}
        override fun onDisplayChanged(displayId: Int) {
            val curRot = getCurrentDisplayRotation()
            if (curRot != lastDisplayRotation) {
                lastDisplayRotation = curRot
                enterImmersiveMode()
                canvasView.recalcAndInvalidate()
            }
        }
    }

    private val statusHandler = Handler(Looper.getMainLooper())
    private val statusRunnable = object : Runnable {
        override fun run() {
            val isOnline = udpTransmitter.isConnected
            val mode = udpTransmitter.transportMode
            val ip = udpTransmitter.targetIp
            val port = udpTransmitter.targetPort
            val fps = udpTransmitter.fps
            val w = udpTransmitter.hostWidth
            val h = udpTransmitter.hostHeight

            if (waitingRemoteHotspot) {
                statusBadgeText.text = "📶 正在遠端啟動電腦 5G 熱點..."
                statusBadgeText.setTextColor(Color.parseColor("#F59E0B"))
            } else if (hotspotConnector.state == HotspotDirectConnector.State.CONNECTING) {
                statusBadgeText.text = "📶 請在系統彈窗點「連線」加入 ${hotspotConnector.currentSsid}..."
                statusBadgeText.setTextColor(Color.parseColor("#F59E0B"))
            } else if (mode == UdpTransmitter.TransportMode.USB_TCP) {
                if (isOnline) {
                    statusBadgeText.text = "🔌 USB 已連線 ($fps Hz · $w x $h)"
                    statusBadgeText.setTextColor(Color.parseColor("#10B981"))
                } else {
                    statusBadgeText.text = "🔌 等待 USB 直連 (127.0.0.1:$port)..."
                    statusBadgeText.setTextColor(Color.parseColor("#F59E0B"))
                }
            } else {
                val isHotspotLink = (hotspotConnector.state == HotspotDirectConnector.State.CONNECTED ||
                    ip.startsWith("192.168.137.") || udpTransmitter.isDeviceOnHotspotSubnet())
                if (isOnline) {
                    if (isHotspotLink) {
                        udpTransmitter.markFirstHotspotSetupDone()
                    }
                    statusBadgeText.text = if (isHotspotLink) {
                        "📶 5G 熱點直連: $ip ($fps Hz · $w x $h)"
                    } else {
                        "⚡ Wi-Fi TCP: $ip ($fps Hz · $w x $h)"
                    }
                    statusBadgeText.setTextColor(Color.parseColor("#10B981"))
                } else if (udpTransmitter.authStatus == UdpTransmitter.AuthStatus.AUTH_FAILED) {
                    statusBadgeText.text = "🔒 Wi-Fi 需配對碼 → 請點右側 Panel 輸入 6 位數"
                    statusBadgeText.setTextColor(Color.parseColor("#F59E0B"))
                } else if (hotspotConnector.state == HotspotDirectConnector.State.CONNECTED) {
                    statusBadgeText.text = "📶 已連 5G 熱點，連線主機中 ($ip:$port)..."
                    statusBadgeText.setTextColor(Color.parseColor("#38BDF8"))
                } else {
                    statusBadgeText.text = "● 等待電腦連線中 ($ip:$port)..."
                    statusBadgeText.setTextColor(Color.parseColor("#38BDF8"))
                }
            }
            updateQuickModeBtn()
            updateHotspotQuickBtn()
            settingsOverlay.refreshStatus()
            statusHandler.postDelayed(this, 1000)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        displayManager = getSystemService(Context.DISPLAY_SERVICE) as? DisplayManager
        lastDisplayRotation = getCurrentDisplayRotation()

        udpTransmitter = UdpTransmitter(this)
        hotspotConnector = HotspotDirectConnector(this)
        canvasView = StylusCanvasView(this, udpTransmitter)
        settingsOverlay = SettingsOverlayView(this, udpTransmitter, canvasView, hotspotConnector,
            onRequestHotspotToggle = { handleHotspotToggleClick() },
            onSettingsReset = {
                cancelPendingCameraLaunch()
                clearRemoteHotspotWait()
                lastRenderedMode = null
                updateQuickModeBtn()
                updateHotspotQuickBtn()
            }
        )

        hotspotConnector.onStateChanged = { state, message, network ->
            when (state) {
                HotspotDirectConnector.State.CONNECTED -> {
                    udpTransmitter.setBoundNetwork(network, udpTransmitter.hotspotIp)
                    Toast.makeText(this@MainActivity, "✓ $message", Toast.LENGTH_SHORT).show()
                }
                HotspotDirectConnector.State.IDLE,
                HotspotDirectConnector.State.UNAVAILABLE -> {
                    udpTransmitter.setBoundNetwork(null)
                    if (message.isNotEmpty()) {
                        Toast.makeText(this@MainActivity, message, Toast.LENGTH_SHORT).show()
                    }
                }
                HotspotDirectConnector.State.CONNECTING -> {
                    Toast.makeText(this@MainActivity, message, Toast.LENGTH_SHORT).show()
                }
            }
            updateHotspotQuickBtn()
            updateQuickModeBtn()
            settingsOverlay.refreshHotspotState()
            settingsOverlay.refreshModeButtons()
        }

        udpTransmitter.onHotspotConfigSynced = { ssid, _, _, changed ->
            settingsOverlay.refreshHotspotFields()
            if (changed) {
                Toast.makeText(
                    this@MainActivity,
                    "✓ 已自動同步電腦 5G 熱點 ($ssid)，點上方「📶 5G 熱點」即可遠端開啟直連",
                    Toast.LENGTH_LONG
                ).show()
            }
        }

        udpTransmitter.onRemoteHotspotReady = { ssid, pass, _ ->
            clearRemoteHotspotWait()
            settingsOverlay.refreshHotspotFields()
            val isFirst = !udpTransmitter.hasCompletedFirstHotspotSetup
            if (isFirst) {
                // 若是從藍牙或 USB 遠端觸發首次 5G 熱點，先切至 WIFI_TCP，掃碼加入 192.168.137.x 返回後才會自動直連 192.168.137.1
                if (udpTransmitter.transportMode != UdpTransmitter.TransportMode.WIFI_TCP) {
                    udpTransmitter.setTransportMode(UdpTransmitter.TransportMode.WIFI_TCP)
                }
                Toast.makeText(
                    this@MainActivity,
                    "🔔 首次啟動 5G 熱點！電腦已跳出 QR Code，即將開啟掃碼介面請對準電腦掃描設定",
                    Toast.LENGTH_LONG
                ).show()
                scheduleOpenCameraForQrScan(1200L)
            } else {
                // 不提前切 WIFI_TCP 避免在 5G 網路建立前錯撥家裡 Wi-Fi；待 CONNECTED 回調自動切換
                hotspotConnector.connectToHotspot(ssid, pass)
            }
        }

        udpTransmitter.onRemoteHotspotError = { err ->
            clearRemoteHotspotWait()
            val msg = when (err) {
                "5G_UNSUPPORTED" -> "⚠ 電腦無線網卡不支援 5 GHz 熱點，建議改用 USB 直連"
                "NO_PROFILE" -> "⚠ 電腦目前沒有作用中的網路連線，無法開啟熱點"
                "SEND_FAILED" -> "⚠ 傳送指令至電腦失敗，請確認連線狀態後重試"
                else -> "⚠ 電腦端開啟 5G 熱點失敗：$err"
            }
            Toast.makeText(this@MainActivity, msg, Toast.LENGTH_LONG).show()
        }

        registerDefaultNetworkWatcher()

        wifiModeBg = GradientDrawable().apply {
            setColor(Color.parseColor("#2A1B4E"))
            cornerRadius = dp(16).toFloat()
            setStroke(dp(1), Color.parseColor("#7C3AED"))
        }
        usbModeBg = GradientDrawable().apply {
            setColor(Color.parseColor("#059669"))
            cornerRadius = dp(16).toFloat()
            setStroke(dp(1), Color.parseColor("#34D399"))
        }
        hotspotIdleBg = GradientDrawable().apply {
            setColor(Color.parseColor("#16324F"))
            cornerRadius = dp(16).toFloat()
            setStroke(dp(1), Color.parseColor("#38BDF8"))
        }
        hotspotConnectingBg = GradientDrawable().apply {
            setColor(Color.parseColor("#78350F"))
            cornerRadius = dp(16).toFloat()
            setStroke(dp(1), Color.parseColor("#F59E0B"))
        }
        hotspotConnectedBg = GradientDrawable().apply {
            setColor(Color.parseColor("#047857"))
            cornerRadius = dp(16).toFloat()
            setStroke(dp(1), Color.parseColor("#34D399"))
        }

        val rootLayout = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(Color.parseColor("#07050E"))
        }

        val topBar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(18), dp(6), dp(18), dp(6))
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#120B24"))
                setStroke(dp(1), Color.parseColor("#2E1952"))
            }
        }

        val topBarParams = LinearLayout.LayoutParams(
            LinearLayout.LayoutParams.MATCH_PARENT,
            dp(50)
        )

        val logoText = TextView(this).apply {
            text = "🎨 TabDraw"
            setTextColor(Color.parseColor("#FAF5FF"))
            textSize = 14f
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            setPadding(0, 0, dp(14), 0)
        }

        val statusPill = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(12), dp(4), dp(12), dp(4))
            layoutParams = LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1.0f).apply {
                rightMargin = dp(8)
            }
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#221538"))
                cornerRadius = dp(14).toFloat()
                setStroke(dp(1), Color.parseColor("#4C1D95"))
            }
        }

        statusBadgeText = TextView(this).apply {
            text = "● 搜尋主機中..."
            setTextColor(Color.parseColor("#38BDF8"))
            textSize = 11f
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
        }
        statusPill.addView(statusBadgeText)

        hotspotQuickBtn = TextView(this).apply {
            setTextColor(Color.WHITE)
            textSize = 11.5f
            maxLines = 1
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            gravity = Gravity.CENTER
            isClickable = true
            isFocusable = true
            setPadding(dp(13), dp(7), dp(13), dp(7))
            layoutParams = LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT
            ).apply { rightMargin = dp(6) }
            setOnClickListener { handleHotspotToggleClick() }
        }

        scanQrBtn = TextView(this).apply {
            text = "📷 掃碼"
            setTextColor(Color.parseColor("#E0F2FE"))
            textSize = 11f
            maxLines = 1
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            gravity = Gravity.CENTER
            isClickable = true
            isFocusable = true
            setPadding(dp(10), dp(7), dp(10), dp(7))
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#1E293B"))
                cornerRadius = dp(16).toFloat()
                setStroke(dp(1), Color.parseColor("#38BDF8"))
            }
            layoutParams = LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT
            ).apply { rightMargin = dp(8) }
            setOnClickListener { openCameraForQrScan() }
        }

        quickModeBtn = TextView(this).apply {
            setTextColor(Color.WHITE)
            textSize = 11.5f
            maxLines = 1
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            gravity = Gravity.CENTER
            isClickable = true
            isFocusable = true
            setPadding(dp(14), dp(7), dp(14), dp(7))
            layoutParams = LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT
            ).apply { rightMargin = dp(8) }
            setOnClickListener {
                cancelPendingHotspotActions()
                val next = if (udpTransmitter.transportMode == UdpTransmitter.TransportMode.WIFI_TCP) {
                    UdpTransmitter.TransportMode.USB_TCP
                } else {
                    UdpTransmitter.TransportMode.WIFI_TCP
                }
                if (next == UdpTransmitter.TransportMode.USB_TCP && hotspotConnector.isActiveOrConnecting) {
                    hotspotConnector.disconnect()
                }
                udpTransmitter.setTransportMode(next)
                updateQuickModeBtn()
                updateHotspotQuickBtn()
                settingsOverlay.refreshModeButtons()
                val msg = if (next == UdpTransmitter.TransportMode.USB_TCP) "切換至 USB 有線直連模式" else "切換至 Wi-Fi 有序 TCP 模式"
                Toast.makeText(this@MainActivity, msg, Toast.LENGTH_SHORT).show()
            }
        }
        updateHotspotQuickBtn()
        updateQuickModeBtn()

        udpTransmitter.onTransportModeChanged = { mode ->
            if (mode != UdpTransmitter.TransportMode.WIFI_TCP) {
                cancelPendingHotspotActions()
            }
            updateQuickModeBtn()
            updateHotspotQuickBtn()
            settingsOverlay.refreshModeButtons()
        }

        panelBtn = TextView(this).apply {
            text = "⚙ TabDraw Panel"
            setTextColor(Color.WHITE)
            textSize = 12f
            maxLines = 1
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            gravity = Gravity.CENTER
            isClickable = true
            isFocusable = true
            setPadding(dp(16), dp(7), dp(16), dp(7))
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#7C3AED"))
                cornerRadius = dp(16).toFloat()
            }
            setOnClickListener {
                settingsOverlay.togglePanel()
            }
        }

        settingsOverlay.onPanelVisibilityChanged = { isVisible ->
            panelBtn.text = if (isVisible) "✕ 關閉設定 (Close)" else "⚙ TabDraw Panel"
            panelBtn.background = GradientDrawable().apply {
                setColor(Color.parseColor(if (isVisible) "#371A68" else "#7C3AED"))
                cornerRadius = dp(16).toFloat()
                if (isVisible) setStroke(dp(1), Color.parseColor("#A855F7"))
            }
        }

        topBar.addView(logoText)
        topBar.addView(statusPill)
        topBar.addView(hotspotQuickBtn)
        topBar.addView(scanQrBtn)
        topBar.addView(quickModeBtn)
        topBar.addView(panelBtn)

        val canvasContainer = FrameLayout(this).apply {
            layoutParams = LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                0,
                1.0f
            )
        }

        canvasContainer.addView(canvasView, FrameLayout.LayoutParams(
            FrameLayout.LayoutParams.MATCH_PARENT,
            FrameLayout.LayoutParams.MATCH_PARENT
        ))

        val overlayParams = FrameLayout.LayoutParams(
            FrameLayout.LayoutParams.WRAP_CONTENT,
            FrameLayout.LayoutParams.WRAP_CONTENT
        ).apply {
            gravity = Gravity.TOP or Gravity.END
            topMargin = dp(8)
            rightMargin = dp(16)
            bottomMargin = dp(8)
        }
        canvasContainer.addView(settingsOverlay, overlayParams)

        rootLayout.addView(topBar, topBarParams)
        rootLayout.addView(canvasContainer)

        setContentView(rootLayout)
        enterImmersiveMode()
    }

    private fun getCurrentDisplayRotation(): Int {
        return try {
            if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.R) {
                display?.rotation ?: -1
            } else {
                @Suppress("DEPRECATION")
                windowManager.defaultDisplay?.rotation ?: -1
            }
        } catch (_: Exception) { -1 }
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        enterImmersiveMode()
        canvasView.recalcAndInvalidate()
    }

    private fun registerDefaultNetworkWatcher() {
        try {
            val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager ?: return
            val cb = object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) {
                    // 網路切換或掃碼加入 5G 熱點時，立即偵測是否已在 192.168.137.x 並切向 192.168.137.1 直連
                    udpTransmitter.onSystemNetworkChanged()
                }
            }
            defaultNetworkCallback = cb
            cm.registerDefaultNetworkCallback(cb)
        } catch (_: Exception) {}
    }

    private fun unregisterDefaultNetworkWatcher() {
        try {
            val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager ?: return
            defaultNetworkCallback?.let { cm.unregisterNetworkCallback(it) }
            defaultNetworkCallback = null
        } catch (_: Exception) {}
    }

    private fun cancelPendingCameraLaunch() {
        pendingCameraRunnable?.let { statusHandler.removeCallbacks(it) }
        pendingCameraRunnable = null
    }

    private fun scheduleOpenCameraForQrScan(delayMs: Long) {
        cancelPendingCameraLaunch()
        val r = Runnable {
            pendingCameraRunnable = null
            if (!isFinishing && !isDestroyed) {
                openCameraForQrScan()
            }
        }
        pendingCameraRunnable = r
        statusHandler.postDelayed(r, delayMs)
    }

    private fun openCameraForQrScan() {
        // 1. 小米平板優先啟動系統「掃一掃」(com.xiaomi.scanner) 直接進 QR 掃碼模式
        try {
            val miScanner = packageManager.getLaunchIntentForPackage("com.xiaomi.scanner")
            if (miScanner != null) {
                miScanner.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                startActivity(miScanner)
                return
            }
        } catch (_: Exception) {}

        // 2. 通用 Android：直接啟動系統相機（不經 resolveActivity 過濾，避免 Android 11+ 套件可見度限制誤判）
        try {
            val camIntent = Intent(MediaStore.INTENT_ACTION_STILL_IMAGE_CAMERA).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            startActivity(camIntent)
            return
        } catch (_: ActivityNotFoundException) {
        } catch (_: Exception) {}

        // 3. 最後備援：直接嘗試已知相機套件
        try {
            val sysCam = packageManager.getLaunchIntentForPackage("com.android.camera")
            if (sysCam != null) {
                sysCam.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                startActivity(sysCam)
                return
            }
        } catch (_: Exception) {}

        Toast.makeText(this, "找不到系統相機或掃碼 App，請手動開啟相機掃描電腦 QR Code", Toast.LENGTH_LONG).show()
    }

    private fun clearRemoteHotspotWait() {
        waitingRemoteHotspot = false
        remoteHotspotTimeoutRunnable?.let { statusHandler.removeCallbacks(it) }
        remoteHotspotTimeoutRunnable = null
        updateHotspotQuickBtn()
    }

    private fun cancelPendingHotspotActions() {
        cancelPendingCameraLaunch()
        if (waitingRemoteHotspot) {
            clearRemoteHotspotWait()
        }
    }

    private fun handleHotspotToggleClick() {
        // 1. 取消等待遠端開啟
        if (waitingRemoteHotspot) {
            clearRemoteHotspotWait()
            Toast.makeText(this, "已取消等待電腦開啟 5G 熱點", Toast.LENGTH_SHORT).show()
            return
        }

        // 2. 若平板 Wi-Fi 已在電腦 5G 熱點網段 (192.168.137.x)，但目前模式是藍牙或 USB -> 立刻切換為 5G 熱點 TCP，絕不誤送 STOP_HOTSPOT_5G！
        val onHotspotSubnet = udpTransmitter.isDeviceOnHotspotSubnet()
        if (onHotspotSubnet && udpTransmitter.transportMode != UdpTransmitter.TransportMode.WIFI_TCP) {
            udpTransmitter.switchToHotspotTcp()
            lastRenderedMode = null
            updateHotspotQuickBtn()
            updateQuickModeBtn()
            settingsOverlay.refreshModeButtons()
            if (udpTransmitter.pairingPin.length != 6) {
                settingsOverlay.togglePanel(true)
                Toast.makeText(this, "✓ 已切換至 5G 熱點！請填入電腦上的 6 位配對碼並按套用即可開始畫", Toast.LENGTH_LONG).show()
            } else {
                Toast.makeText(this, "✓ 已在 5G 熱點上，正在切換直連 ${udpTransmitter.hotspotIp}:9999...", Toast.LENGTH_SHORT).show()
            }
            return
        }

        // 3. 若已在 5G 熱點直連中（含掃碼連上 192.168.137.x）-> 絕不再重複跳掃碼！
        val onHotspotAlready = hotspotConnector.isActiveOrConnecting || onHotspotSubnet ||
            (udpTransmitter.isConnected && udpTransmitter.transportMode == UdpTransmitter.TransportMode.WIFI_TCP &&
                udpTransmitter.targetIp.startsWith("192.168.137."))
        if (onHotspotAlready) {
            // 若平板透過掃碼連上 5G 熱點，但剛重置過還沒有 6 位配對碼 -> 直接開設定面板提示輸入配對碼，絕不退回掃碼！
            if (onHotspotSubnet && !udpTransmitter.isConnected && udpTransmitter.pairingPin.length != 6) {
                settingsOverlay.togglePanel(true)
                Toast.makeText(this, "✓ 已連上 5G 熱點！請填入電腦上的 6 位配對碼並按套用即可開始畫", Toast.LENGTH_LONG).show()
                return
            }
            if (onHotspotSubnet && !udpTransmitter.isConnected) {
                // 已在 5G 熱點網段但尚未連上 TCP -> 強制立刻重連 192.168.137.1（不中斷熱點也不跳掃碼）
                udpTransmitter.onSystemNetworkChanged()
                Toast.makeText(this, "✓ 已在 5G 熱點上，正在直連 ${udpTransmitter.hotspotIp}:9999...", Toast.LENGTH_SHORT).show()
                return
            }
            val sentStop = udpTransmitter.requestRemoteStopHotspot5G()
            if (hotspotConnector.isActiveOrConnecting) {
                if (sentStop) {
                    statusHandler.postDelayed({ hotspotConnector.disconnect() }, 250L)
                } else {
                    hotspotConnector.disconnect()
                }
            } else if (sentStop) {
                Toast.makeText(this, "已通知電腦關閉 5G 熱點，平板將恢復原本 Wi-Fi", Toast.LENGTH_SHORT).show()
            }
            return
        }

        val isFirst = !udpTransmitter.hasCompletedFirstHotspotSetup

        // 3. 若目前已連上電腦（家裡 Wi-Fi 或 USB）-> 遠端呼叫電腦端啟動 5G 熱點（首次會自動彈出電腦 QR Code！）
        if (udpTransmitter.isConnected) {
            waitingRemoteHotspot = true
            updateHotspotQuickBtn()
            udpTransmitter.requestRemoteStartHotspot5G(isFirst)
            Toast.makeText(
                this,
                if (isFirst) "📶 首次啟動：正在呼叫電腦開啟 5G 熱點並顯示 QR Code..." else "📶 正在呼叫電腦開啟 5G 直連熱點...",
                Toast.LENGTH_SHORT
            ).show()
            val timeout = Runnable {
                if (waitingRemoteHotspot) {
                    clearRemoteHotspotWait()
                    val ssid = udpTransmitter.hotspotSsid.trim()
                    if (ssid.isNotEmpty() && !isFirst) {
                        hotspotConnector.connectToHotspot(ssid, udpTransmitter.hotspotPassphrase)
                    } else {
                        Toast.makeText(this, "⚠ 電腦端回應逾時，請確認電腦 TabDraw 已開啟", Toast.LENGTH_LONG).show()
                    }
                }
            }
            remoteHotspotTimeoutRunnable = timeout
            statusHandler.postDelayed(timeout, 28_000L)
            return
        }

        // 4. 尚未連上電腦（例如平板先開）：首次 -> 提示掃電腦 QR Code 並自動開相機；非首次 -> 直接嘗試連線已記住的 5G 熱點
        val ssid = udpTransmitter.hotspotSsid.trim()
        val pass = udpTransmitter.hotspotPassphrase
        if (isFirst || ssid.isEmpty()) {
            Toast.makeText(
                this,
                "🔔 首次啟動 5G 熱點：請先在電腦端開啟 5G 熱點顯示 QR Code，即將自動開啟掃碼介面！",
                Toast.LENGTH_LONG
            ).show()
            scheduleOpenCameraForQrScan(1200L)
            return
        }

        if (udpTransmitter.transportMode != UdpTransmitter.TransportMode.WIFI_TCP) {
            udpTransmitter.setTransportMode(UdpTransmitter.TransportMode.WIFI_TCP)
        }
        hotspotConnector.connectToHotspot(ssid, pass)
    }

    private fun updateHotspotQuickBtn() {
        val st = hotspotConnector.state
        val wait = waitingRemoteHotspot
        val inWifiMode = (udpTransmitter.transportMode == UdpTransmitter.TransportMode.WIFI_TCP)
        val onHotspotTcp = inWifiMode && (udpTransmitter.isDeviceOnHotspotSubnet() ||
            (udpTransmitter.isConnected && udpTransmitter.targetIp.startsWith("192.168.137.")))
        if (st == lastRenderedHotspotState && wait == lastRenderedWaitingRemote && onHotspotTcp == lastRenderedOnHotspotTcp) return
        lastRenderedHotspotState = st
        lastRenderedWaitingRemote = wait
        lastRenderedOnHotspotTcp = onHotspotTcp
        when {
            wait -> {
                hotspotQuickBtn.text = "📶 呼叫電腦中..."
                hotspotQuickBtn.background = hotspotConnectingBg
            }
            st == HotspotDirectConnector.State.CONNECTED || onHotspotTcp -> {
                hotspotQuickBtn.text = "📶 斷開 5G"
                hotspotQuickBtn.background = hotspotConnectedBg
            }
            st == HotspotDirectConnector.State.CONNECTING -> {
                hotspotQuickBtn.text = "📶 連線 5G 中..."
                hotspotQuickBtn.background = hotspotConnectingBg
            }
            else -> {
                hotspotQuickBtn.text = "📶 5G 熱點"
                hotspotQuickBtn.background = hotspotIdleBg
            }
        }
    }

    private fun updateQuickModeBtn() {
        if (!::quickModeBtn.isInitialized) return
        val current = udpTransmitter.transportMode
        if (current == lastRenderedMode) return
        lastRenderedMode = current
        val isUsb = (current == UdpTransmitter.TransportMode.USB_TCP)
        quickModeBtn.text = if (isUsb) "🔌 USB 模式" else "🌐 Wi-Fi 模式"
        quickModeBtn.background = if (isUsb) usbModeBg else wifiModeBg
    }

    override fun onStart() {
        super.onStart()
        udpTransmitter.start()
        statusHandler.removeCallbacks(statusRunnable)
        statusHandler.post(statusRunnable)
    }

    override fun onResume() {
        super.onResume()
        enterImmersiveMode()
        displayManager?.registerDisplayListener(displayListener, statusHandler)
        // 從系統相機 / 掃碼器返回時立即重新檢查網段，若剛加入 5G 熱點立刻直連 192.168.137.1
        udpTransmitter.onSystemNetworkChanged()
    }

    override fun onPause() {
        super.onPause()
        cancelPendingCameraLaunch()
        displayManager?.unregisterDisplayListener(displayListener)
    }

    override fun onStop() {
        super.onStop()
        statusHandler.removeCallbacks(statusRunnable)
        // 若正在等待電腦開啟 5G 或正透過系統彈窗連線中，不要在暫時遮罩/切相機時提前中斷連線
        if (!waitingRemoteHotspot && !hotspotConnector.isActiveOrConnecting) {
            udpTransmitter.stop()
        }
    }

    override fun onDestroy() {
        super.onDestroy()
        settingsOverlay.dismissDialogs()
        cancelPendingCameraLaunch()
        clearRemoteHotspotWait()
        unregisterDefaultNetworkWatcher()
        hotspotConnector.disconnect()
        udpTransmitter.destroy()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) enterImmersiveMode()
    }

    private fun enterImmersiveMode() {
        if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.R) {
            window.insetsController?.let { ctrl ->
                ctrl.hide(WindowInsets.Type.statusBars() or WindowInsets.Type.navigationBars())
                ctrl.systemBarsBehavior =
                    WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        } else {
            @Suppress("DEPRECATION")
            window.decorView.systemUiVisibility = (
                View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                or View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                or View.SYSTEM_UI_FLAG_FULLSCREEN
            )
        }
    }

    private fun dp(value: Int): Int =
        (value * resources.displayMetrics.density + 0.5f).toInt()
}
