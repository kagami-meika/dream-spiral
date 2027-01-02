using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DreamSpiral.Core;

public sealed class AutoPauseService
{
    private const int BiRgb = 0;
    private const uint DibRgbColors = 0;
    private const uint Srccopy = 0x00CC0020;
    private const uint InputKeyboard = 1;
    private const uint KeyeventfKeyup = 0x0002;
    private const uint KeyeventfScancode = 0x0008;
    private const ushort VkR = 0x52;

    private readonly HashSet<string> _firedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _pendingSince = new(StringComparer.Ordinal);
    private long _lastRunStartTime;
    private int _lastRoundIndex = -1;
    private DateTime _lastSentUtc = DateTime.MinValue;

    public bool HasPendingTrigger => _pendingSince.Count > 0;

    public void Reset()
    {
        _firedKeys.Clear();
        _pendingSince.Clear();
        _lastRunStartTime = 0;
        _lastRoundIndex = -1;
    }

    public string? EvaluateAndPause(
        AppSettings settings,
        LiveSnapshot? snap,
        LiveHudState hud,
        AutoPlanRecord? plan,
        int roundIndex,
        int roundBaseFights,
        RouteEngine engine,
        GameData data)
    {
        if (!settings.EnableExperimental) return null;
        if (!settings.ExpPauseBeforeSsr && !settings.ExpPauseOnDetour && !settings.ExpPauseOnExit) return null;
        if (snap == null || !snap.Anchor.InMaze || !hud.HasPlan || plan == null || roundIndex < 0 || roundIndex >= plan.Segs.Count)
            return null;

        if (snap.StartTime != _lastRunStartTime || roundIndex != _lastRoundIndex)
        {
            _firedKeys.Clear();
            _pendingSince.Clear();
            _lastRunStartTime = snap.StartTime;
            _lastRoundIndex = roundIndex;
        }

        var a = snap.Anchor;
        var seg = plan.Segs[roundIndex];
        var meta = roundIndex < plan.MapMeta.Count ? plan.MapMeta[roundIndex] : null;
        int bossFloor = meta?.Floors.FirstOrDefault(f => f.Type == "Boss")?.Floor ?? 55;
        int deltaFights = Math.Max(0, BossEnergyAdvisor.Fights(a, snap.Wins, bossFloor) - roundBaseFights);
        bool bossDone = seg.Q >= 0 && (a.FieldNum > bossFloor || (a.FieldNum == bossFloor && snap.Wins > 0));

        string? triggerKey = null;
        string? triggerReason = null;

        // 1. Exit condition reached (based on route summary)
        if (settings.ExpPauseOnExit)
        {
            bool reachedExit = seg.Q == -1
                ? deltaFights >= seg.P
                : (seg.Q == 0 ? bossDone : (bossDone && (deltaFights - seg.P) >= seg.Q));
            if (reachedExit)
            {
                string key = $"exit:{roundIndex}";
                if (!_firedKeys.Contains(key))
                {
                    triggerKey = key;
                    triggerReason = "已达撤退条件";
                }
            }
        }

        // 2. Before SSR / Exclusive drop (next battle drops SSR)
        if (triggerKey == null && settings.ExpPauseBeforeSsr)
        {
            bool nextIsSsr = hud.NextDrops.Any(d => d.IsImminent && (d.RarityKey == "SSR通用" || d.RarityKey == "SSR专属"));
            if (nextIsSsr)
            {
                string key = $"ssr:{roundIndex}:{deltaFights}:{(bossDone ? 1 : 0)}";
                if (!_firedKeys.Contains(key))
                {
                    triggerKey = key;
                    triggerReason = "下场掉落 SSR/专属";
                }
            }
        }

        // 3. Detour / topup floor (including capped floor after topupFloor like 54F Gold in 53F+54F)
        if (triggerKey == null && settings.ExpPauseOnDetour && seg.Q >= 0 && !bossDone && meta != null && meta.Floors.Count > 0)
        {
            var preFl = new List<FloorInfo>();
            foreach (var f in meta.Floors)
            {
                if (f.Type == "Boss") break;
                preFl.Add(f);
            }
            var (aEff, bEff) = EncounterBudget.RangeParams(data.Model, ["Normal"]);
            var fullPrePlan = engine.ComputeFloorBattlePlan(preFl, seg.P, aEff, bEff, null);
            bool needPauseHere = fullPrePlan.DetourPauseFloors.Contains(a.FieldNum) && deltaFights < seg.P;
            if (needPauseHere)
            {
                var row = fullPrePlan.Rows.FirstOrDefault(r => r.Floor == a.FieldNum);
                // Only pause if we haven't already met the floor's minimum target
                if (row == null || deltaFights < row.TargetLo || a.FieldNum == fullPrePlan.TopupFloor)
                {
                    string key = $"detour:{roundIndex}:{a.FieldNum}";
                    if (!_firedKeys.Contains(key))
                    {
                        triggerKey = key;
                        triggerReason = $"{a.FieldNum}F 绕路补战节点";
                    }
                }
            }
        }

        if (triggerKey == null) return null;
        if ((DateTime.UtcNow - _lastSentUtc).TotalMilliseconds < 1500) return null;

        var nowUtc = DateTime.UtcNow;
        if (!_pendingSince.TryGetValue(triggerKey, out var firstSeenUtc))
        {
            firstSeenUtc = nowUtc;
            _pendingSince[triggerKey] = firstSeenUtc;
        }

        IntPtr hwnd = FindForegroundGameWindow();
        if (hwnd == IntPtr.Zero)
        {
            if ((nowUtc - firstSeenUtc).TotalSeconds > 15.0)
            {
                _pendingSince.Remove(triggerKey);
                _firedKeys.Add(triggerKey);
            }
            return null;
        }

        bool autoOn = IsAutoOn(hwnd, out double ratio, out double aspect, out string roiDebug);
        if (!autoOn)
        {
            if ((nowUtc - firstSeenUtc).TotalSeconds > 12.0)
            {
                AppLogger.Debug($"自动暂停超时放弃({triggerReason}): {roiDebug}, aspect={aspect:F3}, magRatio={ratio:F4}");
                _pendingSince.Remove(triggerKey);
                _firedKeys.Add(triggerKey);
            }
            else
            {
                AppLogger.Debug($"自动暂停等待画面({triggerReason}): {roiDebug}, aspect={aspect:F3}, magRatio={ratio:F4}");
            }
            return null;
        }

        if (SendRKey())
        {
            _pendingSince.Remove(triggerKey);
            _firedKeys.Add(triggerKey);
            _lastSentUtc = nowUtc;
            AppLogger.Info($"实验性自动暂停已触发({triggerReason}) -> 发送 R 键 ({roiDebug}, ratio={ratio:F3}, aspect={aspect:F3})");
            return triggerReason;
        }

        return null;
    }

