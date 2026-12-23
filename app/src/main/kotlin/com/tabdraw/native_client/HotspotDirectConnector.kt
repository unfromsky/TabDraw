package com.tabdraw.native_client

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.wifi.WifiNetworkSpecifier
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.util.Log

/**
 * HotspotDirectConnector — Android 10+ (API 29+) 官方 WifiNetworkSpecifier 5G 熱點直連管理器
 *
 * 行為特色：
 * 1. 不離開 App，直接在畫面上彈出 Android 系統「連線」確認窗，點一下即可切換至電腦 5G 熱點。
 * 2. 連上後將 App 專屬網路與 Socket 綁定至該熱點 Network（走 192.168.137.1，零 NAT、零其他 App 干擾）。
 * 3. 手動斷開或關閉 TabDraw（onDestroy）時自動釋放回調並解除綁定，系統自動恢復原本家裡的 Wi-Fi。
 * 4. 跨 onPause/onResume 保持存活，避免系統確認彈窗取得焦點觸發 onPause 時意外取消連線請求。
 */
class HotspotDirectConnector(private val appContext: Context) {

    enum class State {
        IDLE,
        CONNECTING,
        CONNECTED,
        UNAVAILABLE
    }

    companion object {
        private const val TAG = "HotspotDirectConn"
        private const val REQUEST_TIMEOUT_MS = 35_000
    }

    private val mainHandler = Handler(Looper.getMainLooper())
    private val connectivityManager =
        appContext.applicationContext.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager

    private val stateLock = Any()
    private var activeCallback: ConnectivityManager.NetworkCallback? = null
    private var activeNetwork: Network? = null

    @Volatile var state: State = State.IDLE
        private set

    @Volatile var currentSsid: String = ""
        private set

    var onStateChanged: ((State, String, Network?) -> Unit)? = null

    val isSupported: Boolean
        get() = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q

    val isActiveOrConnecting: Boolean
        get() = state == State.CONNECTING || state == State.CONNECTED

    fun connectToHotspot(ssid: String, passphrase: String) {
        if (!isSupported) {
            notifyState(State.UNAVAILABLE, "需要 Android 10 以上版本，請手動從系統 Wi-Fi 切換", null)
            return
        }
        val cleanSsid = ssid.trim()
        if (cleanSsid.isEmpty()) {
            notifyState(State.UNAVAILABLE, "尚未設定 5G 熱點名稱 (SSID)", null)
            return
        }

        // 先釋放任何舊請求
        disconnectInternal(notifyIdle = false)

        currentSsid = cleanSsid
        notifyState(State.CONNECTING, "請在系統彈窗點「連線」加入 $cleanSsid ...", null)

        try {
            val specifierBuilder = WifiNetworkSpecifier.Builder()
                .setSsid(cleanSsid)
            if (passphrase.isNotEmpty()) {
                specifierBuilder.setWpa2Passphrase(passphrase)
            }

            val request = NetworkRequest.Builder()
                .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
                .removeCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                .setNetworkSpecifier(specifierBuilder.build())
                .build()

            val cb = object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) {
                    val isCurrent = synchronized(stateLock) {
                        if (activeCallback !== this) return@synchronized false
                        activeNetwork = network
                        true
                    }
                    if (!isCurrent) return

                    try {
                        connectivityManager.bindProcessToNetwork(network)
                    } catch (e: Exception) {
                        Log.w(TAG, "bindProcessToNetwork failed: ${e.message}")
                    }
                    Log.i(TAG, "5G hotspot connected via WifiNetworkSpecifier: $cleanSsid")
                    notifyState(State.CONNECTED, "已透過 5G 熱點直連 ($cleanSsid)", network)
                }

                override fun onUnavailable() {
                    val isCurrent = synchronized(stateLock) {
                        if (activeCallback !== this) return@synchronized false
                        activeCallback = null
                        activeNetwork = null
                        true
                    }
                    if (!isCurrent) return

                    try {
                        connectivityManager.bindProcessToNetwork(null)
                    } catch (_: Exception) {}
                    Log.i(TAG, "5G hotspot unavailable or cancelled: $cleanSsid")
                    notifyState(State.UNAVAILABLE, "未連上 $cleanSsid（已取消或尚未開啟 5G 熱點）", null)
                }

                override fun onLost(network: Network) {
                    val isCurrent = synchronized(stateLock) {
                        if (activeCallback !== this) return@synchronized false
                        activeNetwork = null
                        true
                    }
                    if (!isCurrent) return

                    try {
                        connectivityManager.bindProcessToNetwork(null)
                    } catch (_: Exception) {}
                    Log.i(TAG, "5G hotspot network lost: $cleanSsid")
                    disconnectInternal(notifyIdle = false)
                    notifyState(State.IDLE, "5G 熱點連線已中斷，已恢復一般 Wi-Fi", null)
                }
            }

            synchronized(stateLock) {
                activeCallback = cb
            }

            connectivityManager.requestNetwork(request, cb, REQUEST_TIMEOUT_MS)
        } catch (e: Exception) {
            Log.e(TAG, "requestNetwork error: ${e.message}", e)
            disconnectInternal(notifyIdle = false)
            notifyState(State.UNAVAILABLE, "無法呼叫系統 5G 熱點連線：${e.message}", null)
        }
    }

    fun disconnect() {
        disconnectInternal(notifyIdle = true)
    }

    private fun disconnectInternal(notifyIdle: Boolean) {
        val cbToUnregister: ConnectivityManager.NetworkCallback?
        synchronized(stateLock) {
            cbToUnregister = activeCallback
            activeCallback = null
            activeNetwork = null
        }

        if (cbToUnregister != null) {
            try {
                connectivityManager.unregisterNetworkCallback(cbToUnregister)
            } catch (e: Exception) {
                Log.w(TAG, "unregisterNetworkCallback ignored: ${e.message}")
            }
        }
        try {
            connectivityManager.bindProcessToNetwork(null)
        } catch (_: Exception) {}

        if (notifyIdle) {
            notifyState(State.IDLE, "已斷開 5G 熱點，恢復系統原本 Wi-Fi", null)
        }
    }

    private fun notifyState(newState: State, message: String, network: Network?) {
        state = newState
        val cb = onStateChanged ?: return
        mainHandler.post { cb.invoke(newState, message, network) }
    }
}
