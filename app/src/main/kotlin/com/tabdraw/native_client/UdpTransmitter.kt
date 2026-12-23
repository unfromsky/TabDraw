package com.tabdraw.native_client

import android.content.Context
import android.net.Network
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.Process
import android.util.Base64
import android.util.Log
import kotlinx.coroutines.*
import java.io.BufferedReader
import java.io.InputStreamReader
import java.io.OutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Socket
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

/**
 * UdpTransmitter — V2 雙通道有序 TCP_NODELAY 筆跡傳輸層 (Wi-Fi TCP 配對 + USB ADB TCP)
 *
 * 架構升級：
 * 1. Wi-Fi 與 USB 均採有序 TCP + TCP_NODELAY（徹底消除 Wi-Fi UDP 掉包與亂序切斷筆畫）；UDP 9998 僅負責自動探索
 * 2. Wi-Fi 連線需透過 6 位數 PIN 配對碼向電腦端驗證 (TABDRAW_AUTH:<PIN>:<Model>)；USB Loopback 免配對
 * 3. 每次斷線／重連必定清空待送佇列，絕不回放過期舊筆跡
 * 4. AtomicLong sessionGen 代次隔離 + 非阻塞安全關 Socket，杜絕主執行緒 ANR 與舊執行緒干擾
 */
class UdpTransmitter(private val appContext: Context? = null) {

    enum class TransportMode {
        WIFI_TCP,
        USB_TCP
    }

    enum class AuthStatus {
        NONE,
        AUTH_OK,
        AUTH_FAILED
    }

    companion object {
        private const val TAG = "UdpTransmitter"
        const val DEFAULT_IP   = "192.168.0.13"
        const val DEFAULT_PORT = 9999
        const val DISCOVERY_PORT = 9998
        private const val PREFS_NAME = "tabdraw_prefs"
        private const val KEY_IP = "last_ip"
        private const val KEY_LAN_IP = "last_lan_ip"
        private const val KEY_PORT = "last_port"
        private const val KEY_PIN = "pairing_pin"
        private const val KEY_MODE = "transport_mode"
        private const val KEY_HOTSPOT_SSID = "hotspot_ssid"
        private const val KEY_HOTSPOT_PASS = "hotspot_pass"
        private const val KEY_HOTSPOT_IP = "hotspot_ip"
        private const val KEY_HOTSPOT_SETUP_DONE = "hotspot_first_setup_done"
        const val DEFAULT_HOTSPOT_IP = "192.168.137.1"
        private const val MAX_QUEUE_SIZE = 64
    }

    private val mainHandler = Handler(Looper.getMainLooper())
    private val prefs = appContext?.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    @Volatile var lastLanIp: String = loadInitialLanIp()
    @Volatile var targetIp: String = prefs?.getString(KEY_IP, DEFAULT_IP) ?: DEFAULT_IP
    @Volatile var targetPort: Int  = prefs?.getInt(KEY_PORT, DEFAULT_PORT) ?: DEFAULT_PORT
    @Volatile var pairingPin: String = prefs?.getString(KEY_PIN, "") ?: ""
    @Volatile var hotspotSsid: String = prefs?.getString(KEY_HOTSPOT_SSID, "") ?: ""
    @Volatile var hotspotPassphrase: String = prefs?.getString(KEY_HOTSPOT_PASS, "") ?: ""
    @Volatile var hotspotIp: String = prefs?.getString(KEY_HOTSPOT_IP, DEFAULT_HOTSPOT_IP) ?: DEFAULT_HOTSPOT_IP
    @Volatile var hasCompletedFirstHotspotSetup: Boolean = prefs?.getBoolean(KEY_HOTSPOT_SETUP_DONE, false) ?: false
        private set
    @Volatile var boundNetwork: Network? = null
        private set
    @Volatile var autoDiscovered: Boolean = false

    private fun loadInitialLanIp(): String {
        val savedLan = prefs?.getString(KEY_LAN_IP, null)
        if (!savedLan.isNullOrBlank() && !savedLan.startsWith("192.168.137.")) return savedLan
        val savedIp = prefs?.getString(KEY_IP, null)
        if (!savedIp.isNullOrBlank() && !savedIp.startsWith("192.168.137.")) return savedIp
        return DEFAULT_IP
    }
    @Volatile var transportMode: TransportMode = loadSavedMode()
        private set

