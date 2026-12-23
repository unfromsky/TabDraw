using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

class Receiver {
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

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
    const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int nIndex);

    const uint PT_PEN = 3;
    const uint POINTER_FEEDBACK_INDIRECT = 2;

    const uint POINTER_FLAG_INRANGE = 0x00000002;
    const uint POINTER_FLAG_INCONTACT = 0x00000004;
    const uint POINTER_FLAG_FIRSTBUTTON = 0x00000010;
    const uint POINTER_FLAG_DOWN = 0x00010000;
    const uint POINTER_FLAG_UPDATE = 0x00020000;
    const uint POINTER_FLAG_UP = 0x00040000;

    const uint PEN_MASK_PRESSURE = 0x00000001;
    const uint PEN_MASK_TILT_X = 0x00000004;

    [StructLayout(LayoutKind.Sequential)] struct POINT_NATIVE { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT_NATIVE { public int left, top, right, bottom; }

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
    struct IntFloatUnion {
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

    sealed class ClientSession {
        public readonly TcpClient Client;
        public readonly NetworkStream Stream;
        public readonly bool IsLoopback;
        public readonly string Channel;
        public readonly object WriteLock = new object();
        public volatile bool IsAuthorized;
        public bool HasLastSeq;
        public ushort LastSeq;
        public bool HasActiveStroke;
        public ushort ActiveStrokeId;
        public bool HasEndedStroke;
        public ushort LastEndedStrokeId;

        public ClientSession(TcpClient c, NetworkStream s, bool loopback) {
            Client = c;
            Stream = s;
            IsLoopback = loopback;
            Channel = loopback ? "USB" : "Wi-Fi";
            IsAuthorized = loopback;
        }
    }

    static readonly object inputLock = new object();
    static readonly object sessionLock = new object();
    static ClientSession activeSession = null;

    static IntPtr penDevice = IntPtr.Zero;
    static bool penAvailable = false;
    static bool penInRange = false;
    static bool penInContact = false;
    static int consecutiveErr87 = 0;
    static bool mouseIsDown = false;
    static int lastPenX = 0;
    static int lastPenY = 0;
    static long lastStylusTimeMs = 0;
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static readonly POINTER_TYPE_INFO[] reusablePenBuffer = new POINTER_TYPE_INFO[1];
    static readonly INPUT[] reusableMouseBuffer = new INPUT[1];
    static readonly int sizeOfInput = Marshal.SizeOf(typeof(INPUT));
    static int screenW = 1920;
    static int screenH = 1080;
    static string localIp = "192.168.0.13";
    static string pairingPin = "000000";

    static long totalPackets = 0;
    static int drawSecPackets = 0;
    static long seqGaps = 0;
    static long apiFailures = 0;
    static string activeChannel = "Wait";

    static string LoadOrCreatePairingPin() {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TabDraw", "pairing.pin");
        try {
            if (File.Exists(path)) {
                string s = File.ReadAllText(path, Encoding.ASCII).Trim();
                if (s.Length == 6) return s;
            }
        } catch { }
        byte[] rnd = new byte[4];
        using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) { rng.GetBytes(rnd); }
        string pin = (BitConverter.ToUInt32(rnd, 0) % 1000000u).ToString("D6");
        try {
            string dir = Path.GetDirectoryName(path);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, pin, Encoding.ASCII);
        } catch { }
        return pin;
    }

    static void Main(string[] args) {
        try {
            if (Environment.OSVersion.Version.Major >= 10) SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            else SetProcessDPIAware();
        } catch { try { SetProcessDPIAware(); } catch { } }

        try {
            penDevice = CreateSyntheticPointerDevice(PT_PEN, 1, POINTER_FEEDBACK_INDIRECT);
            penAvailable = (penDevice != IntPtr.Zero);
        } catch { penDevice = IntPtr.Zero; penAvailable = false; }

        Console.CancelKeyPress += (s, e) => {
            lock (inputLock) {
                ReleaseAllInputsLocked();
                if (penDevice != IntPtr.Zero) {
                    DestroySyntheticPointerDevice(penDevice);
                    penDevice = IntPtr.Zero;
                }
            }
        };

        localIp = GetBestLocalIPv4();
        pairingPin = LoadOrCreatePairingPin();
        screenW = GetSystemMetrics(0);
        screenH = GetSystemMetrics(1);

        Console.Title = "TabDraw V2 - Ordered TCP Receiver (USB + Wi-Fi)";
        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.WriteLine("========================================================");
        Console.WriteLine("  TabDraw V2 - Ordered TCP Receiver (USB + Wi-Fi)");
        Console.WriteLine("========================================================");
        Console.ResetColor();
        Console.WriteLine(string.Format("  [HOST IP]           {0}", localIp));
        Console.WriteLine(string.Format("  [DATA PORT]         TCP {0} (USB Loopback + Wi-Fi Paired)", PORT));
        Console.WriteLine(string.Format("  [WIFI PAIRING PIN]  {0}", pairingPin));
        Console.WriteLine(string.Format("  [DISCOVERY BEACON]  UDP {0}/sec", DISCOVERY_PORT));
        Console.WriteLine(string.Format("  [SCREEN RESOLUTION] {0} x {1}", screenW, screenH));
        Console.WriteLine(string.Format("  [INPUT ENGINE]      {0}", penAvailable ? "Windows Ink Native Pen (PT_PEN)" : "SendInput Mouse (NOCOALESCE)"));
        Console.WriteLine("--------------------------------------------------------\n");

        StartBroadcastBeacon();

        new Thread(() => {
            int tick = 0;
            while (true) {
                Thread.Sleep(200);
                CheckIdleWatchdog();
                tick++;
                if (tick < 5) continue;
                tick = 0;

                int hz = Interlocked.Exchange(ref drawSecPackets, 0);
                if (totalPackets > 0) {
                    Console.ForegroundColor = ConsoleColor.Cyan;
                    Console.Write(string.Format("\r  ⚡ [{0,-5}] Draw: {1,3} Hz | Total: {2,7} | Gap: {3} | Fail: {4}   ",
                        activeChannel, hz, Interlocked.Read(ref totalPackets), Interlocked.Read(ref seqGaps), Interlocked.Read(ref apiFailures)));
                    Console.ResetColor();
                }
            }
        }) { IsBackground = true }.Start();

        TcpListener tcp;
        try {
            tcp = new TcpListener(IPAddress.Any, PORT);
            tcp.Start();
        } catch (Exception ex) {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("[ERROR] Failed to bind TCP port 9999: " + ex.Message);
            Console.ResetColor();
            Console.ReadKey();
            return;
        }

        while (true) {
            try {
                TcpClient client = tcp.AcceptTcpClient();
                client.NoDelay = true;
                client.ReceiveBufferSize = 256 * 1024;
                client.SendTimeout = 500;
                NetworkStream stream = client.GetStream();
                stream.WriteTimeout = 500;

                bool loopback = false;
                try {
                    IPEndPoint rep = client.Client.RemoteEndPoint as IPEndPoint;
                    if (rep != null) loopback = IPAddress.IsLoopback(rep.Address);
                } catch { }

                ClientSession session = new ClientSession(client, stream, loopback);
                if (loopback) {
                    PromoteSession(session);
                    SendLine(session, "TABDRAW_AUTH:OK\n");
                    SendHostInfo(session);
                } else {
                    client.ReceiveTimeout = 5000;
                    stream.ReadTimeout = 5000;
                }

                new Thread(() => RunSessionReader(session)) {
                    IsBackground = true,
                    Priority = ThreadPriority.Highest
                }.Start();
            } catch { Thread.Sleep(100); }
        }
    }

    static void PromoteSession(ClientSession s) {
        ClientSession old = null;
        lock (sessionLock) {
            if (activeSession != s) { old = activeSession; activeSession = s; }
        }
        if (old != null) {
            lock (inputLock) { ReleaseAllInputsLocked(); }
            try { old.Client.Close(); } catch { }
        }
        activeChannel = s.Channel;
    }

    static bool SendLine(ClientSession s, string line) {
        if (s == null) return false;
        byte[] data = Encoding.ASCII.GetBytes(line);
        lock (s.WriteLock) {
            try { s.Stream.Write(data, 0, data.Length); s.Stream.Flush(); return true; }
            catch { return false; }
        }
    }

    static void SendHostInfo(ClientSession s) {
        if (s == null) return;
        string ip = s.IsLoopback ? "127.0.0.1" : localIp;
        SendLine(s, string.Format("TABDRAW_HOST:{0}:{1}:{2}x{3}\n", ip, PORT, screenW, screenH));
    }

    static void RunSessionReader(ClientSession session) {
        byte[] readBuf = new byte[4096];
        byte[] packetBuf = new byte[28];
        byte[] lineBuf = new byte[192];
        const string PREFIX = "TABDRAW_";
        int state = 0, expectedLen = 22, binPos = 0, asciiPos = 0;

        try {
            while (session.Client.Connected) {
                int n = session.Stream.Read(readBuf, 0, readBuf.Length);
                if (n <= 0) break;

                for (int i = 0; i < n; i++) {
                    byte b = readBuf[i];
                    reprocess:
                    if (state == 0) {
                        if (b == 0xAB) state = 1;
                        else if (b == (byte)PREFIX[0]) { lineBuf[0] = b; asciiPos = 1; state = 3; }
                    } else if (state == 1) {
                        if (b == 0xCD || b == 0xCE) {
                            packetBuf[0] = 0xAB; packetBuf[1] = b;
                            expectedLen = (b == 0xCE) ? 28 : 22;
                            binPos = 2; state = 2;
                        } else if (b == 0xAB) { state = 1; }
                        else { state = 0; goto reprocess; }
                    } else if (state == 2) {
                        packetBuf[binPos++] = b;
                        if (binPos == expectedLen) {
                            if (!HandlePacket(session, packetBuf, expectedLen)) return;
                            state = 0; binPos = 0;
                        }
                    } else if (state == 3) {
                        if (b == (byte)PREFIX[asciiPos]) {
                            lineBuf[asciiPos++] = b;
                            if (asciiPos == PREFIX.Length) state = 4;
                        } else { state = 0; goto reprocess; }
                    } else if (state == 4) {
                        if (b == '\n' || asciiPos >= lineBuf.Length) {
                            string msg = Encoding.UTF8.GetString(lineBuf, 0, asciiPos).Trim();
                            if (msg.StartsWith("TABDRAW_AUTH:")) {
                                string[] parts = msg.Split(new char[] { ':' }, 3);
                                string pin = (parts.Length >= 2) ? parts[1].Trim() : "";
                                if (session.IsLoopback || pin == pairingPin) {
                                    session.IsAuthorized = true;
                                    try { session.Client.ReceiveTimeout = 0; session.Stream.ReadTimeout = Timeout.Infinite; } catch { }
                                    PromoteSession(session);
                                    SendLine(session, "TABDRAW_AUTH:OK\n");
                                    SendHostInfo(session);
                                } else {
                                    SendLine(session, "TABDRAW_AUTH:FAIL\n");
                                    return;
                                }
                            } else if (msg.StartsWith("TABDRAW_CLIENT:") && !session.IsAuthorized) {
                                SendLine(session, "TABDRAW_AUTH:FAIL\n");
                                return;
                            }
                            state = 0; asciiPos = 0;
                        } else {
                            lineBuf[asciiPos++] = b;
                        }
                    }
                }
            }
        } catch { }
        finally {
            bool wasActive = false;
            lock (sessionLock) {
                if (activeSession == session) { activeSession = null; wasActive = true; }
            }
            if (wasActive) { lock (inputLock) { ReleaseAllInputsLocked(); } }
            try { session.Client.Close(); } catch { }
        }
    }

    static bool HandlePacket(ClientSession s, byte[] bytes, int len) {
        if (!s.IsAuthorized) { SendLine(s, "TABDRAW_AUTH:FAIL\n"); return false; }
        ClientSession cur;
        lock (sessionLock) { cur = activeSession; }
        if (cur != s) return false;

        byte xor = 0;
        for (int i = 0; i < len - 1; i++) xor ^= bytes[i];
        if (xor != bytes[len - 1]) return true;

        bool isV2 = (len == 28 && bytes[1] == 0xCE);
        ushort seq = (ushort)((bytes[2] << 8) | bytes[3]);
        byte flag = bytes[4];
        ushort strokeId = isV2 ? (ushort)((bytes[5] << 8) | bytes[6]) : (ushort)0;
        float x = ReadFloatBE(bytes, isV2 ? 11 : 5);
        float y = ReadFloatBE(bytes, isV2 ? 15 : 9);
        float pressure = ReadFloatBE(bytes, isV2 ? 19 : 13);
        float tilt = ReadFloatBE(bytes, isV2 ? 23 : 17);

        if (s.HasLastSeq) {
            short diff = (short)(seq - s.LastSeq);
            if (diff <= 0 && diff >= -64) return true;
            if (diff > 1 && diff < 1000) Interlocked.Add(ref seqGaps, diff - 1);
        }
        s.LastSeq = seq;
        s.HasLastSeq = true;

        if (isV2 && strokeId != 0) {
            if (flag == 1 && s.HasActiveStroke && strokeId == s.ActiveStrokeId) return true;
            if (flag == 3 && s.HasActiveStroke && strokeId != s.ActiveStrokeId) return true;
            if (flag == 1) { s.HasActiveStroke = true; s.ActiveStrokeId = strokeId; }
            else if (flag == 3) { s.HasActiveStroke = false; s.HasEndedStroke = true; s.LastEndedStrokeId = strokeId; }
        }

        Interlocked.Exchange(ref lastStylusTimeMs, clock.ElapsedMilliseconds);
        Interlocked.Increment(ref totalPackets);
        if (flag == 1 || flag == 2 || flag == 3) Interlocked.Increment(ref drawSecPackets);

        ProcessInput(x, y, pressure, tilt, flag);
        return true;
    }

    static void StartBroadcastBeacon() {
        new Thread(() => {
            try {
                UdpClient beacon = new UdpClient();
                beacon.EnableBroadcast = true;
                IPEndPoint target = new IPEndPoint(IPAddress.Broadcast, DISCOVERY_PORT);
                while (true) {
                    byte[] msg = Encoding.ASCII.GetBytes(string.Format("TABDRAW_HOST:{0}:{1}:{2}x{3}:V2", localIp, PORT, screenW, screenH));
                    try { beacon.Send(msg, msg.Length, target); } catch { }
                    ClientSession snap;
                    lock (sessionLock) { snap = activeSession; }
                    if (snap != null && snap.IsAuthorized) SendHostInfo(snap);
                    Thread.Sleep(1000);
                }
            } catch { }
        }) { IsBackground = true }.Start();
    }

    static string GetBestLocalIPv4() {
        try {
            IPHostEntry entry = Dns.GetHostEntry(Dns.GetHostName());
            foreach (IPAddress ip in entry.AddressList) {
                if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)) {
                    string str = ip.ToString();
                    if (!str.StartsWith("169.254")) return str;
                }
            }
        } catch { }
        return "192.168.0.13";
    }

    static float ReadFloatBE(byte[] bytes, int offset) {
        IntFloatUnion u = new IntFloatUnion();
        u.IntVal = (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
        return u.FloatVal;
    }

    static void ProcessInput(float normX, float normY, float pressure, float tilt, byte flag) {
        float clampedX = Math.Max(0.0f, Math.Min(normX, 1.0f));
        float clampedY = Math.Max(0.0f, Math.Min(normY, 1.0f));
        int pixelX = (int)Math.Round(clampedX * Math.Max(1, screenW - 1));
        int pixelY = (int)Math.Round(clampedY * Math.Max(1, screenH - 1));

        lock (inputLock) {
            if (penAvailable && penDevice != IntPtr.Zero) {
                lastPenX = pixelX; lastPenY = pixelY;
                uint mappedPressure = (uint)Math.Max(1, Math.Min(1024, (int)Math.Round(pressure * 1024.0f)));
                int tiltDeg = Math.Max(-90, Math.Min(90, (int)Math.Round(tilt * (180.0 / Math.PI))));

                if (flag == 0) {
                    if (penInContact && SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0)) penInContact = false;
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, 0, tiltDeg)) penInRange = true;
                } else if (flag == 1) {
                    if (penInContact && SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0)) penInContact = false;
                    if (!penInRange && SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, 0, tiltDeg)) penInRange = true;
                    if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_FIRSTBUTTON | POINTER_FLAG_DOWN, mappedPressure, tiltDeg)) { penInContact = true; penInRange = true; }
                } else if (flag == 2) {
                    if (!penInRange && SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, 0, tiltDeg)) penInRange = true;
                    if (!penInContact) {
                        if (SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_FIRSTBUTTON | POINTER_FLAG_DOWN, mappedPressure, tiltDeg)) { penInContact = true; penInRange = true; }
                    } else {
                        SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_FIRSTBUTTON | POINTER_FLAG_UPDATE, mappedPressure, tiltDeg);
                    }
                } else if (flag == 3) {
                    if (penInContact && SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, tiltDeg)) { penInContact = false; penInRange = true; }
                } else if (flag == 4) {
                    if (penInContact && SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0)) penInContact = false;
                    if (penInRange && SendRawPenFrameLocked(pixelX, pixelY, POINTER_FLAG_UPDATE, 0, 0)) penInRange = false;
                }
                return;
            }

            if (flag == 4) return;
            int screenX = (int)Math.Round(clampedX * 65535.0);
            int screenY = (int)Math.Round(clampedY * 65535.0);
            uint baseFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE;
            if (flag == 1) {
                if (mouseIsDown && SendMouseRawLocked(screenX, screenY, MOUSEEVENTF_LEFTUP)) mouseIsDown = false;
                if (SendMouseRawLocked(screenX, screenY, baseFlags | MOUSEEVENTF_LEFTDOWN)) mouseIsDown = true;
            } else if (flag == 2) {
                uint f = baseFlags | MOUSEEVENTF_MOVE_NOCOALESCE;
                bool addDown = !mouseIsDown;
                if (addDown) f |= MOUSEEVENTF_LEFTDOWN;
                if (SendMouseRawLocked(screenX, screenY, f) && addDown) mouseIsDown = true;
            } else if (flag == 3 || flag == 0) {
                if (mouseIsDown && SendMouseRawLocked(screenX, screenY, baseFlags | MOUSEEVENTF_LEFTUP)) mouseIsDown = false;
                else SendMouseRawLocked(screenX, screenY, baseFlags);
            }
        }
    }

    static bool SendRawPenFrameLocked(int x, int y, uint pointerFlags, uint pressure, int tiltX) {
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
        bool ok = InjectSyntheticPointerInput(penDevice, reusablePenBuffer, 1);
        if (ok) {
            consecutiveErr87 = 0;
        } else {
            int err = Marshal.GetLastWin32Error();
            Interlocked.Increment(ref apiFailures);
            if (err == 87 && ++consecutiveErr87 >= 3) {
                penInContact = false;
                penInRange = false;
                consecutiveErr87 = 0;
            }
        }
        return ok;
    }

    static bool SendMouseRawLocked(int dx, int dy, uint dwFlags) {
        reusableMouseBuffer[0].type = INPUT_MOUSE;
        reusableMouseBuffer[0].u.mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = dwFlags };
        bool ok = (SendInput(1, reusableMouseBuffer, sizeOfInput) == 1);
        if (!ok) Interlocked.Increment(ref apiFailures);
        return ok;
    }

    static void ReleaseAllInputsLocked() {
        if (penDevice != IntPtr.Zero) {
            if (penInContact) { SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0); penInContact = false; }
            if (penInRange) { SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_UPDATE, 0, 0); penInRange = false; }
        }
        if (mouseIsDown) { SendMouseRawLocked(0, 0, MOUSEEVENTF_LEFTUP); mouseIsDown = false; }
        consecutiveErr87 = 0;
    }

    static void CheckIdleWatchdog() {
        long idleMs = clock.ElapsedMilliseconds - Interlocked.Read(ref lastStylusTimeMs);
        lock (inputLock) {
            if (penDevice != IntPtr.Zero) {
                if (penInContact && idleMs > 1800) {
                    SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0);
                    penInContact = false;
                    SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_UPDATE, 0, 0);
                    penInRange = false;
                } else if (!penInContact && penInRange && idleMs > 450) {
                    SendRawPenFrameLocked(lastPenX, lastPenY, POINTER_FLAG_UPDATE, 0, 0);
                    penInRange = false;
                }
            }
            if (mouseIsDown && idleMs > 1800) {
                SendMouseRawLocked(0, 0, MOUSEEVENTF_LEFTUP);
                mouseIsDown = false;
            }
        }
    }
}
