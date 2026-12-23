using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

/// <summary>
/// TabDraw V2 自動化回歸測試套件
/// 覆蓋：長筆、快速連筆、延遲 EXIT/UP、重複 DOWN、斷線重連與舊連線隔離、壓感、V1相容、USB免配對、Wi-Fi配對拒絕/通過、180度旋轉宣告
/// </summary>
class TabDrawRegressionTest {
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr hWndParent, EnumProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int maxCount);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    const uint WM_CLOSE = 0x0010;

    static int passed = 0;
    static int failed = 0;

    static void Assert(bool cond, string name, string detail) {
        if (cond) {
            passed++;
            Console.WriteLine(string.Format("[PASS] {0,-44} | {1}", name, detail));
        } else {
            failed++;
            Console.WriteLine(string.Format("[FAIL] {0,-44} | {1}", name, detail));
        }
    }

    static void WriteFloatBE(byte[] buf, int offset, float val) {
        byte[] b = BitConverter.GetBytes(val);
        buf[offset] = b[3];
        buf[offset + 1] = b[2];
        buf[offset + 2] = b[1];
        buf[offset + 3] = b[0];
    }

    static byte[] MakeV2Packet(ushort seq, byte flag, ushort strokeId, uint sampleMs, float x, float y, float pressure, float tilt) {
        byte[] p = new byte[28];
        p[0] = 0xAB;
        p[1] = 0xCE;
        p[2] = (byte)(seq >> 8);
        p[3] = (byte)(seq & 0xFF);
        p[4] = flag;
        p[5] = (byte)(strokeId >> 8);
        p[6] = (byte)(strokeId & 0xFF);
        p[7] = (byte)((sampleMs >> 24) & 0xFF);
        p[8] = (byte)((sampleMs >> 16) & 0xFF);
        p[9] = (byte)((sampleMs >> 8) & 0xFF);
        p[10] = (byte)(sampleMs & 0xFF);
        WriteFloatBE(p, 11, x);
        WriteFloatBE(p, 15, y);
        WriteFloatBE(p, 19, pressure);
        WriteFloatBE(p, 23, tilt);
        byte xor = 0;
        for (int i = 0; i < 27; i++) xor ^= p[i];
        p[27] = xor;
        return p;
    }

    static byte[] MakeV1Packet(ushort seq, byte flag, float x, float y, float pressure, float tilt) {
        byte[] p = new byte[22];
        p[0] = 0xAB;
        p[1] = 0xCD;
        p[2] = (byte)(seq >> 8);
        p[3] = (byte)(seq & 0xFF);
        p[4] = flag;
        WriteFloatBE(p, 5, x);
        WriteFloatBE(p, 9, y);
        WriteFloatBE(p, 13, pressure);
        WriteFloatBE(p, 17, tilt);
        byte xor = 0;
        for (int i = 0; i < 21; i++) xor ^= p[i];
        p[21] = xor;
        return p;
    }

    static List<string> ReadUiTexts(IntPtr hwnd) {
        List<string> list = new List<string>();
        EnumChildWindows(hwnd, (child, lp) => {
            StringBuilder sb = new StringBuilder(512);
            if (GetWindowText(child, sb, sb.Capacity) > 0) {
                list.Add(sb.ToString());
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static string FindUiLine(List<string> texts, string prefix) {
        foreach (string t in texts) {
            if (t.StartsWith(prefix)) return t;
        }
        return "";
    }

    static string GetLanIPv4() {
        try {
            foreach (IPAddress ip in Dns.GetHostEntry(Dns.GetHostName()).AddressList) {
                if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)) {
                    string s = ip.ToString();
                    if (!s.StartsWith("169.254")) return s;
                }
            }
        } catch { }
        return null;
    }

    static string ReadLineWithTimeout(StreamReader r, int timeoutMs) {
        try {
            r.BaseStream.ReadTimeout = timeoutMs;
            return r.ReadLine();
        } catch {
            return null;
        }
    }

    static int Main(string[] args) {
        string hostExe = @"C:\AI\TabDraw\TabDraw_Host.exe";
        string apkPath = @"C:\AI\TabDraw\TabDraw.apk";
        string manifestPath = @"C:\AI\TabDraw\app\src\main\AndroidManifest.xml";

        Console.WriteLine("=== TabDraw V2 Automated Regression Test Suite ===");

        // 1. 靜態檢查：180° 旋轉宣告 (sensorLandscape) 與 APK 產物完整性
        string manifestXml = File.ReadAllText(manifestPath, Encoding.UTF8);
        Assert(manifestXml.Contains("android:screenOrientation=\"sensorLandscape\""),
            "T01.Manifest sensorLandscape", "AndroidManifest.xml declares sensorLandscape");
        Assert(manifestXml.Contains("<queries>") && manifestXml.Contains("STILL_IMAGE_CAMERA") && manifestXml.Contains("CHANGE_NETWORK_STATE"),
            "T01b.Manifest queries + network perm", "AndroidManifest.xml declares <queries> and CHANGE_NETWORK_STATE");

        bool apkHasV2Symbols = false;
        using (ZipArchive zip = ZipFile.OpenRead(apkPath)) {
            foreach (ZipArchiveEntry entry in zip.Entries) {
                if (entry.FullName.EndsWith(".dex", StringComparison.OrdinalIgnoreCase)) {
                    using (Stream s = entry.Open())
                    using (MemoryStream ms = new MemoryStream()) {
                        s.CopyTo(ms);
                        string raw = Encoding.ASCII.GetString(ms.ToArray());
                        if (raw.Contains("TABDRAW_AUTH:") && raw.Contains("WIFI_TCP") && raw.Contains("recalcAndInvalidate")) {
                            apkHasV2Symbols = true;
                        }
                    }
                }
            }
        }
        Assert(apkHasV2Symbols, "T02.APK V2 DEX symbols", "TabDraw.apk contains V2 auth, Wi-Fi TCP, and rotation symbols");

        // 2. 啟動實機 TabDraw_Host.exe 進行端到端測試
        Process host = Process.Start(new ProcessStartInfo { FileName = hostExe, UseShellExecute = false });
        try {
            IntPtr hwnd = IntPtr.Zero;
            for (int i = 0; i < 40; i++) {
                host.Refresh();
                if (host.MainWindowHandle != IntPtr.Zero) { hwnd = host.MainWindowHandle; break; }
                Thread.Sleep(100);
            }
            Assert(hwnd != IntPtr.Zero, "T03.Host GUI launch", "HWND=0x" + hwnd.ToString("X"));

            Thread.Sleep(400);
            List<string> initUi = ReadUiTexts(hwnd);
            string pinLine = FindUiLine(initUi, "Wi-Fi 配對碼: ");
            string hostPin = pinLine.Replace("Wi-Fi 配對碼: ", "").Trim();
            Assert(hostPin.Length == 6, "T04.Host 6-digit Pairing PIN", "PIN=" + hostPin);

            // 3. USB Loopback (127.0.0.1) 免配對連線測試
            using (TcpClient usb = new TcpClient()) {
                usb.NoDelay = true;
                usb.Connect("127.0.0.1", 9999);
                NetworkStream ns = usb.GetStream();
                StreamReader sr = new StreamReader(ns, Encoding.ASCII);

                string authLine = ReadLineWithTimeout(sr, 2000);
                string hostLine = ReadLineWithTimeout(sr, 2000);
                Assert(authLine == "TABDRAW_AUTH:OK" && hostLine != null && hostLine.StartsWith("TABDRAW_HOST:127.0.0.1:9999:"),
                    "T05.USB Loopback auto-auth", string.Format("auth={0}, host={1}", authLine, hostLine));

                byte[] hello = Encoding.UTF8.GetBytes("TABDRAW_CLIENT:REG_USB_SIM:USB\n");
                ns.Write(hello, 0, hello.Length);

                // 4. 長筆測試 (120 點繞圓，驗證 V2 壓感與平板原始取樣時間 4ms)
                ushort seq = 1;
                uint sampleT = 10000;
                ns.Write(MakeV2Packet(seq++, 1, 1, sampleT, 0.5f, 0.5f, 0.10f, 0.1f), 0, 28);
                for (int i = 1; i <= 118; i++) {
                    sampleT += 4;
                    double ang = i * (2.0 * Math.PI / 118.0);
                    float x = (float)(0.5 + 0.15 * Math.Cos(ang));
                    float y = (float)(0.5 + 0.15 * Math.Sin(ang));
                    float p = (i < 60) ? (0.1f + 0.85f * (i / 60f)) : (0.95f - 0.85f * ((i - 60) / 58f));
                    ns.Write(MakeV2Packet(seq++, 2, 1, sampleT, x, y, p, 0.2f), 0, 28);
                    Thread.Sleep(2);
                }
                sampleT += 4;
                ns.Write(MakeV2Packet(seq++, 3, 1, sampleT, 0.65f, 0.5f, 0.0f, 0.0f), 0, 28);
                ns.Flush();

                // 5. 快速連筆 + 延遲 EXIT/UP + 重複 DOWN 防斷筆測試
                // 開始 strokeId=2 (seq=121), MOVE (seq=122)
                sampleT += 20;
                ns.Write(MakeV2Packet(seq++, 1, 2, sampleT, 0.4f, 0.4f, 0.6f, 0.1f), 0, 28);
                sampleT += 4;
                ns.Write(MakeV2Packet(seq++, 2, 2, sampleT, 0.41f, 0.41f, 0.65f, 0.1f), 0, 28);
                // 故意塞入：過期 EXIT (seq 落後)、重複同筆 DOWN (strokeId=2)、跨筆舊 UP (strokeId=1, seq=123)!
                ns.Write(MakeV2Packet((ushort)(seq - 4), 4, 0, sampleT - 10, 0.4f, 0.4f, 0f, 0f), 0, 28); // 延遲 EXIT
                ns.Write(MakeV2Packet(seq++, 1, 2, sampleT + 1, 0.41f, 0.41f, 0.7f, 0.1f), 0, 28);        // 重複同筆 DOWN
                ns.Write(MakeV2Packet(seq++, 3, 1, sampleT + 2, 0.41f, 0.41f, 0f, 0f), 0, 28);           // 跨筆舊 UP (strokeId=1)
                // 繼續 strokeId=2 MOVE 並正常 UP
                sampleT += 4;
                ns.Write(MakeV2Packet(seq++, 2, 2, sampleT, 0.42f, 0.42f, 0.7f, 0.1f), 0, 28);
                sampleT += 4;
                ns.Write(MakeV2Packet(seq++, 3, 2, sampleT, 0.43f, 0.43f, 0.0f, 0.0f), 0, 28);

                // 6. V1 22-byte 向後相容測試 (stroke 3 via V1)
                ns.Write(MakeV1Packet(seq++, 1, 0.3f, 0.3f, 0.5f, 0.0f), 0, 22);
                ns.Write(MakeV1Packet(seq++, 2, 0.32f, 0.32f, 0.5f, 0.0f), 0, 22);
                ns.Write(MakeV1Packet(seq++, 3, 0.33f, 0.33f, 0.0f, 0.0f), 0, 22);
                ns.Flush();

                Thread.Sleep(1300);
                List<string> ui = ReadUiTexts(hwnd);
                string sampleLine = FindUiLine(ui, "取樣間隔:");
                string seqLine = FindUiLine(ui, "封包品質:");
                string pktLine = "";
                foreach (string t in ui) { if (t.EndsWith(" pkts")) pktLine = t; }

                Assert(pktLine == "130 pkts", "T06.Long stroke + V1 compat total pkts", "UI=" + pktLine);
                Assert(sampleLine.Contains("Med 4.0"), "T07.Android raw sample interval (4.0ms)", "UI=" + sampleLine);
                Assert(seqLine.Contains("擋過期 3"), "T08.Reject stale EXIT + dup DOWN + cross-stroke UP", "UI=" + seqLine);

                // 7. 模擬筆畫中途新連線接管：舊連線退出絕不得干擾新連線
                ns.Write(MakeV2Packet(seq++, 1, 4, sampleT + 20, 0.5f, 0.5f, 0.8f, 0f), 0, 28);
                ns.Flush();
                Thread.Sleep(50);

                using (TcpClient usb2 = new TcpClient()) {
                    usb2.NoDelay = true;
                    usb2.Connect("127.0.0.1", 9999);
                    NetworkStream ns2 = usb2.GetStream();
                    StreamReader sr2 = new StreamReader(ns2, Encoding.ASCII);
                    string auth2 = ReadLineWithTimeout(sr2, 2000);
                    ReadLineWithTimeout(sr2, 2000);

                    // 新連線立即從 seq=0, strokeId=1 開始新筆，驗證重連不回放、不誤判亂序
                    ns2.Write(MakeV2Packet(0, 1, 1, 500, 0.6f, 0.6f, 0.7f, 0f), 0, 28);
                    ns2.Write(MakeV2Packet(1, 2, 1, 504, 0.61f, 0.61f, 0.7f, 0f), 0, 28);
                    ns2.Write(MakeV2Packet(2, 3, 1, 508, 0.62f, 0.62f, 0.0f, 0f), 0, 28);
                    ns2.Flush();
                    Thread.Sleep(1300);

                    List<string> ui2 = ReadUiTexts(hwnd);
                    string seqLine2 = FindUiLine(ui2, "封包品質:");
                    Assert(auth2 == "TABDRAW_AUTH:OK" && seqLine2.Contains("擋過期 3"),
                        "T09.Session takeover & reconnect isolation", "auth2=" + auth2 + ", " + seqLine2);
                }
            }

            // 8. 區網 Wi-Fi TCP 配對安全測試（連線至本機非 Loopback 區網 IP！）
            string lanIp = GetLanIPv4();
            if (!string.IsNullOrEmpty(lanIp)) {
                // 8a. 未授權直接送二進位封包 -> 必須拒絕 TABDRAW_AUTH:FAIL
                using (TcpClient badBin = new TcpClient()) {
                    badBin.Connect(lanIp, 9999);
                    NetworkStream bns = badBin.GetStream();
                    StreamReader bsr = new StreamReader(bns, Encoding.ASCII);
                    bns.Write(MakeV2Packet(0, 1, 1, 100, 0.5f, 0.5f, 0.5f, 0f), 0, 28);
                    bns.Flush();
                    string resp = ReadLineWithTimeout(bsr, 2000);
                    Assert(resp == "TABDRAW_AUTH:FAIL", "T10a.LAN reject unauth binary packet", "resp=" + resp);
                }

                // 8b. 錯誤 PIN -> 必須拒絕 TABDRAW_AUTH:FAIL
                using (TcpClient badPin = new TcpClient()) {
                    badPin.Connect(lanIp, 9999);
                    NetworkStream bns = badPin.GetStream();
                    StreamReader bsr = new StreamReader(bns, Encoding.ASCII);
                    string wrongPin = (hostPin == "123456") ? "654321" : "123456";
                    byte[] msg = Encoding.UTF8.GetBytes("TABDRAW_AUTH:" + wrongPin + ":INTRUDER\n");
                    bns.Write(msg, 0, msg.Length);
                    bns.Flush();
                    string resp = ReadLineWithTimeout(bsr, 2000);
                    Assert(resp == "TABDRAW_AUTH:FAIL", "T10b.LAN reject wrong PIN", "resp=" + resp);
                }

                // 8c. 正確 6 位 PIN -> 必須回傳 TABDRAW_AUTH:OK 與 TABDRAW_HOST 並接受 V2 筆跡
                using (TcpClient goodWifi = new TcpClient()) {
                    goodWifi.NoDelay = true;
                    goodWifi.Connect(lanIp, 9999);
                    NetworkStream gns = goodWifi.GetStream();
                    StreamReader gsr = new StreamReader(gns, Encoding.ASCII);
                    byte[] msg = Encoding.UTF8.GetBytes("TABDRAW_AUTH:" + hostPin + ":REG_WIFI_TAB\n");
                    gns.Write(msg, 0, msg.Length);
                    gns.Flush();
                    string resp1 = ReadLineWithTimeout(gsr, 2000);
                    string resp2 = ReadLineWithTimeout(gsr, 2000);

                    gns.Write(MakeV2Packet(0, 1, 1, 2000, 0.5f, 0.5f, 0.9f, 0.1f), 0, 28);
                    gns.Write(MakeV2Packet(1, 2, 1, 2004, 0.52f, 0.52f, 0.9f, 0.1f), 0, 28);
                    gns.Write(MakeV2Packet(2, 3, 1, 2008, 0.54f, 0.54f, 0.0f, 0.0f), 0, 28);
                    gns.Flush();
                    Thread.Sleep(1300);

                    List<string> ui3 = ReadUiTexts(hwnd);
                    string chanLine = "";
                    string seqLine3 = FindUiLine(ui3, "封包品質:");
                    foreach (string t in ui3) { if (t.Contains("Wi-Fi 有序 TCP")) chanLine = t; }
                    Assert(resp1 == "TABDRAW_AUTH:OK" && resp2 != null && resp2.StartsWith("TABDRAW_HOST:") && chanLine.Length > 0 && seqLine3.Contains("未授權 2"),
                        "T10c.LAN valid PIN auth + V2 stroke", string.Format("resp1={0}, chan={1}, {2}", resp1, chanLine, seqLine3));

                    // 8d. 確認不會每秒重複送出 TABDRAW_HOTSPOT 洗版 (CRIT-05)
                    int hotspotSpamCount = 0;
                    DateTime until = DateTime.UtcNow.AddMilliseconds(2300);
                    while (DateTime.UtcNow < until) {
                        string extra = ReadLineWithTimeout(gsr, 500);
                        if (extra == null) continue;
                        if (extra.StartsWith("TABDRAW_HOTSPOT:")) hotspotSpamCount++;
                    }
                    Assert(hotspotSpamCount <= 1, "T10d.No 1Hz TABDRAW_HOTSPOT TCP spam", "hotspotLinesIn2.3s=" + hotspotSpamCount);
                }

                // 8e. 未授權 LAN 送 TABDRAW_CMD:START_HOTSPOT_5G -> 必須拒絕 TABDRAW_AUTH:FAIL
                using (TcpClient badCmd = new TcpClient()) {
                    badCmd.Connect(lanIp, 9999);
                    NetworkStream cns = badCmd.GetStream();
                    StreamReader csr = new StreamReader(cns, Encoding.ASCII);
                    byte[] cmsg = Encoding.UTF8.GetBytes("TABDRAW_CMD:START_HOTSPOT_5G:FIRST\n");
                    cns.Write(cmsg, 0, cmsg.Length);
                    cns.Flush();
                    string cresp = ReadLineWithTimeout(csr, 2000);
                    Assert(cresp == "TABDRAW_AUTH:FAIL", "T10e.LAN reject unauth TABDRAW_CMD", "resp=" + cresp);
                }
            } else {
                Console.WriteLine("[SKIP] T10.LAN Pairing tests (no non-loopback IPv4 detected in sandbox)");
            }

            // 9. 乾淨關閉測試
            SendMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            bool exited = host.WaitForExit(3000);
            Assert(exited && host.ExitCode == 0, "T11.Host clean shutdown", "exited=" + exited);
        } finally {
            try { if (!host.HasExited) host.Kill(); } catch { }
        }

        // 10. Clean-slate --reset-config 測試（確認清除 hotspot_qr_shown.flag 且不會在未連熱點時提前寫回）
        string flagPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"TabDraw\hotspot_qr_shown.flag");
        string backupFlag = null;
        if (File.Exists(flagPath)) backupFlag = File.ReadAllText(flagPath);
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(flagPath));
            File.WriteAllText(flagPath, "test-seed");
            Process resetHost = Process.Start(new ProcessStartInfo {
                FileName = hostExe,
                Arguments = "--reset-config",
                UseShellExecute = false
            });
            try {
                IntPtr rh = IntPtr.Zero;
                for (int i = 0; i < 40; i++) {
                    resetHost.Refresh();
                    if (resetHost.MainWindowHandle != IntPtr.Zero) { rh = resetHost.MainWindowHandle; break; }
                    Thread.Sleep(100);
                }
                Thread.Sleep(400);
                bool flagCleared = !File.Exists(flagPath);
                Assert(rh != IntPtr.Zero && flagCleared, "T12.Clean-slate --reset-config flag", "flagCleared=" + flagCleared);
                if (rh != IntPtr.Zero) SendMessage(rh, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                resetHost.WaitForExit(3000);
            } finally {
                try { if (!resetHost.HasExited) resetHost.Kill(); } catch { }
            }
        } finally {
            try {
                if (backupFlag != null) File.WriteAllText(flagPath, backupFlag);
                else if (File.Exists(flagPath)) File.Delete(flagPath);
            } catch { }
        }

        Console.WriteLine(string.Format("\n=== SUMMARY: {0} PASSED, {1} FAILED ===", passed, failed));
        return (failed == 0) ? 0 : 1;
    }
}