    private static IntPtr FindForegroundGameWindow()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return IntPtr.Zero;

        try
        {
            _ = GetWindowThreadProcessId(fg, out uint pid);
            if (pid != 0)
            {
                using var proc = Process.GetProcessById((int)pid);
                string pname = proc.ProcessName;
                if (pname.Contains("HeavenBurnsRed", StringComparison.OrdinalIgnoreCase))
                    return fg;
            }
        }
        catch { }

        var sb = new StringBuilder(256);
        _ = GetWindowText(fg, sb, sb.Capacity);
        string title = sb.ToString();
        if (title.Contains("HeavenBurnsRed", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("ヘブンバーンズレッド", StringComparison.Ordinal) ||
            title.Contains("炽焰天穹", StringComparison.Ordinal))
        {
            return fg;
        }
        return IntPtr.Zero;
    }

    public static bool IsAutoOn(IntPtr hwnd, out double magentaRatio, out double aspect, out string roiDebug)
    {
        magentaRatio = 0;
        aspect = 0;
        roiDebug = "";
        if (!GetClientRect(hwnd, out var rc)) return false;
        int cw = rc.Right - rc.Left;
        int ch = rc.Bottom - rc.Top;
        if (cw < 320 || ch < 180) return false;

        var origin = new POINT { X = 0, Y = 0 };
        if (!ClientToScreen(hwnd, ref origin)) return false;

        aspect = (double)cw / ch;
        // Calibrated from 16:9 (1.778) and 16:10 (1.600) client areas (title bar excluded):
        // 16:9: x=[0.321..0.403], y=[0.054..0.103]; 16:10: x=[0.319..0.404], y=[0.050..0.095]
        double x0 = 0.318, x1 = 0.405;
        double y0 = aspect >= 1.68 ? 0.050 : 0.045;
        double y1 = aspect >= 1.68 ? 0.106 : 0.098;

        int sx = origin.X + (int)Math.Round(cw * x0);
        int sy = origin.Y + (int)Math.Round(ch * y0);
        int rw = Math.Max(4, (int)Math.Round(cw * (x1 - x0)));
        int rh = Math.Max(4, (int)Math.Round(ch * (y1 - y0)));
        roiDebug = $"client={cw}x{ch} roi=({sx},{sy},{rw}x{rh})";

        IntPtr hdcScreen = IntPtr.Zero;
        IntPtr hdcMem = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr hOld = IntPtr.Zero;
        try
        {
            hdcScreen = GetDC(IntPtr.Zero);
            if (hdcScreen == IntPtr.Zero) return false;
            hdcMem = CreateCompatibleDC(hdcScreen);
            if (hdcMem == IntPtr.Zero) return false;
            hBitmap = CreateCompatibleBitmap(hdcScreen, rw, rh);
            if (hBitmap == IntPtr.Zero) return false;
            hOld = SelectObject(hdcMem, hBitmap);

            if (!BitBlt(hdcMem, 0, 0, rw, rh, hdcScreen, sx, sy, Srccopy))
                return false;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = rw,
                    biHeight = -rh,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BiRgb,
                }
            };