    @Volatile var hostWidth: Int = 1920
    @Volatile var hostHeight: Int = 1080
    @Volatile var authStatus: AuthStatus = AuthStatus.NONE
        private set

    @Volatile private var tcpConnectedAndAuthed: Boolean = false

    val isConnected: Boolean
        get() = tcpConnectedAndAuthed

    var onHostResolutionChanged: ((Int, Int) -> Unit)? = null
    var onConnectionStateChanged: ((Boolean, String, Int) -> Unit)? = null
    var onTransportModeChanged: ((TransportMode) -> Unit)? = null
    var onAuthStatusChanged: ((AuthStatus) -> Unit)? = null
    var onHotspotConfigSynced: ((String, String, String, Boolean) -> Unit)? = null
    var onRemoteHotspotReady: ((String, String, String) -> Unit)? = null
    var onRemoteHotspotError: ((String) -> Unit)? = null

    // ── 保序 64 格佇列 ────────────────────────────────────────────
    private val queueLock = Object()
    private val packetQueue = ArrayDeque<ByteArray>(MAX_QUEUE_SIZE)

    private var discoverySocket: DatagramSocket? = null
    private var wifiLock: WifiManager.WifiLock? = null

    private val tcpStateLock = Any()
    private val tcpWriteLock = Any()
    private val retryWakeLock = Object()
    @Volatile private var tcpSocket: Socket? = null
    @Volatile private var connectingSocket: Socket? = null
    @Volatile private var tcpOut: OutputStream? = null

    private val sessionGen = AtomicLong(0L)
    @Volatile private var isStarted = false
    private var senderThread: Thread? = null
    private var tcpConnectThread: Thread? = null
    private var discoveryJob: Job? = null
    private val scope = CoroutineScope(Dispatchers.IO + SupervisorJob())

    // ── 真實傳送統計（閒置超過 1.2 秒自動回報 0 Hz） ───────────────
    private val frameCount = AtomicInteger(0)
    private val lastFpsTime = AtomicLong(System.currentTimeMillis())
    private val lastSentTimeMs = AtomicLong(0L)
    @Volatile private var cachedFps: Int = 0
    val fps: Int
        get() = if (System.currentTimeMillis() - lastSentTimeMs.get() > 1200L) 0 else cachedFps

    val sampledCount = AtomicLong(0)
    val sentCount    = AtomicLong(0)
    val droppedCount = AtomicLong(0)
    val failedCount  = AtomicLong(0)

    private fun loadSavedMode(): TransportMode {
        val saved = prefs?.getString(KEY_MODE, TransportMode.WIFI_TCP.name)
        return if (saved == TransportMode.USB_TCP.name) TransportMode.USB_TCP else TransportMode.WIFI_TCP
    }

    fun setTransportMode(mode: TransportMode) {
        if (transportMode == mode) return
        val wasStarted = isStarted
        if (wasStarted) stop()
        transportMode = mode
        prefs?.edit()?.putString(KEY_MODE, mode.name)?.apply()
        notifyTransportModeChanged(mode)
        if (wasStarted) start()
    }

    fun start() {
        if (isStarted) return
        isStarted = true
        val mySession = sessionGen.incrementAndGet()
        cachedFps = 0
        frameCount.set(0)
        lastFpsTime.set(System.currentTimeMillis())
        authStatus = AuthStatus.NONE

        val mode = transportMode
        if (mode == TransportMode.WIFI_TCP) {
            acquireLowLatencyWifiLock()
            startDiscoveryListener(mySession)
        }
        startTcpManagerLoop(mySession, mode)
        startSenderThread(mySession)
    }

    fun stop() {
        isStarted = false
        sessionGen.incrementAndGet()

        clearQueue()
        synchronized(queueLock) { queueLock.notifyAll() }
        synchronized(retryWakeLock) { retryWakeLock.notifyAll() }
        senderThread?.interrupt()
        senderThread = null

        tcpConnectThread?.interrupt()
        tcpConnectThread = null
        closeTcpSocket(null)

        discoveryJob?.cancel()
        discoveryJob = null
        try { discoverySocket?.close() } catch (_: Exception) {}
        discoverySocket = null

        releaseWifiLock()
        tcpConnectedAndAuthed = false
        cachedFps = 0
        notifyConnectionState(false, currentEndpointLabel(), targetPort)
        Log.i(TAG, "Transmitter stopped")
    }

    fun destroy() {
        stop()
        scope.cancel()
    }

