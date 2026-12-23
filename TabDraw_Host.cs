using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TabDraw {
    public static class Program {
        [DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [STAThread]
        public static void Main(string[] args) {
            if (args != null) {
                for (int i = 0; i < args.Length; i++) {
                    if (string.Equals(args[i], "--reset-config", StringComparison.OrdinalIgnoreCase)) {
                        MainForm.ResetFirstTimeHotspotFlag();
                    }
                }
            }
            try {
                if (Environment.OSVersion.Version.Major >= 10) {
                    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
                } else {
                    SetProcessDPIAware();
                }
            } catch {
                try { SetProcessDPIAware(); } catch { }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    public enum InputMode {
        PenMode = 0,
        MouseMode = 1
    }

    public class MainForm : Form {
        // ── Win32 滑鼠 SendInput 定義 (A/B 模式，同時相容 x86/x64 佈局) ──
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HARDWAREINPUT {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        struct INPUT_UNION {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct INPUT {
            public uint type;
            public INPUT_UNION u;
        }

        const uint INPUT_MOUSE = 0;
        const uint MOUSEEVENTF_MOVE = 0x0001;
        const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        const uint MOUSEEVENTF_LEFTUP = 0x0004;
        const uint MOUSEEVENTF_MOVE_NOCOALESCE = 0x2000;
        const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        static extern int GetSystemMetrics(int nIndex);

        // ── Win32 Windows Ink 原生數位筆注入 (PT_PEN) ────────────────
        const uint PT_PEN = 3;
        const uint POINTER_FEEDBACK_DEFAULT = 1;
        const uint POINTER_FEEDBACK_INDIRECT = 2;
        const uint POINTER_FEEDBACK_NONE = 3;

        const uint POINTER_FLAG_NONE = 0x00000000;
        const uint POINTER_FLAG_INRANGE = 0x00000002;
        const uint POINTER_FLAG_INCONTACT = 0x00000004;
        const uint POINTER_FLAG_FIRSTBUTTON = 0x00000010;
        const uint POINTER_FLAG_DOWN = 0x00010000;
        const uint POINTER_FLAG_UPDATE = 0x00020000;
        const uint POINTER_FLAG_UP = 0x00040000;

        const uint PEN_MASK_PRESSURE = 0x00000001;
        const uint PEN_MASK_TILT_X = 0x00000004;

        [StructLayout(LayoutKind.Sequential)]
        struct POINT_NATIVE {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT_NATIVE {
            public int left, top, right, bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct POINTER_INFO {
            public uint pointerType;
            public uint pointerId;
            public uint frameId;
            public uint pointerFlags;
            public IntPtr sourceDevice;
            public IntPtr windowTarget;
            public POINT_NATIVE ptPixelLocation;
            public POINT_NATIVE ptPixelLocationRaw;
            public POINT_NATIVE ptHimetricLocation;
            public POINT_NATIVE ptHimetricLocationRaw;
            public uint dwTime;
            public uint historyCount;
            public int InputData;
            public uint dwKeyStates;
            public ulong PerformanceCount;
            public int ButtonChangeType;
        }

        // 包含 POINTER_TOUCH_INFO 以確保 C++ Union 總大小在 x64 下精確對齊 152 Bytes
        [StructLayout(LayoutKind.Sequential)]
        struct POINTER_TOUCH_INFO {
            public POINTER_INFO pointerInfo;
            public uint touchFlags;
            public uint touchMask;
            public RECT_NATIVE rcContact;
            public RECT_NATIVE rcContactRaw;
            public uint orientation;
            public uint pressure;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct POINTER_PEN_INFO {
            public POINTER_INFO pointerInfo;
            public uint penFlags;
            public uint penMask;
            public uint pressure;
            public uint rotation;
            public int tiltX;
            public int tiltY;
        }

        [StructLayout(LayoutKind.Explicit)]
        struct POINTER_TYPE_INFO_UNION {
            [FieldOffset(0)] public POINTER_TOUCH_INFO touchInfo;
            [FieldOffset(0)] public POINTER_PEN_INFO penInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct POINTER_TYPE_INFO {
            public uint type;
            public POINTER_TYPE_INFO_UNION u;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct IntFloatUnion {
            [FieldOffset(0)] public int IntVal;
            [FieldOffset(0)] public float FloatVal;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr CreateSyntheticPointerDevice(uint pointerType, uint maxCount, uint mode);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool InjectSyntheticPointerInput(IntPtr device, [In] POINTER_TYPE_INFO[] pointerInfo, uint count);

        [DllImport("user32.dll", SetLastError = true)]
        static extern void DestroySyntheticPointerDevice(IntPtr device);

        const int PORT = 9999;
        const int DISCOVERY_PORT = 9998;

        // ── 獨立連線 Session（USB 與 Wi-Fi 徹底隔離狀態） ─────────────
        private sealed class ClientSession {
            public readonly long SessionId;
            public readonly TcpClient Client;
            public readonly NetworkStream Stream;
            public readonly string RemoteIp;
            public readonly bool IsLoopback;
            public readonly bool IsHotspot;
            public readonly string ChannelTag;
            public readonly object WriteLock = new object();

            public volatile bool IsAuthorized;
            public volatile string DeviceName = "Unknown Tablet";

            // 獨立序號與筆畫狀態 (受 diagLock / inputLock 保護)
            public bool HasLastSeq;
            public ushort LastSeq;
            public bool HasActiveStroke;
            public ushort ActiveStrokeId;
            public bool HasEndedStroke;
            public ushort LastEndedStrokeId;
            public bool HasPrevSampleTime;
            public uint PrevSampleTimeMs;
            public long LastDrawMoveTicks;

            public ClientSession(long id, TcpClient client, NetworkStream stream, string remoteIp, bool isLoopback) {
                SessionId = id;
                Client = client;
                Stream = stream;
                RemoteIp = remoteIp;
                IsLoopback = isLoopback;
                IsHotspot = (!isLoopback && remoteIp != null && remoteIp.StartsWith("192.168.137."));
                ChannelTag = isLoopback ? "USB (TCP)" : (IsHotspot ? "5G 熱點 (TCP)" : "Wi-Fi (TCP)");
                IsAuthorized = isLoopback; // USB Loopback (127.0.0.1) 免配對，Wi-Fi / 熱點須驗證配對碼
            }
        }

        // ── UI 元件 ─────────────────────────────────────────────────
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private ComboBox comboMonitors;
        private ComboBox comboInputMode;
        private Label lblInputModeDesc;
        private Label lblSelectedMonitorInfo;
        private Label lblClientDevice;
        private Label lblClientChannel;
        private Label lblDrawHz;
        private Label lblHoverHz;
        private Label lblPressure;
        private Label lblPackets;
        private Label lblServerStatus;
        private Label lblPairingPin;
        private CheckBox chkHoverMouseArrow;
        private Label lblNetInfo;
        private Button btnToggleHotspot5G;
        private Button btnShowHotspotQr;
        private Button btnFixFirewall;
        private Label lblHotspotStatus;
        private Label lblUsbStatus;
        private Button btnSetupUsb;
        private Label lblDiagRecvIntervals;
        private Label lblDiagSampleIntervals;
        private Label lblDiagSeq;
        private Label lblDiagBreaks;
        private Label lblDiagApi;
        private Label lblDiagApiTime;
        private Panel previewPanel;

        // ── 執行與網路狀態 ──────────────────────────────────────────
        private volatile bool isRunning = true;
        private volatile int activeInputMode = (int)InputMode.PenMode;
        private volatile bool hoverMouseArrowEnabled = true;
        private TcpListener tcpServer;
        private readonly object sessionLock = new object();
        private ClientSession activeSession = null;
        private long nextSessionId = 0;
        private int adbSetupRunning = 0;
        private int usbManualResetRequested = 0;
        private int usbDeviceChangedHint = 0;
        private volatile bool hadUsbDeviceBefore = false;
        private long lastAdbAutoResetTicks = 0;
        private int autoResetAttemptsSinceLoss = 0;
        private readonly AutoResetEvent usbWatchdogWake = new AutoResetEvent(false);
        private volatile string pairingPin = "000000";

        private Thread usbWatchdogThread;

        private Thread tcpAcceptThread;
        private Thread broadcastThread;
        private Thread statsThread;

        // ── Windows Ink 數位筆與滑鼠狀態機 ──────────────────────────
        private readonly object inputLock = new object();
        private IntPtr penDevice = IntPtr.Zero;
        private bool penAvailable = false;
        private bool penInRange = false;
        private bool penInContact = false;
        private int consecutiveErr87 = 0;
        private bool mouseIsDown = false;
        private int lastPenX = 0;
        private int lastPenY = 0;
        private long lastStylusTimeMs = 0;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly POINTER_TYPE_INFO[] reusablePenBuffer = new POINTER_TYPE_INFO[1];
        private readonly INPUT[] reusableMouseBuffer = new INPUT[1];
        private readonly int sizeOfInput = Marshal.SizeOf(typeof(INPUT));

        // ── 低負擔即時診斷統計 (受 diagLock 保護，每秒彙整一次) ──────
        private readonly object diagLock = new object();
        private long totalPackets = 0;
        private long v2Packets = 0;
        private int secDrawPackets = 0;
        private int secHoverPackets = 0;
        private int currentDrawHz = 0;
        private int currentHoverHz = 0;
        private int lastActiveDrawHz = 0;
        private int peakDrawHz = 0;
        private float currentPressure = 0f;

        private long seqGaps = 0;
        private long seqDuplicates = 0;
        private long seqOutOfOrder = 0;
        private long rejectedStaleEvents = 0;
        private long rejectedDupDown = 0;
        private long rejectedUnauth = 0;

        // 筆畫連續性與提筆/重置原因分類統計
        private long strokesStarted = 0;
        private long liftByUp = 0;
        private long liftByHover = 0;
        private long liftByHoverExit = 0;
        private long liftByErr87Reset = 0;
        private long liftByWatchdog = 0;
        private long liftByDisconnect = 0;
        private long liftByModeSwitch = 0;

        // 收包間隔與平板原始取樣間隔環狀緩衝 (僅同筆連續 MOVE)
        private const int INTERVAL_BUF_SIZE = 1024;
        private readonly double[] recvIntervalRing = new double[INTERVAL_BUF_SIZE];
        private int recvIntervalWriteIdx = 0;
        private int recvIntervalCount = 0;
        private double lastRecvMedMs = 0, lastRecvP95Ms = 0, lastRecvMaxMs = 0;

        private readonly double[] sampleIntervalRing = new double[INTERVAL_BUF_SIZE];
        private int sampleIntervalWriteIdx = 0;
        private int sampleIntervalCount = 0;
        private double lastSampleMedMs = 0, lastSampleP95Ms = 0, lastSampleMaxMs = 0;

        // API 呼叫與錯誤環狀明細
        private long apiAttempts = 0;
        private long apiSuccess = 0;
        private long apiFailures = 0;
        private int lastWin32Error = 0;
        private string lastErrDetail = "";
        private double apiTotalMs = 0;
        private double apiMaxMs = 0;
        private const int ERR_HISTORY_SIZE = 8;
        private readonly string[] errHistory = new string[ERR_HISTORY_SIZE];
        private int errHistoryWriteIdx = 0;
        private int errHistoryCount = 0;

        private string clientDeviceName = "等待平板連線...";
        private string clientIpAddress = "--";
        private string activeChannelLabel = "待命中 (USB / Wi-Fi TCP 9999)";
        private string usbStatusText = "USB 通道：待偵測";
        private Color usbStatusColor = Color.FromArgb(56, 189, 248);

        // ── 5GHz 行動熱點直連狀態與序列工作佇列 ───────────────────────
        private enum HotspotWorkType { Query, Start5G, Stop }
        private sealed class HotspotWorkItem {
            public HotspotWorkType Type;
            public bool Flag;
            public ClientSession Requester;
        }
        private readonly object hotspotQueueLock = new object();
        private readonly Queue<HotspotWorkItem> hotspotQueue = new Queue<HotspotWorkItem>();
        private readonly AutoResetEvent hotspotQueueWake = new AutoResetEvent(false);
        private Thread hotspotWorkerThread;
        private volatile bool hotspotBusy = false;
        private volatile bool hotspotIsOn = false;
        private volatile bool hotspot5GSupported = true;
        private volatile string hotspotBand = "";
        private volatile string hotspotSsid = "";
        private volatile string hotspotPassphrase = "";
        private volatile string hotspotIp = "";
        private volatile int hotspotLinkMbps = 0;
        private volatile bool lastObservedHotspotNicUp = false;
        private string lastSentHotspotDigest = "";
        private volatile bool firewallCheckDone = false;
        private volatile bool firewallRuleOk = false;
        private HotspotQrForm activeQrForm = null;
        private string hotspotStatusText = "5G 熱點：正在檢查網卡支援度...";
        private Color hotspotStatusColor = Color.FromArgb(160, 150, 190);

        // ── 目標螢幕指標 ────────────────────────────────────────────
        private Screen selectedScreen;
        private volatile int screenLeft = 0;
        private volatile int screenTop = 0;
        private volatile int screenWidth = 1920;
        private volatile int screenHeight = 1080;
        private volatile bool isSingleScreenMode = true;
        private int monitorW = 1920;
        private int monitorH = 1080;
        private string localIp = "192.168.0.13";

        // 深紫科技感配色
        private readonly Color COLOR_BG = Color.FromArgb(16, 11, 30);
        private readonly Color COLOR_CARD = Color.FromArgb(28, 19, 56);
        private readonly Color COLOR_CARD_BORDER = Color.FromArgb(76, 29, 149);
        private readonly Color COLOR_ACCENT = Color.FromArgb(168, 85, 247);
        private readonly Color COLOR_CYAN = Color.FromArgb(56, 189, 248);
        private readonly Color COLOR_GREEN = Color.FromArgb(16, 185, 129);
        private readonly Color COLOR_AMBER = Color.FromArgb(245, 158, 11);
        private readonly Color COLOR_TEXT = Color.FromArgb(250, 245, 255);

        public MainForm() {
            localIp = GetBestLocalIPv4();
            pairingPin = LoadOrCreatePairingPin(false);
            selectedScreen = Screen.PrimaryScreen;
            if (selectedScreen != null) {
                monitorW = selectedScreen.Bounds.Width;
                monitorH = selectedScreen.Bounds.Height;
            }

            InitSyntheticPen();

            InitializeTray();
            InitializeComponent();
            UpdateSelectedMonitorMetrics();

            StartTcpUnifiedServer();
            StartBroadcasting();
            StartStatsLoop();
            StartUsbKeepaliveWatchdog();
            StartHotspotWorkerLoop();
            QueryHotspotStatusAsync(false);
            CheckFirewallRuleAsync();
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            if (lblUsbStatus != null) {
                lblUsbStatus.Text = usbStatusText;
                lblUsbStatus.ForeColor = usbStatusColor;
            }
            if (lblHotspotStatus != null) {
                lblHotspotStatus.Text = hotspotStatusText;
                lblHotspotStatus.ForeColor = hotspotStatusColor;
            }
            SyncHotspotButtonAppearance(hotspotIsOn);
            if (firewallCheckDone) {
                ApplyFirewallButtonAppearance(firewallRuleOk);
            }
        }

        protected override void WndProc(ref Message m) {
            base.WndProc(ref m);
            // WM_DEVICECHANGE (0x0219: USB 插拔或平板解鎖重連) / WM_POWERBROADCAST (0x0218: 電腦休眠喚醒)
            if (m.Msg == 0x0219 || m.Msg == 0x0218) {
                Interlocked.Exchange(ref usbDeviceChangedHint, 1);
                try { usbWatchdogWake.Set(); } catch { }
            }
        }

        // ── 6 位數區網配對碼持久化管理 ───────────────────────────────
        private static string GetPinFilePath() {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TabDraw");
            return Path.Combine(dir, "pairing.pin");
        }

        private static string LoadOrCreatePairingPin(bool forceRegenerate) {
            string path = GetPinFilePath();
            try {
                if (!forceRegenerate && File.Exists(path)) {
                    string existing = File.ReadAllText(path, Encoding.ASCII).Trim();
                    if (existing.Length == 6) {
                        bool allDigits = true;
                        for (int i = 0; i < 6; i++) {
                            if (existing[i] < '0' || existing[i] > '9') { allDigits = false; break; }
                        }
                        if (allDigits) return existing;
                    }
                }
            } catch { }

            byte[] rnd = new byte[4];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) {
                rng.GetBytes(rnd);
            }
            uint val = BitConverter.ToUInt32(rnd, 0) % 1000000u;
            string pin = val.ToString("D6");

            try {
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, pin, Encoding.ASCII);
            } catch { }
            return pin;
        }

        private void RegeneratePairingPin() {
            pairingPin = LoadOrCreatePairingPin(true);
            if (lblPairingPin != null) {
                lblPairingPin.Text = string.Format("Wi-Fi 配對碼: {0}", pairingPin);
            }
            // 更換配對碼時踢除目前的 Wi-Fi 連線以立即生效（不影響本機 USB 連線）
            ClientSession toKick = null;
            lock (sessionLock) {
                if (activeSession != null && !activeSession.IsLoopback) {
                    toKick = activeSession;
                    activeSession = null;
                }
            }
            if (toKick != null) {
                lock (inputLock) { ReleaseAllInputsLocked("Disconnect"); }
                try { toKick.Client.Close(); } catch { }
            }
        }

        private IntPtr CreatePenDeviceWithFeedback(bool suppressPenReticle) {
            uint preferredMode = suppressPenReticle ? POINTER_FEEDBACK_NONE : POINTER_FEEDBACK_INDIRECT;
            IntPtr dev = CreateSyntheticPointerDevice(PT_PEN, 1, preferredMode);
            if (dev == IntPtr.Zero && preferredMode != POINTER_FEEDBACK_INDIRECT) {
                dev = CreateSyntheticPointerDevice(PT_PEN, 1, POINTER_FEEDBACK_INDIRECT);
            }
            return dev;
        }

        private void InitSyntheticPen() {
            try {
                penDevice = CreatePenDeviceWithFeedback(hoverMouseArrowEnabled);
                penAvailable = (penDevice != IntPtr.Zero);
                activeInputMode = penAvailable ? (int)InputMode.PenMode : (int)InputMode.MouseMode;
            } catch {
                penDevice = IntPtr.Zero;
                penAvailable = false;
                activeInputMode = (int)InputMode.MouseMode;
            }
        }

        private void RecreateSyntheticPenLocked() {
            ReleaseAllInputsLocked("ModeSwitch");
            if (penDevice != IntPtr.Zero) {
                try { DestroySyntheticPointerDevice(penDevice); } catch { }
                penDevice = IntPtr.Zero;
            }
            try {
                penDevice = CreatePenDeviceWithFeedback(hoverMouseArrowEnabled);
                penAvailable = (penDevice != IntPtr.Zero);
            } catch {
                penDevice = IntPtr.Zero;
                penAvailable = false;
            }
        }

        private void InitializeComponent() {
            this.SuspendLayout();
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.Text = "TabDraw - 電腦控制台 (5G 熱點直連 · USB & Wi-Fi 有序 TCP · V2)";
            this.ClientSize = new Size(960, 830);
            this.MinimumSize = new Size(910, 780);
            this.BackColor = COLOR_BG;
            this.ForeColor = COLOR_TEXT;
            this.Font = new Font("Segoe UI", 9f, FontStyle.Regular);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Icon = SystemIcons.Application;

            // ── 頂部導航列 ──────────────────────────────────────────
            Panel topBar = new Panel {
                Dock = DockStyle.Top,
                Height = 60,
                BackColor = Color.FromArgb(20, 14, 38),
                Padding = new Padding(18, 8, 18, 8)
            };

            Label titleLabel = new Label {
                Text = "🎨 TabDraw Host V2",
                Font = new Font("Segoe UI", 12.5f, FontStyle.Bold),
                ForeColor = COLOR_TEXT,
                AutoSize = true,
                Location = new Point(18, 10)
            };

            Label subTitleLabel = new Label {
                Text = "USB + Wi-Fi 有序 TCP_NODELAY · 每筆獨立保護 · Windows Ink 壓感數位板",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(160, 150, 180),
                AutoSize = true,
                Location = new Point(20, 35)
            };

            lblServerStatus = new Label {
                Text = "● 監聽中 (TCP 9999 · 探索 UDP 9998)",
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = COLOR_GREEN,
                AutoSize = true,
                Dock = DockStyle.Right,
                TextAlign = ContentAlignment.MiddleRight
            };

            topBar.Controls.Add(titleLabel);
            topBar.Controls.Add(subTitleLabel);
            topBar.Controls.Add(lblServerStatus);
            this.Controls.Add(topBar);

            // ── 主要內容區域 (2x2 卡片網格) ──────────────────────────
            TableLayoutPanel mainLayout = new TableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Padding = new Padding(12, 10, 12, 12),
                BackColor = COLOR_BG
            };
            mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 42f));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 58f));

            // ── 卡片 1：繪圖目標螢幕 ─────────────────────────────────
            TableLayoutPanel cardMonitor = CreateCardLayout("🖥 繪圖目標螢幕 (Target Monitor)");
            Label lblMonSelect = new Label {
                Text = "選擇要將平板對應到哪一個電腦螢幕：",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(190, 180, 210),
                Dock = DockStyle.Fill,
                AutoSize = true
            };

            comboMonitors = new ComboBox {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(40, 28, 70),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f),
                Margin = new Padding(0, 4, 0, 8)
            };
            RefreshMonitorsList();
            comboMonitors.SelectedIndexChanged += ComboMonitors_SelectedIndexChanged;

            previewPanel = new Panel {
                Dock = DockStyle.Fill,
                MinimumSize = new Size(200, 85),
                BackColor = Color.FromArgb(18, 12, 34),
                Margin = new Padding(0, 2, 0, 6)
            };
            previewPanel.Paint += PreviewPanel_Paint;

            lblSelectedMonitorInfo = new Label {
                Text = string.Format("解析度: {0} x {1}", monitorW, monitorH),
                Font = new Font("Consolas", 8.5f),
                ForeColor = COLOR_CYAN,
                Dock = DockStyle.Fill,
                AutoSize = true
            };

            AddCardRow(cardMonitor, lblMonSelect, SizeType.AutoSize, 0);
            AddCardRow(cardMonitor, comboMonitors, SizeType.AutoSize, 0);
            AddCardRow(cardMonitor, previewPanel, SizeType.Percent, 100f);
            AddCardRow(cardMonitor, lblSelectedMonitorInfo, SizeType.AutoSize, 0);

            // ── 卡片 2：已連線平板狀態 ─────────────────────────────────
            TableLayoutPanel cardClient = CreateCardLayout("📱 平板連線與即時狀態 (Tablet Status)");

            Label lblDeviceTag = new Label { Text = "連線設備型號", ForeColor = COLOR_ACCENT, Font = new Font("Segoe UI", 8f), AutoSize = true };
            lblClientDevice = new Label { Text = "等待平板連線...", ForeColor = COLOR_TEXT, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 6) };

            Label lblChannelTag = new Label { Text = "活躍傳輸通道 (USB / Wi-Fi 獨立隔離)", ForeColor = COLOR_ACCENT, Font = new Font("Segoe UI", 8f), AutoSize = true };
            lblClientChannel = new Label { Text = activeChannelLabel, ForeColor = COLOR_CYAN, Font = new Font("Consolas", 8.5f), AutoSize = true, Margin = new Padding(0, 0, 0, 8) };

            TableLayoutPanel metricsGrid = new TableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 2,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8)
            };
            metricsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
            metricsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
            metricsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));
            metricsGrid.Controls.Add(new Label { Text = "落筆 Hz", ForeColor = COLOR_ACCENT, Font = new Font("Segoe UI", 8f), AutoSize = true }, 0, 0);
            metricsGrid.Controls.Add(new Label { Text = "懸浮 Hz", ForeColor = COLOR_ACCENT, Font = new Font("Segoe UI", 8f), AutoSize = true }, 1, 0);
            metricsGrid.Controls.Add(new Label { Text = "下筆壓感", ForeColor = COLOR_ACCENT, Font = new Font("Segoe UI", 8f), AutoSize = true }, 2, 0);

            lblDrawHz = new Label { Text = "0 Hz", ForeColor = COLOR_GREEN, Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), AutoSize = true };
            lblHoverHz = new Label { Text = "0 Hz", ForeColor = Color.FromArgb(180, 170, 220), Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), AutoSize = true };
            lblPressure = new Label { Text = "0 %", ForeColor = COLOR_CYAN, Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), AutoSize = true };
            metricsGrid.Controls.Add(lblDrawHz, 0, 1);
            metricsGrid.Controls.Add(lblHoverHz, 1, 1);
            metricsGrid.Controls.Add(lblPressure, 2, 1);

            Label lblPktTag = new Label { Text = "累積有效封包", ForeColor = COLOR_ACCENT, Font = new Font("Segoe UI", 8f), AutoSize = true };
            lblPackets = new Label { Text = "0 pkts", ForeColor = Color.FromArgb(180, 170, 200), Font = new Font("Consolas", 9f), AutoSize = true };

            AddCardRow(cardClient, lblDeviceTag, SizeType.AutoSize, 0);
            AddCardRow(cardClient, lblClientDevice, SizeType.AutoSize, 0);
            AddCardRow(cardClient, lblChannelTag, SizeType.AutoSize, 0);
            AddCardRow(cardClient, lblClientChannel, SizeType.AutoSize, 0);
            AddCardRow(cardClient, metricsGrid, SizeType.AutoSize, 0);
            AddCardRow(cardClient, lblPktTag, SizeType.AutoSize, 0);
            AddCardRow(cardClient, lblPackets, SizeType.Percent, 100f);

            // ── 卡片 3：操作模式、5G 直連熱點與 USB 連線 ─────────────────
            TableLayoutPanel cardEngine = CreateCardLayout("⚡ 操作模式、5G 直連熱點與 USB");

            Label lblModeTitle = new Label {
                Text = "操作模式（切換時會自動安全提筆）：",
                Font = new Font("Segoe UI", 8f),
                ForeColor = COLOR_ACCENT,
                AutoSize = true
            };

            comboInputMode = new ComboBox {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(40, 28, 70),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.5f),
                Margin = new Padding(0, 3, 0, 4)
            };
            comboInputMode.Items.Add("數位筆模式（繪圖用 · 支援壓感）");
            comboInputMode.Items.Add("滑鼠模式（當成滑鼠用 · 無壓感）");
            comboInputMode.SelectedIndex = activeInputMode;
            comboInputMode.SelectedIndexChanged += ComboInputMode_SelectedIndexChanged;

            lblInputModeDesc = new Label {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = new Font("Segoe UI", 8f),
                ForeColor = Color.FromArgb(185, 175, 215),
                Margin = new Padding(0, 0, 0, 4)
            };
            UpdateInputModeDesc();

            chkHoverMouseArrow = new CheckBox {
                Text = "懸浮時顯示滑鼠箭頭（畫布外像滑鼠、落筆保有壓感）",
                Checked = hoverMouseArrowEnabled,
                Enabled = (activeInputMode == (int)InputMode.PenMode),
                AutoSize = true,
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                ForeColor = COLOR_CYAN,
                Margin = new Padding(0, 0, 0, 4)
            };
            chkHoverMouseArrow.CheckedChanged += (s, e) => {
                hoverMouseArrowEnabled = chkHoverMouseArrow.Checked;
                lock (inputLock) {
                    RecreateSyntheticPenLocked();
                }
            };

            // Wi-Fi 區網配對碼列
            TableLayoutPanel pinRow = new TableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Height = 32,
                Margin = new Padding(0, 2, 0, 4)
            };
            pinRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65f));
            pinRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35f));

            lblPairingPin = new Label {
                Text = string.Format("Wi-Fi 配對碼: {0}", pairingPin),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Consolas", 10.5f, FontStyle.Bold),
                ForeColor = COLOR_AMBER
            };

            Button btnRegenPin = new Button {
                Text = "🔄 換新配對碼",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(46, 26, 84),
                ForeColor = COLOR_TEXT,
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnRegenPin.FlatAppearance.BorderColor = COLOR_CARD_BORDER;
            btnRegenPin.Click += (s, e) => RegeneratePairingPin();

            pinRow.Controls.Add(lblPairingPin, 0, 0);
            pinRow.Controls.Add(btnRegenPin, 1, 0);

            lblNetInfo = new Label {
                Text = string.Format("Wi-Fi TCP: {0}:{1} (需配對) | USB TCP: 127.0.0.1:{1} (免配對)", localIp, PORT),
                Font = new Font("Consolas", 7.8f),
                ForeColor = Color.FromArgb(170, 160, 200),
                Dock = DockStyle.Fill,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 5)
            };

            // 5GHz 直連熱點控制列（一鍵開關 + QR Code 配對）
            TableLayoutPanel hotspotRow = new TableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Height = 32,
                Margin = new Padding(0, 0, 0, 3)
            };
            hotspotRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64f));
            hotspotRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));

            btnToggleHotspot5G = new Button {
                Text = "📶 一鍵開啟 5G 直連熱點",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(6, 95, 70),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 4, 0)
            };
            btnToggleHotspot5G.FlatAppearance.BorderColor = COLOR_GREEN;
            btnToggleHotspot5G.Click += (s, e) => ToggleHotspot5GAsync();

            btnShowHotspotQr = new Button {
                Text = "📱 配對 QR Code",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(30, 58, 95),
                ForeColor = COLOR_CYAN,
                Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(4, 0, 0, 0)
            };
            btnShowHotspotQr.FlatAppearance.BorderColor = COLOR_CYAN;
            btnShowHotspotQr.Click += (s, e) => OpenHotspotQrDialog();

            hotspotRow.Controls.Add(btnToggleHotspot5G, 0, 0);
            hotspotRow.Controls.Add(btnShowHotspotQr, 1, 0);

            lblHotspotStatus = new Label {
                Text = hotspotStatusText,
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = new Font("Segoe UI", 8f),
                ForeColor = hotspotStatusColor,
                Margin = new Padding(0, 0, 0, 4)
            };

            // 防火牆放行按鈕（解決 Windows 行動熱點 Public 網路封鎖）
            btnFixFirewall = new Button {
                Text = "🛡 檢查防火牆狀態...",
                Dock = DockStyle.Fill,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(46, 26, 84),
                ForeColor = COLOR_AMBER,
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 5)
            };
            btnFixFirewall.FlatAppearance.BorderColor = COLOR_CARD_BORDER;
            btnFixFirewall.Click += (s, e) => AddFirewallAllowRuleElevated();

            btnSetupUsb = new Button {
                Text = "🔌 啟用 / 重連 USB 有線直連 (ADB Reverse)",
                Dock = DockStyle.Fill,
                Height = 30,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(91, 33, 182),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 4)
            };
            btnSetupUsb.FlatAppearance.BorderColor = COLOR_ACCENT;
            btnSetupUsb.Click += (s, e) => {
                UpdateUsbStatusUi("USB 通道：正在手動重檢（若 ADB 卡死將自動重啟）...", COLOR_AMBER);
                Interlocked.Exchange(ref usbManualResetRequested, 1);
                usbWatchdogWake.Set();
            };

            lblUsbStatus = new Label {
                Text = usbStatusText,
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = new Font("Segoe UI", 8f),
                ForeColor = usbStatusColor
            };

            AddCardRow(cardEngine, lblModeTitle, SizeType.AutoSize, 0);
            AddCardRow(cardEngine, comboInputMode, SizeType.AutoSize, 0);
            AddCardRow(cardEngine, lblInputModeDesc, SizeType.AutoSize, 0);
            AddCardRow(cardEngine, chkHoverMouseArrow, SizeType.AutoSize, 0);
            AddCardRow(cardEngine, pinRow, SizeType.Absolute, 32f);
            AddCardRow(cardEngine, lblNetInfo, SizeType.AutoSize, 0);
            AddCardRow(cardEngine, hotspotRow, SizeType.Absolute, 32f);
            AddCardRow(cardEngine, lblHotspotStatus, SizeType.AutoSize, 0);
            AddCardRow(cardEngine, btnFixFirewall, SizeType.AutoSize, 0);
            AddCardRow(cardEngine, btnSetupUsb, SizeType.AutoSize, 0);
            AddCardRow(cardEngine, lblUsbStatus, SizeType.Percent, 100f);

            // ── 卡片 4：即時效能與斷筆診斷 (Diagnostics) ──────────────────
            TableLayoutPanel cardDiag = CreateCardLayout("📊 即時效能與斷筆診斷 (Live Diagnostics)");

            lblDiagRecvIntervals = new Label {
                Text = "收包間隔: Med -- | P95 -- | Max -- ms",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = new Font("Consolas", 8.2f),
                ForeColor = COLOR_CYAN,
                Margin = new Padding(0, 2, 0, 4)
            };

            lblDiagSampleIntervals = new Label {
                Text = "取樣間隔: Med -- | P95 -- | Max -- ms (平板原始)",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = new Font("Consolas", 8.2f),
                ForeColor = Color.FromArgb(165, 243, 252),
                Margin = new Padding(0, 0, 0, 4)
            };

            lblDiagSeq = new Label {
                Text = "封包品質: 缺口 0 | 亂序 0 | 擋過期 0 | 未授權 0",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = new Font("Consolas", 8.2f),
                ForeColor = COLOR_GREEN,
                Margin = new Padding(0, 0, 0, 4)
            };

            lblDiagBreaks = new Label {
                Text = "筆畫統計: 起筆 0 | 正常UP 0 | Err87重置 0 | 斷線 0",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = new Font("Consolas", 8.2f),
                ForeColor = COLOR_TEXT,
                Margin = new Padding(0, 0, 0, 4)
            };

            lblDiagApi = new Label {
                Text = "API 結果: 成功 0 / 0 | 失敗 0 (Err:0)",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = new Font("Consolas", 8.2f),
                ForeColor = COLOR_TEXT,
                Margin = new Padding(0, 0, 0, 4)
            };

            lblDiagApiTime = new Label {
                Text = "API 耗時: Avg -- ms | Max -- ms",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = new Font("Consolas", 8.2f),
                ForeColor = Color.FromArgb(200, 190, 230),
                Margin = new Padding(0, 0, 0, 6)
            };

            TableLayoutPanel diagBtnRow = new TableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Height = 34,
                Margin = new Padding(0, 4, 0, 0)
            };
            diagBtnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            diagBtnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

            Button btnCopyDiag = new Button {
                Text = "📋 複製完整診斷報告",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(46, 26, 84),
                ForeColor = COLOR_TEXT,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 4, 0)
            };
            btnCopyDiag.FlatAppearance.BorderColor = COLOR_CARD_BORDER;
            btnCopyDiag.Click += (s, e) => CopyDiagnosticsToClipboard();

            Button btnResetDiag = new Button {
                Text = "↺ 重置統計",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(46, 26, 84),
                ForeColor = COLOR_CYAN,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(4, 0, 0, 0)
            };
            btnResetDiag.FlatAppearance.BorderColor = COLOR_CARD_BORDER;
            btnResetDiag.Click += (s, e) => ResetDiagnostics();

            diagBtnRow.Controls.Add(btnCopyDiag, 0, 0);
            diagBtnRow.Controls.Add(btnResetDiag, 1, 0);

            AddCardRow(cardDiag, lblDiagRecvIntervals, SizeType.AutoSize, 0);
            AddCardRow(cardDiag, lblDiagSampleIntervals, SizeType.AutoSize, 0);
            AddCardRow(cardDiag, lblDiagSeq, SizeType.AutoSize, 0);
            AddCardRow(cardDiag, lblDiagBreaks, SizeType.AutoSize, 0);
            AddCardRow(cardDiag, lblDiagApi, SizeType.AutoSize, 0);
            AddCardRow(cardDiag, lblDiagApiTime, SizeType.Percent, 100f);
            AddCardRow(cardDiag, diagBtnRow, SizeType.Absolute, 38f);

            mainLayout.Controls.Add(cardMonitor, 0, 0);
            mainLayout.Controls.Add(cardClient, 1, 0);
            mainLayout.Controls.Add(cardEngine, 0, 1);
            mainLayout.Controls.Add(cardDiag, 1, 1);

            this.Controls.Add(mainLayout);
            mainLayout.BringToFront();
            this.ResumeLayout(true);
        }

        private TableLayoutPanel CreateCardLayout(string title) {
            TableLayoutPanel panel = new TableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 1,
                BackColor = COLOR_CARD,
                Margin = new Padding(6),
                Padding = new Padding(14, 10, 14, 12)
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.Paint += (s, e) => {
                using (Pen p = new Pen(COLOR_CARD_BORDER, 1.5f)) {
                    e.Graphics.DrawRectangle(p, 0, 0, panel.Width - 1, panel.Height - 1);
                }
            };

            Label lblTitle = new Label {
                Text = title,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = COLOR_TEXT,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            panel.Controls.Add(lblTitle, 0, 0);
            return panel;
        }

        private static void AddCardRow(TableLayoutPanel card, Control ctrl, SizeType sizeType, float height) {
            int rowIdx = card.RowCount;
            card.RowCount = rowIdx + 1;
            card.RowStyles.Add(sizeType == SizeType.AutoSize ? new RowStyle(SizeType.AutoSize) : new RowStyle(sizeType, height));
            card.Controls.Add(ctrl, 0, rowIdx);
        }

        private void ComboInputMode_SelectedIndexChanged(object sender, EventArgs e) {
            int chosen = comboInputMode.SelectedIndex;
            if (chosen == (int)InputMode.PenMode && !penAvailable) {
                MessageBox.Show("目前系統不支援 Windows Ink 數位筆介面，將改用滑鼠模式。",
                    "TabDraw", MessageBoxButtons.OK, MessageBoxIcon.Information);
                comboInputMode.SelectedIndex = (int)InputMode.MouseMode;
                return;
            }
            lock (inputLock) {
                ReleaseAllInputsLocked("ModeSwitch");
                activeInputMode = chosen;
            }
            if (chkHoverMouseArrow != null) {
                chkHoverMouseArrow.Enabled = (chosen == (int)InputMode.PenMode);
            }
            UpdateInputModeDesc();
        }

        private void UpdateInputModeDesc() {
            InputMode mode = (InputMode)activeInputMode;
            if (mode == InputMode.PenMode) {
                lblInputModeDesc.ForeColor = COLOR_GREEN;
                lblInputModeDesc.Text = "繪圖主力模式：支援 1024 階壓感與流暢圓弧，適合 PhotoCraft / Patchy。";
            } else {
                lblInputModeDesc.ForeColor = COLOR_CYAN;
                lblInputModeDesc.Text = "把平板筆當成一般滑鼠使用（無壓感），適合網頁版或一般視窗操作。";
            }
        }

        private void InitializeTray() {
            trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("🎨 顯示 TabDraw 控制台", null, (s, e) => RestoreFromTray());
            trayMenu.Items.Add("-");
            trayMenu.Items.Add("✕ 結束 TabDraw", null, (s, e) => this.Close());

            trayIcon = new NotifyIcon {
                Text = "TabDraw - 伺服器運行中",
                Icon = SystemIcons.Application,
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            trayIcon.DoubleClick += (s, e) => RestoreFromTray();
        }

        private void RestoreFromTray() {
            this.Show();
            this.WindowState = FormWindowState.Normal;
            this.BringToFront();
            this.Activate();
        }

        protected override void OnResize(EventArgs e) {
            base.OnResize(e);
            if (this.WindowState == FormWindowState.Minimized) {
                this.Hide();
                if (trayIcon != null) {
                    trayIcon.ShowBalloonTip(1500, "TabDraw 運行中", "已縮小至系統匣，手寫筆在背景持續運作！", ToolTipIcon.Info);
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            isRunning = false;
            try { usbWatchdogWake.Set(); } catch { }
            try { hotspotQueueWake.Set(); } catch { }
            CloseHotspotQrDialogOnUiThread();
            lock (inputLock) {
                ReleaseAllInputsLocked("Disconnect");
                if (penDevice != IntPtr.Zero) {
                    try { DestroySyntheticPointerDevice(penDevice); } catch { }
                    penDevice = IntPtr.Zero;
                    penAvailable = false;
                }
            }
            if (trayIcon != null) {
                trayIcon.Visible = false;
                trayIcon.Dispose();
            }
            try { if (tcpServer != null) tcpServer.Stop(); } catch { }
            CloseActiveSession(null);
            base.OnFormClosing(e);
        }

        // ── 螢幕管理 ──────────────────────────────────────────────
        private void RefreshMonitorsList() {
            comboMonitors.Items.Clear();
            for (int i = 0; i < Screen.AllScreens.Length; i++) {
                Screen s = Screen.AllScreens[i];
                string name = string.Format("[螢幕 {0}] {1} - {2}x{3}{4}",
                    i + 1, s.DeviceName, s.Bounds.Width, s.Bounds.Height,
                    s.Primary ? " (主螢幕)" : "");
                comboMonitors.Items.Add(name);
                if (s.Primary && comboMonitors.SelectedIndex == -1) {
                    comboMonitors.SelectedIndex = i;
                }
            }
            if (Screen.AllScreens.Length > 1) {
                comboMonitors.Items.Add("[全桌面] 跨螢幕合併桌面 (Virtual Desktop)");
            }
            if (comboMonitors.SelectedIndex == -1 && comboMonitors.Items.Count > 0) {
                comboMonitors.SelectedIndex = 0;
            }
        }

        private void ComboMonitors_SelectedIndexChanged(object sender, EventArgs e) {
            int idx = comboMonitors.SelectedIndex;
            if (idx >= 0 && idx < Screen.AllScreens.Length) {
                selectedScreen = Screen.AllScreens[idx];
            } else {
                selectedScreen = null;
            }
            UpdateSelectedMonitorMetrics();
            previewPanel.Invalidate();
            ThreadPool.QueueUserWorkItem(_ => SendHostInfoToActiveSession());
        }

        private void UpdateSelectedMonitorMetrics() {
            if (selectedScreen != null) {
                Rectangle b = selectedScreen.Bounds;
                screenLeft = b.Left;
                screenTop = b.Top;
                screenWidth = b.Width;
                screenHeight = b.Height;
                isSingleScreenMode = true;

                monitorW = b.Width;
                monitorH = b.Height;
                lblSelectedMonitorInfo.Text = string.Format("解析度: {0} x {1} ({2:F2}:1)",
                    monitorW, monitorH, (float)monitorW / Math.Max(1, monitorH));
            } else {
                screenLeft = GetSystemMetrics(76);
                screenTop = GetSystemMetrics(77);
                screenWidth = GetSystemMetrics(78);
                screenHeight = GetSystemMetrics(79);
                isSingleScreenMode = false;

                monitorW = screenWidth;
                monitorH = screenHeight;
                lblSelectedMonitorInfo.Text = string.Format("虛擬全螢幕: {0} x {1}", monitorW, monitorH);
            }
        }

        private void PreviewPanel_Paint(object sender, PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int pw = previewPanel.Width;
            int ph = previewPanel.Height;

            float aspect = (float)monitorW / Math.Max(1, monitorH);
            float panelAspect = (float)(pw - 20) / Math.Max(1, ph - 20);

            float drawW, drawH;
            if (panelAspect > aspect) {
                drawH = ph - 18;
                drawW = drawH * aspect;
            } else {
                drawW = pw - 18;
                drawH = drawW / aspect;
            }

            float drawX = (pw - drawW) / 2f;
            float drawY = (ph - drawH) / 2f;

            using (SolidBrush b = new SolidBrush(Color.FromArgb(32, 22, 60))) {
                g.FillRectangle(b, drawX, drawY, drawW, drawH);
            }
            using (Pen p = new Pen(COLOR_CYAN, 2f)) {
                g.DrawRectangle(p, drawX, drawY, drawW, drawH);
            }

            string text = string.Format("{0} x {1}", monitorW, monitorH);
            using (Font f = new Font("Segoe UI", 9f, FontStyle.Bold))
            using (SolidBrush tb = new SolidBrush(COLOR_TEXT)) {
                SizeF sf = g.MeasureString(text, f);
                g.DrawString(text, f, tb, drawX + (drawW - sf.Width) / 2f, drawY + (drawH - sf.Height) / 2f);
            }
        }

        // ── USB ADB Reverse 自動通道設定 ─────────────────────────────
        private string FindAdbExecutable() {
            string sdkAdb = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Android\Sdk\platform-tools\adb.exe"
            );
            if (File.Exists(sdkAdb)) return sdkAdb;
            return "adb.exe";
        }

        // ── USB ADB Reverse 自動保活看門狗（插拔線 / 平板休眠解鎖 / ADB 卡死自動救回） ──
        private void StartUsbKeepaliveWatchdog() {
            usbWatchdogThread = new Thread(() => {
                bool firstRun = true;
                while (isRunning) {
                    try {
                        bool manualReset = (Interlocked.Exchange(ref usbManualResetRequested, 0) != 0);
                        bool deviceHint = (Interlocked.Exchange(ref usbDeviceChangedHint, 0) != 0);
                        if (deviceHint || manualReset) {
                            autoResetAttemptsSinceLoss = 0;
                        }

                        // 若目前已有活躍 USB 連線且非手動強制重連，則無須輪詢 ADB，直接靜默等待 3 秒
                        bool usbActive = false;
                        lock (sessionLock) {
                            usbActive = (activeSession != null && activeSession.IsLoopback && activeSession.Client.Connected);
                        }
                        if (usbActive) {
                            hadUsbDeviceBefore = true;
                            autoResetAttemptsSinceLoss = 0;
                        }
                        if (!usbActive || manualReset) {
                            EnsureUsbReverseOnce(firstRun, manualReset, deviceHint);
                            firstRun = false;
                        }
                    } catch { }

                    if (!isRunning) break;
                    usbWatchdogWake.WaitOne(3000);
                }
            }) { IsBackground = true };
            usbWatchdogThread.Start();
        }

        private static void StartAdbServerHidden(string adbPath) {
            try {
                // 必須用 UseShellExecute=true + Hidden 啟動 daemon，避免常駐 adb.exe 繼承 stdout 管道造成阻塞
                ProcessStartInfo startPsi = new ProcessStartInfo {
                    FileName = adbPath,
                    Arguments = "start-server",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process startProc = Process.Start(startPsi)) {
                    if (startProc != null && !startProc.WaitForExit(10000)) {
                        try { startProc.Kill(); } catch { }
                    }
                }
            } catch { }
        }

        private static void RestartAdbServerHidden(string adbPath) {
            int killCode;
            string killOut, killErr;
            RunShortProcess(adbPath, "kill-server", 3000, out killCode, out killOut, out killErr);
            Thread.Sleep(450);
            StartAdbServerHidden(adbPath);
            Thread.Sleep(700);
        }

        private void EnsureUsbReverseOnce(bool allowStartServer, bool forceResetIfFailed, bool deviceHint) {
            if (Interlocked.CompareExchange(ref adbSetupRunning, 1, 0) != 0) return;
            string adbPath = FindAdbExecutable();
            try {
                // 先快速檢查目前 reverse 列表（若 daemon 正常僅耗時 ~25ms，不閃視窗）
                int listCode;
                string listOut, listErr;
                bool listOk = RunShortProcess(adbPath, "reverse --list", 3000, out listCode, out listOut, out listErr);

                if (!forceResetIfFailed && listOk && listCode == 0 && listOut.IndexOf("tcp:" + PORT, StringComparison.OrdinalIgnoreCase) >= 0) {
                    hadUsbDeviceBefore = true;
                    autoResetAttemptsSinceLoss = 0;
                    UpdateUsbStatusUi(string.Format("✓ USB 通道已就緒 (ADB reverse tcp:{0})，平板切至 USB 模式即可秒連", PORT), COLOR_GREEN);
                    return;
                }

                string combined = (listOut + " " + listErr);
                bool daemonDown = !listOk || combined.IndexOf("cannot connect to daemon", StringComparison.OrdinalIgnoreCase) >= 0
                                          || combined.IndexOf("daemon not running", StringComparison.OrdinalIgnoreCase) >= 0;

                if (daemonDown && (allowStartServer || forceResetIfFailed || deviceHint)) {
                    StartAdbServerHidden(adbPath);
                    Thread.Sleep(400);
                }

                // 規則不在或手動重檢 -> 立即嘗試建立 reverse tcp:9999 tcp:9999
                int revCode;
                string revOut, revErr;
                bool revOk = RunShortProcess(adbPath, string.Format("reverse tcp:{0} tcp:{0}", PORT), 4000, out revCode, out revOut, out revErr);
                if (revOk && revCode == 0) {
                    hadUsbDeviceBefore = true;
                    autoResetAttemptsSinceLoss = 0;
                    UpdateUsbStatusUi(string.Format("✓ USB 通道已自動打通 (ADB reverse tcp:{0})，平板切 USB 模式即可連線", PORT), COLOR_GREEN);
                    return;
                }

                string msg = string.IsNullOrEmpty(revErr) ? revOut : revErr;
                bool needsUserAction = msg.IndexOf("unauthorized", StringComparison.OrdinalIgnoreCase) >= 0
                                    || msg.IndexOf("authorizing", StringComparison.OrdinalIgnoreCase) >= 0
                                    || msg.IndexOf("more than one", StringComparison.OrdinalIgnoreCase) >= 0;

                bool isStuckCandidate = !revOk
                                     || msg.IndexOf("no devices", StringComparison.OrdinalIgnoreCase) >= 0
                                     || msg.IndexOf("offline", StringComparison.OrdinalIgnoreCase) >= 0
                                     || msg.IndexOf("device not found", StringComparison.OrdinalIgnoreCase) >= 0
                                     || msg.IndexOf("protocol fault", StringComparison.OrdinalIgnoreCase) >= 0
                                     || msg.IndexOf("closed", StringComparison.OrdinalIgnoreCase) >= 0;

                // 平板閒置解鎖後 Windows WinUSB 與舊 adb.exe 常會失聯假死 -> 透過 kill-server + start-server 自動救回
                long nowTicks = Stopwatch.GetTimestamp();
                double secsSinceLastReset = (lastAdbAutoResetTicks == 0)
                    ? 999.0
                    : (nowTicks - lastAdbAutoResetTicks) / (double)Stopwatch.Frequency;

                bool shouldAutoReset = !needsUserAction && isStuckCandidate
                                    && (hadUsbDeviceBefore || deviceHint || !revOk || msg.IndexOf("offline", StringComparison.OrdinalIgnoreCase) >= 0)
                                    && secsSinceLastReset >= 20.0
                                    && autoResetAttemptsSinceLoss < 3;

                if (!needsUserAction && (forceResetIfFailed || shouldAutoReset)) {
                    lastAdbAutoResetTicks = nowTicks;
                    if (!forceResetIfFailed) autoResetAttemptsSinceLoss++;
                    UpdateUsbStatusUi("USB 通道：偵測到 ADB 休眠失聯，正在重啟 ADB 服務並重建通道...", COLOR_AMBER);

                    RestartAdbServerHidden(adbPath);

                    revOk = RunShortProcess(adbPath, string.Format("reverse tcp:{0} tcp:{0}", PORT), 4000, out revCode, out revOut, out revErr);
                    if (revOk && revCode == 0) {
                        hadUsbDeviceBefore = true;
                        autoResetAttemptsSinceLoss = 0;
                        UpdateUsbStatusUi(string.Format("✓ 已重啟 ADB 並救回 USB 通道 (tcp:{0})，平板切 USB 模式即可連線", PORT), COLOR_GREEN);
                        return;
                    }
                    msg = string.IsNullOrEmpty(revErr) ? revOut : revErr;
                }

                if (!revOk) {
                    UpdateUsbStatusUi("USB 通道：ADB 回應逾時，將於 3 秒後自動重試...", COLOR_AMBER);
                } else if (msg.IndexOf("no devices", StringComparison.OrdinalIgnoreCase) >= 0) {
                    if (forceResetIfFailed) {
                        UpdateUsbStatusUi("USB 通道：已重啟 ADB 仍未偵測到平板，請確認線材與平板已解鎖", COLOR_AMBER);
                    } else {
                        UpdateUsbStatusUi("USB 通道：未偵測到 USB 平板（插線後 3 秒內自動打通）", Color.FromArgb(160, 150, 190));
                    }
                } else if (msg.IndexOf("unauthorized", StringComparison.OrdinalIgnoreCase) >= 0 || msg.IndexOf("authorizing", StringComparison.OrdinalIgnoreCase) >= 0) {
                    UpdateUsbStatusUi("⚠ 請在平板點選「允許 USB 偵錯」，授權後 3 秒內自動打通", COLOR_AMBER);
                } else if (msg.IndexOf("more than one", StringComparison.OrdinalIgnoreCase) >= 0) {
                    UpdateUsbStatusUi("⚠ 偵測到多台 Android 裝置，請拔除其他裝置", COLOR_AMBER);
                } else {
                    UpdateUsbStatusUi("USB 通道待命: " + msg, COLOR_AMBER);
                }
            } catch (Exception ex) {
                UpdateUsbStatusUi("找不到 adb.exe: " + ex.Message, COLOR_AMBER);
            } finally {
                Interlocked.Exchange(ref adbSetupRunning, 0);
            }
        }

        private static bool RunShortProcess(string fileName, string args, int timeoutMs, out int exitCode, out string stdout, out string stderr) {
            exitCode = -1;
            stdout = "";
            stderr = "";

            ProcessStartInfo psi = new ProcessStartInfo {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            StringBuilder outSb = new StringBuilder();
            StringBuilder errSb = new StringBuilder();

            using (Process proc = new Process { StartInfo = psi }) {
                proc.OutputDataReceived += (s, ev) => { if (ev.Data != null) outSb.AppendLine(ev.Data); };
                proc.ErrorDataReceived += (s, ev) => { if (ev.Data != null) errSb.AppendLine(ev.Data); };

                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                if (!proc.WaitForExit(timeoutMs)) {
                    try { proc.CancelOutputRead(); } catch { }
                    try { proc.CancelErrorRead(); } catch { }
                    try { proc.Kill(); } catch { }
                    return false;
                }

                Thread.Sleep(120);
                try { proc.CancelOutputRead(); } catch { }
                try { proc.CancelErrorRead(); } catch { }
                exitCode = proc.ExitCode;
                stdout = outSb.ToString().Trim();
                stderr = errSb.ToString().Trim();
                return true;
            }
        }

        private void UpdateUsbStatusUi(string text, Color color) {
            usbStatusText = text;
            usbStatusColor = color;
            if (this.IsHandleCreated && !this.IsDisposed) {
                try {
                    this.BeginInvoke((MethodInvoker)delegate {
                        lblUsbStatus.Text = text;
                        lblUsbStatus.ForeColor = color;
                    });
                } catch { }
            }
        }

        // ── 統一有序 TCP 伺服器 (Port 9999：同時服務 USB Loopback 與已配對 Wi-Fi LAN) ──
        private void StartTcpUnifiedServer() {
            try {
                tcpServer = new TcpListener(IPAddress.Any, PORT);
                tcpServer.Start();
            } catch (Exception ex) {
                lblServerStatus.Text = "✕ TCP 9999 被佔用: " + ex.Message;
                lblServerStatus.ForeColor = Color.Red;
                return;
            }

            tcpAcceptThread = new Thread(() => {
                while (isRunning) {
                    try {
                        TcpClient client = tcpServer.AcceptTcpClient();
                        client.NoDelay = true;
                        client.ReceiveBufferSize = 256 * 1024;
                        client.SendBufferSize = 32 * 1024;
                        client.SendTimeout = 500;

                        NetworkStream stream = client.GetStream();
                        stream.WriteTimeout = 500;

                        string remoteIp = "127.0.0.1";
                        bool isLoopback = false;
                        try {
                            IPEndPoint rep = client.Client.RemoteEndPoint as IPEndPoint;
                            if (rep != null) {
                                remoteIp = rep.Address.ToString();
                                isLoopback = IPAddress.IsLoopback(rep.Address);
                            }
                        } catch { }

                        long sid = Interlocked.Increment(ref nextSessionId);
                        ClientSession session = new ClientSession(sid, client, stream, remoteIp, isLoopback);

                        // USB Loopback 免配對立即升格為活躍連線；Wi-Fi 需先通過 TABDRAW_AUTH:<PIN> 才升格（未配對限時 5 秒）
                        if (session.IsLoopback) {
                            PromoteActiveSession(session);
                            SendLineToSession(session, "TABDRAW_AUTH:OK\n");
                            SendHostInfoToSession(session, true);
                        } else {
                            client.ReceiveTimeout = 5000;
                            stream.ReadTimeout = 5000;
                        }

                        Thread reader = new Thread(() => RunTcpSessionReader(session)) {
                            IsBackground = true,
                            Priority = ThreadPriority.Highest
                        };
                        reader.Start();
                    } catch {
                        if (!isRunning) break;
                        Thread.Sleep(200);
                    }
                }
            }) { IsBackground = true };
            tcpAcceptThread.Start();
        }

        private void PromoteActiveSession(ClientSession newSession) {
            ClientSession oldSession = null;
            lock (sessionLock) {
                if (activeSession != newSession) {
                    oldSession = activeSession;
                    activeSession = newSession;
                }
            }
            if (oldSession != null) {
                // 切換至新連線前先安全結束舊筆畫，避免新舊筆交錯或卡鍵
                lock (inputLock) {
                    ReleaseAllInputsLocked("Disconnect");
                }
                try { oldSession.Client.Close(); } catch { }
            }
            if (newSession.IsLoopback) {
                hadUsbDeviceBefore = true;
                autoResetAttemptsSinceLoss = 0;
            }
            if (newSession.IsHotspot) {
                // 僅當平板真正透過 192.168.137.x 熱點通過驗證連線後，才正式標記首次熱點設定完成並自動收合 QR 視窗
                MarkFirstHotspotQrShown();
                CloseHotspotQrDialogOnUiThread();
            }
            clientIpAddress = newSession.RemoteIp;
            activeChannelLabel = FormatSessionChannelLabel(newSession);
        }

        private string FormatSessionChannelLabel(ClientSession session) {
            if (session.IsLoopback) {
                return string.Format("🔌 USB 有線直連 · {0}", session.RemoteIp);
            }
            if (session.IsHotspot) {
                string bandTag = string.Equals(hotspotBand, "FiveGigahertz", StringComparison.OrdinalIgnoreCase)
                    ? "5G 熱點直連"
                    : "熱點直連";
                return string.Format("📶 {0} · {1}", bandTag, session.RemoteIp);
            }
            return string.Format("🌐 Wi-Fi 有序 TCP · {0}", session.RemoteIp);
        }

        private void CloseActiveSession(ClientSession onlyIfMatches) {
            ClientSession toClose = null;
            lock (sessionLock) {
                if (onlyIfMatches == null || activeSession == onlyIfMatches) {
                    toClose = activeSession;
                    activeSession = null;
                }
            }
            if (toClose != null) {
                try { toClose.Client.Close(); } catch { }
            }
        }

        private bool SendLineToSession(ClientSession session, string line) {
            if (session == null) return false;
            byte[] data = Encoding.ASCII.GetBytes(line);
            lock (session.WriteLock) {
                try {
                    session.Stream.Write(data, 0, data.Length);
                    session.Stream.Flush();
                    return true;
                } catch {
                    return false;
                }
            }
        }

        private void SendHostInfoToSession(ClientSession session, bool includeHotspot = false) {
            if (session == null) return;
            string hostIp = session.IsLoopback ? "127.0.0.1" : localIp;
            if (!session.IsLoopback) {
                try {
                    IPEndPoint lep = session.Client.Client.LocalEndPoint as IPEndPoint;
                    if (lep != null && lep.Address != null && !IPAddress.IsLoopback(lep.Address) && !lep.Address.Equals(IPAddress.Any)) {
                        hostIp = lep.Address.ToString();
                    }
                } catch { }
            }
            string msgStr = string.Format("TABDRAW_HOST:{0}:{1}:{2}x{3}\n", hostIp, PORT, monitorW, monitorH);
            if (!SendLineToSession(session, msgStr)) {
                CloseActiveSession(session);
                return;
            }
            if (includeHotspot) {
                SendHotspotInfoToSession(session);
            }
        }

        private void SendHotspotInfoToSession(ClientSession session) {
            if (session == null || !session.IsAuthorized) return;
            string ssid = hotspotSsid;
            if (string.IsNullOrEmpty(ssid)) return;
            string pass = hotspotPassphrase ?? "";
            string hsIp = string.IsNullOrEmpty(hotspotIp) ? "192.168.137.1" : hotspotIp;
            string is5g = string.Equals(hotspotBand, "FiveGigahertz", StringComparison.OrdinalIgnoreCase) ? "1" : "0";
            string ssidB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(ssid));
            string passB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(pass));
            string pin = pairingPin ?? "";
            string line = string.Format("TABDRAW_HOTSPOT:{0}:{1}:{2}:{3}:{4}\n", ssidB64, passB64, hsIp, is5g, pin);
            SendLineToSession(session, line);
        }

        private void SendHotspotInfoToActiveSession() {
            ClientSession snap;
            lock (sessionLock) { snap = activeSession; }
            if (snap != null && snap.IsAuthorized) {
                SendHotspotInfoToSession(snap);
            }
        }

        private void SendHostInfoToActiveSession(bool includeHotspot = false) {
            ClientSession snap;
            lock (sessionLock) { snap = activeSession; }
            if (snap != null && snap.IsAuthorized) {
                SendHostInfoToSession(snap, includeHotspot);
            }
        }

        private static bool ConstantTimeEquals(string a, string b) {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= (a[i] ^ b[i]);
            return diff == 0;
        }

        private void RunTcpSessionReader(ClientSession session) {
            // 支援 V1 (0xAB 0xCD, 22B)、V2 (0xAB 0xCE, 28B) 及 ASCII 控制列 (TABDRAW_AUTH / TABDRAW_CLIENT)
            byte[] readBuf = new byte[4096];
            byte[] packetBuf = new byte[28];
            byte[] lineBuf = new byte[192];
            const string ASCII_PREFIX = "TABDRAW_";

            int state = 0; // 0=Seek, 1=GotAB, 2=BinPayload, 3=AsciiPrefix, 4=AsciiLine, 5=DiscardAsciiOverflow
            int expectedBinLen = 22;
            int binPos = 0;
            int asciiPos = 0;

            try {
                while (isRunning && session.Client.Connected) {
                    int n = session.Stream.Read(readBuf, 0, readBuf.Length);
                    if (n <= 0) break;

                    for (int i = 0; i < n; i++) {
                        byte b = readBuf[i];
                        reprocess:
                        if (state == 0) {
                            if (b == 0xAB) {
                                state = 1;
                            } else if (b == (byte)ASCII_PREFIX[0]) {
                                lineBuf[0] = b;
                                asciiPos = 1;
                                state = 3;
                            }
                        } else if (state == 1) {
                            if (b == 0xCD || b == 0xCE) {
                                packetBuf[0] = 0xAB;
                                packetBuf[1] = b;
                                expectedBinLen = (b == 0xCE) ? 28 : 22;
                                binPos = 2;
                                state = 2;
                            } else if (b == 0xAB) {
                                state = 1;
                            } else {
                                state = 0;
                                goto reprocess;
                            }
                        } else if (state == 2) {
                            packetBuf[binPos++] = b;
                            if (binPos == expectedBinLen) {
                                if (!HandleSessionBinaryPacket(session, packetBuf, expectedBinLen)) {
                                    // 未授權的區網來源直接送二進位控制封包 -> 拒絕並中斷
                                    return;
                                }
                                state = 0;
                                binPos = 0;
                            }
                        } else if (state == 3) {
                            if (b == (byte)ASCII_PREFIX[asciiPos]) {
                                lineBuf[asciiPos++] = b;
                                if (asciiPos == ASCII_PREFIX.Length) {
                                    state = 4;
                                }
                            } else {
                                state = 0;
                                goto reprocess;
                            }
                        } else if (state == 4) {
                            if (b == '\n') {
                                string msg = Encoding.UTF8.GetString(lineBuf, 0, asciiPos).Trim();
                                if (!HandleSessionControlLine(session, msg)) {
                                    return;
                                }
                                state = 0;
                                asciiPos = 0;
                            } else if (asciiPos >= lineBuf.Length) {
                                // 超長異常控制列：丟棄直到換行符，避免截斷派發或殘留污染位元組流
                                state = 5;
                                asciiPos = 0;
                            } else {
                                lineBuf[asciiPos++] = b;
                            }
                        } else if (state == 5) {
                            if (b == '\n') {
                                state = 0;
                            }
                        }
                    }
                }
            } catch { }
            finally {
                bool wasActive = false;
                lock (sessionLock) {
                    if (activeSession == session) {
                        activeSession = null;
                        wasActive = true;
                    }
                }
                // 僅當「目前活躍連線」結束時才安全提筆；舊連線退出絕不干擾新連線！
                if (wasActive) {
                    lock (inputLock) {
                        ReleaseAllInputsLocked("Disconnect");
                    }
                }
                try { session.Client.Close(); } catch { }
            }
        }

        private bool HandleSessionControlLine(ClientSession session, string msg) {
            if (msg.StartsWith("TABDRAW_AUTH:")) {
                // 格式: TABDRAW_AUTH:<6位PIN>:<DeviceModel>
                string[] parts = msg.Split(new char[] { ':' }, 3);
                string pin = (parts.Length >= 2) ? parts[1].Trim() : "";
                string dev = (parts.Length >= 3) ? parts[2].Trim() : session.DeviceName;

                if (session.IsLoopback || ConstantTimeEquals(pin, pairingPin)) {
                    session.IsAuthorized = true;
                    try {
                        session.Client.ReceiveTimeout = 0;
                        session.Stream.ReadTimeout = Timeout.Infinite;
                    } catch { }
                    if (!string.IsNullOrEmpty(dev)) {
                        session.DeviceName = dev;
                        clientDeviceName = dev;
                    }
                    PromoteActiveSession(session);
                    SendLineToSession(session, "TABDRAW_AUTH:OK\n");
                    SendHostInfoToSession(session, true);
                    return true;
                } else {
                    lock (diagLock) { rejectedUnauth++; }
                    SendLineToSession(session, "TABDRAW_AUTH:FAIL\n");
                    return false;
                }
            } else if (msg.StartsWith("TABDRAW_CLIENT:")) {
                if (!session.IsAuthorized) {
                    lock (diagLock) { rejectedUnauth++; }
                    SendLineToSession(session, "TABDRAW_AUTH:FAIL\n");
                    return false;
                }
                string[] parts = msg.Split(':');
                if (parts.Length >= 2 && !string.IsNullOrEmpty(parts[1])) {
                    session.DeviceName = parts[1];
                    ClientSession cur;
                    lock (sessionLock) { cur = activeSession; }
                    if (cur == session) {
                        clientDeviceName = parts[1];
                    }
                }
                return true;
            } else if (msg.StartsWith("TABDRAW_CMD:")) {
                if (!session.IsAuthorized) {
                    lock (diagLock) { rejectedUnauth++; }
                    SendLineToSession(session, "TABDRAW_AUTH:FAIL\n");
                    return false;
                }
                if (msg == "TABDRAW_CMD:START_HOTSPOT_5G" || msg == "TABDRAW_CMD:START_HOTSPOT_5G:FIRST") {
                    bool isFirst = msg.EndsWith(":FIRST", StringComparison.OrdinalIgnoreCase);
                    StartHotspot5GAsync(isFirst, session);
                } else if (msg == "TABDRAW_CMD:STOP_HOTSPOT_5G") {
                    StopHotspotAsync();
                }
                return true;
            }
            return true;
        }

        // ── 統一二進位筆跡封包解析 (V1 22B + V2 28B) + 嚴格每筆隔離與診斷 ──
        private bool HandleSessionBinaryPacket(ClientSession session, byte[] bytes, int len) {
            if (!session.IsAuthorized) {
                lock (diagLock) { rejectedUnauth++; }
                SendLineToSession(session, "TABDRAW_AUTH:FAIL\n");
                return false;
            }

            // 確認此連線仍是當前唯一活躍連線（防止已被取代的舊連線殘留封包干擾新筆）
            ClientSession currentActive;
            lock (sessionLock) { currentActive = activeSession; }
            if (currentActive != session) return false;

            if (bytes[0] != 0xAB) return true;
            bool isV2 = (len == 28 && bytes[1] == 0xCE);
            if (!isV2 && !(len == 22 && bytes[1] == 0xCD)) return true;

            byte xor = 0;
            for (int i = 0; i < len - 1; i++) xor ^= bytes[i];
            if (xor != bytes[len - 1]) return true;

            long recvTicks = Stopwatch.GetTimestamp();
            long nowMs = clock.ElapsedMilliseconds;

            ushort seq = (ushort)((bytes[2] << 8) | bytes[3]);
            byte flag = bytes[4];
            ushort strokeId = 0;
            uint sampleTimeMs = 0;
            float normX, normY, pressure, tilt;

            if (isV2) {
                strokeId = (ushort)((bytes[5] << 8) | bytes[6]);
                sampleTimeMs = ((uint)bytes[7] << 24)
                             | ((uint)bytes[8] << 16)
                             | ((uint)bytes[9] << 8)
                             | bytes[10];
                normX = ReadFloatBE(bytes, 11);
                normY = ReadFloatBE(bytes, 15);
                pressure = ReadFloatBE(bytes, 19);
                tilt = ReadFloatBE(bytes, 23);
            } else {
                normX = ReadFloatBE(bytes, 5);
                normY = ReadFloatBE(bytes, 9);
                pressure = ReadFloatBE(bytes, 13);
                tilt = ReadFloatBE(bytes, 17);
            }

            bool rejectPacket = false;

            lock (diagLock) {
                totalPackets++;
                if (isV2) v2Packets++;

                // 1. 每連線獨立序號檢查（過濾所有過期與重複封包，包含遲到的 DOWN / UP / EXIT！）
                bool isOutOfOrder = false;
                bool isDuplicate = false;
                if (session.HasLastSeq) {
                    short diff = (short)(seq - session.LastSeq);
                    if (diff == 0) {
                        seqDuplicates++;
                        isDuplicate = true;
                    } else if (diff < 0 && diff >= -64) {
                        seqOutOfOrder++;
                        isOutOfOrder = true;
                    } else if (diff > 1 && diff < 1000) {
                        seqGaps += (diff - 1);
                        session.LastSeq = seq;
                    } else {
                        session.LastSeq = seq;
                    }
                } else {
                    session.LastSeq = seq;
                    session.HasLastSeq = true;
                }

                if (isOutOfOrder || isDuplicate) {
                    // 關鍵修正：不只擋 HOVER/MOVE，也擋下過期或重複的 DOWN / UP / EXIT，避免切斷當前筆畫！
                    rejectedStaleEvents++;
                    rejectPacket = true;
                }

                // 2. V2 每筆 strokeId 隔離保護：拒絕跨筆、已結束筆或重複同筆 DOWN
                if (!rejectPacket && isV2 && strokeId != 0) {
                    if (flag == 1) { // DOWN
                        if (session.HasActiveStroke && strokeId == session.ActiveStrokeId) {
                            rejectedDupDown++;
                            rejectedStaleEvents++;
                            rejectPacket = true;
                        } else if (session.HasEndedStroke && IsOlderWrap16(strokeId, session.LastEndedStrokeId)) {
                            rejectedStaleEvents++;
                            rejectPacket = true;
                        } else if (session.HasActiveStroke && IsOlderWrap16(strokeId, session.ActiveStrokeId)) {
                            rejectedStaleEvents++;
                            rejectPacket = true;
                        } else {
                            session.HasActiveStroke = true;
                            session.ActiveStrokeId = strokeId;
                        }
                    } else if (flag == 2) { // MOVE
                        if (session.HasEndedStroke && (strokeId == session.LastEndedStrokeId || IsOlderWrap16(strokeId, session.LastEndedStrokeId))) {
                            rejectedStaleEvents++;
                            rejectPacket = true;
                        } else if (session.HasActiveStroke && IsOlderWrap16(strokeId, session.ActiveStrokeId)) {
                            rejectedStaleEvents++;
                            rejectPacket = true;
                        } else if (!session.HasActiveStroke) {
                            // 若 DOWN 遺失由首個 MOVE 補起筆，同步紀錄當前筆號
                            session.HasActiveStroke = true;
                            session.ActiveStrokeId = strokeId;
                        } else if (strokeId != session.ActiveStrokeId) {
                            session.ActiveStrokeId = strokeId;
                        }
                    } else if (flag == 3) { // UP
                        if (session.HasActiveStroke && strokeId != session.ActiveStrokeId) {
                            // 跨筆遲到的舊 UP 絕不可切斷新筆！
                            rejectedStaleEvents++;
                            rejectPacket = true;
                        } else if (session.HasEndedStroke && (strokeId == session.LastEndedStrokeId || IsOlderWrap16(strokeId, session.LastEndedStrokeId))) {
                            rejectedStaleEvents++;
                            rejectPacket = true;
                        } else {
                            session.HasActiveStroke = false;
                            session.HasEndedStroke = true;
                            session.LastEndedStrokeId = strokeId;
                        }
                    }
                } else if (!rejectPacket && (flag == 0 || flag == 4)) {
                    // HOVER / HOVER_EXIT 到達時，若本連線仍在正常順序下且結束了筆畫，清掉筆畫活躍狀態
                    if (session.HasActiveStroke) {
                        session.HasEndedStroke = true;
                        session.LastEndedStrokeId = session.ActiveStrokeId;
                        session.HasActiveStroke = false;
                    }
                }

                // 3. 統計通過驗證的落筆 Hz、收包間隔與平板原始取樣間隔
                if (!rejectPacket) {
                    if (flag == 1 || flag == 2 || flag == 3) {
                        secDrawPackets++;
                    } else {
                        secHoverPackets++;
                    }

                    if (flag == 2) {
                        if (session.LastDrawMoveTicks > 0) {
                            double recvDeltaMs = (recvTicks - session.LastDrawMoveTicks) * 1000.0 / Stopwatch.Frequency;
                            if (recvDeltaMs >= 0 && recvDeltaMs < 2000.0) {
                                recvIntervalRing[recvIntervalWriteIdx] = recvDeltaMs;
                                recvIntervalWriteIdx = (recvIntervalWriteIdx + 1) % INTERVAL_BUF_SIZE;
                                if (recvIntervalCount < INTERVAL_BUF_SIZE) recvIntervalCount++;
                            }
                        }
                        session.LastDrawMoveTicks = recvTicks;

                        if (isV2) {
                            if (session.HasPrevSampleTime) {
                                uint sampleDelta = unchecked(sampleTimeMs - session.PrevSampleTimeMs);
                                if (sampleDelta < 2000u) {
                                    sampleIntervalRing[sampleIntervalWriteIdx] = (double)sampleDelta;
                                    sampleIntervalWriteIdx = (sampleIntervalWriteIdx + 1) % INTERVAL_BUF_SIZE;
                                    if (sampleIntervalCount < INTERVAL_BUF_SIZE) sampleIntervalCount++;
                                }
                            }
                            session.PrevSampleTimeMs = sampleTimeMs;
                            session.HasPrevSampleTime = true;
                        }
                    } else {
                        session.LastDrawMoveTicks = 0;
                        session.HasPrevSampleTime = false;
                    }
                }
            }

            Interlocked.Exchange(ref lastStylusTimeMs, nowMs);
            currentPressure = (flag == 1 || flag == 2) ? pressure : 0f;
            clientIpAddress = session.RemoteIp;
            activeChannelLabel = FormatSessionChannelLabel(session);

            if (rejectPacket) return true;

            ProcessStylusInput(normX, normY, pressure, tilt, flag, strokeId);
            return true;
        }

        private static bool IsOlderWrap16(ushort candidate, ushort reference) {
            short diff = (short)(candidate - reference);
            return (diff < 0 && diff >= -1000);
        }

        private void ProcessStylusInput(float normX, float normY, float pressure, float tilt, byte flag, ushort strokeId) {
            float clampedX = Math.Max(0.0f, Math.Min(normX, 1.0f));
            float clampedY = Math.Max(0.0f, Math.Min(normY, 1.0f));

            int targetPixelX, targetPixelY;
            if (isSingleScreenMode) {
                targetPixelX = screenLeft + (int)Math.Round(clampedX * Math.Max(1, screenWidth - 1));
                targetPixelY = screenTop + (int)Math.Round(clampedY * Math.Max(1, screenHeight - 1));
            } else {
                int vL = GetSystemMetrics(76);
                int vT = GetSystemMetrics(77);
                int vW = GetSystemMetrics(78);
                int vH = GetSystemMetrics(79);
                targetPixelX = vL + (int)Math.Round(clampedX * Math.Max(1, vW - 1));
                targetPixelY = vT + (int)Math.Round(clampedY * Math.Max(1, vH - 1));
            }

            lock (inputLock) {
                InputMode mode = (InputMode)activeInputMode;
                if (mode == InputMode.PenMode && penAvailable) {
                    InjectPenEventLocked(targetPixelX, targetPixelY, pressure, tilt, flag, strokeId);
                } else {
                    InjectMouseEventLocked(targetPixelX, targetPixelY, flag, true);
                }
            }
        }

        private void RecordApiResult(bool success, int errCode, double elapsedMs, string detail) {
            lock (diagLock) {
                apiAttempts++;
                if (success) {
                    apiSuccess++;
                } else {
                    apiFailures++;
                    if (errCode != 0) {
                        lastWin32Error = errCode;
                        if (!string.IsNullOrEmpty(detail)) {
                            lastErrDetail = detail;
                            string entry = string.Format("{0} err={1} {2}", DateTime.Now.ToString("HH:mm:ss.fff"), errCode, detail);
                            errHistory[errHistoryWriteIdx] = entry;
                            errHistoryWriteIdx = (errHistoryWriteIdx + 1) % ERR_HISTORY_SIZE;
                            if (errHistoryCount < ERR_HISTORY_SIZE) errHistoryCount++;
                        }
                    }
                }
                apiTotalMs += elapsedMs;
                if (elapsedMs > apiMaxMs) apiMaxMs = elapsedMs;
            }
        }

        private void RecordLiftReason(string reason) {
            lock (diagLock) {
                if (reason == "UP") liftByUp++;
                else if (reason == "Hover") liftByHover++;
                else if (reason == "HoverExit") liftByHoverExit++;
                else if (reason == "Err87Reset") liftByErr87Reset++;
                else if (reason == "Watchdog") liftByWatchdog++;
                else if (reason == "Disconnect") liftByDisconnect++;
                else if (reason == "ModeSwitch") liftByModeSwitch++;
            }
        }

        private void InjectPenEventLocked(int pixelX, int pixelY, float pressure, float tiltRadians, byte flag, ushort strokeId) {
            if (penDevice == IntPtr.Zero) return;

            lastPenX = pixelX;
            lastPenY = pixelY;

            uint mappedPressure = (uint)Math.Max(1, Math.Min(1024, (int)Math.Round(pressure * 1024.0f)));
            int tiltDeg = Math.Max(-90, Math.Min(90, (int)Math.Round(tiltRadians * (180.0 / Math.PI))));

            if (flag == 0) {
                if (penInContact) {
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0, flag, strokeId)) {
                        penInContact = false;
                        RecordLiftReason("Hover");
                    }
                }
                if (hoverMouseArrowEnabled) {
                    if (penInRange) {
                        if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_UPDATE, 0, 0, flag, strokeId)) {
                            penInRange = false;
                        }
                    }
                    SendMouseMoveOnlyLocked(pixelX, pixelY);
                } else {
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, 0, tiltDeg, flag, strokeId)) {
                        penInRange = true;
                    }
                }
            } else if (flag == 1) {
                if (penInContact) {
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0, flag, strokeId)) {
                        penInContact = false;
                        RecordLiftReason("UP");
                    }
                }
                if (!penInRange) {
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, 0, tiltDeg, flag, strokeId)) {
                        penInRange = true;
                    }
                }
                if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_FIRSTBUTTON | POINTER_FLAG_DOWN, mappedPressure, tiltDeg, flag, strokeId)) {
                    penInContact = true;
                    penInRange = true;
                    lock (diagLock) { strokesStarted++; }
                }
            } else if (flag == 2) {
                if (!penInRange) {
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, 0, tiltDeg, flag, strokeId)) {
                        penInRange = true;
                    }
                }
                if (!penInContact) {
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_FIRSTBUTTON | POINTER_FLAG_DOWN, mappedPressure, tiltDeg, flag, strokeId)) {
                        penInContact = true;
                        penInRange = true;
                        lock (diagLock) { strokesStarted++; }
                    }
                } else {
                    SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_FIRSTBUTTON | POINTER_FLAG_UPDATE, mappedPressure, tiltDeg, flag, strokeId);
                }
            } else if (flag == 3) {
                if (penInContact) {
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, tiltDeg, flag, strokeId)) {
                        penInContact = false;
                        penInRange = true;
                        RecordLiftReason("UP");
                    }
                }
                if (hoverMouseArrowEnabled) {
                    if (penInRange) {
                        if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_UPDATE, 0, 0, flag, strokeId)) {
                            penInRange = false;
                        }
                    }
                    SendMouseMoveOnlyLocked(pixelX, pixelY);
                }
            } else if (flag == 4) {
                if (penInContact) {
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0, flag, strokeId)) {
                        penInContact = false;
                        RecordLiftReason("HoverExit");
                    }
                }
                if (penInRange) {
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_UPDATE, 0, 0, flag, strokeId)) {
                        penInRange = false;
                    }
                }
            }
        }

        private bool SendRawPenFrameLocked(int x, int y, uint pointerFlags, uint pressure, int tiltX, byte srcFlag, ushort strokeId) {
            POINTER_TYPE_INFO info = new POINTER_TYPE_INFO();
            info.type = PT_PEN;
            info.u.penInfo.pointerInfo.pointerType = PT_PEN;
            info.u.penInfo.pointerInfo.pointerId = 0;
            info.u.penInfo.pointerInfo.pointerFlags = pointerFlags;
            info.u.penInfo.pointerInfo.ptPixelLocation = new POINT_NATIVE { X = x, Y = y };
            info.u.penInfo.penMask = PEN_MASK_PRESSURE | PEN_MASK_TILT_X;
            info.u.penInfo.pressure = pressure;
            info.u.penInfo.tiltX = tiltX;

            reusablePenBuffer[0] = info;
            long t0 = Stopwatch.GetTimestamp();
            bool ok = InjectSyntheticPointerInput(penDevice, reusablePenBuffer, 1);
            int err = ok ? 0 : Marshal.GetLastWin32Error();
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            string detail = ok ? null : string.Format("f={0},sid={1},pf=0x{2:X},p={3},xy=({4},{5})", srcFlag, strokeId, pointerFlags, pressure, x, y);
            RecordApiResult(ok, err, ms, detail);

            if (ok) {
                consecutiveErr87 = 0;
            } else if (err == 87) {
                // 不再因為單一點 err=87 就立刻清空 penInContact 切斷筆畫；僅當連續 3 次 87 證實核心工作階段已中斷時才重置恢復
                consecutiveErr87++;
                if (consecutiveErr87 >= 3) {
                    if (penInContact) RecordLiftReason("Err87Reset");
                    penInContact = false;
                    penInRange = false;
                    consecutiveErr87 = 0;
                }
            }
            return ok;
        }

        private bool SendMouseRawLocked(int normVx, int normVy, uint dwFlags) {
            reusableMouseBuffer[0].type = INPUT_MOUSE;
            reusableMouseBuffer[0].u.mi = new MOUSEINPUT {
                dx = normVx,
                dy = normVy,
                mouseData = 0,
                dwFlags = dwFlags,
                time = 0,
                dwExtraInfo = IntPtr.Zero
            };

            long t0 = Stopwatch.GetTimestamp();
            uint sent = SendInput(1, reusableMouseBuffer, sizeOfInput);
            int err = (sent == 1) ? 0 : Marshal.GetLastWin32Error();
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            string detail = (sent == 1) ? null : string.Format("mf=0x{0:X}", dwFlags);
            RecordApiResult(sent == 1, err, ms, detail);
            return (sent == 1);
        }

        private void SendMouseMoveOnlyLocked(int targetPixelX, int targetPixelY) {
            int vL = GetSystemMetrics(76);
            int vT = GetSystemMetrics(77);
            int vW = GetSystemMetrics(78);
            int vH = GetSystemMetrics(79);

            int normVx = (int)Math.Round(((double)(targetPixelX - vL) / Math.Max(1, vW - 1)) * 65535.0);
            int normVy = (int)Math.Round(((double)(targetPixelY - vT) / Math.Max(1, vH - 1)) * 65535.0);
            normVx = Math.Max(0, Math.Min(65535, normVx));
            normVy = Math.Max(0, Math.Min(65535, normVy));

            SendMouseRawLocked(normVx, normVy, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK);
        }

        private void InjectMouseEventLocked(int targetPixelX, int targetPixelY, byte flag, bool noCoalesceOnDrawMove) {
            if (flag == 4) return;

            int vL = GetSystemMetrics(76);
            int vT = GetSystemMetrics(77);
            int vW = GetSystemMetrics(78);
            int vH = GetSystemMetrics(79);

            int normVx = (int)Math.Round(((double)(targetPixelX - vL) / Math.Max(1, vW - 1)) * 65535.0);
            int normVy = (int)Math.Round(((double)(targetPixelY - vT) / Math.Max(1, vH - 1)) * 65535.0);
            normVx = Math.Max(0, Math.Min(65535, normVx));
            normVy = Math.Max(0, Math.Min(65535, normVy));

            uint baseFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;

            if (flag == 1) {
                if (mouseIsDown) {
                    if (SendMouseRawLocked(normVx, normVy, MOUSEEVENTF_LEFTUP)) {
                        mouseIsDown = false;
                        RecordLiftReason("UP");
                    }
                }
                if (SendMouseRawLocked(normVx, normVy, baseFlags | MOUSEEVENTF_LEFTDOWN)) {
                    mouseIsDown = true;
                    lock (diagLock) { strokesStarted++; }
                }
            } else if (flag == 2) {
                uint moveFlags = baseFlags;
                bool addingDown = false;
                if (!mouseIsDown) {
                    moveFlags |= MOUSEEVENTF_LEFTDOWN;
                    addingDown = true;
                }
                if (noCoalesceOnDrawMove) {
                    moveFlags |= MOUSEEVENTF_MOVE_NOCOALESCE;
                }
                if (SendMouseRawLocked(normVx, normVy, moveFlags) && addingDown) {
                    mouseIsDown = true;
                    lock (diagLock) { strokesStarted++; }
                }
            } else if (flag == 3) {
                if (mouseIsDown) {
                    if (SendMouseRawLocked(normVx, normVy, baseFlags | MOUSEEVENTF_LEFTUP)) {
                        mouseIsDown = false;
                        RecordLiftReason("UP");
                    }
                } else {
                    SendMouseRawLocked(normVx, normVy, baseFlags);
                }
            } else if (flag == 0) {
                if (mouseIsDown) {
                    if (SendMouseRawLocked(normVx, normVy, baseFlags | MOUSEEVENTF_LEFTUP)) {
                        mouseIsDown = false;
                        RecordLiftReason("Hover");
                    }
                } else {
                    SendMouseRawLocked(normVx, normVy, baseFlags);
                }
            }
        }

        private void CheckPenIdleWatchdog() {
            long idleMs = clock.ElapsedMilliseconds - Interlocked.Read(ref lastStylusTimeMs);
            lock (inputLock) {
                if (penDevice != IntPtr.Zero) {
                    if (penInContact && idleMs > 1800) {
                        SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0, 3, 0);
                        penInContact = false;
                        RecordLiftReason("Watchdog");
                        SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_UPDATE, 0, 0, 4, 0);
                        penInRange = false;
                    } else if (!penInContact && penInRange && idleMs > 450) {
                        SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_UPDATE, 0, 0, 4, 0);
                        penInRange = false;
                    }
                }
                if (mouseIsDown && idleMs > 1800) {
                    SendMouseRawLocked(0, 0, MOUSEEVENTF_LEFTUP);
                    mouseIsDown = false;
                    RecordLiftReason("Watchdog");
                }
            }
        }

        private void ReleaseAllInputsLocked(string reason) {
            if (penDevice != IntPtr.Zero) {
                if (penInContact) {
                    SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0, 3, 0);
                    penInContact = false;
                    RecordLiftReason(reason);
                }
                if (penInRange) {
                    SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_UPDATE, 0, 0, 4, 0);
                    penInRange = false;
                }
            }
            if (mouseIsDown) {
                SendMouseRawLocked(0, 0, MOUSEEVENTF_LEFTUP);
                mouseIsDown = false;
                RecordLiftReason(reason);
            }
            consecutiveErr87 = 0;
        }

        private void ResetDiagnostics() {
            lock (diagLock) {
                totalPackets = 0;
                v2Packets = 0;
                secDrawPackets = 0;
                secHoverPackets = 0;
                currentDrawHz = 0;
                currentHoverHz = 0;
                lastActiveDrawHz = 0;
                peakDrawHz = 0;
                seqGaps = 0;
                seqDuplicates = 0;
                seqOutOfOrder = 0;
                rejectedStaleEvents = 0;
                rejectedDupDown = 0;
                rejectedUnauth = 0;
                strokesStarted = 0;
                liftByUp = 0;
                liftByHover = 0;
                liftByHoverExit = 0;
                liftByErr87Reset = 0;
                liftByWatchdog = 0;
                liftByDisconnect = 0;
                liftByModeSwitch = 0;
                recvIntervalWriteIdx = 0;
                recvIntervalCount = 0;
                lastRecvMedMs = 0; lastRecvP95Ms = 0; lastRecvMaxMs = 0;
                sampleIntervalWriteIdx = 0;
                sampleIntervalCount = 0;
                lastSampleMedMs = 0; lastSampleP95Ms = 0; lastSampleMaxMs = 0;
                apiAttempts = 0;
                apiSuccess = 0;
                apiFailures = 0;
                lastWin32Error = 0;
                lastErrDetail = "";
                apiTotalMs = 0;
                apiMaxMs = 0;
                errHistoryWriteIdx = 0;
                errHistoryCount = 0;
            }
            UpdateDiagnosticsUi();
        }

        private void CopyDiagnosticsToClipboard() {
            string report;
            lock (diagLock) {
                double avgApi = (apiAttempts > 0) ? (apiTotalMs / apiAttempts) : 0.0;
                string errExtra = string.IsNullOrEmpty(lastErrDetail) ? "" : (" [" + lastErrDetail + "]");
                StringBuilder sb = new StringBuilder();
                sb.AppendFormat("TabDraw V2 診斷報告 ({0})\r\n", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendFormat("模式: {0} | 懸浮滑鼠箭頭={1}\r\n", comboInputMode.SelectedItem, hoverMouseArrowEnabled ? "ON" : "OFF");
                sb.AppendFormat("通道: {0} ({1})\r\n", activeChannelLabel, clientDeviceName);
                sb.AppendFormat("螢幕: {0}x{1}\r\n", monitorW, monitorH);
                sb.AppendFormat("落筆 Hz: 即時={0} | 最近有效={1} | 峰值={2} Hz | 懸浮={3} Hz | 總有效封包={4} (V2={5})\r\n",
                    currentDrawHz, lastActiveDrawHz, peakDrawHz, currentHoverHz, totalPackets, v2Packets);
                sb.AppendFormat("電腦收包間隔 (n={0}): Med={1:F2}ms | P95={2:F2}ms | Max={3:F2}ms\r\n",
                    recvIntervalCount, lastRecvMedMs, lastRecvP95Ms, lastRecvMaxMs);
                sb.AppendFormat("平板取樣間隔 (n={0}): Med={1:F2}ms | P95={2:F2}ms | Max={3:F2}ms\r\n",
                    sampleIntervalCount, lastSampleMedMs, lastSampleP95Ms, lastSampleMaxMs);
                sb.AppendFormat("封包品質: Gap={0} | OoO={1} | Dup={2} | 擋過期/跨筆={3} (重複DOWN={4}) | 擋未授權={5}\r\n",
                    seqGaps, seqOutOfOrder, seqDuplicates, rejectedStaleEvents, rejectedDupDown, rejectedUnauth);
                sb.AppendFormat("筆畫與斷筆統計: 起筆={0} | 正常UP={1} | Hover切斷={2} | Exit切斷={3} | Err87重置={4} | 逾時={5} | 斷線={6} | 切模式={7}\r\n",
                    strokesStarted, liftByUp, liftByHover, liftByHoverExit, liftByErr87Reset, liftByWatchdog, liftByDisconnect, liftByModeSwitch);
                sb.AppendFormat("API 狀態: 成功={0} / 嘗試={1} | 失敗={2} | LastErr={3}{4}\r\n",
                    apiSuccess, apiAttempts, apiFailures, lastWin32Error, errExtra);
                sb.AppendFormat("API 耗時: Avg={0:F3}ms | Max={1:F3}ms", avgApi, apiMaxMs);
                if (errHistoryCount > 0) {
                    sb.Append("\r\n最近 API 錯誤明細:\r\n");
                    int start = (errHistoryWriteIdx - errHistoryCount + ERR_HISTORY_SIZE) % ERR_HISTORY_SIZE;
                    for (int i = 0; i < errHistoryCount; i++) {
                        sb.Append("  - ").AppendLine(errHistory[(start + i) % ERR_HISTORY_SIZE]);
                    }
                }
                report = sb.ToString();
            }
            try {
                Clipboard.SetText(report);
                lblDiagApiTime.Text = "✓ 已複製完整診斷報告到剪貼簿！";
            } catch { }
        }

        // ── 5GHz 行動熱點一鍵控制與 QR Code 配對 ────────────────────
        private sealed class ActiveNicEndpoint {
            public IPAddress Address;
            public IPAddress SubnetMask;
            public IPAddress BroadcastAddress;
            public bool IsHotspot;
            public int SpeedMbps;
            public string Name;
        }

        private static List<ActiveNicEndpoint> EnumerateActiveIPv4Endpoints() {
            List<ActiveNicEndpoint> list = new List<ActiveNicEndpoint>();
            try {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces()) {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                    string nicDesc = ((nic.Name ?? "") + " " + (nic.Description ?? "")).ToLowerInvariant();
                    bool isVirtualHypervisor = nicDesc.Contains("vethernet") || nicDesc.Contains("hyper-v") ||
                        nicDesc.Contains("wsl") || nicDesc.Contains("docker") || nicDesc.Contains("vmware") ||
                        nicDesc.Contains("virtualbox") || nicDesc.Contains("zerotier") || nicDesc.Contains("tailscale");

                    IPInterfaceProperties props;
                    try { props = nic.GetIPProperties(); } catch { continue; }
                    if (props == null) continue;

                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses) {
                        if (ua.Address == null || ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (IPAddress.IsLoopback(ua.Address)) continue;
                        string ipStr = ua.Address.ToString();
                        if (ipStr.StartsWith("169.254.")) continue;

                        bool isHotspot = ipStr.StartsWith("192.168.137.");
                        if (isVirtualHypervisor && !isHotspot) continue;

                        IPAddress mask = ua.IPv4Mask;
                        if (mask == null || mask.Equals(IPAddress.Any)) {
                            mask = IPAddress.Parse("255.255.255.0");
                        }

                        byte[] ipBytes = ua.Address.GetAddressBytes();
                        byte[] maskBytes = mask.GetAddressBytes();
                        byte[] bcastBytes = new byte[4];
                        for (int i = 0; i < 4; i++) {
                            bcastBytes[i] = (byte)(ipBytes[i] | (byte)(~maskBytes[i]));
                        }
                        int mbps = (nic.Speed > 0) ? (int)Math.Round(nic.Speed / 1000000.0) : 0;

                        list.Add(new ActiveNicEndpoint {
                            Address = ua.Address,
                            SubnetMask = mask,
                            BroadcastAddress = new IPAddress(bcastBytes),
                            IsHotspot = isHotspot,
                            SpeedMbps = mbps,
                            Name = nic.Name ?? ""
                        });
                    }
                }
            } catch { }
            return list;
        }

        private void RefreshHotspotLinkMetrics(bool triggerWinRtRefreshOnChange) {
            List<ActiveNicEndpoint> eps = EnumerateActiveIPv4Endpoints();
            string foundHotspotIp = "";
            int foundHotspotMbps = 0;
            string foundLanIp = "";

            for (int i = 0; i < eps.Count; i++) {
                ActiveNicEndpoint ep = eps[i];
                if (ep.IsHotspot) {
                    foundHotspotIp = ep.Address.ToString();
                    foundHotspotMbps = ep.SpeedMbps;
                } else if (string.IsNullOrEmpty(foundLanIp)) {
                    foundLanIp = ep.Address.ToString();
                }
            }

            if (!string.IsNullOrEmpty(foundLanIp)) {
                localIp = foundLanIp;
            }
            hotspotIp = foundHotspotIp;
            hotspotLinkMbps = foundHotspotMbps;

            bool nicUp = !string.IsNullOrEmpty(foundHotspotIp);
            if (nicUp != lastObservedHotspotNicUp) {
                lastObservedHotspotNicUp = nicUp;
                if (triggerWinRtRefreshOnChange && !hotspotBusy) {
                    QueryHotspotStatusAsync(false);
                }
            } else if (hotspotIsOn && nicUp) {
                ApplyHotspotStatusLabel();
            }
        }

        private static bool RunPowerShellUtf8(string script, int timeoutMs, out int exitCode, out string stdout, out string stderr) {
            exitCode = -1;
            stdout = "";
            stderr = "";

            string wrapped = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8;\r\n" + script;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped));

            ProcessStartInfo psi = new ProcessStartInfo {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + encoded,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };

            StringBuilder outSb = new StringBuilder();
            StringBuilder errSb = new StringBuilder();

            using (Process proc = new Process { StartInfo = psi }) {
                proc.OutputDataReceived += (s, ev) => { if (ev.Data != null) outSb.AppendLine(ev.Data); };
                proc.ErrorDataReceived += (s, ev) => { if (ev.Data != null) errSb.AppendLine(ev.Data); };

                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                if (!proc.WaitForExit(timeoutMs)) {
                    try { proc.CancelOutputRead(); } catch { }
                    try { proc.CancelErrorRead(); } catch { }
                    try { proc.Kill(); } catch { }
                    return false;
                }

                Thread.Sleep(80);
                try { proc.CancelOutputRead(); } catch { }
                try { proc.CancelErrorRead(); } catch { }
                exitCode = proc.ExitCode;
                stdout = outSb.ToString().Trim();
                stderr = errSb.ToString().Trim();
                return true;
            }
        }

        private static string BuildHotspotWinRtScript(string action) {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.AppendLine("[Windows.Networking.Connectivity.NetworkInformation,Windows.Networking.Connectivity,ContentType=WindowsRuntime] | Out-Null");
            sb.AppendLine("[Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager,Windows.Networking.NetworkOperators,ContentType=WindowsRuntime] | Out-Null");
            sb.AppendLine("[Windows.Networking.NetworkOperators.TetheringWiFiBand,Windows.Networking.NetworkOperators,ContentType=WindowsRuntime] | Out-Null");
            sb.AppendLine("function Wait-WinRtOp($op, $timeoutMs) {");
            sb.AppendLine("  $sw = [System.Diagnostics.Stopwatch]::StartNew()");
            sb.AppendLine("  while ($op.Status.ToString() -eq 'Started' -and $sw.ElapsedMilliseconds -lt $timeoutMs) { Start-Sleep -Milliseconds 100 }");
            sb.AppendLine("  if ($op.Status.ToString() -eq 'Started') { throw 'WINRT_TIMEOUT' }");
            sb.AppendLine("  if ($op.Status.ToString() -eq 'Error') { throw ('WINRT_OP_ERROR:' + $op.ErrorCode.Message) }");
            sb.AppendLine("  try { return $op.GetResults() } catch { return $null }");
            sb.AppendLine("}");
            sb.AppendLine("function To-B64([string]$s) { if ([string]::IsNullOrEmpty($s)) { return '' }; return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($s)) }");
            sb.AppendLine("try {");
            sb.AppendLine("  $p = [Windows.Networking.Connectivity.NetworkInformation]::GetInternetConnectionProfile()");
            sb.AppendLine("  if ($null -eq $p) { $p = [Windows.Networking.Connectivity.NetworkInformation]::GetConnectionProfiles() | Select-Object -First 1 }");
            sb.AppendLine("  if ($null -eq $p) { Write-Output 'RESULT=ERR'; Write-Output 'ERR=NO_PROFILE'; exit 0 }");
            sb.AppendLine("  $m = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager]::CreateFromConnectionProfile($p)");
            sb.AppendLine("  $cfg = $m.GetCurrentAccessPointConfiguration()");
            sb.AppendLine("  $band5 = [Windows.Networking.NetworkOperators.TetheringWiFiBand]::FiveGigahertz");
            sb.AppendLine("  $sup5 = $cfg.IsBandSupported($band5)");

            if (action == "start5g") {
                sb.AppendLine("  if (-not $sup5) {");
                sb.AppendLine("    Write-Output 'RESULT=ERR'");
                sb.AppendLine("    Write-Output 'ERR=5G_UNSUPPORTED'");
                sb.AppendLine("    Write-Output ('STATE=' + $m.TetheringOperationalState)");
                sb.AppendLine("    Write-Output ('BAND=' + $cfg.Band)");
                sb.AppendLine("    Write-Output 'SUP5=False'");
                sb.AppendLine("    exit 0");
                sb.AppendLine("  }");
                sb.AppendLine("  $needReconfig = ($cfg.Band.ToString() -ne 'FiveGigahertz')");
                sb.AppendLine("  if ($needReconfig) {");
                sb.AppendLine("    if ($m.TetheringOperationalState.ToString() -eq 'On') { Wait-WinRtOp ($m.StopTetheringAsync()) 12000 | Out-Null; Start-Sleep -Milliseconds 400 }");
                sb.AppendLine("    $cfg.Band = $band5");
                sb.AppendLine("    Wait-WinRtOp ($m.ConfigureAccessPointAsync($cfg)) 12000 | Out-Null");
                sb.AppendLine("    Start-Sleep -Milliseconds 300");
                sb.AppendLine("  }");
                sb.AppendLine("  if ($m.TetheringOperationalState.ToString() -ne 'On') {");
                sb.AppendLine("    $res = Wait-WinRtOp ($m.StartTetheringAsync()) 15000");
                sb.AppendLine("    if ($null -ne $res -and $res.Status.ToString() -ne 'Success') {");
                sb.AppendLine("      Write-Output 'RESULT=ERR'");
                sb.AppendLine("      Write-Output ('ERR=START_' + $res.Status.ToString())");
                sb.AppendLine("      exit 0");
                sb.AppendLine("    }");
                sb.AppendLine("  }");
                sb.AppendLine("  $cfg = $m.GetCurrentAccessPointConfiguration()");
            } else if (action == "stop") {
                sb.AppendLine("  if ($m.TetheringOperationalState.ToString() -eq 'On') {");
                sb.AppendLine("    $res = Wait-WinRtOp ($m.StopTetheringAsync()) 15000");
                sb.AppendLine("    if ($null -ne $res -and $res.Status.ToString() -ne 'Success') {");
                sb.AppendLine("      Write-Output 'RESULT=ERR'");
                sb.AppendLine("      Write-Output ('ERR=STOP_' + $res.Status.ToString())");
                sb.AppendLine("      exit 0");
                sb.AppendLine("    }");
                sb.AppendLine("  }");
                sb.AppendLine("  $cfg = $m.GetCurrentAccessPointConfiguration()");
            }

            sb.AppendLine("  Write-Output 'RESULT=OK'");
            sb.AppendLine("  Write-Output ('STATE=' + $m.TetheringOperationalState)");
            sb.AppendLine("  Write-Output ('BAND=' + $cfg.Band)");
            sb.AppendLine("  Write-Output ('SUP5=' + $sup5)");
            sb.AppendLine("  Write-Output ('SSID_B64=' + (To-B64 $cfg.Ssid))");
            sb.AppendLine("  Write-Output ('PASS_B64=' + (To-B64 $cfg.Passphrase))");
            sb.AppendLine("} catch {");
            sb.AppendLine("  Write-Output 'RESULT=ERR'");
            sb.AppendLine("  Write-Output ('ERR=' + $_.Exception.Message)");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static Dictionary<string, string> ParseKeyValueLines(string output) {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(output)) return map;
            string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++) {
                int eq = lines[i].IndexOf('=');
                if (eq > 0) {
                    string k = lines[i].Substring(0, eq).Trim();
                    string v = lines[i].Substring(eq + 1).Trim();
                    map[k] = v;
                }
            }
            return map;
        }

        private static string DecodeB64Utf8(Dictionary<string, string> map, string key) {
            string val;
            if (!map.TryGetValue(key, out val) || string.IsNullOrEmpty(val)) return "";
            try {
                return Encoding.UTF8.GetString(Convert.FromBase64String(val));
            } catch {
                return "";
            }
        }

        // ── Windows 防火牆 Private + Public TCP 9999 檢查與一鍵放行 ───
        private void CheckFirewallRuleAsync() {
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    int code;
                    string stdout, stderr;
                    bool ok = RunShortProcess("netsh", "advfirewall firewall show rule name=\"TabDraw Host TCP 9999\"", 4000, out code, out stdout, out stderr);
                    bool hasProfile = stdout.IndexOf("Public", StringComparison.OrdinalIgnoreCase) >= 0 || stdout.IndexOf("公用", StringComparison.OrdinalIgnoreCase) >= 0 || stdout.IndexOf("Any", StringComparison.OrdinalIgnoreCase) >= 0 || stdout.IndexOf("任何", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool hasAllow = stdout.IndexOf("Allow", StringComparison.OrdinalIgnoreCase) >= 0 || stdout.IndexOf("允許", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool hasEnabled = stdout.IndexOf("Yes", StringComparison.OrdinalIgnoreCase) >= 0 || stdout.IndexOf("是", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool hasRule = ok && code == 0 && !string.IsNullOrEmpty(stdout) && hasProfile && hasAllow && hasEnabled;
                    firewallRuleOk = hasRule;
                    firewallCheckDone = true;
                    UpdateFirewallButtonUi(hasRule);
                } catch {
                    firewallRuleOk = false;
                    firewallCheckDone = true;
                    UpdateFirewallButtonUi(false);
                }
            });
        }

        private void ApplyFirewallButtonAppearance(bool allowed) {
            if (btnFixFirewall == null) return;
            if (allowed) {
                btnFixFirewall.Text = "✓ 防火牆已放行 (TCP 9999)";
                btnFixFirewall.ForeColor = COLOR_GREEN;
                btnFixFirewall.BackColor = Color.FromArgb(16, 48, 42);
                btnFixFirewall.FlatAppearance.BorderColor = COLOR_GREEN;
            } else {
                btnFixFirewall.Text = "🛡 一鍵放行防火牆 (5G熱點必備)";
                btnFixFirewall.ForeColor = COLOR_AMBER;
                btnFixFirewall.BackColor = Color.FromArgb(72, 36, 18);
                btnFixFirewall.FlatAppearance.BorderColor = COLOR_AMBER;
            }
        }

        private void UpdateFirewallButtonUi(bool allowed) {
            if (!this.IsHandleCreated || this.IsDisposed) return;
            try {
                this.BeginInvoke((MethodInvoker)delegate {
                    ApplyFirewallButtonAppearance(allowed);
                });
            } catch { }
        }

        private void AddFirewallAllowRuleElevated() {
            string exePath = Application.ExecutablePath;
            if (btnFixFirewall != null) btnFixFirewall.Enabled = false;
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    string cmdArgs = string.Format(
                        "/c netsh advfirewall firewall delete rule name=\"TabDraw Host TCP 9999\" >nul 2>&1 & " +
                        "netsh advfirewall firewall add rule name=\"TabDraw Host TCP 9999\" dir=in action=allow protocol=TCP localport={0} profile=private,public program=\"{1}\" & " +
                        "netsh advfirewall firewall delete rule name=\"TabDraw Host UDP 9998\" >nul 2>&1 & " +
                        "netsh advfirewall firewall add rule name=\"TabDraw Host UDP 9998\" dir=in action=allow protocol=UDP localport={2} profile=private,public program=\"{1}\"",
                        PORT, exePath, DISCOVERY_PORT
                    );
                    ProcessStartInfo psi = new ProcessStartInfo {
                        FileName = "cmd.exe",
                        Arguments = cmdArgs,
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (Process p = Process.Start(psi)) {
                        if (p != null) {
                            p.WaitForExit(15000);
                        }
                    }
                    CheckFirewallRuleAsync();
                } catch (System.ComponentModel.Win32Exception) {
                    UpdateHotspotUi("⚠ 已取消防火牆放行授權（若 5G 熱點無法連線，請再點「一鍵放行防火牆」）", COLOR_AMBER, hotspotIsOn);
                } catch (Exception ex) {
                    UpdateHotspotUi("⚠ 無法設定防火牆：" + ex.Message, COLOR_AMBER, hotspotIsOn);
                } finally {
                    if (this.IsHandleCreated && !this.IsDisposed) {
                        try { this.BeginInvoke((MethodInvoker)delegate { if (btnFixFirewall != null) btnFixFirewall.Enabled = true; }); } catch { }
                    }
                }
            });
        }

        // ── 序列熱點工作執行緒（絕不遺失遠端 START / STOP 指令） ──────
        private void StartHotspotWorkerLoop() {
            hotspotWorkerThread = new Thread(() => {
                while (isRunning) {
                    HotspotWorkItem item = null;
                    lock (hotspotQueueLock) {
                        if (hotspotQueue.Count > 0) {
                            item = hotspotQueue.Dequeue();
                        }
                    }
                    if (item == null) {
                        hotspotQueueWake.WaitOne(1000);
                        continue;
                    }
                    hotspotBusy = true;
                    try {
                        if (item.Type == HotspotWorkType.Query) {
                            ExecuteQueryHotspotWork(item.Flag);
                        } else if (item.Type == HotspotWorkType.Start5G) {
                            ExecuteStart5GWork(item.Flag, item.Requester);
                        } else if (item.Type == HotspotWorkType.Stop) {
                            ExecuteStopHotspotWork();
                        }
                    } catch (Exception ex) {
                        UpdateHotspotUi("⚠ 5G 熱點執行緒例外：" + ex.Message, COLOR_AMBER, hotspotIsOn);
                        if (item.Type == HotspotWorkType.Start5G) {
                            SendHotspotErrorToSession(item.Requester, ex.Message);
                        }
                    } finally {
                        hotspotBusy = false;
                        bool morePending;
                        lock (hotspotQueueLock) { morePending = (hotspotQueue.Count > 0); }
                        if (!morePending) {
                            SetHotspotButtonsEnabled(true);
                        }
                    }
                }
            }) { IsBackground = true };
            hotspotWorkerThread.Start();
        }

        private void EnqueueHotspotWork(HotspotWorkType type, bool flag, ClientSession requester) {
            lock (hotspotQueueLock) {
                if (type == HotspotWorkType.Query && !flag) {
                    // 合併重複的靜默狀態查詢，避免佇列堆積
                    foreach (HotspotWorkItem existing in hotspotQueue) {
                        if (existing.Type == HotspotWorkType.Query) return;
                    }
                }
                hotspotQueue.Enqueue(new HotspotWorkItem {
                    Type = type,
                    Flag = flag,
                    Requester = requester
                });
            }
            if (type == HotspotWorkType.Start5G || type == HotspotWorkType.Stop) {
                SetHotspotButtonsEnabled(false);
            }
            try { hotspotQueueWake.Set(); } catch { }
        }

        private void QueryHotspotStatusAsync(bool openQrAfter) {
            EnqueueHotspotWork(HotspotWorkType.Query, openQrAfter, null);
        }

        private void ExecuteQueryHotspotWork(bool openQrAfter) {
            int code;
            string stdout, stderr;
            bool ok = RunPowerShellUtf8(BuildHotspotWinRtScript("status"), 12000, out code, out stdout, out stderr);
            RefreshHotspotLinkMetrics(false);
            if (!ok) {
                UpdateHotspotUi("5G 熱點：查詢逾時，請稍後重試", COLOR_AMBER, false);
                return;
            }
            Dictionary<string, string> map = ParseKeyValueLines(stdout);
            string res = map.ContainsKey("RESULT") ? map["RESULT"] : "ERR";
            if (res == "OK") {
                ApplyParsedHotspotState(map);
                if (openQrAfter) {
                    ShowHotspotQrDialogOnUiThread(false);
                }
            } else {
                string err = map.ContainsKey("ERR") ? map["ERR"] : stderr;
                if (err == "NO_PROFILE") {
                    UpdateHotspotUi("5G 熱點：未偵測到作用中的網路設定檔（請確認 Wi-Fi 或網路已開啟）", COLOR_AMBER, false);
                } else {
                    UpdateHotspotUi("5G 熱點狀態不可用：" + err, COLOR_AMBER, false);
                }
            }
        }

        private static string GetHotspotFirstFlagPath() {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TabDraw");
            return Path.Combine(dir, "hotspot_qr_shown.flag");
        }

        public static bool HasShownFirstHotspotQr() {
            try { return File.Exists(GetHotspotFirstFlagPath()); } catch { return false; }
        }

        public static void MarkFirstHotspotQrShown() {
            try {
                string path = GetHotspotFirstFlagPath();
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, DateTime.Now.ToString("O"), Encoding.ASCII);
            } catch { }
        }

        public static void ResetFirstTimeHotspotFlag() {
            try {
                string path = GetHotspotFirstFlagPath();
                if (File.Exists(path)) File.Delete(path);
            } catch { }
        }

        private void SendHotspotReadyToSession(ClientSession session) {
            ClientSession target = session;
            if (target == null) {
                lock (sessionLock) { target = activeSession; }
            }
            if (target == null || !target.IsAuthorized) return;
            string ssid = hotspotSsid;
            if (string.IsNullOrEmpty(ssid)) return;
            string pass = hotspotPassphrase ?? "";
            string hsIp = string.IsNullOrEmpty(hotspotIp) ? "192.168.137.1" : hotspotIp;
            string is5g = string.Equals(hotspotBand, "FiveGigahertz", StringComparison.OrdinalIgnoreCase) ? "1" : "0";
            string ssidB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(ssid));
            string passB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(pass));
            string pin = pairingPin ?? "";
            string line = string.Format("TABDRAW_HOTSPOT_READY:{0}:{1}:{2}:{3}:{4}\n", ssidB64, passB64, hsIp, is5g, pin);
            SendLineToSession(target, line);
        }

        private void SendHotspotErrorToSession(ClientSession session, string errCode) {
            ClientSession target = session;
            if (target == null) {
                lock (sessionLock) { target = activeSession; }
            }
            if (target == null || !target.IsAuthorized) return;
            SendLineToSession(target, "TABDRAW_HOTSPOT_ERR:" + (errCode ?? "UNKNOWN") + "\n");
        }

        private void ToggleHotspot5GAsync() {
            bool turningOn = !hotspotIsOn || !string.Equals(hotspotBand, "FiveGigahertz", StringComparison.OrdinalIgnoreCase);
            if (turningOn) {
                StartHotspot5GAsync(false, null);
            } else {
                StopHotspotAsync();
            }
        }

        private void StartHotspot5GAsync(bool remoteRequestsQr, ClientSession requesterSession) {
            UpdateHotspotUi(
                requesterSession != null
                    ? "5G 熱點：收到平板遠端請求，正在開啟 5 GHz 直連熱點..."
                    : "5G 熱點：正在強制切換 5 GHz 並啟動直連熱點（約 2～4 秒）...",
                COLOR_AMBER,
                hotspotIsOn
            );
            EnqueueHotspotWork(HotspotWorkType.Start5G, remoteRequestsQr, requesterSession);
        }

        private void ExecuteStart5GWork(bool remoteRequestsQr, ClientSession requesterSession) {
            bool isFirstTime = !HasShownFirstHotspotQr();
            bool shouldAutoShowQr = isFirstTime || remoteRequestsQr;
            bool wasAlreadyOn5G = hotspotIsOn && string.Equals(hotspotBand, "FiveGigahertz", StringComparison.OrdinalIgnoreCase);

            int code;
            string stdout, stderr;
            bool ok = RunPowerShellUtf8(BuildHotspotWinRtScript("start5g"), 22000, out code, out stdout, out stderr);
            if (!ok) {
                UpdateHotspotUi("⚠ 5G 熱點操作逾時，請確認 Windows 無線網卡已啟用", COLOR_AMBER, hotspotIsOn);
                SendHotspotErrorToSession(requesterSession, "TIMEOUT");
                return;
            }

            Dictionary<string, string> map = ParseKeyValueLines(stdout);
            string res = map.ContainsKey("RESULT") ? map["RESULT"] : "ERR";
            if (res == "OK") {
                for (int retry = 0; retry < 12; retry++) {
                    RefreshHotspotLinkMetrics(false);
                    if (!string.IsNullOrEmpty(hotspotIp)) break;
                    Thread.Sleep(250);
                }
                if (!wasAlreadyOn5G && requesterSession != null && !string.IsNullOrEmpty(hotspotIp)) {
                    // 剛開啟 5G 熱點時等待 5 GHz 射頻 Beacon 穩定廣播，避免平板端 Wi-Fi 掃描過早觸發找不到 SSID
                    UpdateHotspotUi("5G 熱點：介面已就緒，正在等待 5 GHz 訊號穩定廣播 (1.8 秒)...", COLOR_AMBER, true);
                    Thread.Sleep(1800);
                    RefreshHotspotLinkMetrics(false);
                }
                ApplyParsedHotspotState(map);
                if (hotspotIsOn) {
                    SendHotspotReadyToSession(requesterSession);
                    if (shouldAutoShowQr) {
                        ShowHotspotQrDialogOnUiThread(true);
                    }
                } else {
                    UpdateHotspotUi("⚠ 熱點尚未進入開啟狀態，請稍後重試", COLOR_AMBER, false);
                    SendHotspotErrorToSession(requesterSession, "NOT_ON");
                }
            } else {
                string err = map.ContainsKey("ERR") ? map["ERR"] : stderr;
                SendHotspotErrorToSession(requesterSession, err);
                if (err == "5G_UNSUPPORTED") {
                    hotspot5GSupported = false;
                    UpdateHotspotUi("⚠ 此無線網卡不支援 5 GHz 行動熱點（為避免 2.4G 多邊形已中止開啟，建議改用 USB）", COLOR_AMBER, false);
                } else if (err == "NO_PROFILE") {
                    UpdateHotspotUi("⚠ 無法開啟熱點：電腦目前沒有作用中的網路連線", COLOR_AMBER, false);
                } else {
                    UpdateHotspotUi("⚠ 5G 熱點操作失敗：" + err, COLOR_AMBER, hotspotIsOn);
                }
            }
        }

        private void StopHotspotAsync() {
            UpdateHotspotUi("5G 熱點：正在關閉行動熱點...", COLOR_AMBER, hotspotIsOn);
            EnqueueHotspotWork(HotspotWorkType.Stop, false, null);
        }

        private void ExecuteStopHotspotWork() {
            int code;
            string stdout, stderr;
            bool ok = RunPowerShellUtf8(BuildHotspotWinRtScript("stop"), 22000, out code, out stdout, out stderr);
            if (!ok) {
                UpdateHotspotUi("⚠ 關閉熱點逾時，請稍後重試", COLOR_AMBER, hotspotIsOn);
                return;
            }
            Dictionary<string, string> map = ParseKeyValueLines(stdout);
            string res = map.ContainsKey("RESULT") ? map["RESULT"] : "ERR";
            if (res == "OK") {
                Thread.Sleep(300);
                RefreshHotspotLinkMetrics(false);
                ApplyParsedHotspotState(map);
                CloseHotspotQrDialogOnUiThread();
            } else {
                string err = map.ContainsKey("ERR") ? map["ERR"] : stderr;
                UpdateHotspotUi("⚠ 關閉熱點失敗：" + err, COLOR_AMBER, hotspotIsOn);
            }
        }

        private void ApplyParsedHotspotState(Dictionary<string, string> map) {
            string state = map.ContainsKey("STATE") ? map["STATE"] : "";
            string band = map.ContainsKey("BAND") ? map["BAND"] : "";
            string sup5 = map.ContainsKey("SUP5") ? map["SUP5"] : "True";

            hotspotIsOn = string.Equals(state, "On", StringComparison.OrdinalIgnoreCase);
            hotspotBand = band;
            hotspot5GSupported = string.Equals(sup5, "True", StringComparison.OrdinalIgnoreCase);

            string ssid = DecodeB64Utf8(map, "SSID_B64");
            if (!string.IsNullOrEmpty(ssid)) hotspotSsid = ssid;
            if (map.ContainsKey("PASS_B64")) {
                hotspotPassphrase = DecodeB64Utf8(map, "PASS_B64");
            }

            ApplyHotspotStatusLabel();

            // 僅當熱點資訊實際異動時才推送給平板，避免重複洗版覆蓋使用者輸入
            string digest = string.Format("{0}|{1}|{2}|{3}|{4}", hotspotSsid, hotspotPassphrase, hotspotIp, hotspotBand, pairingPin);
            if (!string.Equals(digest, lastSentHotspotDigest, StringComparison.Ordinal)) {
                lastSentHotspotDigest = digest;
                SendHotspotInfoToActiveSession();
            }
        }

        private void ApplyHotspotStatusLabel() {
            string ipShow = string.IsNullOrEmpty(hotspotIp) ? "192.168.137.1" : hotspotIp;
            string speedPart = (hotspotLinkMbps > 0) ? string.Format(" · {0} Mbps", hotspotLinkMbps) : "";
            bool is5G = string.Equals(hotspotBand, "FiveGigahertz", StringComparison.OrdinalIgnoreCase);

            if (hotspotIsOn) {
                if (is5G) {
                    UpdateHotspotUi(
                        string.Format("✓ 5G 熱點運行中 (5 GHz{0} · {1})，平板連上會自動直連", speedPart, ipShow),
                        COLOR_GREEN,
                        true
                    );
                } else {
                    UpdateHotspotUi(
                        string.Format("⚠ 熱點目前在 {0}{1}（易變多邊形），請點上方按鈕強制切換 5 GHz",
                            string.IsNullOrEmpty(hotspotBand) ? "2.4 GHz / Auto" : hotspotBand, speedPart),
                        COLOR_AMBER,
                        true
                    );
                }
            } else if (!hotspot5GSupported) {
                UpdateHotspotUi("⚠ 此無線網卡不支援 5 GHz 熱點（建議使用 USB 直連或 5G 路由器）", COLOR_AMBER, false);
            } else {
                string ssidHint = string.IsNullOrEmpty(hotspotSsid) ? "" : ("（" + hotspotSsid + "）");
                UpdateHotspotUi("5G 熱點：已支援 5 GHz" + ssidHint + "，按上方一鍵開啟即可直連", Color.FromArgb(160, 150, 190), false);
            }
        }

        private void SyncHotspotButtonAppearance(bool isOn) {
            if (btnToggleHotspot5G == null) return;
            bool is5G = string.Equals(hotspotBand, "FiveGigahertz", StringComparison.OrdinalIgnoreCase);
            if (isOn && is5G) {
                btnToggleHotspot5G.Text = "⏹ 關閉 5G 直連熱點";
                btnToggleHotspot5G.BackColor = Color.FromArgb(127, 29, 29);
                btnToggleHotspot5G.FlatAppearance.BorderColor = Color.FromArgb(248, 113, 113);
            } else if (isOn && !is5G) {
                btnToggleHotspot5G.Text = "⚡ 強制切回 5G 直連熱點";
                btnToggleHotspot5G.BackColor = Color.FromArgb(146, 64, 14);
                btnToggleHotspot5G.FlatAppearance.BorderColor = COLOR_AMBER;
            } else {
                btnToggleHotspot5G.Text = "📶 一鍵開啟 5G 直連熱點";
                btnToggleHotspot5G.BackColor = Color.FromArgb(6, 95, 70);
                btnToggleHotspot5G.FlatAppearance.BorderColor = COLOR_GREEN;
            }
        }

        private void UpdateHotspotUi(string text, Color color, bool isOn) {
            hotspotStatusText = text;
            hotspotStatusColor = color;
            if (this.IsHandleCreated && !this.IsDisposed) {
                try {
                    this.BeginInvoke((MethodInvoker)delegate {
                        if (lblHotspotStatus != null) {
                            lblHotspotStatus.Text = text;
                            lblHotspotStatus.ForeColor = color;
                        }
                        SyncHotspotButtonAppearance(isOn);
                    });
                } catch { }
            }
        }

        private void SetHotspotButtonsEnabled(bool enabled) {
            if (this.IsHandleCreated && !this.IsDisposed) {
                try {
                    this.BeginInvoke((MethodInvoker)delegate {
                        if (btnToggleHotspot5G != null) btnToggleHotspot5G.Enabled = enabled;
                        if (btnShowHotspotQr != null) btnShowHotspotQr.Enabled = enabled;
                    });
                } catch { }
            }
        }

        private void OpenHotspotQrDialog() {
            if (string.IsNullOrEmpty(hotspotSsid)) {
                QueryHotspotStatusAsync(true);
                return;
            }
            ShowHotspotQrDialogOnUiThread(false);
        }

        private void CloseHotspotQrDialogOnUiThread() {
            if (!this.IsHandleCreated || this.IsDisposed) return;
            try {
                this.BeginInvoke((MethodInvoker)delegate {
                    if (activeQrForm != null && !activeQrForm.IsDisposed) {
                        try { activeQrForm.Close(); } catch { }
                    }
                    activeQrForm = null;
                });
            } catch { }
        }

        private void ShowHotspotQrDialogOnUiThread(bool isFirstTimeAuto = false) {
            if (!this.IsHandleCreated || this.IsDisposed) return;
            try {
                this.BeginInvoke((MethodInvoker)delegate {
                    if (string.IsNullOrEmpty(hotspotSsid)) {
                        MessageBox.Show("目前無法讀取 Windows 行動熱點設定，請確認電腦無線網卡已啟用。",
                            "TabDraw 5G 熱點配對", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    if (!this.Visible || this.WindowState == FormWindowState.Minimized) {
                        RestoreFromTray();
                    }
                    // 非強制獨佔（Modeless）單一實例視窗：不鎖死主視窗、不重複堆疊
                    if (activeQrForm != null && !activeQrForm.IsDisposed) {
                        try { activeQrForm.Close(); } catch { }
                        activeQrForm = null;
                    }
                    string ipShow = string.IsNullOrEmpty(hotspotIp) ? "192.168.137.1" : hotspotIp;
                    bool is5G = string.Equals(hotspotBand, "FiveGigahertz", StringComparison.OrdinalIgnoreCase);
                    HotspotQrForm dlg = new HotspotQrForm(hotspotSsid, hotspotPassphrase, pairingPin, ipShow, hotspotIsOn, is5G, hotspotLinkMbps, isFirstTimeAuto);
                    dlg.FormClosed += (s, ev) => { if (activeQrForm == dlg) activeQrForm = null; };
                    activeQrForm = dlg;
                    dlg.Show(this);
                    dlg.BringToFront();
                });
            } catch { }
        }

        private void StartBroadcasting() {
            broadcastThread = new Thread(() => {
                while (isRunning) {
                    try {
                        List<ActiveNicEndpoint> endpoints = EnumerateActiveIPv4Endpoints();
                        if (endpoints.Count == 0) {
                            // 退回預設廣播
                            using (UdpClient fallback = new UdpClient()) {
                                fallback.EnableBroadcast = true;
                                string msgStr = string.Format("TABDRAW_HOST:{0}:{1}:{2}x{3}:V2", localIp, PORT, monitorW, monitorH);
                                byte[] msg = Encoding.ASCII.GetBytes(msgStr);
                                fallback.Send(msg, msg.Length, new IPEndPoint(IPAddress.Broadcast, DISCOVERY_PORT));
                            }
                        } else {
                            // 每個活躍網卡各自廣播自己的 IP（熱點介面發 192.168.137.1 到 192.168.137.255，平板連熱點後免手打 IP 直接秒連）
                            for (int i = 0; i < endpoints.Count; i++) {
                                ActiveNicEndpoint ep = endpoints[i];
                                string msgStr = string.Format("TABDRAW_HOST:{0}:{1}:{2}x{3}:V2", ep.Address, PORT, monitorW, monitorH);
                                byte[] msg = Encoding.ASCII.GetBytes(msgStr);
                                try {
                                    using (UdpClient nicBeacon = new UdpClient(new IPEndPoint(ep.Address, 0))) {
                                        nicBeacon.EnableBroadcast = true;
                                        nicBeacon.Send(msg, msg.Length, new IPEndPoint(ep.BroadcastAddress, DISCOVERY_PORT));
                                        nicBeacon.Send(msg, msg.Length, new IPEndPoint(IPAddress.Broadcast, DISCOVERY_PORT));
                                    }
                                } catch { }
                            }
                        }
                        SendHostInfoToActiveSession();
                    } catch { }
                    Thread.Sleep(1000);
                }
            }) { IsBackground = true };
            broadcastThread.Start();
        }

        private void StartStatsLoop() {
            statsThread = new Thread(() => {
                int tick = 0;
                int nicPollCounter = 0;
                while (isRunning) {
                    Thread.Sleep(200);
                    CheckPenIdleWatchdog();
                    tick++;
                    if (tick < 5) continue;
                    tick = 0;

                    nicPollCounter++;
                    if (nicPollCounter >= 2) {
                        nicPollCounter = 0;
                        RefreshHotspotLinkMetrics(true);
                    }

                    ComputeIntervalPercentiles();
                    UpdateDiagnosticsUi();
                }
            }) { IsBackground = true };
            statsThread.Start();
        }

        private static void CalcPercentiles(double[] ring, int count, out double med, out double p95, out double max) {
            if (count <= 0) { med = 0; p95 = 0; max = 0; return; }
            double[] snap = new double[count];
            Array.Copy(ring, 0, snap, 0, count);
            Array.Sort(snap);
            med = snap[count / 2];
            int p95Idx = Math.Min(count - 1, (int)Math.Ceiling(count * 0.95) - 1);
            p95 = snap[p95Idx];
            max = snap[count - 1];
        }

        private void ComputeIntervalPercentiles() {
            double[] recvSnap = null;
            double[] sampleSnap = null;
            int nRecv = 0, nSample = 0;

            lock (diagLock) {
                currentDrawHz = secDrawPackets;
                currentHoverHz = secHoverPackets;
                if (currentDrawHz > 0) {
                    lastActiveDrawHz = currentDrawHz;
                    if (currentDrawHz > peakDrawHz) peakDrawHz = currentDrawHz;
                }
                secDrawPackets = 0;
                secHoverPackets = 0;

                nRecv = recvIntervalCount;
                if (nRecv > 0) {
                    recvSnap = new double[nRecv];
                    Array.Copy(recvIntervalRing, 0, recvSnap, 0, nRecv);
                }
                nSample = sampleIntervalCount;
                if (nSample > 0) {
                    sampleSnap = new double[nSample];
                    Array.Copy(sampleIntervalRing, 0, sampleSnap, 0, nSample);
                }
            }

            if (recvSnap != null && nRecv > 0) {
                double med, p95, max;
                CalcPercentiles(recvSnap, nRecv, out med, out p95, out max);
                lock (diagLock) { lastRecvMedMs = med; lastRecvP95Ms = p95; lastRecvMaxMs = max; }
            }
            if (sampleSnap != null && nSample > 0) {
                double med, p95, max;
                CalcPercentiles(sampleSnap, nSample, out med, out p95, out max);
                lock (diagLock) { lastSampleMedMs = med; lastSampleP95Ms = p95; lastSampleMaxMs = max; }
            }
        }

        private void UpdateDiagnosticsUi() {
            if (!this.IsHandleCreated || this.IsDisposed) return;

            int drawHz, hoverHz, nRecv, nSample, lastErr;
            long pkts, gaps, ooo, stale, unauth, strokes, lUp, lErr87, lDisc, att, succ, fail;
            double rMed, rP95, rMax, sMed, sP95, sMax, avgApi, maxApi;
            float press = currentPressure;
            string dev = clientDeviceName;
            string chan = activeChannelLabel;

            lock (diagLock) {
                drawHz = currentDrawHz;
                hoverHz = currentHoverHz;
                pkts = totalPackets;
                nRecv = recvIntervalCount;
                rMed = lastRecvMedMs; rP95 = lastRecvP95Ms; rMax = lastRecvMaxMs;
                nSample = sampleIntervalCount;
                sMed = lastSampleMedMs; sP95 = lastSampleP95Ms; sMax = lastSampleMaxMs;
                gaps = seqGaps;
                ooo = seqOutOfOrder;
                stale = rejectedStaleEvents;
                unauth = rejectedUnauth;
                strokes = strokesStarted;
                lUp = liftByUp;
                lErr87 = liftByErr87Reset;
                lDisc = liftByDisconnect;
                att = apiAttempts;
                succ = apiSuccess;
                fail = apiFailures;
                lastErr = lastWin32Error;
                avgApi = (att > 0) ? (apiTotalMs / att) : 0.0;
                maxApi = apiMaxMs;
            }

            try {
                this.BeginInvoke((MethodInvoker)delegate {
                    lblDrawHz.Text = string.Format("{0} Hz", drawHz);
                    lblHoverHz.Text = string.Format("{0} Hz", hoverHz);
                    lblPressure.Text = string.Format("{0:F0} %", press * 100f);
                    lblPackets.Text = string.Format("{0:N0} pkts", pkts);
                    lblClientDevice.Text = dev;
                    lblClientChannel.Text = chan;
                    if (lblNetInfo != null) {
                        if (!string.IsNullOrEmpty(hotspotIp)) {
                            lblNetInfo.Text = string.Format("5G 熱點: {0}:{1} | Wi-Fi: {2}:{1} | USB: 127.0.0.1:{1}", hotspotIp, PORT, localIp);
                        } else {
                            lblNetInfo.Text = string.Format("Wi-Fi TCP: {0}:{1} (需配對) | USB TCP: 127.0.0.1:{1} (免配對)", localIp, PORT);
                        }
                    }

                    if (nRecv > 0) {
                        lblDiagRecvIntervals.Text = string.Format("收包間隔: Med {0:F1} | P95 {1:F1} | Max {2:F1} ms", rMed, rP95, rMax);
                        lblDiagRecvIntervals.ForeColor = (rP95 > 20.0) ? COLOR_AMBER : COLOR_CYAN;
                    } else {
                        lblDiagRecvIntervals.Text = "收包間隔: Med -- | P95 -- | Max -- ms";
                        lblDiagRecvIntervals.ForeColor = COLOR_CYAN;
                    }

                    if (nSample > 0) {
                        lblDiagSampleIntervals.Text = string.Format("取樣間隔: Med {0:F1} | P95 {1:F1} | Max {2:F1} ms (平板原始)", sMed, sP95, sMax);
                    } else {
                        lblDiagSampleIntervals.Text = "取樣間隔: Med -- | P95 -- | Max -- ms (平板原始)";
                    }

                    lblDiagSeq.Text = string.Format("封包品質: 缺口 {0} | 亂序 {1} | 擋過期 {2} | 未授權 {3}", gaps, ooo, stale, unauth);
                    lblDiagSeq.ForeColor = (gaps > 0 || ooo > 0 || unauth > 0) ? COLOR_AMBER : COLOR_GREEN;

                    lblDiagBreaks.Text = string.Format("筆畫統計: 起筆 {0} | 正常UP {1} | Err87重置 {2} | 斷線 {3}", strokes, lUp, lErr87, lDisc);
                    lblDiagBreaks.ForeColor = (lErr87 > 0) ? COLOR_AMBER : COLOR_TEXT;

                    lblDiagApi.Text = string.Format("API 結果: 成功 {0} / {1} | 失敗 {2} (Err:{3})", succ, att, fail, lastErr);
                    lblDiagApi.ForeColor = (fail > 0) ? Color.OrangeRed : COLOR_TEXT;

                    lblDiagApiTime.Text = string.Format("API 耗時: Avg {0:F3}ms | Max {1:F3}ms", avgApi, maxApi);
                });
            } catch { }
        }

        private static float ReadFloatBE(byte[] bytes, int offset) {
            IntFloatUnion u = new IntFloatUnion();
            u.IntVal = (bytes[offset] << 24)
                     | (bytes[offset + 1] << 16)
                     | (bytes[offset + 2] << 8)
                     | bytes[offset + 3];
            return u.FloatVal;
        }

        private static string GetBestLocalIPv4() {
            try {
                string host = Dns.GetHostName();
                IPHostEntry entry = Dns.GetHostEntry(host);
                foreach (IPAddress ip in entry.AddressList) {
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)) {
                        string str = ip.ToString();
                        if (!str.StartsWith("169.254.") && !str.StartsWith("192.168.137.")) return str;
                    }
                }
            } catch { }
            return "192.168.0.13";
        }
    }

    // ── 標準 Wi-Fi 配對 QR Code 視窗 ────────────────────────────────
    public sealed class HotspotQrForm : Form {
        private readonly Bitmap qrBitmap;

        public HotspotQrForm(string ssid, string passphrase, string pairingPin, string hotspotIp, bool isOn, bool is5G, int linkMbps, bool isFirstTimeAuto = false) {
            this.SuspendLayout();
            this.AutoScaleDimensions = new SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.Text = isFirstTimeAuto
                ? "TabDraw - 首次 5G 熱點設定（請用平板掃描 QR Code）"
                : "TabDraw - 5G 熱點直連配對 QR Code";
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.ClientSize = new Size(440, 600);
            this.BackColor = Color.FromArgb(18, 12, 34);
            this.ForeColor = Color.FromArgb(250, 245, 255);
            this.Font = new Font("Segoe UI", 9f);

            string wifiPayload = QrCodeEncoder.BuildWifiQrPayload(ssid, passphrase);
            bool[,] matrix = QrCodeEncoder.Encode(wifiPayload);
            qrBitmap = QrCodeEncoder.RenderBitmap(matrix, 7, 4);

            TableLayoutPanel root = new TableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(16, 12, 16, 14),
                BackColor = this.BackColor
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 260f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));

            Label lblHeader = new Label {
                Text = isFirstTimeAuto && isOn && is5G
                    ? "🔔 首次啟動 5G 熱點！請用平板掃描此 QR Code 設定"
                    : (isOn && is5G
                        ? string.Format("✓ 5 GHz 直連熱點運行中{0}", linkMbps > 0 ? (" (" + linkMbps + " Mbps)") : "")
                        : (isOn ? "⚠ 熱點運行中（目前非 5 GHz）" : "⚠ 熱點目前尚未開啟（請先點主畫面一鍵開啟）")),
                ForeColor = isFirstTimeAuto ? Color.FromArgb(245, 158, 11) : ((isOn && is5G) ? Color.FromArgb(16, 185, 129) : Color.FromArgb(245, 158, 11)),
                Font = new Font("Segoe UI", 9.8f, FontStyle.Bold),
                Dock = DockStyle.Fill,
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Margin = new Padding(0, 0, 0, 8)
            };

            PictureBox picQr = new PictureBox {
                Image = qrBitmap,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.White,
                Dock = DockStyle.Fill,
                Margin = new Padding(68, 2, 68, 10)
            };

            TableLayoutPanel infoPanel = new TableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                AutoSize = true,
                BackColor = Color.FromArgb(28, 19, 56),
                Padding = new Padding(12, 8, 12, 8),
                Margin = new Padding(0, 0, 0, 8)
            };
            infoPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int r = 0; r < 4; r++) infoPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            infoPanel.Paint += (s, e) => {
                using (Pen p = new Pen(Color.FromArgb(76, 29, 149), 1.5f)) {
                    e.Graphics.DrawRectangle(p, 0, 0, infoPanel.Width - 1, infoPanel.Height - 1);
                }
            };

            infoPanel.Controls.Add(new Label {
                Text = "熱點名稱 (SSID)：" + ssid,
                ForeColor = Color.FromArgb(240, 235, 255),
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 2, 0, 3)
            }, 0, 0);
            infoPanel.Controls.Add(new Label {
                Text = "熱點密碼 (PASS)：" + passphrase,
                ForeColor = Color.FromArgb(165, 243, 252),
                Font = new Font("Consolas", 9.5f),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            }, 0, 1);
            infoPanel.Controls.Add(new Label {
                Text = "TabDraw 配對碼：" + pairingPin,
                ForeColor = Color.FromArgb(245, 158, 11),
                Font = new Font("Consolas", 11.5f, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            }, 0, 2);
            infoPanel.Controls.Add(new Label {
                Text = string.Format("熱點直連位址：{0}:9999（平板連上後本視窗將自動關閉）", hotspotIp),
                ForeColor = Color.FromArgb(170, 160, 200),
                Font = new Font("Consolas", 8.2f),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 2)
            }, 0, 3);

            Label lblGuide = new Label {
                Text = "首次配對 2 步驟：\r\n"
                     + "1. 用平板內建相機／掃碼對準上方 QR Code 加入 5G 熱點。\r\n"
                     + "2. 打開平板 TabDraw（Wi-Fi 模式）確認 6 位配對碼，會自動直連！\r\n"
                     + "（之後平板記住此熱點，下次開啟不會再自動跳出本視窗。）",
                ForeColor = Color.FromArgb(200, 190, 225),
                Font = new Font("Segoe UI", 8.5f),
                Dock = DockStyle.Fill,
                AutoSize = true,
                Margin = new Padding(2, 2, 2, 6)
            };

            Button btnClose = new Button {
                Text = "關閉視窗",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(91, 33, 182),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Dock = DockStyle.Fill,
                Margin = new Padding(120, 2, 120, 0)
            };
            btnClose.FlatAppearance.BorderColor = Color.FromArgb(168, 85, 247);
            btnClose.Click += (s, e) => this.Close();

            root.Controls.Add(lblHeader, 0, 0);
            root.Controls.Add(picQr, 0, 1);
            root.Controls.Add(infoPanel, 0, 2);
            root.Controls.Add(lblGuide, 0, 3);
            root.Controls.Add(btnClose, 0, 4);

            this.Controls.Add(root);
            this.ResumeLayout(true);
        }

        protected override void Dispose(bool disposing) {
            if (disposing && qrBitmap != null) {
                qrBitmap.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ── 純 C# ISO/IEC 18004 QR Code 編碼器 (Byte Mode · EC Level M · V1~V10) ──
    public static class QrCodeEncoder {
        private sealed class VersionSpec {
            public int Version;
            public int TotalCodewords;
            public int DataCodewords;
            public int EcPerBlock;
            public int Group1Blocks;
            public int Group1Data;
            public int Group2Blocks;
            public int Group2Data;
            public int[] AlignCoords;
        }

        // ISO/IEC 18004 Table 9 (Error Correction Level M, Versions 1..10)
        private static readonly VersionSpec[] SpecsM = new VersionSpec[] {
            new VersionSpec { Version = 1,  TotalCodewords = 26,  DataCodewords = 16,  EcPerBlock = 10, Group1Blocks = 1, Group1Data = 16, Group2Blocks = 0, Group2Data = 0,  AlignCoords = new int[0] },
            new VersionSpec { Version = 2,  TotalCodewords = 44,  DataCodewords = 28,  EcPerBlock = 16, Group1Blocks = 1, Group1Data = 28, Group2Blocks = 0, Group2Data = 0,  AlignCoords = new int[] { 6, 18 } },
            new VersionSpec { Version = 3,  TotalCodewords = 70,  DataCodewords = 44,  EcPerBlock = 26, Group1Blocks = 1, Group1Data = 44, Group2Blocks = 0, Group2Data = 0,  AlignCoords = new int[] { 6, 22 } },
            new VersionSpec { Version = 4,  TotalCodewords = 100, DataCodewords = 64,  EcPerBlock = 18, Group1Blocks = 2, Group1Data = 32, Group2Blocks = 0, Group2Data = 0,  AlignCoords = new int[] { 6, 26 } },
            new VersionSpec { Version = 5,  TotalCodewords = 134, DataCodewords = 86,  EcPerBlock = 24, Group1Blocks = 2, Group1Data = 43, Group2Blocks = 0, Group2Data = 0,  AlignCoords = new int[] { 6, 30 } },
            new VersionSpec { Version = 6,  TotalCodewords = 172, DataCodewords = 108, EcPerBlock = 16, Group1Blocks = 4, Group1Data = 27, Group2Blocks = 0, Group2Data = 0,  AlignCoords = new int[] { 6, 34 } },
            new VersionSpec { Version = 7,  TotalCodewords = 196, DataCodewords = 124, EcPerBlock = 18, Group1Blocks = 4, Group1Data = 31, Group2Blocks = 0, Group2Data = 0,  AlignCoords = new int[] { 6, 22, 38 } },
            new VersionSpec { Version = 8,  TotalCodewords = 242, DataCodewords = 154, EcPerBlock = 22, Group1Blocks = 2, Group1Data = 38, Group2Blocks = 2, Group2Data = 39, AlignCoords = new int[] { 6, 24, 42 } },
            new VersionSpec { Version = 9,  TotalCodewords = 292, DataCodewords = 182, EcPerBlock = 22, Group1Blocks = 3, Group1Data = 36, Group2Blocks = 2, Group2Data = 37, AlignCoords = new int[] { 6, 26, 46 } },
            new VersionSpec { Version = 10, TotalCodewords = 346, DataCodewords = 216, EcPerBlock = 26, Group1Blocks = 4, Group1Data = 43, Group2Blocks = 1, Group2Data = 44, AlignCoords = new int[] { 6, 28, 50 } }
        };

        private static readonly byte[] GfExp = new byte[512];
        private static readonly byte[] GfLog = new byte[256];

        static QrCodeEncoder() {
            int x = 1;
            for (int i = 0; i < 255; i++) {
                GfExp[i] = (byte)x;
                GfLog[x] = (byte)i;
                x <<= 1;
                if ((x & 0x100) != 0) x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++) {
                GfExp[i] = GfExp[i - 255];
            }
        }

        public static string EscapeWifiField(string s) {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length + 4);
            for (int i = 0; i < s.Length; i++) {
                char ch = s[i];
                if (ch == '\\' || ch == ';' || ch == ',' || ch == '"' || ch == ':') {
                    sb.Append('\\');
                }
                sb.Append(ch);
            }
            return sb.ToString();
        }

        public static string BuildWifiQrPayload(string ssid, string passphrase) {
            string authType = string.IsNullOrEmpty(passphrase) ? "nopass" : "WPA";
            return string.Format("WIFI:T:{0};S:{1};P:{2};;", authType, EscapeWifiField(ssid), EscapeWifiField(passphrase));
        }

        public static bool[,] Encode(string text) {
            byte[] payload = Encoding.UTF8.GetBytes(text ?? "");
            VersionSpec spec = null;
            for (int i = 0; i < SpecsM.Length; i++) {
                int countBits = (SpecsM[i].Version <= 9) ? 8 : 16;
                int neededBits = 4 + countBits + payload.Length * 8;
                if (neededBits <= SpecsM[i].DataCodewords * 8) {
                    spec = SpecsM[i];
                    break;
                }
            }
            if (spec == null) {
                throw new ArgumentException("QR payload too long (max 213 UTF-8 bytes).");
            }

            byte[] dataCodewords = BuildDataCodewords(payload, spec);
            byte[] finalCodewords = BuildInterleavedCodewords(dataCodewords, spec);

            int n = 17 + 4 * spec.Version;
            bool[,] modules = new bool[n, n];
            bool[,] isFunction = new bool[n, n];

            DrawFunctionPatterns(modules, isFunction, spec);
            PlaceDataBits(modules, isFunction, finalCodewords, n);

            int bestMask = 0;
            int bestPenalty = int.MaxValue;
            bool[,] bestGrid = null;

            for (int mask = 0; mask < 8; mask++) {
                bool[,] cand = (bool[,])modules.Clone();
                ApplyMask(cand, isFunction, mask, n);
                DrawFormatBits(cand, isFunction, mask, n);
                int penalty = ComputePenalty(cand, n);
                if (penalty < bestPenalty) {
                    bestPenalty = penalty;
                    bestMask = mask;
                    bestGrid = cand;
                }
            }

            return bestGrid;
        }

        public static Bitmap RenderBitmap(bool[,] matrix, int modulePx, int quietModules) {
            int n = matrix.GetLength(0);
            int total = (n + quietModules * 2) * modulePx;
            Bitmap bmp = new Bitmap(total, total, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp)) {
                g.Clear(Color.White);
                using (SolidBrush black = new SolidBrush(Color.Black)) {
                    for (int r = 0; r < n; r++) {
                        for (int c = 0; c < n; c++) {
                            if (matrix[r, c]) {
                                g.FillRectangle(black, (c + quietModules) * modulePx, (r + quietModules) * modulePx, modulePx, modulePx);
                            }
                        }
                    }
                }
            }
            return bmp;
        }

        private static byte[] BuildDataCodewords(byte[] payload, VersionSpec spec) {
            List<bool> bits = new List<bool>(spec.DataCodewords * 8);
            AppendBits(bits, 0x4, 4); // Byte mode indicator
            AppendBits(bits, payload.Length, (spec.Version <= 9) ? 8 : 16);
            for (int i = 0; i < payload.Length; i++) {
                AppendBits(bits, payload[i], 8);
            }
            int capBits = spec.DataCodewords * 8;
            int term = Math.Min(4, capBits - bits.Count);
            AppendBits(bits, 0, term);
            while ((bits.Count % 8) != 0) bits.Add(false);

            byte[] result = new byte[spec.DataCodewords];
            int idx = 0;
            for (int i = 0; i < bits.Count; i += 8) {
                byte b = 0;
                for (int j = 0; j < 8; j++) {
                    b = (byte)((b << 1) | (bits[i + j] ? 1 : 0));
                }
                result[idx++] = b;
            }
            byte[] pad = new byte[] { 0xEC, 0x11 };
            int p = 0;
            while (idx < spec.DataCodewords) {
                result[idx++] = pad[p];
                p ^= 1;
            }
            return result;
        }

        private static void AppendBits(List<bool> bits, int value, int count) {
            for (int i = count - 1; i >= 0; i--) {
                bits.Add(((value >> i) & 1) != 0);
            }
        }

        private static byte GfMul(byte a, byte b) {
            if (a == 0 || b == 0) return 0;
            return GfExp[GfLog[a] + GfLog[b]];
        }

        private static byte[] BuildRsGenerator(int degree) {
            byte[] poly = new byte[] { 1 };
            for (int i = 0; i < degree; i++) {
                byte root = GfExp[i];
                byte[] next = new byte[poly.Length + 1];
                for (int j = 0; j < poly.Length; j++) {
                    next[j] ^= poly[j];
                    next[j + 1] ^= GfMul(poly[j], root);
                }
                poly = next;
            }
            return poly;
        }

        private static byte[] ComputeRsEc(byte[] data, int ecCount) {
            byte[] gen = BuildRsGenerator(ecCount);
            byte[] rem = new byte[ecCount];
            for (int i = 0; i < data.Length; i++) {
                byte factor = (byte)(data[i] ^ rem[0]);
                Array.Copy(rem, 1, rem, 0, ecCount - 1);
                rem[ecCount - 1] = 0;
                if (factor != 0) {
                    for (int j = 0; j < ecCount; j++) {
                        rem[j] ^= GfMul(gen[j + 1], factor);
                    }
                }
            }
            return rem;
        }

        private static byte[] BuildInterleavedCodewords(byte[] data, VersionSpec spec) {
            int totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
            byte[][] dataBlocks = new byte[totalBlocks][];
            byte[][] ecBlocks = new byte[totalBlocks][];

            int offset = 0;
            int bIdx = 0;
            for (int i = 0; i < spec.Group1Blocks; i++) {
                byte[] blk = new byte[spec.Group1Data];
                Array.Copy(data, offset, blk, 0, spec.Group1Data);
                offset += spec.Group1Data;
                dataBlocks[bIdx] = blk;
                ecBlocks[bIdx] = ComputeRsEc(blk, spec.EcPerBlock);
                bIdx++;
            }
            for (int i = 0; i < spec.Group2Blocks; i++) {
                byte[] blk = new byte[spec.Group2Data];
                Array.Copy(data, offset, blk, 0, spec.Group2Data);
                offset += spec.Group2Data;
                dataBlocks[bIdx] = blk;
                ecBlocks[bIdx] = ComputeRsEc(blk, spec.EcPerBlock);
                bIdx++;
            }

            List<byte> outBytes = new List<byte>(spec.TotalCodewords);
            int maxDataLen = Math.Max(spec.Group1Data, spec.Group2Data);
            for (int i = 0; i < maxDataLen; i++) {
                for (int b = 0; b < totalBlocks; b++) {
                    if (i < dataBlocks[b].Length) outBytes.Add(dataBlocks[b][i]);
                }
            }
            for (int i = 0; i < spec.EcPerBlock; i++) {
                for (int b = 0; b < totalBlocks; b++) {
                    outBytes.Add(ecBlocks[b][i]);
                }
            }
            return outBytes.ToArray();
        }

        private static void SetFunc(bool[,] modules, bool[,] isFunc, int r, int c, bool dark) {
            modules[r, c] = dark;
            isFunc[r, c] = true;
        }

        private static void DrawFinder(bool[,] modules, bool[,] isFunc, int top, int left, int n) {
            for (int dr = -1; dr <= 7; dr++) {
                for (int dc = -1; dc <= 7; dc++) {
                    int r = top + dr, c = left + dc;
                    if (r < 0 || r >= n || c < 0 || c >= n) continue;
                    bool dark = (dr >= 0 && dr <= 6 && dc >= 0 && dc <= 6) &&
                                (dr == 0 || dr == 6 || dc == 0 || dc == 6 || (dr >= 2 && dr <= 4 && dc >= 2 && dc <= 4));
                    SetFunc(modules, isFunc, r, c, dark);
                }
            }
        }

        private static void DrawAlignment(bool[,] modules, bool[,] isFunc, int centerR, int centerC) {
            for (int dr = -2; dr <= 2; dr++) {
                for (int dc = -2; dc <= 2; dc++) {
                    int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                    SetFunc(modules, isFunc, centerR + dr, centerC + dc, dist != 1);
                }
            }
        }

        private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunc, VersionSpec spec) {
            int n = 17 + 4 * spec.Version;

            // Timing patterns
            for (int i = 0; i < n; i++) {
                SetFunc(modules, isFunc, 6, i, (i % 2) == 0);
                SetFunc(modules, isFunc, i, 6, (i % 2) == 0);
            }

            // Three finder patterns + separators
            DrawFinder(modules, isFunc, 0, 0, n);
            DrawFinder(modules, isFunc, 0, n - 7, n);
            DrawFinder(modules, isFunc, n - 7, 0, n);

            // Alignment patterns
            int[] coords = spec.AlignCoords;
            for (int i = 0; i < coords.Length; i++) {
                for (int j = 0; j < coords.Length; j++) {
                    int r = coords[i], c = coords[j];
                    if ((r < 9 && c < 9) || (r < 9 && c >= n - 8) || (r >= n - 8 && c < 9)) continue;
                    DrawAlignment(modules, isFunc, r, c);
                }
            }

            // Reserve format info areas (will be overwritten per mask)
            DrawFormatBits(modules, isFunc, 0, n);

            // Version info (V7..V10)
            if (spec.Version >= 7) {
                int rem = spec.Version << 12;
                for (int i = 17; i >= 12; i--) {
                    if (((rem >> i) & 1) != 0) rem ^= (0x1F25 << (i - 12));
                }
                int verBits = (spec.Version << 12) | rem;
                for (int i = 0; i < 18; i++) {
                    bool dark = ((verBits >> i) & 1) != 0;
                    int a = n - 11 + (i % 3);
                    int b = i / 3;
                    SetFunc(modules, isFunc, a, b, dark);
                    SetFunc(modules, isFunc, b, a, dark);
                }
            }
        }

        private static void DrawFormatBits(bool[,] modules, bool[,] isFunc, int maskPattern, int n) {
            // EC Level M indicator = 00
            int data = (0 << 3) | (maskPattern & 7);
            int rem = data << 10;
            for (int i = 14; i >= 10; i--) {
                if (((rem >> i) & 1) != 0) rem ^= (0x537 << (i - 10));
            }
            int bits = ((data << 10) | rem) ^ 0x5412;

            // Copy 1 (top-left)
            for (int i = 0; i <= 5; i++) SetFunc(modules, isFunc, 8, i, ((bits >> (14 - i)) & 1) != 0);
            SetFunc(modules, isFunc, 8, 7, ((bits >> 8) & 1) != 0);
            SetFunc(modules, isFunc, 8, 8, ((bits >> 7) & 1) != 0);
            SetFunc(modules, isFunc, 7, 8, ((bits >> 6) & 1) != 0);
            for (int i = 0; i <= 5; i++) SetFunc(modules, isFunc, 5 - i, 8, ((bits >> (5 - i)) & 1) != 0);

            // Copy 2 (bottom-left & top-right)
            for (int i = 0; i < 7; i++) SetFunc(modules, isFunc, n - 1 - i, 8, ((bits >> (14 - i)) & 1) != 0);
            SetFunc(modules, isFunc, n - 8, 8, true); // Dark module
            for (int i = 0; i < 8; i++) SetFunc(modules, isFunc, 8, n - 8 + i, ((bits >> (7 - i)) & 1) != 0);
        }

        private static void PlaceDataBits(bool[,] modules, bool[,] isFunc, byte[] codewords, int n) {
            int bitIdx = 0;
            int totalBits = codewords.Length * 8;
            bool upward = true;

            for (int right = n - 1; right >= 1; right -= 2) {
                if (right == 6) right = 5;
                for (int vert = 0; vert < n; vert++) {
                    int r = upward ? (n - 1 - vert) : vert;
                    for (int j = 0; j < 2; j++) {
                        int c = right - j;
                        if (!isFunc[r, c]) {
                            bool dark = false;
                            if (bitIdx < totalBits) {
                                dark = ((codewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                                bitIdx++;
                            }
                            modules[r, c] = dark;
                        }
                    }
                }
                upward = !upward;
            }
        }

        private static void ApplyMask(bool[,] modules, bool[,] isFunc, int mask, int n) {
            for (int r = 0; r < n; r++) {
                for (int c = 0; c < n; c++) {
                    if (isFunc[r, c]) continue;
                    bool invert = false;
                    switch (mask) {
                        case 0: invert = ((r + c) % 2) == 0; break;
                        case 1: invert = (r % 2) == 0; break;
                        case 2: invert = (c % 3) == 0; break;
                        case 3: invert = ((r + c) % 3) == 0; break;
                        case 4: invert = (((r / 2) + (c / 3)) % 2) == 0; break;
                        case 5: invert = (((r * c) % 2) + ((r * c) % 3)) == 0; break;
                        case 6: invert = ((((r * c) % 2) + ((r * c) % 3)) % 2) == 0; break;
                        case 7: invert = ((((r + c) % 2) + ((r * c) % 3)) % 2) == 0; break;
                    }
                    if (invert) modules[r, c] = !modules[r, c];
                }
            }
        }

        private static int ComputePenalty(bool[,] m, int n) {
            int penalty = 0;
            // Rule 1: adjacent modules in row/col
            for (int r = 0; r < n; r++) {
                int runLen = 1;
                for (int c = 1; c < n; c++) {
                    if (m[r, c] == m[r, c - 1]) {
                        runLen++;
                        if (runLen == 5) penalty += 3;
                        else if (runLen > 5) penalty += 1;
                    } else {
                        runLen = 1;
                    }
                }
            }
            for (int c = 0; c < n; c++) {
                int runLen = 1;
                for (int r = 1; r < n; r++) {
                    if (m[r, c] == m[r - 1, c]) {
                        runLen++;
                        if (runLen == 5) penalty += 3;
                        else if (runLen > 5) penalty += 1;
                    } else {
                        runLen = 1;
                    }
                }
            }
            // Rule 2: 2x2 blocks
            for (int r = 0; r < n - 1; r++) {
                for (int c = 0; c < n - 1; c++) {
                    bool v = m[r, c];
                    if (v == m[r, c + 1] && v == m[r + 1, c] && v == m[r + 1, c + 1]) {
                        penalty += 3;
                    }
                }
            }
            // Rule 4: dark/light balance
            int dark = 0;
            for (int r = 0; r < n; r++) {
                for (int c = 0; c < n; c++) {
                    if (m[r, c]) dark++;
                }
            }
            int k = Math.Abs(dark * 20 - n * n * 10) / (n * n);
            penalty += k * 10;
            return penalty;
        }
    }
}