            byte[] buf = new byte[rw * rh * 4];
            if (GetDIBits(hdcMem, hBitmap, 0, (uint)rh, buf, ref bmi, DibRgbColors) == 0)
                return false;

            int total = rw * rh;
            int magCount = 0;
            for (int i = 0; i < buf.Length; i += 4)
            {
                int b = buf[i];
                int g = buf[i + 1];
                int r = buf[i + 2];
                int mag = (r - g) + (b - g);
                if (mag > 100 && r > 140 && b > 110)
                    magCount++;
            }

            magentaRatio = total > 0 ? (double)magCount / total : 0;
            return magentaRatio >= 0.06;
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"自动暂停截屏检测异常: {ex.Message}");
            return false;
        }
        finally
        {
            if (hOld != IntPtr.Zero && hdcMem != IntPtr.Zero) SelectObject(hdcMem, hOld);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (hdcMem != IntPtr.Zero) DeleteDC(hdcMem);
            if (hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    private static bool SendRKey()
    {
        ushort scan = (ushort)MapVirtualKey(VkR, 0);
        var inputs = new INPUT[2];
        inputs[0] = new INPUT
        {
            type = InputKeyboard,
            U = new InputUnion
            {
                ki = new KEYBDINPUT { wVk = VkR, wScan = scan, dwFlags = KeyeventfScancode }
            }
        };
        inputs[1] = new INPUT
        {
            type = InputKeyboard,
            U = new InputUnion
            {
                ki = new KEYBDINPUT { wVk = VkR, wScan = scan, dwFlags = KeyeventfScancode | KeyeventfKeyup }
            }
        };
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return sent == inputs.Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint uCode, uint uMapType);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, uint dwRop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbi, uint uUsage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
}
