package com.tabdraw.native_client

import android.app.Activity
import android.app.AlertDialog
import android.content.Context
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.text.InputFilter
import android.text.InputType
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.widget.*

/**
 * SettingsOverlayView — 深紫色系科技感設定面板（內建 ScrollView + Wi-Fi 6位配對碼輸入）
 */
class SettingsOverlayView(
    private val activity: Activity,
    private val transmitter: UdpTransmitter,
    private val canvasView: StylusCanvasView,
    private val hotspotConnector: HotspotDirectConnector,
    private val onRequestHotspotToggle: () -> Unit,
    private val onSettingsReset: () -> Unit = {}
) : LinearLayout(activity) {

    companion object {
        const val PREFS_NAME = "tabdraw_settings"
        const val KEY_AUTO_SLEEP = "pref_auto_sleep"
        const val KEY_LOCAL_STROKE = "pref_local_stroke"
    }

    private val pinInput: EditText
    private val hotspotSsidInput: EditText
    private val hotspotPassInput: EditText
    private val btnHotspotDirect: Button
    private val ipInput: EditText
    private val portInput: EditText
    private val statusIndicator: TextView
    private val autoSleepCheckBox: CheckBox
    private val localStrokeCheckBox: CheckBox
    private val btnModeWifi: Button
    private val btnModeUsb: Button
    private val panelContainer: ScrollView
    private var activeResetDialog: AlertDialog? = null

    var onPanelVisibilityChanged: ((Boolean) -> Unit)? = null

    init {
        orientation = VERTICAL
        gravity = Gravity.END
        elevation = 25f

        val prefs = activity.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        val initialAutoSleep = prefs.getBoolean(KEY_AUTO_SLEEP, true)
        val initialLocalStroke = prefs.getBoolean(KEY_LOCAL_STROKE, true)
        applyScreenLockPolicy(initialAutoSleep)
        canvasView.showLocalStroke = initialLocalStroke

        val panelWidth = dp(370)
        panelContainer = ScrollView(activity).apply {
            visibility = View.GONE
            isVerticalScrollBarEnabled = true
            isFillViewport = false
            layoutParams = LayoutParams(panelWidth, LayoutParams.WRAP_CONTENT).apply {
                gravity = Gravity.END
            }
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#F5100B1E"))
                cornerRadius = dp(16).toFloat()
                setStroke(dp(1.5f), Color.parseColor("#7C3AED"))
            }
        }

        val bodyLayout = LinearLayout(activity).apply {
            orientation = VERTICAL
            layoutParams = FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.WRAP_CONTENT
            )
            setPadding(dp(18), dp(14), dp(18), dp(16))
        }

        val titleView = TextView(activity).apply {
            text = "⚙ TABDRAW SETTINGS (V2)"
            setTextColor(Color.parseColor("#FAF5FF"))
            textSize = 13f
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            setPadding(0, 0, 0, dp(4))
        }

        statusIndicator = TextView(activity).apply {
            text = getStatusDescription()
            setTextColor(Color.parseColor("#38BDF8"))
            textSize = 10f
            typeface = Typeface.MONOSPACE
            setPadding(0, 0, 0, dp(8))
        }

        val modeLabel = TextView(activity).apply {
            text = "傳輸連線模式 (有序 TCP_NODELAY)"
            setTextColor(Color.parseColor("#C084FC"))
            textSize = 10.5f
            setPadding(dp(2), dp(2), dp(2), dp(4))
        }

        val modeRow = LinearLayout(activity).apply {
            orientation = HORIZONTAL
            layoutParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
        }

        btnModeWifi = Button(activity).apply {
            text = "🌐 Wi-Fi TCP"
            textSize = 11.5f
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            layoutParams = LayoutParams(0, dp(38), 1f).apply { rightMargin = dp(4) }
            setOnClickListener {
                transmitter.setTransportMode(UdpTransmitter.TransportMode.WIFI_TCP)
                refreshModeButtons()
                Toast.makeText(context, "已切換為 Wi-Fi 有序 TCP 模式", Toast.LENGTH_SHORT).show()
            }
        }

        btnModeUsb = Button(activity).apply {
            text = "🔌 USB 直連"
            textSize = 11.5f
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            layoutParams = LayoutParams(0, dp(38), 1f).apply { leftMargin = dp(4) }
            setOnClickListener {
                if (hotspotConnector.isActiveOrConnecting) {
                    hotspotConnector.disconnect()
                }
                transmitter.setTransportMode(UdpTransmitter.TransportMode.USB_TCP)
                refreshModeButtons()
                Toast.makeText(context, "已切換為 USB 有線直連模式", Toast.LENGTH_SHORT).show()
            }
        }
        modeRow.addView(btnModeWifi)
        modeRow.addView(btnModeUsb)
        refreshModeButtons()

        localStrokeCheckBox = CheckBox(activity).apply {
            text = "顯示平板本地筆跡 (關閉可降至最低負荷)"
            isChecked = initialLocalStroke
            setTextColor(Color.parseColor("#E9D5FF"))
            textSize = 11f
            setOnCheckedChangeListener { _, isChecked ->
                prefs.edit().putBoolean(KEY_LOCAL_STROKE, isChecked).apply()
                canvasView.showLocalStroke = isChecked
            }
        }

        autoSleepCheckBox = CheckBox(activity).apply {
            text = "允許平板自動鎖定螢幕 (休眠)"
            isChecked = initialAutoSleep
            setTextColor(Color.parseColor("#E9D5FF"))
            textSize = 11f
            setOnCheckedChangeListener { _, isChecked ->
                prefs.edit().putBoolean(KEY_AUTO_SLEEP, isChecked).apply()
                applyScreenLockPolicy(isChecked)
                val tip = if (isChecked) "已啟用：隨系統定時休眠" else "已關閉：繪圖期間保持螢幕常亮"
                Toast.makeText(context, tip, Toast.LENGTH_SHORT).show()
            }
        }

        val divider = View(activity).apply {
            setBackgroundColor(Color.parseColor("#2E1B4E"))
            layoutParams = LayoutParams(LayoutParams.MATCH_PARENT, dp(1)).apply {
                setMargins(0, dp(6), 0, dp(6))
            }
        }

        // ── Wi-Fi 6 位數配對碼 ──────────────────────────────────────
        val pinLabel = TextView(activity).apply {
            text = "🔒 WI-FI 配對碼 (請輸入電腦控制台上的 6 位數字)"
            setTextColor(Color.parseColor("#FBBF24"))
            textSize = 10f
            setPadding(dp(2), dp(2), dp(2), dp(2))
        }

        pinInput = EditText(activity).apply {
            setText(transmitter.pairingPin)
            setTextColor(Color.parseColor("#FEF08A"))
            setHintTextColor(Color.parseColor("#6B7280"))
            hint = "例如 482915"
            inputType = InputType.TYPE_CLASS_NUMBER
            filters = arrayOf(InputFilter.LengthFilter(6))
            textSize = 14f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            layoutParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#251B42"))
                cornerRadius = dp(8).toFloat()
                setStroke(dp(1), Color.parseColor("#D97706"))
            }
            setPadding(dp(12), dp(7), dp(12), dp(7))
        }

        // ── 5G 直連熱點設定（可由電腦自動同步） ───────────────────────
        val hotspotLabel = TextView(activity).apply {
            text = "📶 5G 熱點直連（已連過電腦會自動同步，免手動輸入）"
            setTextColor(Color.parseColor("#34D399"))
            textSize = 10f
            setPadding(dp(2), dp(8), dp(2), dp(2))
        }

        hotspotSsidInput = EditText(activity).apply {
            setText(transmitter.hotspotSsid)
            setTextColor(Color.WHITE)
            setHintTextColor(Color.parseColor("#6B7280"))
            hint = "5G 熱點名稱 (SSID)"
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
            textSize = 12f
            layoutParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#162A36"))
                cornerRadius = dp(8).toFloat()
                setStroke(dp(1), Color.parseColor("#0D9488"))
            }
            setPadding(dp(12), dp(7), dp(12), dp(7))
        }

        hotspotPassInput = EditText(activity).apply {
            setText(transmitter.hotspotPassphrase)
            setTextColor(Color.WHITE)
            setHintTextColor(Color.parseColor("#6B7280"))
            hint = "5G 熱點密碼 (Passphrase)"
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
            textSize = 12f
            layoutParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(5)
            }
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#162A36"))
                cornerRadius = dp(8).toFloat()
                setStroke(dp(1), Color.parseColor("#0D9488"))
            }
            setPadding(dp(12), dp(7), dp(12), dp(7))
        }

        btnHotspotDirect = Button(activity).apply {
            text = "📶 一鍵彈窗連 5G 熱點"
            setTextColor(Color.WHITE)
            textSize = 11.5f
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            layoutParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(6)
            }
            setPadding(dp(12), dp(8), dp(12), dp(8))
            setOnClickListener {
                handleHotspotDirectClick()
            }
        }
        refreshHotspotState()

        val ipLabel = TextView(activity).apply {
            text = "TARGET IP (Wi-Fi 電腦位址，可自動探索)"
            setTextColor(Color.parseColor("#C084FC"))
            textSize = 10f
            setPadding(dp(2), dp(6), dp(2), dp(2))
        }

        ipInput = EditText(activity).apply {
            setText(transmitter.targetIp)
            setTextColor(Color.WHITE)
            setHintTextColor(Color.parseColor("#6B7280"))
            hint = "192.168.x.x"
            inputType = InputType.TYPE_CLASS_PHONE
            textSize = 12.5f
            layoutParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#251B42"))
                cornerRadius = dp(8).toFloat()
                setStroke(dp(1), Color.parseColor("#581C87"))
            }
            setPadding(dp(12), dp(7), dp(12), dp(7))
        }

        val portLabel = TextView(activity).apply {
            text = "TCP PORT (預設 9999)"
            setTextColor(Color.parseColor("#C084FC"))
            textSize = 10f
            setPadding(dp(2), dp(6), dp(2), dp(2))
        }

        portInput = EditText(activity).apply {
            setText(transmitter.targetPort.toString())
            setTextColor(Color.WHITE)
            inputType = InputType.TYPE_CLASS_NUMBER
            textSize = 12.5f
            layoutParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#251B42"))
                cornerRadius = dp(8).toFloat()
                setStroke(dp(1), Color.parseColor("#581C87"))
            }
            setPadding(dp(12), dp(7), dp(12), dp(7))
        }

        val applyBtn = Button(activity).apply {
            text = "✦ APPLY CONNECT (套用並重連)"
            setTextColor(Color.WHITE)
            textSize = 11.5f
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#7C3AED"))
                cornerRadius = dp(8).toFloat()
            }
            setPadding(dp(14), dp(8), dp(14), dp(8))
            setOnClickListener { applySettings() }
        }

        val applyBtnParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(10)
        }

        val closeBtn = Button(activity).apply {
            text = "✕ 收合面板 (Close)"
            setTextColor(Color.parseColor("#C084FC"))
            textSize = 11f
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#1B122C"))
                cornerRadius = dp(8).toFloat()
                setStroke(dp(1), Color.parseColor("#4C1D95"))
            }
            setPadding(dp(14), dp(7), dp(14), dp(7))
            setOnClickListener { togglePanel(false) }
        }

        val closeBtnParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(6)
        }

        val resetAllBtn = Button(activity).apply {
            text = "🗑 重置所有設定（恢復首次空白狀態）"
            setTextColor(Color.parseColor("#FCA5A5"))
            textSize = 10.5f
            background = GradientDrawable().apply {
                setColor(Color.parseColor("#2A1215"))
                cornerRadius = dp(8).toFloat()
                setStroke(dp(1), Color.parseColor("#991B1B"))
            }
            setPadding(dp(12), dp(7), dp(12), dp(7))
            setOnClickListener { confirmResetAllSettings() }
        }

        val resetBtnParams = LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
            topMargin = dp(8)
        }

        bodyLayout.addView(titleView)
        bodyLayout.addView(statusIndicator)
        bodyLayout.addView(modeLabel)
        bodyLayout.addView(modeRow)
        bodyLayout.addView(localStrokeCheckBox)
        bodyLayout.addView(autoSleepCheckBox)
        bodyLayout.addView(divider)
        bodyLayout.addView(pinLabel)
        bodyLayout.addView(pinInput)
        bodyLayout.addView(hotspotLabel)
        bodyLayout.addView(hotspotSsidInput)
        bodyLayout.addView(hotspotPassInput)
        bodyLayout.addView(btnHotspotDirect)
        bodyLayout.addView(ipLabel)
        bodyLayout.addView(ipInput)
        bodyLayout.addView(portLabel)
        bodyLayout.addView(portInput)
        bodyLayout.addView(applyBtn, applyBtnParams)
        bodyLayout.addView(closeBtn, closeBtnParams)
        bodyLayout.addView(resetAllBtn, resetBtnParams)

        panelContainer.addView(bodyLayout)
        addView(panelContainer)
    }

    fun refreshModeButtons() {
        val isUsb = (transmitter.transportMode == UdpTransmitter.TransportMode.USB_TCP)
        btnModeWifi.setTextColor(if (!isUsb) Color.WHITE else Color.parseColor("#9CA3AF"))
        btnModeWifi.background = GradientDrawable().apply {
            setColor(Color.parseColor(if (!isUsb) "#7C3AED" else "#1E1535"))
            cornerRadius = dp(8).toFloat()
            setStroke(dp(1), Color.parseColor(if (!isUsb) "#C084FC" else "#4C1D95"))
        }

        btnModeUsb.setTextColor(if (isUsb) Color.WHITE else Color.parseColor("#9CA3AF"))
        btnModeUsb.background = GradientDrawable().apply {
            setColor(Color.parseColor(if (isUsb) "#059669" else "#1E1535"))
            cornerRadius = dp(8).toFloat()
            setStroke(dp(1), Color.parseColor(if (isUsb) "#34D399" else "#4C1D95"))
        }
        statusIndicator.text = getStatusDescription()
    }

    private fun applyScreenLockPolicy(allowAutoSleep: Boolean) {
        activity.runOnUiThread {
            if (allowAutoSleep) {
                activity.window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            } else {
                activity.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            }
        }
    }

    fun refreshHotspotFields() {
        if (!hotspotSsidInput.hasFocus() && hotspotSsidInput.text.toString() != transmitter.hotspotSsid) {
            hotspotSsidInput.setText(transmitter.hotspotSsid)
        }
        if (!hotspotPassInput.hasFocus() && hotspotPassInput.text.toString() != transmitter.hotspotPassphrase) {
            hotspotPassInput.setText(transmitter.hotspotPassphrase)
        }
        if (!pinInput.hasFocus() && pinInput.text.toString() != transmitter.pairingPin) {
            pinInput.setText(transmitter.pairingPin)
        }
        refreshHotspotState()
    }

    fun refreshHotspotState() {
        val st = hotspotConnector.state
        when (st) {
            HotspotDirectConnector.State.CONNECTED -> {
                btnHotspotDirect.text = "⏹ 斷開 5G 熱點（恢復家裡 Wi-Fi）"
                btnHotspotDirect.background = GradientDrawable().apply {
                    setColor(Color.parseColor("#991B1B"))
                    cornerRadius = dp(8).toFloat()
                    setStroke(dp(1), Color.parseColor("#F87171"))
                }
            }
            HotspotDirectConnector.State.CONNECTING -> {
                btnHotspotDirect.text = "📶 等待系統彈窗確認中（點此取消）"
                btnHotspotDirect.background = GradientDrawable().apply {
                    setColor(Color.parseColor("#92400E"))
                    cornerRadius = dp(8).toFloat()
                    setStroke(dp(1), Color.parseColor("#F59E0B"))
                }
            }
            else -> {
                val ssidHint = transmitter.hotspotSsid.takeIf { it.isNotEmpty() }?.let { " ($it)" } ?: ""
                btnHotspotDirect.text = "📶 一鍵切換 5G 熱點直連$ssidHint"
                btnHotspotDirect.background = GradientDrawable().apply {
                    setColor(Color.parseColor("#047857"))
                    cornerRadius = dp(8).toFloat()
                    setStroke(dp(1), Color.parseColor("#34D399"))
                }
            }
        }
    }

    private fun handleHotspotDirectClick() {
        saveHotspotInputs()
        val pin = pinInput.text.toString().trim()
        if (pin.length == 6 && pin != transmitter.pairingPin) {
            // 只儲存配對碼，絕不提前 reconnectNow() 斷開現有 TCP，確保遠端 START_HOTSPOT_5G 指令能順利送出
            transmitter.savePinOnly(pin)
        }
        onRequestHotspotToggle()
    }

    private fun saveHotspotInputs() {
        val ssid = hotspotSsidInput.text.toString().trim()
        val pass = hotspotPassInput.text.toString()
        transmitter.updateHotspotConfig(ssid, pass, transmitter.hotspotIp)
    }

    fun dismissDialogs() {
        try { activeResetDialog?.dismiss() } catch (_: Exception) {}
        activeResetDialog = null
    }

    private fun confirmResetAllSettings() {
        dismissDialogs()
        activeResetDialog = AlertDialog.Builder(activity)
            .setTitle("重置所有 TabDraw 設定？")
            .setMessage("這將清除已儲存的 5G 熱點名稱/密碼、首次設定紀錄、配對碼與 IP，讓平板恢復成全新首次啟動狀態。")
            .setPositiveButton("確定重置") { _, _ ->
                hotspotConnector.disconnect()
                val settingsPrefs = activity.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                settingsPrefs.edit().clear().apply()
                localStrokeCheckBox.isChecked = true
                autoSleepCheckBox.isChecked = true
                canvasView.showLocalStroke = true
                applyScreenLockPolicy(true)
                transmitter.resetAllConfig()
                hotspotSsidInput.clearFocus()
                hotspotPassInput.clearFocus()
                pinInput.clearFocus()
                ipInput.clearFocus()
                portInput.clearFocus()
                hotspotSsidInput.setText("")
                hotspotPassInput.setText("")
                pinInput.setText("")
                ipInput.setText(transmitter.targetIp)
                portInput.setText(transmitter.targetPort.toString())
                refreshModeButtons()
                refreshHotspotState()
                onSettingsReset()
                Toast.makeText(context, "✓ 已清除所有設定，恢復成全新首次狀態", Toast.LENGTH_LONG).show()
            }
            .setNegativeButton("取消", null)
            .show()
    }

    fun togglePanel(forceVisible: Boolean? = null) {
        val willBeVisible = forceVisible ?: (panelContainer.visibility != View.VISIBLE)
        if (willBeVisible) {
            panelContainer.visibility = View.VISIBLE
            refreshModeButtons()
            refreshHotspotFields()
            ipInput.setText(transmitter.targetIp)
            portInput.setText(transmitter.targetPort.toString())
        } else {
            panelContainer.visibility = View.GONE
        }
        onPanelVisibilityChanged?.invoke(willBeVisible)
    }

    val isPanelOpen: Boolean
        get() = panelContainer.visibility == View.VISIBLE

    fun refreshStatus() {
        if (panelContainer.visibility == View.VISIBLE) {
            statusIndicator.text = getStatusDescription()
        }
    }

    private fun getStatusDescription(): String {
        val modeTag = if (transmitter.transportMode == UdpTransmitter.TransportMode.USB_TCP) "USB TCP" else "Wi-Fi TCP"
        val sent = transmitter.sentCount.get()
        val drop = transmitter.droppedCount.get()
        val fail = transmitter.failedCount.get()
        val stateLine = when {
            transmitter.isConnected -> "⚡ [$modeTag] 已連線 · ${transmitter.hostWidth}x${transmitter.hostHeight}"
            transmitter.transportMode == UdpTransmitter.TransportMode.WIFI_TCP &&
                transmitter.authStatus == UdpTransmitter.AuthStatus.AUTH_FAILED ->
                "🔒 [$modeTag] 需輸入正確 6 位配對碼"
            else -> "● [$modeTag] 等待連線中..."
        }
        return "$stateLine\n送出: $sent | 佇列淘汰: $drop | 失敗: $fail"
    }

    private fun applySettings() {
        saveHotspotInputs()
        val ip   = ipInput.text.toString().trim().ifEmpty { transmitter.targetIp }
        val port = portInput.text.toString().trim().toIntOrNull() ?: UdpTransmitter.DEFAULT_PORT
        val pin  = pinInput.text.toString().trim()
        transmitter.updateConnectionConfig(ip, port, pin)
        transmitter.autoDiscovered = false
        statusIndicator.text = getStatusDescription()
        val msg = if (transmitter.transportMode == UdpTransmitter.TransportMode.USB_TCP) {
            "✓ 正在重連 USB 127.0.0.1:$port"
        } else if (pin.length != 6) {
            "⚠ 請輸入電腦端顯示的 6 位數字配對碼"
        } else {
            "✓ 正在以配對碼連線 $ip:$port"
        }
        Toast.makeText(context, msg, Toast.LENGTH_SHORT).show()
        if (transmitter.transportMode == UdpTransmitter.TransportMode.USB_TCP || pin.length == 6) {
            togglePanel(false)
        }
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        super.onTouchEvent(event)
        return true
    }

    private fun dp(value: Int): Int =
        (value * resources.displayMetrics.density + 0.5f).toInt()

    private fun dp(value: Float): Int =
        (value * resources.displayMetrics.density + 0.5f).toInt()
}