    fun reconnectNow() {
        if (!isStarted) return
        stop()
        start()
    }

    private fun clearQueue() {
        synchronized(queueLock) {
            packetQueue.clear()
        }
    }

    private fun currentEndpointLabel(): String =
        if (transportMode == TransportMode.USB_TCP) "127.0.0.1 (USB)" else targetIp

    private fun notifyConnectionState(connected: Boolean, ip: String, port: Int) {
        val cb = onConnectionStateChanged ?: return
        mainHandler.post { cb.invoke(connected, ip, port) }
    }

    private fun notifyHostResolution(w: Int, h: Int) {
        val cb = onHostResolutionChanged ?: return
        mainHandler.post { cb.invoke(w, h) }
    }

    private fun notifyTransportModeChanged(mode: TransportMode) {
        val cb = onTransportModeChanged ?: return
        mainHandler.post { cb.invoke(mode) }
    }

    private fun notifyAuthStatus(status: AuthStatus) {
        authStatus = status
        val cb = onAuthStatusChanged ?: return
        mainHandler.post { cb.invoke(status) }
    }

    private fun acquireLowLatencyWifiLock() {
        try {
            val wm = appContext?.applicationContext?.getSystemService(Context.WIFI_SERVICE) as? WifiManager ?: return
            if (wifiLock == null) {
                @Suppress("DEPRECATION")
                val lockMode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    WifiManager.WIFI_MODE_FULL_LOW_LATENCY
                } else {
                    WifiManager.WIFI_MODE_FULL_HIGH_PERF
                }
                wifiLock = wm.createWifiLock(lockMode, "TabDraw:StylusLowLatency").apply {
                    setReferenceCounted(false)
                }
            }
            if (wifiLock?.isHeld == false) {
                wifiLock?.acquire()
            }
        } catch (e: Exception) {
            Log.w(TAG, "Wi-Fi lock unavailable: $e")
        }
    }

    private fun releaseWifiLock() {
        try {
            if (wifiLock?.isHeld == true) wifiLock?.release()
        } catch (_: Exception) {}
    }

    fun markFirstHotspotSetupDone() {
        if (!hasCompletedFirstHotspotSetup) {
            hasCompletedFirstHotspotSetup = true
            prefs?.edit()?.putBoolean(KEY_HOTSPOT_SETUP_DONE, true)?.apply()
        }
    }

    fun savePinOnly(pin: String) {
        val cleanPin = pin.trim()
        pairingPin = cleanPin
        prefs?.edit()?.putString(KEY_PIN, cleanPin)?.apply()
    }

    fun resetAllConfig() {
        val wasStarted = isStarted
        if (wasStarted) stop()
        boundNetwork = null
        lastLanIp = DEFAULT_IP
        targetIp = DEFAULT_IP
        targetPort = DEFAULT_PORT
        pairingPin = ""
        hotspotSsid = ""
        hotspotPassphrase = ""
        hotspotIp = DEFAULT_HOTSPOT_IP
        hasCompletedFirstHotspotSetup = false
        autoDiscovered = false
        transportMode = TransportMode.WIFI_TCP
        authStatus = AuthStatus.NONE
        prefs?.edit()?.clear()?.apply()
        notifyTransportModeChanged(TransportMode.WIFI_TCP)
        if (wasStarted) start()
    }

    fun requestRemoteStartHotspot5G(isFirstTime: Boolean): Boolean {
        val cmd = if (isFirstTime) "TABDRAW_CMD:START_HOTSPOT_5G:FIRST" else "TABDRAW_CMD:START_HOTSPOT_5G"
        return sendControlCommand(cmd, reportErrorOnFail = true)
    }

    fun requestRemoteStopHotspot5G(): Boolean {
        return sendControlCommand("TABDRAW_CMD:STOP_HOTSPOT_5G", reportErrorOnFail = false)
    }

    private fun sendControlCommand(cmd: String, reportErrorOnFail: Boolean): Boolean {
        if (!tcpConnectedAndAuthed) return false
        val out: OutputStream = synchronized(tcpStateLock) { tcpOut } ?: return false
        val payload = (cmd.trim() + "\n").toByteArray(Charsets.UTF_8)
        scope.launch {
            try {
                synchronized(tcpWriteLock) {
                    out.write(payload)
                    out.flush()
                }
            } catch (e: Exception) {
                Log.w(TAG, "sendControlCommand($cmd) failed: ${e.message}")
                if (reportErrorOnFail) {
                    onRemoteHotspotError?.let { cb -> mainHandler.post { cb.invoke("SEND_FAILED") } }
                }
            }
        }
        return true
    }

    fun isDeviceOnHotspotSubnet(): Boolean {
        return try {
            val ifaces = NetworkInterface.getNetworkInterfaces() ?: return false
            while (ifaces.hasMoreElements()) {
                val nif = ifaces.nextElement()
                if (!nif.isUp || nif.isLoopback) continue
                val addrs = nif.inetAddresses
                while (addrs.hasMoreElements()) {
                    val addr = addrs.nextElement()
                    if (addr is Inet4Address && !addr.isLoopbackAddress) {
                        val ip = addr.hostAddress ?: continue
                        if (ip.startsWith("192.168.137.")) return true
                    }
                }
            }
            false
        } catch (_: Exception) {
            false
        }
    }

    fun onSystemNetworkChanged() {
        restartDiscoveryNow()
        if (transportMode != TransportMode.WIFI_TCP) return
        val onHotspot = (boundNetwork != null || isDeviceOnHotspotSubnet())
        val currentIsHotspot = targetIp.startsWith("192.168.137.")
        if (onHotspot && !currentIsHotspot) {
            // 平板已連上電腦 5G 熱點 (192.168.137.x) -> 立即改直連 192.168.137.1（絕不繞經 ICS NAT 的 192.168.0.x！）
            targetIp = hotspotIp.ifEmpty { DEFAULT_HOTSPOT_IP }
            closeTcpSocket(null)
            wakeReconnectNow()
        } else if (!onHotspot && currentIsHotspot && lastLanIp.isNotBlank()) {
            // 平板已離開熱點回到家裡 Wi-Fi -> 立即還原 lastLanIp
            targetIp = lastLanIp
            closeTcpSocket(null)
            wakeReconnectNow()
        } else if (!tcpConnectedAndAuthed) {
            wakeReconnectNow()
        }
    }

    private fun wakeReconnectNow() {
        synchronized(retryWakeLock) { retryWakeLock.notifyAll() }
    }

    private fun sleepRetryWait(mySession: Long, delayMs: Long) {
        if (delayMs <= 0L || sessionGen.get() != mySession) return
        synchronized(retryWakeLock) {
            if (sessionGen.get() == mySession) {
                try { retryWakeLock.wait(delayMs) } catch (_: InterruptedException) {}
            }
        }
    }

    fun restartDiscoveryNow() {
        try { discoverySocket?.close() } catch (_: Exception) {}
    }

    fun switchToHotspotTcp() {
        val hsIp = hotspotIp.ifEmpty { DEFAULT_HOTSPOT_IP }
        targetIp = hsIp
        if (transportMode != TransportMode.WIFI_TCP) {
            setTransportMode(TransportMode.WIFI_TCP)
        } else {
            closeTcpSocket(null)
            restartDiscoveryNow()
            wakeReconnectNow()
        }
    }

    fun setBoundNetwork(network: Network?, hotspotTargetIp: String? = null) {
        val prev = boundNetwork
        boundNetwork = network
        if (network != null) {
            val resolvedIp = hotspotTargetIp?.trim().takeUnless { it.isNullOrEmpty() } ?: hotspotIp.ifEmpty { DEFAULT_HOTSPOT_IP }
            // 不覆寫 lastLanIp / KEY_IP，確保離開 5G 熱點後能秒速還原原本家裡 Wi-Fi IP
            targetIp = resolvedIp
            if (transportMode != TransportMode.WIFI_TCP) {
                setTransportMode(TransportMode.WIFI_TCP)
                return
            }
            closeTcpSocket(null)
            restartDiscoveryNow()
            wakeReconnectNow()
        } else if (prev != null) {
            if (targetIp.startsWith("192.168.137.") && lastLanIp.isNotBlank()) {
                targetIp = lastLanIp
            }
            // 僅於目前仍在 Wi-Fi 模式時重連；若使用者剛切換至藍牙或 USB，絕不可誤關新通道 Socket
            if (transportMode == TransportMode.WIFI_TCP) {
                closeTcpSocket(null)
                restartDiscoveryNow()
                wakeReconnectNow()
            }
        }
    }

    fun updateHotspotConfig(ssid: String, passphrase: String, ip: String = DEFAULT_HOTSPOT_IP) {
        val cleanSsid = ssid.trim()
        val cleanIp = ip.trim().ifEmpty { DEFAULT_HOTSPOT_IP }
        hotspotSsid = cleanSsid
        hotspotPassphrase = passphrase
        hotspotIp = cleanIp
        prefs?.edit()
            ?.putString(KEY_HOTSPOT_SSID, cleanSsid)
            ?.putString(KEY_HOTSPOT_PASS, passphrase)
            ?.putString(KEY_HOTSPOT_IP, cleanIp)
            ?.apply()
    }

    private fun parseHotspotSyncLine(msg: String, isReadySignal: Boolean = false) {
        // 格式: TABDRAW_HOTSPOT[_READY]:<ssid_b64>:<pass_b64>:<hotspot_ip>:<is5g>:<pin>
        if (!msg.startsWith("TABDRAW_HOTSPOT:") && !msg.startsWith("TABDRAW_HOTSPOT_READY:")) return
        val parts = msg.split(":")
        if (parts.size < 4) return
        try {
            val ssid = String(Base64.decode(parts[1], Base64.DEFAULT), Charsets.UTF_8).trim()
            val pass = if (parts[2].isNotEmpty()) String(Base64.decode(parts[2], Base64.DEFAULT), Charsets.UTF_8) else ""
            val hsIp = parts[3].trim().ifEmpty { DEFAULT_HOTSPOT_IP }
            val syncedPin = if (parts.size >= 6) parts[5].trim() else ""
            if (ssid.isEmpty()) return

            val configChanged = (ssid != hotspotSsid || pass != hotspotPassphrase || hsIp != hotspotIp)
            val pinChanged = (syncedPin.length == 6 && pairingPin != syncedPin)

            if (configChanged) {
                updateHotspotConfig(ssid, pass, hsIp)
            }
            if (pinChanged) {
                pairingPin = syncedPin
                prefs?.edit()?.putString(KEY_PIN, syncedPin)?.apply()
            }

            if (isReadySignal) {
                val rcb = onRemoteHotspotReady
                if (rcb != null) {
                    mainHandler.post { rcb.invoke(ssid, pass, hsIp) }
                }
            } else if (configChanged || pinChanged) {
                val cb = onHotspotConfigSynced
                if (cb != null) {
                    mainHandler.post { cb.invoke(ssid, pass, hsIp, configChanged) }
                }
            }
        } catch (e: Exception) {
            Log.w(TAG, "Failed to parse TABDRAW_HOTSPOT: ${e.message}")
        }
    }

    private fun closeTcpSocket(onlyIfMatches: Socket?) {
        var toClose: Socket? = null
        var connToClose: Socket? = null
        synchronized(tcpStateLock) {
            if (onlyIfMatches == null || tcpSocket === onlyIfMatches) {
                toClose = tcpSocket
                tcpSocket = null
                tcpOut = null
            }
            if (onlyIfMatches == null || connectingSocket === onlyIfMatches) {
                connToClose = connectingSocket
                connectingSocket = null
            }
        }
        try { toClose?.close() } catch (_: Exception) {}
        if (connToClose !== toClose) {
            try { connToClose?.close() } catch (_: Exception) {}
        }
    }

    /**
     * 統一 TCP 連線管理執行緒 (USB 連 127.0.0.1，Wi-Fi 連 targetIp 並送出 6 位配對碼)
     */
    private fun startTcpManagerLoop(mySession: Long, mode: TransportMode) {
        tcpConnectThread = Thread({
            val deviceModel = "${Build.MANUFACTURER} ${Build.MODEL}".trim()
            while (sessionGen.get() == mySession) {
                var sock: Socket? = null
                var retryDelayMs = 800L
                if (mode == TransportMode.WIFI_TCP) {
                    val onHotspotSub = (boundNetwork != null || isDeviceOnHotspotSubnet())
                    if (onHotspotSub) {
                        val hsIp = hotspotIp.ifEmpty { DEFAULT_HOTSPOT_IP }
                        if (targetIp != hsIp) targetIp = hsIp
                    } else if (targetIp.startsWith("192.168.137.") && lastLanIp.isNotBlank()) {
                        targetIp = lastLanIp
                    }
                }
                val host = if (mode == TransportMode.USB_TCP) "127.0.0.1" else targetIp
                val port = targetPort

                try {
                    // Wi-Fi 模式下若尚未輸入 6 位配對碼，先等待使用者輸入，不對電腦發送無效連線
                    if (mode == TransportMode.WIFI_TCP && pairingPin.length != 6) {
                        notifyAuthStatus(AuthStatus.AUTH_FAILED)
                        sleepRetryWait(mySession, 1000L)
                        continue
                    }

                    val net = if (mode == TransportMode.WIFI_TCP) boundNetwork else null
                    val s: Socket = (if (net != null) net.socketFactory.createSocket() else null) ?: Socket()
                    sock = s
                    synchronized(tcpStateLock) {
                        if (sessionGen.get() != mySession) {
                            try { s.close() } catch (_: Exception) {}
                            return@Thread
                        }
                        connectingSocket = s
                    }
                    s.tcpNoDelay = true
                    s.sendBufferSize = 32 * 1024
                    s.receiveBufferSize = 16 * 1024
                    try { s.trafficClass = 0xB8 } catch (_: Exception) {
                        try { s.trafficClass = 0x10 } catch (_: Exception) {}
                    }
                    s.connect(InetSocketAddress(host, port), 1800)

                    if (sessionGen.get() != mySession) {
                        try { s.close() } catch (_: Exception) {}
                        break
                    }

                    val out = s.getOutputStream()
                    val reader = BufferedReader(InputStreamReader(s.getInputStream(), Charsets.US_ASCII))

                    // 送出握手／配對驗證列
                    val handshake = if (mode == TransportMode.USB_TCP) {
                        "TABDRAW_CLIENT:$deviceModel:USB\n"
                    } else {
                        "TABDRAW_AUTH:$pairingPin:$deviceModel\n"
                    }
                    synchronized(tcpWriteLock) {
                        out.write(handshake.toByteArray(Charsets.UTF_8))
                        out.flush()
                    }

                    // 驗證回覆：需收到 TABDRAW_AUTH:OK 才允許開始發送筆跡（Wi-Fi 密碼錯誤會收到 TABDRAW_AUTH:FAIL）
                    s.soTimeout = 3000
                    var authed = false
                    while (sessionGen.get() == mySession && !authed) {
                        val line = reader.readLine() ?: break
                        val trimmed = line.trim()
                        if (trimmed == "TABDRAW_AUTH:OK") {
                            authed = true
                        } else if (trimmed == "TABDRAW_AUTH:FAIL") {
                            notifyAuthStatus(AuthStatus.AUTH_FAILED)
                            retryDelayMs = 3000L
                            break
                        } else if (trimmed.startsWith("TABDRAW_HOST:")) {
                            parseHostBeacon(trimmed, isFromTcp = true)
                        } else if (trimmed.startsWith("TABDRAW_HOTSPOT:")) {
                            parseHotspotSyncLine(trimmed, isReadySignal = false)
                        } else if (trimmed.startsWith("TABDRAW_HOTSPOT_READY:")) {
                            parseHotspotSyncLine(trimmed, isReadySignal = true)
                        } else if (trimmed.startsWith("TABDRAW_HOTSPOT_ERR:")) {
                            val err = trimmed.substringAfter("TABDRAW_HOTSPOT_ERR:", "UNKNOWN")
                            onRemoteHotspotError?.let { cb -> mainHandler.post { cb.invoke(err) } }
                        }
                    }

                    if (!authed || sessionGen.get() != mySession) {
                        try { s.close() } catch (_: Exception) {}
                        if (sessionGen.get() == mySession) sleepRetryWait(mySession, retryDelayMs)
                        continue
                    }

                    // 連線與配對成功：清空任何殘留舊筆跡佇列並重置封包序號，避免重連回放舊筆！
                    s.soTimeout = 0
                    clearQueue()
                    StylusPacket.resetSeq()

                    synchronized(tcpStateLock) {
                        if (sessionGen.get() != mySession) {
                            try { s.close() } catch (_: Exception) {}
                            return@Thread
                        }
                        if (connectingSocket === s) connectingSocket = null
                        tcpSocket = s
                        tcpOut = out
                    }
                    tcpConnectedAndAuthed = true
                    notifyAuthStatus(AuthStatus.AUTH_OK)
                    notifyConnectionState(true, currentEndpointLabel(), port)
                    Log.i(TAG, "TCP connected & authorized [$mode] → $host:$port")

                    // 持續讀取電腦端螢幕解析度更新與心跳
                    while (sessionGen.get() == mySession) {
                        val line = reader.readLine() ?: break
                        val trimmed = line.trim()
                        if (trimmed.startsWith("TABDRAW_HOST:")) {
                            parseHostBeacon(trimmed, isFromTcp = true)
                        } else if (trimmed.startsWith("TABDRAW_HOTSPOT:")) {
                            parseHotspotSyncLine(trimmed, isReadySignal = false)
                        } else if (trimmed.startsWith("TABDRAW_HOTSPOT_READY:")) {
                            parseHotspotSyncLine(trimmed, isReadySignal = true)
                        } else if (trimmed.startsWith("TABDRAW_HOTSPOT_ERR:")) {
                            val err = trimmed.substringAfter("TABDRAW_HOTSPOT_ERR:", "UNKNOWN")
                            onRemoteHotspotError?.let { cb -> mainHandler.post { cb.invoke(err) } }
                        } else if (trimmed == "TABDRAW_AUTH:FAIL") {
                            notifyAuthStatus(AuthStatus.AUTH_FAILED)
                            break
                        }
                    }
                } catch (_: InterruptedException) {
                    break
                } catch (e: Exception) {
                    Log.d(TAG, "TCP [$mode] reconnect wait ($host:$port): ${e.message}")
                } finally {
                    if (sock != null) {
                        closeTcpSocket(sock)
                        try { sock.close() } catch (_: Exception) {}
                    }
                    if (sessionGen.get() == mySession) {
                        clearQueue()
                        val wasConnected = tcpConnectedAndAuthed
                        tcpConnectedAndAuthed = false
                        if (wasConnected) {
                            cachedFps = 0
                            notifyConnectionState(false, currentEndpointLabel(), port)
                        }
                    }
                }

                if (sessionGen.get() == mySession) {
                    sleepRetryWait(mySession, retryDelayMs)
                }
            }
        }, "TabDraw-TcpMgr-$mySession").apply {
            isDaemon = true
            start()
        }
    }

    private fun startSenderThread(mySession: Long) {
        senderThread = Thread({
            try {
                Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_DISPLAY)
            } catch (_: Exception) {}

            while (sessionGen.get() == mySession) {
                val bytes: ByteArray = try {
                    synchronized(queueLock) {
                        while (packetQueue.isEmpty() && sessionGen.get() == mySession) {
                            queueLock.wait()
                        }
                        if (sessionGen.get() != mySession) return@Thread
                        packetQueue.removeFirst()
                    }
                } catch (_: InterruptedException) {
                    break
                }

                val ok = sendTcpHotPath(bytes)
                if (ok) {
                    sentCount.incrementAndGet()
                    updateFps()
                } else {
                    failedCount.incrementAndGet()
                }
            }
        }, "TabDraw-Sender-$mySession").apply {
            isDaemon = true
            start()
        }
    }

    fun send(packet: StylusPacket) {
        sampledCount.incrementAndGet()
        if (!tcpConnectedAndAuthed) return
        val bytes = packet.toBytes()
        synchronized(queueLock) {
            if (packetQueue.size >= MAX_QUEUE_SIZE) {
                var removeIdx = -1
                for (i in 0 until packetQueue.size) {
                    val item = packetQueue[i]
                    if (item.size >= 5) {
                        val f = item[4]
                        if (f == StylusPacket.FLAG_HOVER || f == StylusPacket.FLAG_MOVE) {
                            removeIdx = i
                            break
                        }
                    }
                }
                if (removeIdx >= 0) {
                    packetQueue.removeAt(removeIdx)
                } else {
                    packetQueue.removeFirst()
                }
                droppedCount.incrementAndGet()
            }
            packetQueue.addLast(bytes)
            queueLock.notify()
        }
    }

    private fun sendTcpHotPath(bytes: ByteArray): Boolean {
        val sock: Socket?
        val out: OutputStream?
        synchronized(tcpStateLock) {
            sock = tcpSocket
            out = tcpOut
        }
        if (sock == null || out == null) return false

        return try {
            val t0 = System.currentTimeMillis()
            synchronized(tcpWriteLock) {
                out.write(bytes)
                out.flush()
            }
            // 若 Wi-Fi TCP 壅塞導致單次寫入超過 1200ms，主動斷開重連以免積壓回放舊筆
            if (System.currentTimeMillis() - t0 > 1200L) {
                closeTcpSocket(sock)
                return false
            }
            true
        } catch (_: Exception) {
            closeTcpSocket(sock)
            false
        }
    }

    private fun parseHostBeacon(msg: String, isFromTcp: Boolean) {
        if (!msg.startsWith("TABDRAW_HOST:")) return
        val parts = msg.split(":")
        if (parts.size < 3) return

        val hostIp = parts[1]
        val hostPort = parts[2].toIntOrNull() ?: DEFAULT_PORT

        if (parts.size >= 4) {
            val resParts = parts[3].split("x")
            if (resParts.size == 2) {
                val w = resParts[0].toIntOrNull() ?: 0
                val h = resParts[1].toIntOrNull() ?: 0
                if (w > 0 && h > 0 && (w != hostWidth || h != hostHeight)) {
                    hostWidth = w
                    hostHeight = h
                    notifyHostResolution(w, h)
                }
            }
        }

        if (!isFromTcp && transportMode == TransportMode.WIFI_TCP) {
            val isHotspotBeacon = hostIp.startsWith("192.168.137.")
            // 若已透過 Android 10+ WifiNetworkSpecifier 綁定 5G 熱點，忽略非熱點網段的廣播以免跳離直連
            if (boundNetwork != null && !isHotspotBeacon) {
                return
            }
            // 若目前已經穩定連線，忽略其他網卡發出的廣播，徹底杜絕多網卡 ping-pong 互踢重連
            if (tcpConnectedAndAuthed) {
                autoDiscovered = true
                return
            }
            if (!isHotspotBeacon) {
                lastLanIp = hostIp
                prefs?.edit()?.putString(KEY_LAN_IP, hostIp)?.apply()
            }
            if (hostIp != targetIp || hostPort != targetPort) {
                autoDiscovered = true
                targetIp = hostIp
                targetPort = hostPort
                if (!isHotspotBeacon) {
                    prefs?.edit()?.putString(KEY_IP, hostIp)?.putInt(KEY_PORT, hostPort)?.apply()
                }
                // 探索到新的電腦 IP，立即中斷任何進行中的連線嘗試以秒速切換
                closeTcpSocket(null)
                wakeReconnectNow()
            } else {
                autoDiscovered = true
            }
        }
    }

    private fun startDiscoveryListener(mySession: Long) {
        discoveryJob = scope.launch {
            while (isActive && sessionGen.get() == mySession) {
                var sock: DatagramSocket? = null
                try {
                    sock = DatagramSocket(null).apply {
                        reuseAddress = true
                        broadcast = true
                        soTimeout = 4000
                        bind(InetSocketAddress(DISCOVERY_PORT))
                    }
                    try { boundNetwork?.bindSocket(sock) } catch (_: Exception) {}
                    discoverySocket = sock
                    val buffer = ByteArray(256)
                    val packet = DatagramPacket(buffer, buffer.size)

                    while (isActive && sessionGen.get() == mySession) {
                        try {
                            sock.receive(packet)
                            val msg = String(packet.data, 0, packet.length).trim()
                            parseHostBeacon(msg, isFromTcp = false)
                        } catch (_: java.net.SocketTimeoutException) {
                            // 若尚未連線（例如平板比電腦早啟動，或剛從 5G 熱點切回家裡 Wi-Fi），定時重綁 UDP Socket 確保能收到新網段廣播
                            if (!tcpConnectedAndAuthed) break
                        }
                    }
                } catch (e: Exception) {
                    if (sessionGen.get() != mySession) break
                    Log.w(TAG, "Discovery listener retry: ${e.message}")
                    delay(500)
                } finally {
                    try { sock?.close() } catch (_: Exception) {}
                }
            }
        }
    }

    private fun updateFps() {
        val now = System.currentTimeMillis()
        lastSentTimeMs.set(now)
        val count = frameCount.incrementAndGet()
        val elapsed = now - lastFpsTime.get()
        if (elapsed >= 1000L) {
            cachedFps = (count * 1000L / elapsed).toInt()
            frameCount.set(0)
            lastFpsTime.set(now)
        }
    }

    fun updateConnectionConfig(ip: String, port: Int, pin: String) {
        targetIp   = ip
        targetPort = port
        pairingPin = pin
        val editor = prefs?.edit()
            ?.putString(KEY_IP, ip)
            ?.putInt(KEY_PORT, port)
            ?.putString(KEY_PIN, pin)
        if (!ip.startsWith("192.168.137.")) {
            lastLanIp = ip
            editor?.putString(KEY_LAN_IP, ip)
        }
        editor?.apply()
        if (isStarted) {
            reconnectNow()
        }
    }
}
