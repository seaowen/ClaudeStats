// ClaudeStats — a small companion widget for the Claude desktop app.
// Docks into the footer row just below the chat input and shows:
//   balance (via the local magpie gateway), session token/cost totals and the
//   latest turn's tokens + elapsed time. Click the bar to expand per-turn details.
//
// Build (C# 5 / .NET Framework 4.8 csc):
//   csc /nologo /target:winexe /platform:x64 /optimize+ /out:ClaudeStats.exe /win32manifest:app.manifest
//       /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll
//       /r:PresentationCore.dll /r:PresentationFramework.dll /r:WindowsBase.dll /r:System.Xaml.dll ClaudeStats.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Shapes = System.Windows.Shapes;
using WF = System.Windows.Forms;
using Drawing = System.Drawing;

namespace ClaudeStats
{
    // ------------------------------------------------------------------ native
    static class Native
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out RECT r, int size);
        // Visible window frame (DWMWA_EXTENDED_FRAME_BOUNDS): GetWindowRect includes the invisible DWM resize
        // borders (10 px on the sides / bottom of Claude Desktop at 175% DPI), which would make anything
        // "centered" against the raw rect sit visibly low. Falls back to GetWindowRect if DWM is unavailable.
        public static bool GetVisibleRect(IntPtr hWnd, out RECT r)
        {
            try
            {
                if (DwmGetWindowAttribute(hWnd, 9, out r, Marshal.SizeOf(typeof(RECT))) == 0 && r.Right > r.Left && r.Bottom > r.Top) return true;
            }
            catch (Exception) { }
            return GetWindowRect(hWnd, out r);
        }
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int idx, IntPtr val);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref int pvParam, uint fWinIni);
        // Windows "screen reader running" flag (SPI_GETSCREENREADER / SPI_SETSCREENREADER).
        // Electron apps (ChatGPT/Codex Desktop) only expose their UI Automation tree when this is on;
        // ClaudeStats turns it on while it runs (if it was off) and restores it on exit.
        public static int GetScreenReader() { int v = 0; try { SystemParametersInfo(0x0042, 0, ref v, 0); } catch (Exception) { } return v; }
        public static void SetScreenReader(int v) { try { int tmp = v; SystemParametersInfo(0x0043, (uint)v, ref tmp, 0); } catch (Exception) { } }

        public const int GWL_EXSTYLE = -20;
        public const int GWLP_HWNDPARENT = -8;
        public const long WS_EX_TOOLWINDOW = 0x00000080L;
        public const long WS_EX_NOACTIVATE = 0x08000000L;
        public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004,
                          SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
        public const long WS_EX_TRANSPARENT = 0x00000020L;
    }

    // ------------------------------------------------------------------ JSON
    public class JsonParser
    {
        string s; int i; int len;
        public static object Parse(string text)
        {
            var p = new JsonParser(); p.s = text; p.i = 0; p.len = text.Length;
            p.SkipWs();
            if (p.i >= p.len) throw new FormatException("empty json");
            return p.ReadValue();
        }
        void SkipWs() { while (i < len) { char c = s[i]; if (c == ' ' || c == '\n' || c == '\r' || c == '\t') i++; else break; } }
        object ReadValue()
        {
            SkipWs(); if (i >= len) throw new FormatException("eof");
            char c = s[i];
            if (c == '{') return ReadObject();
            if (c == '[') return ReadArray();
            if (c == '"') return ReadString();
            if (c == 't') { i += 4; return true; }
            if (c == 'f') { i += 5; return false; }
            if (c == 'n') { i += 4; return null; }
            return ReadNumber();
        }
        Dictionary<string, object> ReadObject()
        {
            var d = new Dictionary<string, object>(); i++; SkipWs();
            if (i < len && s[i] == '}') { i++; return d; }
            while (true)
            {
                SkipWs(); if (i >= len || s[i] != '"') throw new FormatException("key");
                string k = ReadString(); SkipWs();
                if (i >= len || s[i] != ':') throw new FormatException("colon"); i++;
                object v = ReadValue(); d[k] = v; SkipWs();
                if (i >= len) throw new FormatException("obj end");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return d; }
                throw new FormatException("obj");
            }
        }
        List<object> ReadArray()
        {
            var a = new List<object>(); i++; SkipWs();
            if (i < len && s[i] == ']') { i++; return a; }
            while (true)
            {
                a.Add(ReadValue()); SkipWs(); if (i >= len) throw new FormatException("arr end");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return a; }
                throw new FormatException("arr");
            }
        }
        string ReadString()
        {
            i++;
            var sb = new StringBuilder();
            while (i < len)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= len) break;
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 <= len)
                        {
                            string hex = s.Substring(i, 4); i += 4; int cp;
                            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cp)) sb.Append((char)cp);
                        }
                        break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("string");
        }
        double ReadNumber()
        {
            int st = i;
            while (i < len)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') i++; else break;
            }
            if (i == st) throw new FormatException("number");
            return double.Parse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        // ---- helpers
        public static Dictionary<string, object> D(object o) { return o as Dictionary<string, object>; }
        public static List<object> A(object o) { return o as List<object>; }
        public static string S(Dictionary<string, object> d, string k)
        {
            if (d == null) return "";
            object v; if (!d.TryGetValue(k, out v) || v == null) return "";
            string str = v as string; if (str != null) return str;
            if (v is bool) return ((bool)v) ? "true" : "false";
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }
        public static double N(Dictionary<string, object> d, string k)
        {
            if (d == null) return 0;
            object v; if (!d.TryGetValue(k, out v) || v == null) return 0;
            if (v is double) return (double)v;
            double r; if (double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out r)) return r;
            return 0;
        }
        public static bool B(Dictionary<string, object> d, string k)
        {
            if (d == null) return false;
            object v; if (!d.TryGetValue(k, out v) || v == null) return false;
            if (v is bool) return (bool)v;
            return false;
        }
    }

    static class Fmt
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        // token 数：中文万/亿单位（如 1.24万、3964万、1.23亿）
        public static string Tok(double n)
        {
            if (double.IsNaN(n) || n < 0) return "0";
            if (n >= 1e8) return (n / 1e8).ToString("0.##", Inv) + "亿";
            if (n >= 1e4)
            {
                double w = n / 1e4;
                if (w >= 10) return w.ToString("0.#", Inv) + "万";
                return w.ToString("0.##", Inv) + "万";
            }
            return ((long)Math.Round(n)).ToString(Inv);
        }
        // 金额：元
        public static string Money(double v)
        {
            if (double.IsNaN(v) || v <= 0) return "0元";
            if (v < 0.01) return v.ToString("0.0000", Inv) + "元";
            if (v < 1) return v.ToString("0.000", Inv) + "元";
            return v.ToString("0.00", Inv) + "元";
        }
        // 网关给出的余额是 "¥5.25" 之类的字符串，转成 "5.25元"
        public static string MoneyLabel(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (s[0] == '¥' || s[0] == '￥') return s.Substring(1).Trim() + "元";
            return s;
        }
        // 耗时：时/分/秒
        public static string Dur(double sec)
        {
            if (double.IsNaN(sec) || sec < 0) sec = 0;
            if (sec < 0.05) return "0秒";
            if (sec < 10) return sec.ToString("0.0", Inv) + "秒";
            if (sec < 60) return Math.Round(sec).ToString("0", Inv) + "秒";
            if (sec < 3600)
            {
                int m = (int)(sec / 60); int s = (int)Math.Round(sec - m * 60);
                if (s == 60) { m++; s = 0; }
                return m + "分" + s.ToString("0", Inv) + "秒";
            }
            int h = (int)(sec / 3600); int mm = (int)((sec - h * 3600) / 60);
            return h + "小时" + (mm > 0 ? mm + "分" : "");
        }
        // 生成速度：token/秒
        public static string SpeedTok(double outTok, double apiMs, double durSec, bool running)
        {
            if (outTok <= 0) return "—";
            double sec = apiMs > 0 ? apiMs / 1000.0 : (!running ? durSec : 0);
            if (sec <= 0.05) return "—";
            double v = outTok / sec;
            if (v >= 100) return Math.Round(v).ToString("0", Inv) + " token/秒";
            return v.ToString("0.0", Inv) + " token/秒";
        }
        public static string Pct(double v)
        {
            if (double.IsNaN(v) || v < 0) v = 0;
            return v.ToString("0.#", Inv) + "%";
        }
        // window names from magpie are English ("5 hours", "7 days", "Month") -> 中文
        public static string LocalizeWindow(string wn)
        {
            if (string.IsNullOrEmpty(wn)) return "";
            string t = wn.Trim(); string low = t.ToLowerInvariant();
            if (low == "month" || low == "monthly" || low == "this month") return "本月";
            if (low == "week" || low == "weekly" || low == "this week") return "本周";
            if (low == "credits") return "积分";
            if (low == "extra credits") return "额外积分";
            Match m = Regex.Match(low, @"^(\d+)\s*(hours?|hrs?|h)$");
            if (m.Success) return m.Groups[1].Value + "小时";
            m = Regex.Match(low, @"^(\d+)\s*(days?|d)$");
            if (m.Success) return m.Groups[1].Value + "天";
            m = Regex.Match(low, @"^(\d+)\s*(minutes?|mins?|m)$");
            if (m.Success) return m.Groups[1].Value + "分钟";
            m = Regex.Match(low, @"^(\d+)\s*(weeks?|w)$");
            if (m.Success) return m.Groups[1].Value + "周";
            return t;
        }
        // "明天 03:08重置" / "03:08重置" / "1月5日 10:00重置"
        public static string ResetLabel(DateTime utc, DateTime nowLocal)
        {
            if (utc == DateTime.MinValue) return "";
            DateTime local = utc.ToLocalTime();
            if (local <= nowLocal) return "";
            if (local.Date == nowLocal.Date) return local.ToString("HH:mm") + "重置";
            if (local.Date == nowLocal.Date.AddDays(1)) return "明天 " + local.ToString("HH:mm") + "重置";
            return local.ToString("M月d日 HH:mm") + "重置";
        }
        public static DateTime ParseIso(string s)
        {
            if (string.IsNullOrEmpty(s)) return DateTime.MinValue;
            DateTimeOffset dto;
            if (DateTimeOffset.TryParse(s, Inv, DateTimeStyles.AssumeUniversal, out dto)) return dto.UtcDateTime;
            return DateTime.MinValue;
        }
    }

    // ------------------------------------------------------------------ data model
    class MsgInfo
    {
        public string id; public DateTime ts;
        public double inTok, outTok, cacheRead, cacheWrite;
        public string stop;
        public string text = "";
    }
    class Turn
    {
        public DateTime start; public string prompt;
        public List<MsgInfo> msgs = new List<MsgInfo>();
        public DateTime lastTs; public string lastStop;
        // Codex Desktop: task_started / task_complete + token_usage_record response ids
        public string turnId; public bool completed; public double durationMs;
        public string replyText = ""; public DateTime replyTs = DateTime.MinValue;   // last final_answer message of the turn
    }
    class CodexState
    {
        public string sid; public string path; public string title = ""; public long offset; public bool pathMissing;
        public List<byte> pending = new List<byte>();
        public List<Turn> turns = new List<Turn>();
        public Dictionary<string, Turn> byTurnId = new Dictionary<string, Turn>();
        public DateTime lastEventTs = DateTime.MinValue, firstTs = DateTime.MinValue;
        public void ResetData() { offset = 0; pending.Clear(); turns.Clear(); byTurnId.Clear(); lastEventTs = DateTime.MinValue; firstTs = DateTime.MinValue; pathMissing = false; }
    }
    class SessionState
    {
        public string sid; public string path; public long offset; public bool pathMissing;
        public List<byte> pending = new List<byte>();
        public List<Turn> turns = new List<Turn>();
        public Dictionary<string, MsgInfo> msgIds = new Dictionary<string, MsgInfo>();
        public List<MsgInfo> allMsgs = new List<MsgInfo>();
        public DateTime lastEventTs = DateTime.MinValue, firstTs = DateTime.MinValue;
        public void ResetState()
        {
            offset = 0; pending.Clear(); turns.Clear(); msgIds.Clear(); allMsgs.Clear();
            lastEventTs = DateTime.MinValue; firstTs = DateTime.MinValue;
        }
    }
    class SessionRec
    {
        public string LocalId, CliSid, Title, Cwd; public double LastFocusedAt, LastActivityAt; public bool Archived;
    }
    class RowInfo
    {
        public string ResponseId, Session, Kind, Provider, Host, T; public double Cost, Ms, RouteId;
    }
    class TurnSnap
    {
        public int Index; public DateTime Start; public string Prompt;
        public double In, CacheRead, CacheWrite, Out, Cost, ApiMs; public int Reqs;
        public double DurationSec; public bool Running;
        public string FinalText = "";
        public DateTime EndUtc;   // Codex: timestamp of the turn's final_answer message (UTC), used for footer-time fallback
        public double TotalTok { get { return In + CacheRead + CacheWrite + Out; } }
    }
    class QuotaItem
    {
        public string Name, Text; public bool IsBalance;
    }
    // one usage window of a subscription / plan account (e.g. OpenCode Go: 5 hours / 7 days / Month)
    class PlanWindow
    {
        public string Label, Display, Text, Compact, ResetLabel;   // Text: "5小时 剩余99% · 明天03:08重置"
        public double Used, Remaining; public bool HasRemaining; public DateTime ResetsUtc;
    }
    class PlanQuota
    {
        public string Name, Provider, Compact, FullLine;           // Compact: "5小时 剩99%" (bar / tray)
        public double BarRemaining = 100;                           // remaining % of the tightest window (progress bar in the floating bar)
        public List<PlanWindow> Windows = new List<PlanWindow>();
    }
    // anchor of one assistant reply's footer row (in Claude window physical pixels)
    class ChipInfo
    {
        public int Turn; public double RowLeft, RowTop, RowRight, RowH;
    }
    class Snapshot
    {
        public string App = "claude"; public string Sid, Title; public bool HasSession;
        public List<TurnSnap> Turns = new List<TurnSnap>();
        public double TotalIn, TotalCacheRead, TotalCacheWrite, TotalOut, TotalCost, TotalDurationSec, TotalApiMs;
        public int TotalReqs; public bool Running; public TurnSnap RunningTurn;
        public List<QuotaItem> Balances; public List<PlanQuota> Plans = new List<PlanQuota>();
        public List<ChipInfo> Chips = new List<ChipInfo>();
        // geometry of the chat input box (composer) in Claude window physical pixels, from UI Automation
        public bool HasComposer; public int CompL, CompT, CompR, CompB;
        // true while the docked app window shows a chat page (UI Automation found the composer);
        // settings and other pages without a composer keep the floating bar / panel / chips hidden
        public bool ChatPage;
        public DateTime UpdatedLocal; public long DetailsVersion;
        public double TotalTok { get { return TotalIn + TotalCacheRead + TotalCacheWrite + TotalOut; } }
    }

    // ------------------------------------------------------------------ data engine (background thread)
    class DataEngine
    {
        const string BaseUrl = "http://127.0.0.1:3425";
        readonly Action<Snapshot> deliver;
        readonly string sessionsRoot, projectsRoot;
        // two background threads: the engine thread builds and delivers snapshots (local files + UI Automation),
        // the net thread talks to the magpie gateway. Network latency never delays the bar / panel updates.
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly AutoResetEvent netWake = new AutoResetEvent(false);
        Thread worker, netWorker;
        volatile bool stopped;
        readonly object netLock = new object();     // guards the network caches below
        DateTime lastQuotaFetch = DateTime.MinValue, lastSidFetch = DateTime.MinValue, lastGlobalFetch = DateTime.MinValue, lastCodexFetch = DateTime.MinValue;
        List<QuotaItem> gBalances; List<PlanQuota> gPlans = new List<PlanQuota>();   // gBalances null = never loaded
        readonly Dictionary<string, double> costByResp = new Dictionary<string, double>();
        readonly Dictionary<string, double> msByResp = new Dictionary<string, double>();
        List<RowInfo> sidRows; string sidRowsFor = "";
        string lastQuotaSig = "";
        // net-thread-only incremental row state (newest-first API: refresh only reads rows until it meets a known one)
        string netClaudeSid = ""; bool netClaudeLoaded; List<RowInfo> netClaudeRows = new List<RowInfo>(); readonly HashSet<string> netClaudeSeen = new HashSet<string>();
        string netCodexSid = ""; bool netCodexLoaded; readonly HashSet<string> netCodexSeen = new HashSet<string>();
        // identifiers published by the engine thread for the net thread
        volatile string pubApp = "claude", pubClaudeSid = "", pubCodexSid = "";
        readonly Dictionary<string, SessionState> states = new Dictionary<string, SessionState>();
        SessionRec activeRec; string activePath;
        string lastDetailsKey = ""; long detailsVersion = 0;
        // set by the UI thread: the window of the app in front (Claude Desktop or Codex Desktop / ChatGPT app)
        public IntPtr AppHwnd = IntPtr.Zero;
        public string ActiveApp = "claude";
        // Codex Desktop (ChatGPT app, Codex mode): threads in ~/.codex/sessions/**/rollout-*<sid>.jsonl
        readonly string codexSessionsRoot, codexIndexFile;
        CodexState codex;
        // caches for the hot path (engine thread only)
        class RecCacheEntry { public DateTime WriteUtc; public long Length; public SessionRec Rec; }
        readonly Dictionary<string, RecCacheEntry> recCache = new Dictionary<string, RecCacheEntry>();
        List<string[]> codexIndex; DateTime codexIndexWrite = DateTime.MinValue; long codexIndexLen = -1;
        // last UI Automation results (reused by the fast snapshot so the bar can refresh before UIA answers)
        IntPtr uiHwnd = IntPtr.Zero; List<ChipInfo> lastChips = new List<ChipInfo>();
        bool hasLastComp; int lastCompL, lastCompT, lastCompR, lastCompB; string lastDocTitle = "";
        // chat-page detection: composer found by the last UIA pass; consecutive misses before hiding
        bool chatPage; int compMissStreak; int nextWaitMs = 1000;
        public static readonly bool Trace = Environment.GetEnvironmentVariable("CLAUDESTATS_TRACE") == "1";
        public static void TraceLog(string msg)
        {
            if (!Trace) return;
            try
            {
                lock (TraceLock) { File.AppendAllText(Path.Combine(Path.GetTempPath(), "ClaudeStats-trace.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " T+" + Program.Clock.ElapsedMilliseconds + "ms " + msg + "\r\n"); }
            }
            catch (Exception) { }
        }
        static readonly object TraceLock = new object();
        static double Ms(long a, long b) { return (b - a) * 1000.0 / Stopwatch.Frequency; }

        public DataEngine(Action<Snapshot> deliver)
        {
            this.deliver = deliver;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            sessionsRoot = Path.Combine(local, "Claude-3p", "claude-code-sessions");
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            projectsRoot = Path.Combine(home, ".claude", "projects");
            codexSessionsRoot = Path.Combine(home, ".codex", "sessions");
            codexIndexFile = Path.Combine(home, ".codex", "session_index.jsonl");
        }
        public void Start()
        {
            stopped = false;
            worker = new Thread(EngineLoop); worker.IsBackground = true; worker.Name = "ClaudeStats-engine"; worker.Start();
            netWorker = new Thread(NetLoop); netWorker.IsBackground = true; netWorker.Name = "ClaudeStats-net"; netWorker.Start();
        }
        public void Stop()
        {
            stopped = true;
            try { wake.Set(); } catch (Exception) { }
            try { netWake.Set(); } catch (Exception) { }
        }
        // wake the engine right away (app window appeared / focus switched) instead of waiting for the next tick
        public void RequestRefresh()
        {
            try { wake.Set(); } catch (Exception) { }
            try { netWake.Set(); } catch (Exception) { }
        }
        void EngineLoop()
        {
            while (!stopped)
            {
                long t0 = Stopwatch.GetTimestamp();
                try { DoTick(); } catch (Exception ex) { if (Trace) TraceLog("eng ex " + ex.ToString()); }
                int elapsed = (int)((Stopwatch.GetTimestamp() - t0) * 1000L / Stopwatch.Frequency);
                int wait = nextWaitMs - elapsed;
                nextWaitMs = 1000;
                if (wait < 40) wait = 40;
                try { wake.WaitOne(wait); } catch (Exception) { Thread.Sleep(200); }
            }
        }
        void Deliver(Snapshot snap)
        {
            Action<Snapshot> d = deliver;
            if (d != null) d(snap);
        }
        Snapshot BuildCurrent(DateTime now, string app)
        {
            lock (netLock) { return app == "codex" ? BuildCodexSnapshot(now) : BuildSnapshot(now); }
        }

        void DoTick()
        {
            DateTime now = DateTime.UtcNow;
            long t0 = Stopwatch.GetTimestamp();

            // 1. which conversation is focused in Claude Desktop (cached per-file scan)
            SessionRec rec = FindActiveSession();
            if (rec != null)
            {
                if (activeRec == null || rec.CliSid != activeRec.CliSid)
                {
                    activeRec = rec; activePath = FindTranscript(rec);
                }
                else activeRec = rec;
            }
            else activeRec = null;
            pubClaudeSid = activeRec != null ? activeRec.CliSid : "";

            // 2. transcript (incremental tail read)
            SessionState st = null;
            if (activeRec != null && activePath != null)
            {
                if (!states.TryGetValue(activeRec.CliSid, out st))
                {
                    st = new SessionState(); st.sid = activeRec.CliSid; st.path = activePath;
                    states[activeRec.CliSid] = st;
                }
                else st.path = activePath;
                RefreshTranscript(st);
            }

            // read the docked app / window once so a focus switch in the middle of the tick cannot mix the two apps
            string app = ActiveApp;
            bool isCodex = app == "codex";
            IntPtr hwnd = AppHwnd;
            bool hwndChanged = hwnd != uiHwnd;
            if (hwndChanged) { uiHwnd = hwnd; lastChips = new List<ChipInfo>(); hasLastComp = false; lastDocTitle = ""; compMissStreak = 0; }
            if (isCodex)
            {
                TickCodex(now, lastDocTitle);
                pubCodexSid = codex != null ? (codex.sid ?? "") : "";
            }
            pubApp = app;

            // 3. fast path: local data + cached gateway data -> delivered immediately, so the bar / panel never wait
            //    for UI Automation or the magpie gateway. Skipped when the docked window just changed: the UIA
            //    pass below resolves the new window's composer / chat-page state in this same tick.
            if (!hwndChanged)
            {
                Snapshot quick = BuildCurrent(now, app);
                if (hasLastComp)
                {
                    quick.HasComposer = true; quick.CompL = lastCompL; quick.CompT = lastCompT; quick.CompR = lastCompR; quick.CompB = lastCompB;
                }
                quick.ChatPage = chatPage;
                quick.Chips = chatPage ? lastChips : new List<ChipInfo>();
                Deliver(quick);
            }
            long t1 = Stopwatch.GetTimestamp();

            // 4. UI Automation: composer rect (+ document title for Codex) and per-reply footer chips
            if (hwnd != IntPtr.Zero)
            {
                string docTitle = ""; int aL, aT, aR, aB;
                long u0 = Stopwatch.GetTimestamp();
                bool compOk = QueryComposer(hwnd, out aL, out aT, out aR, out aB, out docTitle);
                long u1 = Stopwatch.GetTimestamp();
                if (isCodex && docTitle != lastDocTitle)
                {
                    lastDocTitle = docTitle;
                    TickCodex(now, docTitle);
                    pubCodexSid = codex != null ? (codex.sid ?? "") : "";
                }
                // chat-page detection: the bar is shown only while a composer (chat input box) is present.
                // A single miss is re-checked right away (250 ms) so window transitions do not flicker;
                // two misses in a row mean the app left the chat page (e.g. Settings) -> hide the widget.
                // While not on a chat page keep polling a bit faster (400 ms) so the bar returns quickly.
                if (compOk) { chatPage = true; compMissStreak = 0; }
                else if (chatPage && ++compMissStreak < 2) nextWaitMs = 250;
                else { chatPage = false; nextWaitMs = 400; }

                Snapshot snap = BuildCurrent(now, app);
                if (compOk)
                {
                    snap.HasComposer = true; snap.CompL = aL; snap.CompT = aT; snap.CompR = aR; snap.CompB = aB;
                    hasLastComp = true; lastCompL = aL; lastCompT = aT; lastCompR = aR; lastCompB = aB;
                }
                else if (hasLastComp)
                {
                    snap.HasComposer = true; snap.CompL = lastCompL; snap.CompT = lastCompT; snap.CompR = lastCompR; snap.CompB = lastCompB;
                }
                snap.ChatPage = chatPage;
                snap.Chips = chatPage ? (isCodex ? QueryCodexChips(snap) : QueryChips(snap)) : new List<ChipInfo>();
                lastChips = snap.Chips;
                long u2 = Stopwatch.GetTimestamp();
                Deliver(snap);
                if (Trace) TraceLog("tick app=" + app + " quick=" + Ms(t0, t1).ToString("0.0") + "ms composer=" + Ms(u0, u1).ToString("0") + "ms chips=" + Ms(u1, u2).ToString("0") + "ms compOk=" + compOk + " chat=" + chatPage + " chips=" + snap.Chips.Count + " turns=" + snap.Turns.Count + " tok=" + (long)snap.TotalTok);
            }
            else if (Trace) TraceLog("tick app=" + app + " quick=" + Ms(t0, t1).ToString("0.0") + "ms (no window)");
        }

        // ---- Codex Desktop (ChatGPT app, Codex mode) data --------------------------
        // parsed index, cached by file write time / length (it is read several times per tick)
        List<string[]> ReadCodexIndex()
        {
            var list = new List<string[]>();
            try
            {
                if (!File.Exists(codexIndexFile)) return list;
                FileInfo fi = new FileInfo(codexIndexFile);
                if (codexIndex != null && codexIndexWrite == fi.LastWriteTimeUtc && codexIndexLen == fi.Length) return codexIndex;
                using (var fs = new FileStream(codexIndexFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (line.Length < 10) continue;
                        try
                        {
                            Dictionary<string, object> d = JsonParser.D(JsonParser.Parse(line));
                            if (d == null) continue;
                            string id = JsonParser.S(d, "id");
                            if (id.Length == 0) continue;
                            list.Add(new string[] { id, JsonParser.S(d, "thread_name"), JsonParser.S(d, "updated_at") });
                        }
                        catch (Exception) { }
                    }
                }
                codexIndex = list; codexIndexWrite = fi.LastWriteTimeUtc; codexIndexLen = fi.Length;
            }
            catch (Exception) { }
            return list;
        }
        static string NormTitle(string s)
        {
            if (s == null) return "";
            s = s.Trim().TrimEnd('…', '.', ' ');
            return ReWs.Replace(s, " ");
        }
        string ResolveCodexSid(string docTitle)
        {
            List<string[]> idx = ReadCodexIndex();
            if (idx.Count == 0) return null;
            string dt = NormTitle(docTitle);
            if (dt.Length > 0)
            {
                foreach (string[] e in idx)
                {
                    string tn = NormTitle(e[1]); if (tn.Length == 0) continue;
                    int n = Math.Min(10, Math.Min(tn.Length, dt.Length));
                    if (n >= 4 && string.CompareOrdinal(tn, 0, dt, 0, n) == 0) return e[0];
                }
            }
            // no UIA title yet (or unknown thread): the most recently updated thread is the one in use
            string best = null; DateTime bestT = DateTime.MinValue;
            foreach (string[] e in idx)
            {
                DateTime t = Fmt.ParseIso(e[2]);
                if (best == null || t > bestT) { best = e[0]; bestT = t; }
            }
            return best;
        }
        string CodexTitleFor(string sid, string docTitle)
        {
            foreach (string[] e in ReadCodexIndex()) if (e[0] == sid && e[1].Length > 0) return e[1];
            if (!string.IsNullOrEmpty(docTitle)) return docTitle;
            return "";
        }
        string FindRollout(string sid)
        {
            try
            {
                if (Directory.Exists(codexSessionsRoot))
                {
                    string[] hits = Directory.GetFiles(codexSessionsRoot, "*" + sid + ".jsonl", SearchOption.AllDirectories);
                    if (hits.Length > 0) return hits[0];
                }
            }
            catch (Exception) { }
            return null;
        }
        void TickCodex(DateTime now, string docTitle)
        {
            string wanted = ResolveCodexSid(docTitle);
            if (!string.IsNullOrEmpty(wanted) && (codex == null || codex.sid != wanted))
            {
                codex = new CodexState();
                codex.sid = wanted; codex.title = CodexTitleFor(wanted, docTitle);
                codex.path = FindRollout(wanted);
            }
            if (codex == null) return;
            if (string.IsNullOrEmpty(codex.title) && !string.IsNullOrEmpty(docTitle)) codex.title = docTitle;
            RefreshCodexRollout(codex);
        }
        void RefreshCodexRollout(CodexState st)
        {
            if (st.path == null || st.pathMissing)
            {
                st.path = FindRollout(st.sid);
                if (st.path == null) return;
                st.pathMissing = false;
            }
            try
            {
                using (var fs = new FileStream(st.path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024))
                {
                    long len = fs.Length;
                    if (len < st.offset) st.ResetData();
                    if (len == st.offset) return;
                    fs.Seek(st.offset, SeekOrigin.Begin);
                    int toRead = (int)Math.Min(len - st.offset, 32L * 1024 * 1024);
                    byte[] buf = new byte[toRead]; int got = 0;
                    while (got < toRead) { int n = fs.Read(buf, got, toRead - got); if (n <= 0) break; got += n; }
                    st.offset += got;
                    byte[] all = buf; int total = got;
                    if (st.pending.Count > 0)
                    {
                        all = new byte[st.pending.Count + got]; st.pending.CopyTo(all); Buffer.BlockCopy(buf, 0, all, st.pending.Count, got);
                        total = all.Length; st.pending.Clear();
                    }
                    int lastNl = -1;
                    for (int k = total - 1; k >= 0; k--) { if (all[k] == (byte)'\n') { lastNl = k; break; } }
                    if (lastNl < 0) { for (int k = 0; k < total; k++) st.pending.Add(all[k]); return; }
                    string chunk = Encoding.UTF8.GetString(all, 0, lastNl + 1);
                    for (int k = lastNl + 1; k < total; k++) st.pending.Add(all[k]);
                    int start = 0;
                    for (int k = 0; k < chunk.Length; k++)
                    {
                        if (chunk[k] != '\n') continue;
                        int end = k; if (end > start && chunk[end - 1] == '\r') end--;
                        if (end > start) ProcessCodexLine(chunk.Substring(start, end - start), st);
                        start = k + 1;
                    }
                }
            }
            catch (Exception) { }
        }
        static Turn CodexFindTurn(CodexState st, string turnId)
        {
            Turn t;
            if (!string.IsNullOrEmpty(turnId) && st.byTurnId.TryGetValue(turnId, out t)) return t;
            return null;
        }
        static Turn CodexEnsureTurn(CodexState st, string turnId, DateTime ts)
        {
            Turn turn = CodexFindTurn(st, turnId);
            if (turn != null) return turn;
            if (string.IsNullOrEmpty(turnId) && st.turns.Count > 0) return st.turns[st.turns.Count - 1];
            turn = new Turn(); turn.turnId = turnId; turn.start = ts != DateTime.MinValue ? ts : DateTime.UtcNow;
            st.turns.Add(turn);
            if (!string.IsNullOrEmpty(turnId)) st.byTurnId[turnId] = turn;
            return turn;
        }
        static string CodexItemText(object content)
        {
            if (content == null) return "";
            string s = content as string; if (s != null) return s;
            List<object> arr = JsonParser.A(content);
            if (arr == null) return "";
            var sb = new StringBuilder();
            foreach (object it in arr)
            {
                Dictionary<string, object> b = JsonParser.D(it);
                if (b == null) continue;
                string tx = JsonParser.S(b, "text");
                if (tx.Length > 0) { if (sb.Length > 0) sb.Append('\n'); sb.Append(tx); }
            }
            return sb.ToString();
        }
        static readonly Regex ReEnvCtx = new Regex("<environment_context>[\\s\\S]*?</environment_context>", RegexOptions.Compiled);
        static string CleanCodexPrompt(string t)
        {
            if (string.IsNullOrEmpty(t)) return "";
            t = ReEnvCtx.Replace(t, " ");
            int mi = t.IndexOf("## My request:", StringComparison.Ordinal);
            if (mi >= 0) t = t.Substring(mi + "## My request:".Length);
            t = ReSysReminder.Replace(t, " ");
            t = ReWs.Replace(t, " ").Trim();
            if (t.Length == 0) return "";
            if (t.Length > 160) t = t.Substring(0, 160) + "…";
            return t;
        }
        void ProcessCodexLine(string line, CodexState st)
        {
            if (line.Length < 20) return;
            Dictionary<string, object> d;
            try { d = JsonParser.D(JsonParser.Parse(line)); } catch (Exception) { return; }
            if (d == null) return;
            string type = JsonParser.S(d, "type");
            DateTime t = Fmt.ParseIso(JsonParser.S(d, "timestamp"));
            if (t != DateTime.MinValue)
            {
                if (st.firstTs == DateTime.MinValue || t < st.firstTs) st.firstTs = t;
                if (t > st.lastEventTs) st.lastEventTs = t;
            }
            Dictionary<string, object> pl = JsonParser.D(Get(d, "payload"));
            if (pl == null) return;

            if (type == "session_meta")
            {
                if (string.IsNullOrEmpty(st.title))
                {
                    string cwd = JsonParser.S(pl, "cwd");
                    if (cwd.Length > 0) st.title = Path.GetFileName(cwd.TrimEnd('\\', '/'));
                }
            }
            else if (type == "token_usage_record")
            {
                Dictionary<string, object> usage = JsonParser.D(Get(pl, "usage"));
                if (usage == null) return;
                string respId = JsonParser.S(pl, "response_id");
                string turnId = JsonParser.S(pl, "turn_id");
                Turn turn = CodexEnsureTurn(st, turnId, t);
                double inp = JsonParser.N(usage, "input_tokens");
                double cached = JsonParser.N(usage, "cached_input_tokens");
                double cw = JsonParser.N(usage, "cache_write_input_tokens");
                double outp = JsonParser.N(usage, "output_tokens");
                double nonCached = inp - cached - cw; if (nonCached < 0) nonCached = 0;
                var mi = new MsgInfo();
                mi.id = respId.Length > 0 ? respId : ("codex#" + JsonParser.S(d, "ordinal"));
                mi.ts = t; mi.inTok = nonCached; mi.cacheRead = cached; mi.cacheWrite = cw; mi.outTok = outp; mi.stop = "codex";
                turn.msgs.Add(mi);
                if (t != DateTime.MinValue && t > turn.lastTs) turn.lastTs = t;
            }
            else if (type == "event_msg")
            {
                string ptype = JsonParser.S(pl, "type");
                if (ptype == "task_started")
                {
                    string turnId = JsonParser.S(pl, "turn_id"); if (turnId.Length == 0) turnId = JsonParser.S(pl, "root_turn_id");
                    DateTime start = t;
                    double startedAt = JsonParser.N(pl, "started_at");
                    if (startedAt > 1e9) { try { start = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(startedAt); } catch (Exception) { } }
                    Turn existing = CodexFindTurn(st, turnId);
                    if (existing != null) { existing.start = start != DateTime.MinValue ? start : existing.start; }
                    else
                    {
                        var turn = new Turn();
                        turn.turnId = turnId; turn.start = start != DateTime.MinValue ? start : (t != DateTime.MinValue ? t : DateTime.UtcNow);
                        st.turns.Add(turn);
                        if (!string.IsNullOrEmpty(turnId)) st.byTurnId[turnId] = turn;
                    }
                }
                else if (ptype == "item_completed")
                {
                    Dictionary<string, object> item = JsonParser.D(Get(pl, "item"));
                    if (item != null && JsonParser.S(item, "type") == "UserMessage")
                    {
                        string turnId = JsonParser.S(pl, "turn_id");
                        Turn turn = CodexFindTurn(st, turnId);
                        if (turn == null) turn = CodexEnsureTurn(st, turnId, t);
                        string prompt = CleanCodexPrompt(CodexItemText(Get(item, "content")));
                        if (prompt.Length > 0 && string.IsNullOrEmpty(turn.prompt)) turn.prompt = prompt;
                    }
                }
                else if (ptype == "task_complete")
                {
                    string turnId = JsonParser.S(pl, "turn_id");
                    Turn turn = CodexEnsureTurn(st, turnId, t);
                    turn.completed = true;
                    double dur = JsonParser.N(pl, "duration_ms");
                    if (dur <= 0)
                    {
                        double sSec = JsonParser.N(pl, "started_at"), cSec = JsonParser.N(pl, "completed_at");
                        if (sSec > 1e9 && cSec >= sSec) dur = (cSec - sSec) * 1000.0;
                    }
                    if (dur <= 0 && t != DateTime.MinValue && turn.start != DateTime.MinValue) dur = (t - turn.start).TotalMilliseconds;
                    turn.durationMs = dur;
                    if (t != DateTime.MinValue) turn.lastTs = t;
                }
                else if (ptype == "user_message")
                {
                    string msg = JsonParser.S(pl, "message"); if (msg.Length == 0) msg = JsonParser.S(pl, "text");
                    string prompt = CleanCodexPrompt(msg);
                    if (prompt.Length > 0)
                    {
                        Turn lt = st.turns.Count > 0 ? st.turns[st.turns.Count - 1] : CodexEnsureTurn(st, "", t);
                        if (string.IsNullOrEmpty(lt.prompt)) lt.prompt = prompt;
                    }
                }
            }
            else if (type == "response_item")
            {
                string ptype = JsonParser.S(pl, "type");
                if (ptype == "message" && JsonParser.S(pl, "role") == "user")
                {
                    string prompt = CleanCodexPrompt(CodexItemText(Get(pl, "content")));
                    if (prompt.Length > 0 && st.turns.Count > 0)
                    {
                        Turn lt = st.turns[st.turns.Count - 1];
                        if (string.IsNullOrEmpty(lt.prompt) && !lt.completed) lt.prompt = prompt;
                    }
                }
                else if (ptype == "message" && JsonParser.S(pl, "role") == "assistant" && JsonParser.S(pl, "phase") == "final_answer")
                {
                    // final answer of a turn: its text identifies the reply's action footer in the app window
                    string text = CodexItemText(Get(pl, "content"));
                    if (text.Length > 0)
                    {
                        string turnId = "";
                        Dictionary<string, object> pt = JsonParser.D(Get(pl, "internal_chat_message_metadata_passthrough"));
                        if (pt != null) turnId = JsonParser.S(pt, "turn_id");
                        Turn turn = CodexFindTurn(st, turnId);
                        if (turn == null) turn = CodexEnsureTurn(st, turnId, t);
                        turn.replyText = text;
                        if (t != DateTime.MinValue) turn.replyTs = t;
                    }
                }
            }
        }
        Snapshot BuildCodexSnapshot(DateTime nowUtc)
        {
            var snap = new Snapshot();
            snap.App = "codex";
            snap.Balances = gBalances; snap.Plans = gPlans ?? new List<PlanQuota>(); snap.UpdatedLocal = DateTime.Now;
            CodexState st = codex;
            if (st != null) { snap.Sid = st.sid ?? ""; snap.Title = st.title ?? ""; }
            if (st == null || st.turns.Count == 0) { Stamp(snap); return snap; }
            snap.HasSession = true;
            List<Turn> turns = st.turns;
            Turn lt = turns[turns.Count - 1];
            bool isRunning = false;
            if (!lt.completed)
            {
                double age = lt.start != DateTime.MinValue ? (nowUtc - lt.start).TotalSeconds : 0;
                isRunning = age >= -5 && age < 4 * 3600 && (nowUtc - st.lastEventTs).TotalSeconds < 180;
            }
            for (int idx = 0; idx < turns.Count; idx++)
            {
                Turn t = turns[idx];
                var ts = new TurnSnap();
                ts.Index = idx + 1; ts.Start = t.start; ts.Prompt = t.prompt ?? "";
                ts.FinalText = t.replyText ?? ""; ts.EndUtc = t.replyTs;
                foreach (MsgInfo m in t.msgs)
                {
                    ts.In += m.inTok; ts.CacheRead += m.cacheRead; ts.CacheWrite += m.cacheWrite; ts.Out += m.outTok; ts.Reqs++;
                    double c; if (costByResp.TryGetValue(m.id, out c)) ts.Cost += c;
                    double am; if (msByResp.TryGetValue(m.id, out am)) ts.ApiMs += am;
                }
                bool last = idx == turns.Count - 1;
                if (last && isRunning)
                {
                    ts.Running = true; ts.DurationSec = Math.Max(0, t.start != DateTime.MinValue ? (nowUtc - t.start).TotalSeconds : 0);
                    snap.Running = true; snap.RunningTurn = ts;
                }
                else if (t.completed) ts.DurationSec = t.durationMs > 0 ? t.durationMs / 1000.0 : (t.lastTs > t.start ? (t.lastTs - t.start).TotalSeconds : 0);
                else ts.DurationSec = t.lastTs > t.start ? (t.lastTs - t.start).TotalSeconds : 0;
                snap.Turns.Add(ts);
                snap.TotalIn += ts.In; snap.TotalCacheRead += ts.CacheRead; snap.TotalCacheWrite += ts.CacheWrite;
                snap.TotalOut += ts.Out; snap.TotalCost += ts.Cost; snap.TotalReqs += ts.Reqs; snap.TotalDurationSec += ts.DurationSec; snap.TotalApiMs += ts.ApiMs;
            }
            Stamp(snap);
            return snap;
        }

        // returns true when the row added something new (caller holds netLock)
        bool Remember(RowInfo r)
        {
            if (string.IsNullOrEmpty(r.ResponseId)) return false;
            double old; bool changed = false;
            if (!costByResp.TryGetValue(r.ResponseId, out old)) { costByResp[r.ResponseId] = r.Cost; changed = true; }
            if (r.Ms > 0) { if (!msByResp.TryGetValue(r.ResponseId, out old)) { msByResp[r.ResponseId] = r.Ms; changed = true; } }
            return changed;
        }

        // ---- records -------------------------------------------------------
        // the session list is rescanned every tick, but each local_*.json is only re-read when its size or
        // write time changed
        SessionRec FindActiveSession()
        {
            SessionRec best = null;
            try
            {
                string[] files = Directory.GetFiles(sessionsRoot, "local_*.json", SearchOption.AllDirectories);
                foreach (string f in files)
                {
                    SessionRec r = null;
                    try
                    {
                        FileInfo fi = new FileInfo(f);
                        RecCacheEntry ce;
                        if (recCache.TryGetValue(f, out ce) && ce.WriteUtc == fi.LastWriteTimeUtc && ce.Length == fi.Length) r = ce.Rec;
                        else
                        {
                            r = ReadRec(f);
                            ce = new RecCacheEntry(); ce.WriteUtc = fi.LastWriteTimeUtc; ce.Length = fi.Length; ce.Rec = r;
                            recCache[f] = ce;
                        }
                    }
                    catch (Exception) { }
                    if (r == null || r.Archived || string.IsNullOrEmpty(r.CliSid)) continue;
                    if (best == null || r.LastFocusedAt > best.LastFocusedAt) best = r;
                }
                if (recCache.Count > 400)
                {
                    var alive = new HashSet<string>(files);
                    var stale = new List<string>();
                    foreach (string k in recCache.Keys) if (!alive.Contains(k)) stale.Add(k);
                    foreach (string k in stale) recCache.Remove(k);
                }
            }
            catch (Exception) { }
            return best;
        }
        SessionRec ReadRec(string path)
        {
            try
            {
                byte[] bytes;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length; if (len <= 0 || len > 8 * 1024 * 1024) return null;
                    bytes = new byte[len]; int got = 0;
                    while (got < len) { int n = fs.Read(bytes, got, (int)len - got); if (n <= 0) break; got += n; }
                }
                Dictionary<string, object> d = JsonParser.D(JsonParser.Parse(Encoding.UTF8.GetString(bytes, 0, bytes.Length)));
                if (d == null) return null;
                var r = new SessionRec();
                r.LocalId = JsonParser.S(d, "sessionId");
                r.CliSid = JsonParser.S(d, "cliSessionId");
                r.Title = JsonParser.S(d, "title");
                r.Cwd = JsonParser.S(d, "cwd");
                r.Archived = JsonParser.B(d, "isArchived");
                r.LastFocusedAt = JsonParser.N(d, "lastFocusedAt");
                r.LastActivityAt = JsonParser.N(d, "lastActivityAt");
                return r;
            }
            catch (Exception) { return null; }
        }
        string FindTranscript(SessionRec rec)
        {
            try
            {
                string enc = Regex.Replace(rec.Cwd ?? "", "[^A-Za-z0-9]", "-");
                string p = Path.Combine(projectsRoot, enc, rec.CliSid + ".jsonl");
                if (File.Exists(p)) return p;
                foreach (string d in Directory.GetDirectories(projectsRoot))
                {
                    string q = Path.Combine(d, rec.CliSid + ".jsonl");
                    if (File.Exists(q)) return q;
                }
            }
            catch (Exception) { }
            return null;
        }

        // ---- transcript ----------------------------------------------------
        void RefreshTranscript(SessionState st)
        {
            if (st.path == null || st.pathMissing) return;
            try
            {
                using (var fs = new FileStream(st.path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024))
                {
                    long len = fs.Length;
                    if (len < st.offset) st.ResetState();
                    if (len == st.offset) return;
                    fs.Seek(st.offset, SeekOrigin.Begin);
                    int toRead = (int)Math.Min(len - st.offset, 64L * 1024 * 1024);
                    byte[] buf = new byte[toRead]; int got = 0;
                    while (got < toRead) { int n = fs.Read(buf, got, toRead - got); if (n <= 0) break; got += n; }
                    st.offset += got;
                    ProcessBytes(st, buf, got);
                }
            }
            catch (FileNotFoundException) { st.pathMissing = true; }
            catch (DirectoryNotFoundException) { st.pathMissing = true; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        void ProcessBytes(SessionState st, byte[] buf, int got)
        {
            byte[] all = buf; int total = got;
            if (st.pending.Count > 0)
            {
                all = new byte[st.pending.Count + got]; st.pending.CopyTo(all); Buffer.BlockCopy(buf, 0, all, st.pending.Count, got);
                total = all.Length; st.pending.Clear();
            }
            int lastNl = -1;
            for (int k = total - 1; k >= 0; k--) { if (all[k] == (byte)'\n') { lastNl = k; break; } }
            if (lastNl < 0) { for (int k = 0; k < total; k++) st.pending.Add(all[k]); return; }
            string chunk = Encoding.UTF8.GetString(all, 0, lastNl + 1);
            for (int k = lastNl + 1; k < total; k++) st.pending.Add(all[k]);
            int start = 0;
            for (int k = 0; k < chunk.Length; k++)
            {
                if (chunk[k] != '\n') continue;
                int end = k; if (end > start && chunk[end - 1] == '\r') end--;
                if (end > start) ProcessLine(chunk.Substring(start, end - start), st);
                start = k + 1;
            }
        }
        static readonly Regex ReSysReminder = new Regex("<system-reminder>[\\s\\S]*?</system-reminder>", RegexOptions.Compiled);
        static readonly Regex ReWs = new Regex("\\s+", RegexOptions.Compiled);

        void ProcessLine(string line, SessionState st)
        {
            if (line.Length < 20) return;
            Dictionary<string, object> d;
            try { d = JsonParser.D(JsonParser.Parse(line)); } catch (Exception) { return; }
            if (d == null) return;
            string type = JsonParser.S(d, "type");

            // any record can advance "last activity"
            DateTime t = Fmt.ParseIso(JsonParser.S(d, "timestamp"));
            if (t != DateTime.MinValue)
            {
                if (st.firstTs == DateTime.MinValue || t < st.firstTs) st.firstTs = t;
                if (t > st.lastEventTs) st.lastEventTs = t;
            }

            if (type == "assistant")
            {
                Dictionary<string, object> msg = JsonParser.D(Get(d, "message"));
                if (msg == null) return;
                Dictionary<string, object> usage = JsonParser.D(Get(msg, "usage"));
                if (usage == null) return;
                string id = JsonParser.S(msg, "id");
                if (string.IsNullOrEmpty(id)) id = "ts:" + JsonParser.S(d, "timestamp");
                string recText = ExtractAssistantText(Get(msg, "content"));
                MsgInfo existing;
                if (st.msgIds.TryGetValue(id, out existing))
                {
                    // same message is written once per content block; keep the fullest text for footer matching
                    if (recText.Length > existing.text.Length) existing.text = recText;
                    return;
                }
                var mi = new MsgInfo();
                mi.id = id; mi.ts = t;
                mi.inTok = JsonParser.N(usage, "input_tokens");
                mi.outTok = JsonParser.N(usage, "output_tokens");
                mi.cacheRead = JsonParser.N(usage, "cache_read_input_tokens");
                mi.cacheWrite = JsonParser.N(usage, "cache_creation_input_tokens");
                mi.text = recText;
                string stop = JsonParser.S(msg, "stop_reason");
                mi.stop = (stop == "null") ? "" : stop;
                st.msgIds[id] = mi; st.allMsgs.Add(mi);
                if (st.turns.Count == 0)
                {
                    var t0 = new Turn(); t0.start = t != DateTime.MinValue ? t : DateTime.UtcNow; t0.prompt = "(会话历史)";
                    st.turns.Add(t0);
                }
                Turn turn = st.turns[st.turns.Count - 1];
                turn.msgs.Add(mi);
                if (t != DateTime.MinValue && t > turn.lastTs) turn.lastTs = t;
                turn.lastStop = mi.stop;
            }
            else if (type == "user")
            {
                if (JsonParser.B(d, "isMeta") || JsonParser.B(d, "isSidechain")) return;
                if (d.ContainsKey("toolUseResult")) return;
                Dictionary<string, object> msg = JsonParser.D(Get(d, "message"));
                if (msg == null) return;
                string text = ExtractUserText(Get(msg, "content"));
                if (text == null) return; // tool_result-only record
                string cleaned = CleanPrompt(text);
                if (cleaned.Length == 0) return;
                var turn = new Turn(); turn.start = t != DateTime.MinValue ? t : DateTime.UtcNow; turn.prompt = cleaned;
                st.turns.Add(turn);
            }
        }
        static object Get(Dictionary<string, object> d, string k) { object v; if (d != null && d.TryGetValue(k, out v)) return v; return null; }
        static string ExtractUserText(object content)
        {
            if (content == null) return null;
            string str = content as string;
            if (str != null) return str;
            List<object> arr = JsonParser.A(content);
            if (arr == null) return null;
            var sb = new StringBuilder(); bool hasText = false;
            foreach (object it in arr)
            {
                Dictionary<string, object> b = JsonParser.D(it);
                if (b == null) continue;
                if (JsonParser.S(b, "type") == "text")
                {
                    string tx = JsonParser.S(b, "text");
                    if (tx.Length > 0) { if (hasText) sb.Append(' '); sb.Append(tx); hasText = true; }
                }
            }
            return hasText ? sb.ToString() : null;
        }
        static string ExtractAssistantText(object content)
        {
            List<object> arr = JsonParser.A(content);
            if (arr == null) return "";
            var sb = new StringBuilder();
            foreach (object it in arr)
            {
                Dictionary<string, object> b = JsonParser.D(it);
                if (b == null) continue;
                if (JsonParser.S(b, "type") == "text")
                {
                    string tx = JsonParser.S(b, "text");
                    if (tx.Length > 0) { if (sb.Length > 0) sb.Append(' '); sb.Append(tx); }
                }
            }
            return sb.ToString();
        }
        static string CleanPrompt(string t)
        {
            t = ReSysReminder.Replace(t, " ");
            t = ReWs.Replace(t, " ").Trim();
            if (t.Length == 0) return "";
            if (t == "[Request interrupted by user]" || t == "[Request interrupted by user for tool use]") return "";
            if (t.Length > 160) t = t.Substring(0, 160) + "…";
            return t;
        }
        static bool IsFinalStop(string stop)
        {
            return stop == "end_turn" || stop == "stop_sequence" || stop == "max_tokens" || stop == "refusal";
        }

        // ---- snapshot ------------------------------------------------------
        Snapshot BuildSnapshot(DateTime nowUtc)
        {
            var snap = new Snapshot();
            snap.Balances = gBalances; snap.Plans = gPlans ?? new List<PlanQuota>(); snap.UpdatedLocal = DateTime.Now;
            if (activeRec != null)
            {
                snap.Sid = activeRec.CliSid;
                snap.Title = activeRec.Title;
                if (string.IsNullOrEmpty(snap.Title) && !string.IsNullOrEmpty(activeRec.Cwd))
                    snap.Title = Path.GetFileName(activeRec.Cwd.TrimEnd('\\', '/'));
            }
            SessionState st = null;
            if (activeRec != null) states.TryGetValue(activeRec.CliSid, out st);
            if (st == null || st.turns.Count == 0) { Stamp(snap); return snap; }

            snap.HasSession = true;
            List<Turn> turns = st.turns;
            bool isRunning = false;
            Turn lt = turns[turns.Count - 1];
            if (lt.msgs.Count == 0) isRunning = (nowUtc - lt.start).TotalSeconds < 45 && (nowUtc - lt.start).TotalSeconds > -5;
            else isRunning = !IsFinalStop(lt.lastStop) && (nowUtc - st.lastEventTs).TotalSeconds < 120;

            var matched = new HashSet<string>();
            for (int idx = 0; idx < turns.Count; idx++)
            {
                Turn t = turns[idx];
                var ts = new TurnSnap();
                ts.Index = idx + 1; ts.Start = t.start; ts.Prompt = t.prompt ?? "";
                foreach (MsgInfo m in t.msgs)
                {
                    ts.In += m.inTok; ts.CacheRead += m.cacheRead; ts.CacheWrite += m.cacheWrite; ts.Out += m.outTok; ts.Reqs++;
                    matched.Add(m.id);
                    double c; if (costByResp.TryGetValue(m.id, out c)) ts.Cost += c;
                    double am; if (msByResp.TryGetValue(m.id, out am)) ts.ApiMs += am;
                }
                bool last = idx == turns.Count - 1;
                if (last && isRunning)
                {
                    ts.Running = true; ts.DurationSec = Math.Max(0, (nowUtc - t.start).TotalSeconds);
                    snap.Running = true; snap.RunningTurn = ts;
                }
                else ts.DurationSec = t.lastTs > t.start ? (t.lastTs - t.start).TotalSeconds : 0;
                // text of the turn's final reply (used to match it to its footer row in the UI)
                string ft = "";
                for (int mi2 = t.msgs.Count - 1; mi2 >= 0; mi2--)
                {
                    MsgInfo m = t.msgs[mi2];
                    if (m.text.Length == 0) continue;
                    if (IsFinalStop(m.stop)) { ft = m.text; break; }
                }
                if (ft.Length == 0 && !(last && isRunning))
                {
                    for (int mi2 = t.msgs.Count - 1; mi2 >= 0; mi2--)
                        if (t.msgs[mi2].text.Length > 0) { ft = t.msgs[mi2].text; break; }
                }
                ts.FinalText = ft;
                snap.Turns.Add(ts);
                snap.TotalIn += ts.In; snap.TotalCacheRead += ts.CacheRead; snap.TotalCacheWrite += ts.CacheWrite;
                snap.TotalOut += ts.Out; snap.TotalCost += ts.Cost; snap.TotalReqs += ts.Reqs; snap.TotalDurationSec += ts.DurationSec; snap.TotalApiMs += ts.ApiMs;
            }
            if (sidRows != null && activeRec != null && sidRowsFor == activeRec.CliSid)
                foreach (RowInfo r in sidRows)
                    if (string.IsNullOrEmpty(r.ResponseId) || !matched.Contains(r.ResponseId)) snap.TotalCost += r.Cost;

            Stamp(snap);
            return snap;
        }
        void Stamp(Snapshot snap)
        {
            var sb = new StringBuilder();
            sb.Append(snap.App).Append('|').Append(snap.Sid).Append('|').Append(snap.Title).Append('|').Append(snap.HasSession ? 1 : 0).Append('|').Append(snap.Turns.Count).Append('|').Append(snap.TotalReqs).Append('|').Append((long)Math.Round(snap.TotalCost * 1e6));
            for (int k = 0; k < snap.Turns.Count; k++)
            {
                TurnSnap ts = snap.Turns[k];
                sb.Append('|').Append(ts.Reqs).Append(',').Append((long)Math.Round(ts.Cost * 1e6)).Append(',').Append((long)Math.Round(ts.TotalTok))
                  .Append(',').Append(ts.In).Append(',').Append(ts.Out).Append(',').Append(ts.Running ? 1 : 0).Append(',').Append(ts.Prompt != null ? ts.Prompt.Length : 0).Append(',').Append(ts.Index == snap.Turns.Count ? 1 : 0);
            }
            if (gBalances != null) foreach (QuotaItem b in gBalances) sb.Append('|').Append(b.Name).Append('=').Append(b.Text);
            if (gPlans != null) foreach (PlanQuota p in gPlans) sb.Append('|').Append(p.Name).Append(':').Append(p.FullLine);
            string key = sb.ToString();
            if (key != lastDetailsKey) { lastDetailsKey = key; detailsVersion++; }
            snap.DetailsVersion = detailsVersion;
        }

        // ---- per-reply footer anchors via UI Automation -------------------------
        // The Claude renderer exposes every message's action row: a collapsed toggle named
        // "显示 Claude回复：<preview> 的消息操作" (or, while hovered, an expanded ToolBar "消息操作").
        // We match the preview text against each turn's final reply text and return the row geometry.
        class FooterAnchor
        {
            public string Preview = ""; public double Left, Top, Right, H; public bool Expanded;
            public AutomationElement El;
        }
        static string NormMatch(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c)) continue;
                if (c == '*' || c == '`' || c == '#' || c == '>' || c == '~' || c == '_') continue;
                sb.Append(c);
            }
            return sb.ToString();
        }
        static double ScaleOf(IntPtr hwnd) { uint dpi = Native.GetDpiForWindow(hwnd); return dpi > 0 ? dpi / 96.0 : 1.0; }
        readonly Dictionary<string, string> blockTextCache = new Dictionary<string, string>();
        // text content of a message block (the reply footer lives inside its message block)
        string BlockTextOf(FooterAnchor f)
        {
            if (f.El == null) return "";
            string key = ((int)Math.Round(f.Top)) + ":" + ((int)Math.Round(f.Left)) + ":" + f.Expanded;
            string cached;
            if (blockTextCache.TryGetValue(key, out cached)) return cached;
            string res = "";
            try
            {
                TreeWalker w = TreeWalker.RawViewWalker;
                AutomationElement cur = f.El; AutomationElement block = null;
                for (int i = 0; i < 12 && cur != null; i++)
                {
                    AutomationElement parent = w.GetParent(cur);
                    if (parent == null) break;
                    string nm = parent.Current.Name ?? "";
                    if (nm == "Chat 消息") { block = cur; break; }
                    cur = parent;
                }
                if (block == null) block = cur;
                if (block != null)
                {
                    var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text);
                    AutomationElementCollection ts = block.FindAll(TreeScope.Descendants, cond);
                    var sb = new StringBuilder();
                    int n = 0;
                    foreach (AutomationElement t in ts)
                    {
                        string tx = t.Current.Name;
                        if (string.IsNullOrEmpty(tx)) continue;
                        sb.Append(tx).Append(' ');
                        if (++n >= 800) break;
                    }
                    res = sb.ToString();
                }
            }
            catch (Exception) { }
            if (blockTextCache.Count > 160) blockTextCache.Clear();
            blockTextCache[key] = res;
            return res;
        }
        List<ChipInfo> QueryChips(Snapshot snap)
        {
            var result = new List<ChipInfo>();
            IntPtr hwnd = AppHwnd;
            if (hwnd == IntPtr.Zero || snap == null || snap.Turns.Count == 0) return result;
            double scale = ScaleOf(hwnd);
            var footers = new List<FooterAnchor>();
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                if (root == null) return result;
                var btnCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                AutomationElementCollection btns = root.FindAll(TreeScope.Descendants, btnCond);
                foreach (AutomationElement b in btns)
                {
                    string name = b.Current.Name ?? "";
                    bool withText = name.StartsWith("显示 Claude回复");
                    if (!withText && !name.StartsWith("显示 Claude 已回复")) continue;
                    if (!name.EndsWith("消息操作")) continue;
                    Rect r = b.Current.BoundingRectangle;
                    if (r.Width <= 0 || r.Height < 20 || r.Height > 90) continue;
                    string preview = "";
                    if (withText)
                    {
                        int colon = name.IndexOf('：');
                        if (colon > 0)
                        {
                            preview = name.Substring(colon + 1);
                            if (preview.EndsWith("的消息操作")) preview = preview.Substring(0, preview.Length - 5).TrimEnd();
                        }
                    }
                    var f = new FooterAnchor();
                    f.Left = r.X; f.Top = r.Y; f.H = r.Height;
                    f.Right = r.X + 738.0 * scale; // message column width (CSS px)
                    f.Preview = preview;
                    f.El = b;
                    footers.Add(f);
                }
                var tbCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ToolBar);
                AutomationElementCollection tbs = root.FindAll(TreeScope.Descendants, tbCond);
                foreach (AutomationElement tb in tbs)
                {
                    string nm = tb.Current.Name ?? "";
                    if (nm != "消息操作") continue;
                    Rect r = tb.Current.BoundingRectangle;
                    if (r.Width < 600 || r.Height < 20 || r.Height > 90) continue; // expanded reply footer (user-message toolbar is ~200 wide)
                    var f = new FooterAnchor();
                    f.Left = r.X; f.Top = r.Y; f.H = r.Height; f.Right = r.X + r.Width; f.Expanded = true;
                    f.El = tb;
                    footers.Add(f);
                }
            }
            catch (Exception) { return result; }

            footers.Sort(delegate(FooterAnchor a, FooterAnchor b) { return a.Top.CompareTo(b.Top); });
            var used = new bool[footers.Count];
            var assigned = new int[footers.Count];
            int matchedCount = 0;
            var doneTurns = new List<TurnSnap>();
            foreach (TurnSnap ts in snap.Turns) if (!ts.Running && !string.IsNullOrEmpty(ts.FinalText)) doneTurns.Add(ts);

            // 1) match by reply text preview shown in the collapsed action button
            foreach (TurnSnap ts in doneTurns)
            {
                string tp = NormMatch(ts.FinalText);
                if (tp.Length < 2) continue;
                for (int k = 0; k < footers.Count; k++)
                {
                    if (used[k] || footers[k].Preview.Length == 0) continue;
                    string fn = NormMatch(footers[k].Preview);
                    if (fn.Length < 2) continue;
                    int cmpLen = Math.Min(16, Math.Min(fn.Length, tp.Length));
                    if (cmpLen < 2) continue;
                    if (string.CompareOrdinal(fn, 0, tp, 0, cmpLen) == 0) { used[k] = true; assigned[k] = ts.Index; matchedCount++; break; }
                }
            }
            // 2) footers without a preview text (expanded toolbar / "Claude 已回复") or unmatched:
            //    look inside their message block for the beginning of the turn's final reply
            foreach (TurnSnap ts in doneTurns)
            {
                bool has = false;
                for (int k = 0; k < assigned.Length; k++) if (assigned[k] == ts.Index) { has = true; break; }
                if (has) continue;
                string tp = NormMatch(ts.FinalText);
                if (tp.Length < 2) continue;
                string probe = tp.Substring(0, Math.Min(14, tp.Length));
                for (int k = 0; k < footers.Count; k++)
                {
                    if (used[k]) continue;
                    string bt = BlockTextOf(footers[k]);
                    if (bt.Length == 0) continue;
                    string bn = NormMatch(bt);
                    if (bn.IndexOf(probe, StringComparison.Ordinal) >= 0) { used[k] = true; assigned[k] = ts.Index; matchedCount++; break; }
                }
            }
            // 3) nothing matched by text: mounted footers belong to the last k completed turns
            if (matchedCount == 0 && footers.Count > 0 && footers.Count <= doneTurns.Count)
            {
                int st = doneTurns.Count - footers.Count;
                for (int k = 0; k < footers.Count; k++) { assigned[k] = doneTurns[st + k].Index; used[k] = true; }
            }
            else
            {
                // 4) remaining turns and remaining footers pair up in order when their counts are equal
                var lt = new List<int>(); var lf = new List<int>();
                foreach (TurnSnap ts in doneTurns)
                {
                    bool has = false;
                    for (int k = 0; k < assigned.Length; k++) if (assigned[k] == ts.Index) { has = true; break; }
                    if (!has) lt.Add(ts.Index);
                }
                for (int k = 0; k < footers.Count; k++) if (!used[k]) lf.Add(k);
                if (lt.Count > 0 && lt.Count == lf.Count)
                    for (int j = 0; j < lt.Count; j++) { assigned[lf[j]] = lt[j]; used[lf[j]] = true; }
            }

            for (int k = 0; k < footers.Count; k++)
            {
                if (assigned[k] <= 0) continue;
                FooterAnchor f = footers[k];
                var c = new ChipInfo();
                c.Turn = assigned[k]; c.RowLeft = f.Left; c.RowTop = f.Top; c.RowRight = f.Right; c.RowH = f.H;
                result.Add(c);
            }
            return result;
        }

        // ---- chat input box (composer) geometry via UI Automation ----------------
        // The composer's text editor is an Edit control in the lower half of the window; walking up
        // its ancestors, the outermost "card" (a card-sized group that still holds the editor, its
        // + / send buttons, and not the whole main pane) is the rounded input box.
        bool QueryComposer(IntPtr hwnd, out int L, out int T, out int R, out int B, out string docTitle)
        {
            L = T = R = B = 0; docTitle = "";
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                if (root == null) return false;
                try
                {
                    // document (page) name: for the Codex app this is the open thread's title
                    var docCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
                    AutomationElement doc = root.FindFirst(TreeScope.Descendants, docCond);
                    if (doc != null) docTitle = doc.Current.Name ?? "";
                }
                catch (Exception) { }
                Rect wr = root.Current.BoundingRectangle;
                if (wr.Width < 200 || wr.Height < 200) return false;
                var editCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
                AutomationElementCollection edits = root.FindAll(TreeScope.Descendants, editCond);
                AutomationElement target = null; Rect best = new Rect(0, 0, 0, 0);
                foreach (AutomationElement e in edits)
                {
                    Rect r = e.Current.BoundingRectangle;
                    if (r.Width < 150 || r.Height < 16 || r.Height > 600) continue;
                    if (r.Top < wr.Top + wr.Height * 0.55 || r.Bottom > wr.Bottom) continue;      // must be in the lower part of the window
                    if (r.Left < wr.Left + 120) continue;                                          // past the sidebar (the chat pane can be the left half when split)
                    if (target == null || r.Width * r.Height > best.Width * best.Height) { target = e; best = r; }
                }
                if (target == null) return false;
                // both Claude Desktop and Codex Desktop cap the input card at ~768 CSS px; a full-width
                // "bottom row" container (ChatGPT app: main pane width) is therefore not the composer card
                double dpiScale = 1.0; try { uint dpi = Native.GetDpiForWindow(hwnd); if (dpi > 0) dpiScale = dpi / 96.0; } catch (Exception) { }
                double maxCardW = Math.Min(wr.Width * 0.97, 820.0 * dpiScale);
                double maxCardH = Math.Min(800.0 * dpiScale, wr.Height * 0.45);
                TreeWalker w = TreeWalker.RawViewWalker;
                AutomationElement cur = target;
                var cands = new List<Rect>();
                bool started = false;
                for (int i = 0; i < 12; i++)
                {
                    AutomationElement p = w.GetParent(cur);
                    if (p == null) break;
                    Rect r = p.Current.BoundingRectangle;
                    if (r.Width > 0 && r.Height > 0)
                    {
                        bool cardLike = r.Width >= 300 && r.Width <= maxCardW && r.Height >= 40 && r.Height <= maxCardH && r.Left >= wr.Left + 100;
                        if (cardLike) { cands.Add(r); started = true; cur = p; continue; }
                        if (started) break;
                    }
                    cur = p;
                }
                if (cands.Count == 0) return false;
                Rect outer = cands[cands.Count - 1];
                Rect comp = outer;
                // Codex Desktop / ChatGPT wraps the visible input card in a wider transparent halo with the same
                // vertical bounds and equal left/right padding (+16 CSS each side): align with the inner visible card.
                for (int k = 0; k < cands.Count - 1; k++)
                {
                    Rect c = cands[k];
                    if (Math.Abs(c.Top - outer.Top) <= 2 && Math.Abs(c.Bottom - outer.Bottom) <= 2 && c.Width < outer.Width)
                    {
                        double padL = c.Left - outer.Left, padR = outer.Right - c.Right;
                        if (padL >= 0 && padR >= 0 && Math.Abs(padL - padR) <= 6) { comp = c; break; }
                    }
                }
                L = (int)Math.Round(comp.Left); T = (int)Math.Round(comp.Top); R = (int)Math.Round(comp.Right); B = (int)Math.Round(comp.Bottom);
                return R > L + 100 && B > T + 20;
            }
            catch (Exception) { return false; }
        }

        // ---- Codex Desktop per-reply chips ------------------------------------------
        // ChatGPT/Codex publishes each message's action bar in its UI Automation tree:
        //   assistant reply: Button '复制' + Button '更多操作' + Text 'HH:mm'
        //   user message:    Text 'HH:mm' + Button '复制消息' + Button '编辑消息'
        // Messages are flat siblings under the conversation group, so the text of a reply is the run of text
        // elements right before its footer (bounded by the previous footer, a '用时 …' badge or a 'ChatGPT 说：' marker).
        // We match that text against each completed turn's final_answer message (from the rollout file); if that
        // fails we fall back to the footer's HH:mm label vs the reply timestamp, then to in-order pairing.
        List<ChipInfo> QueryCodexChips(Snapshot snap)
        {
            var result = new List<ChipInfo>();
            IntPtr hwnd = AppHwnd;
            if (hwnd == IntPtr.Zero || snap == null || snap.Turns.Count == 0) return result;
            double scale = ScaleOf(hwnd);
            var turns = new List<TurnSnap>();
            foreach (TurnSnap ts in snap.Turns) if (!ts.Running && !string.IsNullOrEmpty(ts.FinalText)) turns.Add(ts);
            if (turns.Count == 0) return result;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                if (root == null) return result;
                Rect wr = root.Current.BoundingRectangle;
                bool haveWin = wr.Width > 100 && wr.Height > 100;
                double winTop = wr.Top, winBottom = wr.Bottom, rightMax = 0;

                AutomationElementCollection all = root.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
                int n = all.Count;
                var kinds = new List<int>(n);     // 1=Text/ListItem, 2=Button, 0=ignored
                var names = new List<string>(n);
                var xs = new List<double>(n); var ys = new List<double>(n); var hs = new List<double>(n);
                for (int i = 0; i < n; i++)
                {
                    string nm = ""; Rect r = new Rect(0, 0, 0, 0); int kind = 0;
                    try
                    {
                        var c = all[i].Current;
                        nm = c.Name ?? ""; r = c.BoundingRectangle;
                        if (c.ControlType == ControlType.Text || c.ControlType == ControlType.ListItem) kind = 1;
                        else if (c.ControlType == ControlType.Button) kind = 2;
                    }
                    catch (Exception) { nm = ""; }
                    if (kind == 2 && nm.StartsWith("注释")) kind = 0;   // inline annotation badges are not reply text
                    names.Add(nm); kinds.Add(kind); xs.Add(r.X); ys.Add(r.Y); hs.Add(r.Height);
                    if (kind == 1 && r.Width >= 800 && (!haveWin || (r.Bottom > winTop && r.Top < winBottom)) && r.Right > rightMax) rightMax = r.Right;
                }

                // assistant footers: '复制' paired with '更多操作' on the same row, inside the visible conversation area
                var footers = new List<int>();
                var partner = new Dictionary<int, int>();
                for (int i = 0; i < n; i++)
                {
                    if (kinds[i] != 2 || names[i] != "复制") continue;
                    double cy = ys[i] + hs[i] / 2.0;
                    for (int j = i + 1; j < n && j < i + 12; j++)
                    {
                        if (kinds[j] != 2 || names[j] != "更多操作") continue;
                        double cy2 = ys[j] + hs[j] / 2.0;
                        if (Math.Abs(cy2 - cy) > 8) continue;
                        if (haveWin && (cy < winTop || cy > winBottom)) break;   // off-screen reply: skip
                        footers.Add(i); partner[i] = j;
                        break;
                    }
                }
                if (footers.Count == 0) return result;

                // boundaries: previous footers, user-message buttons, '用时 …' badges, speaker markers
                var boundary = new bool[n];
                foreach (int fi in footers) { boundary[fi] = true; int pj; if (partner.TryGetValue(fi, out pj)) boundary[pj] = true; }
                for (int i = 0; i < n; i++)
                {
                    string nm = names[i];
                    if (kinds[i] == 2)
                    {
                        if (nm == "复制消息" || nm == "编辑消息" || nm == "更多操作" || nm == "复制" || nm.StartsWith("用时 ")) boundary[i] = true;
                    }
                    else if (kinds[i] == 1)
                    {
                        if (nm == "ChatGPT 说：" || nm == "你说：" || nm == "ChatGPT 回复：") boundary[i] = true;
                    }
                }

                var assignedTop = new List<double>();
                var used = new bool[turns.Count];
                // 1) match by final_answer reply text prefix
                foreach (int fi in footers)
                {
                    var parts = new List<string>();
                    int j = fi - 1;
                    while (j >= 0 && !boundary[j])
                    {
                        if (kinds[j] != 0 && names[j].Length > 0) parts.Add(names[j]);
                        j--;
                    }
                    parts.Reverse();
                    string block = NormMatch(string.Join(" ", parts.ToArray()));
                    if (block.Length < 6) continue;
                    for (int k = 0; k < turns.Count; k++)
                    {
                        if (used[k]) continue;
                        string tp = NormMatch(turns[k].FinalText);
                        if (tp.Length < 6) continue;
                        int cmpLen = Math.Min(14, Math.Min(block.Length, tp.Length));
                        if (cmpLen < 6) continue;
                        if (string.CompareOrdinal(block, 0, tp, 0, cmpLen) == 0)
                        {
                            used[k] = true;
                            AddCxChip(result, turns[k], xs[fi], ys[fi], hs[fi], rightMax > 0 ? rightMax : xs[fi] + 740.0 * scale);
                            assignedTop.Add(ys[fi]);
                            break;
                        }
                    }
                }
                // 2) ready-to-pair list of still-unmatched footers (top to bottom) and turns (oldest to newest)
                var leftFooters = new List<int>();
                foreach (int fi in footers) if (!assignedTop.Contains(ys[fi])) leftFooters.Add(fi);
                var leftTurns = new List<int>();
                for (int k = 0; k < turns.Count; k++) if (!used[k]) leftTurns.Add(k);
                // 2a) footer HH:mm label vs reply timestamp (tolerance 1 minute)
                foreach (int fi in leftFooters)
                {
                    double cy = ys[fi] + hs[fi] / 2.0;
                    string hhmm = "";
                    for (int j = fi + 1; j < n && j < fi + 40; j++)
                    {
                        if (kinds[j] != 1) continue;
                        if (!Regex.IsMatch(names[j], @"^\d{1,2}:\d{2}$")) continue;
                        if (Math.Abs((ys[j] + hs[j] / 2.0) - cy) <= 10) { hhmm = names[j]; break; }
                    }
                    if (hhmm.Length == 0) continue;
                    int hh, mm; string[] sp = hhmm.Split(':');
                    if (sp.Length != 2 || !int.TryParse(sp[0], out hh) || !int.TryParse(sp[1], out mm)) continue;
                    int matches = 0, mk = -1;
                    for (int q = 0; q < leftTurns.Count; q++)
                    {
                        DateTime rt = turns[leftTurns[q]].EndUtc;
                        if (rt == DateTime.MinValue) continue;
                        DateTime loc = rt.ToLocalTime();
                        int dm = Math.Abs((loc.Hour * 60 + loc.Minute) - (hh * 60 + mm));
                        if (dm <= 1 || dm >= 1439) { matches++; mk = q; }
                    }
                    if (matches == 1)
                    {
                        AddCxChip(result, turns[leftTurns[mk]], xs[fi], ys[fi], hs[fi], rightMax > 0 ? rightMax : xs[fi] + 740.0 * scale);
                        assignedTop.Add(ys[fi]);
                        leftTurns.RemoveAt(mk);
                    }
                }
                // 2b) remaining: if the number of unmatched on-screen footers equals the unmatched turns, pair by order
                leftFooters.Clear();
                foreach (int fi in footers) if (!assignedTop.Contains(ys[fi])) leftFooters.Add(fi);
                if (leftFooters.Count > 0 && leftFooters.Count == leftTurns.Count)
                {
                    for (int q = 0; q < leftFooters.Count; q++)
                    {
                        int fi = leftFooters[q];
                        AddCxChip(result, turns[leftTurns[q]], xs[fi], ys[fi], hs[fi], rightMax > 0 ? rightMax : xs[fi] + 740.0 * scale);
                    }
                }
            }
            catch (Exception) { }
            return result;
        }
        static void AddCxChip(List<ChipInfo> list, TurnSnap ts, double left, double top, double h, double right)
        {
            var chip = new ChipInfo();
            chip.Turn = ts.Index; chip.RowLeft = left; chip.RowTop = top; chip.RowRight = right; chip.RowH = h;
            list.Add(chip);
        }

        // ---- HTTP to magpie -------------------------------------------------
        static string HttpGet(string url, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET"; req.Timeout = timeoutMs; req.ReadWriteTimeout = timeoutMs; req.Proxy = null;
            req.KeepAlive = false;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (var sr = new StreamReader(s, Encoding.UTF8))
                return sr.ReadToEnd();
        }
        // returns true when the quota / balance text shown in the bar or panel changed
        bool FetchQuotas()
        {
            try
            {
                string txt = HttpGet(BaseUrl + "/v1/magpie/quotas", 2500);
                Dictionary<string, object> d = JsonParser.D(JsonParser.Parse(txt));
                if (d == null) return false;
                List<object> data = JsonParser.A(Get(d, "data"));
                if (data == null) return false;
                var bals = new List<QuotaItem>(); var plans = new List<PlanQuota>();
                DateTime nowLocal = DateTime.Now;
                foreach (object it in data)
                {
                    Dictionary<string, object> a = JsonParser.D(it);
                    if (a == null) continue;
                    string provider = JsonParser.S(a, "provider");
                    string name = JsonParser.S(a, "name"); if (name.Length == 0) name = provider;
                    string kind = JsonParser.S(a, "kind");
                    string bal = JsonParser.S(a, "balance");
                    string err = JsonParser.S(a, "error"); string rerr = JsonParser.S(a, "readError");
                    if (kind == "balance" && bal.Length > 0)
                        bals.Add(new QuotaItem { Name = name, Text = bal, IsBalance = true });
                    // plan / subscription accounts (OpenCode Go, ChatGPT, 豆包工作 ...): one PlanQuota per account with its windows
                    List<object> wins = JsonParser.A(Get(a, "windows"));
                    if (wins != null && wins.Count > 0 && err.Length == 0 && rerr.Length == 0)
                    {
                        var plan = new PlanQuota(); plan.Name = name; plan.Provider = provider;
                        var parts = new List<string>();
                        foreach (object w in wins)
                        {
                            Dictionary<string, object> wd = JsonParser.D(w);
                            if (wd == null) continue;
                            var pw = new PlanWindow();
                            pw.Label = Fmt.LocalizeWindow(JsonParser.S(wd, "name"));
                            pw.Display = JsonParser.S(wd, "display");
                            pw.Used = JsonParser.N(wd, "used");
                            pw.HasRemaining = wd.ContainsKey("remaining") && wd["remaining"] != null;
                            pw.Remaining = pw.HasRemaining ? JsonParser.N(wd, "remaining") : Math.Max(0, 100 - pw.Used);
                            pw.ResetsUtc = Fmt.ParseIso(JsonParser.S(wd, "resetsAt"));
                            pw.ResetLabel = Fmt.ResetLabel(pw.ResetsUtc, nowLocal);
                            bool aside = JsonParser.B(wd, "aside");
                            if (aside && pw.Display.Length == 0) continue;      // helper window, only shown when it has display text
                            if (pw.Display.Length > 0)
                            {
                                pw.Text = (pw.Label.Length > 0 ? pw.Label + " " : "") + pw.Display;
                                pw.Compact = (pw.Label.Length > 0 ? pw.Label + " " : "") + pw.Display;
                            }
                            else if (pw.Label.Length > 0)
                            {
                                pw.Text = pw.Label + " 剩余" + Fmt.Pct(pw.Remaining) + (pw.ResetLabel.Length > 0 ? " · " + pw.ResetLabel : "");
                                pw.Compact = pw.Label + " 剩" + Fmt.Pct(pw.Remaining);
                            }
                            else continue;
                            plan.Windows.Add(pw);
                            parts.Add(pw.Text);
                        }
                        if (plan.Windows.Count == 0) continue;
                        // bar / tray summary: the most constrained numeric window (lowest remaining; tie -> nearest reset)
                        PlanWindow worst = null;
                        foreach (PlanWindow pw in plan.Windows)
                        {
                            if (pw.Display.Length > 0) continue;
                            if (worst == null) { worst = pw; continue; }
                            if (pw.Remaining < worst.Remaining - 0.001) worst = pw;
                            else if (Math.Abs(pw.Remaining - worst.Remaining) <= 0.001 && pw.ResetsUtc != DateTime.MinValue && (worst.ResetsUtc == DateTime.MinValue || pw.ResetsUtc < worst.ResetsUtc)) worst = pw;
                        }
                        plan.Compact = worst != null ? worst.Compact : plan.Windows[0].Compact;
                        plan.BarRemaining = worst != null ? worst.Remaining : plan.Windows[0].Remaining;
                        plan.FullLine = name + "  " + string.Join(" · ", parts.ToArray());
                        plans.Add(plan);
                    }
                }
                var qsb = new StringBuilder();
                foreach (QuotaItem b in bals) qsb.Append(b.Name).Append('=').Append(b.Text).Append('|');
                foreach (PlanQuota p in plans) qsb.Append(p.Name).Append(':').Append(p.FullLine).Append(':').Append(p.Compact).Append(':').Append((int)Math.Round(p.BarRemaining)).Append('|');
                string qsig = qsb.ToString();
                if (qsig == lastQuotaSig) return false;
                lock (netLock) { gBalances = bals; gPlans = plans; }
                lastQuotaSig = qsig;
                return true;
            }
            catch (Exception) { return false; }
        }

        // ---- network thread -------------------------------------------------
        void NetLoop()
        {
            while (!stopped)
            {
                try { NetTick(); } catch (Exception) { }
                try { netWake.WaitOne(120); } catch (Exception) { Thread.Sleep(300); }
            }
        }
        void SignalNetChanged()
        {
            try { wake.Set(); } catch (Exception) { }
        }
        void NetTick()
        {
            DateTime now = DateTime.UtcNow;
            // 1) quotas / balance (every 4s)
            if ((now - lastQuotaFetch).TotalSeconds >= 4)
            {
                lastQuotaFetch = now;
                try { if (FetchQuotas()) SignalNetChanged(); } catch (Exception) { }
            }
            string app = pubApp;
            // 2) Claude Desktop usage rows
            if (app != "codex")
            {
                if ((now - lastGlobalFetch).TotalSeconds >= 90)
                {
                    lastGlobalFetch = now;
                    try
                    {
                        double tot;
                        List<RowInfo> rows = FetchRowsPage("claude-desktop", null, 100, 0, out tot);
                        bool any = false;
                        lock (netLock) { foreach (RowInfo r in rows) if (Remember(r)) any = true; }
                        if (any) SignalNetChanged();
                    }
                    catch (Exception) { }
                }
                string sid = pubClaudeSid ?? "";
                if (sid.Length > 0)
                {
                    if (sid != netClaudeSid)
                    {
                        netClaudeSid = sid; netClaudeLoaded = false;
                        netClaudeRows = new List<RowInfo>(); netClaudeSeen.Clear();
                        lastSidFetch = DateTime.MinValue;
                    }
                    bool full = !netClaudeLoaded;
                    if (full || (now - lastSidFetch).TotalSeconds >= 4)
                    {
                        lastSidFetch = now;
                        try { RefreshClaudeRows(sid, full); } catch (Exception) { }
                    }
                }
            }
            // 3) Codex Desktop usage rows (only while Codex is the app the widget is docked to)
            if (app == "codex")
            {
                string sid = pubCodexSid ?? "";
                if (sid.Length > 0)
                {
                    if (sid != netCodexSid)
                    {
                        netCodexSid = sid; netCodexLoaded = false; netCodexSeen.Clear();
                        lastCodexFetch = DateTime.MinValue;
                    }
                    bool full = !netCodexLoaded;
                    if (full || (now - lastCodexFetch).TotalSeconds >= 4)
                    {
                        lastCodexFetch = now;
                        try { RefreshCodexRows(sid, full); } catch (Exception) { }
                    }
                }
            }
        }
        static string RowKey(RowInfo r)
        {
            return r.RouteId.ToString("R", CultureInfo.InvariantCulture) + "|" + r.T + "|" + r.Provider + "|" + r.Host + "|" + r.Kind + "|" + r.ResponseId
                + "|" + r.Cost.ToString("R", CultureInfo.InvariantCulture) + "|" + r.Ms.ToString("R", CultureInfo.InvariantCulture);
        }
        // full load: every row of the session (newest first pages, capped); refresh: only rows above the newest known
        // row, so the 4-second poll stays tiny even for long sessions
        void RefreshClaudeRows(string sid, bool full)
        {
            var added = new List<RowInfo>(); var keys = new HashSet<string>();
            bool ok = true;
            try
            {
                if (full)
                {
                    int offset = 0, pages = 0;
                    while (added.Count < 2000 && pages++ < 8)
                    {
                        double tot;
                        List<RowInfo> page = FetchRowsPage("claude-desktop", sid, 500, offset, out tot);
                        if (page.Count == 0) break;
                        foreach (RowInfo r in page) { string k = RowKey(r); if (keys.Add(k)) added.Add(r); }
                        offset += page.Count;
                        if (page.Count < 500 || offset >= tot) break;
                    }
                }
                else
                {
                    int offset = 0, pages = 0; bool reachedKnown = false;
                    while (pages++ < 20)
                    {
                        double tot;
                        List<RowInfo> page = FetchRowsPage("claude-desktop", sid, 100, offset, out tot);
                        if (page.Count == 0) break;
                        foreach (RowInfo r in page)
                        {
                            string k = RowKey(r);
                            if (netClaudeSeen.Contains(k)) { reachedKnown = true; break; }
                            if (keys.Add(k)) added.Add(r);
                        }
                        if (reachedKnown) break;
                        offset += page.Count;
                        if (page.Count < 100 || offset >= tot) break;
                    }
                }
            }
            catch (Exception) { ok = false; }
            if (full)
            {
                if (!ok) return;
                netClaudeLoaded = true;
                netClaudeRows = new List<RowInfo>(added);
                netClaudeSeen.Clear();
                foreach (RowInfo r in added) netClaudeSeen.Add(RowKey(r));
                lock (netLock)
                {
                    foreach (RowInfo r in added) Remember(r);
                    if (netClaudeSid == sid) { sidRowsFor = sid; sidRows = netClaudeRows; }
                }
                SignalNetChanged();
                return;
            }
            if (added.Count > 0 && netClaudeSid == sid)
            {
                foreach (RowInfo r in added) netClaudeSeen.Add(RowKey(r));
                var merged = new List<RowInfo>(added.Count + netClaudeRows.Count);
                merged.AddRange(added); merged.AddRange(netClaudeRows);
                netClaudeRows = merged;
                lock (netLock)
                {
                    foreach (RowInfo r in added) Remember(r);
                    if (netClaudeSid == sid) { sidRowsFor = sid; sidRows = netClaudeRows; }
                }
                SignalNetChanged();
            }
        }
        void RefreshCodexRows(string sid, bool full)
        {
            var added = new List<RowInfo>(); var keys = new HashSet<string>();
            bool ok = true;
            try
            {
                if (full)
                {
                    int offset = 0, pages = 0;
                    while (added.Count < 1000 && pages++ < 6)
                    {
                        double tot;
                        List<RowInfo> page = FetchRowsPage("codex", sid, 500, offset, out tot);
                        if (page.Count == 0) break;
                        foreach (RowInfo r in page) { string k = RowKey(r); if (keys.Add(k)) added.Add(r); }
                        offset += page.Count;
                        if (page.Count < 500 || offset >= tot) break;
                    }
                }
                else
                {
                    int offset = 0, pages = 0; bool reachedKnown = false;
                    while (pages++ < 20)
                    {
                        double tot;
                        List<RowInfo> page = FetchRowsPage("codex", sid, 100, offset, out tot);
                        if (page.Count == 0) break;
                        foreach (RowInfo r in page)
                        {
                            string k = RowKey(r);
                            if (netCodexSeen.Contains(k)) { reachedKnown = true; break; }
                            if (keys.Add(k)) added.Add(r);
                        }
                        if (reachedKnown) break;
                        offset += page.Count;
                        if (page.Count < 100 || offset >= tot) break;
                    }
                }
            }
            catch (Exception) { ok = false; }
            if (full)
            {
                if (!ok) return;
                netCodexLoaded = true;
                netCodexSeen.Clear();
                foreach (RowInfo r in added) netCodexSeen.Add(RowKey(r));
            }
            else if (added.Count > 0)
            {
                foreach (RowInfo r in added) netCodexSeen.Add(RowKey(r));
            }
            if (added.Count > 0)
            {
                lock (netLock) { foreach (RowInfo r in added) Remember(r); }
                SignalNetChanged();
            }
        }
        List<RowInfo> FetchRowsPage(string agent, string q, int limit, int offset, out double total)
        {
            var res = new List<RowInfo>(); total = 0;
            string url = BaseUrl + "/v1/magpie/usage/requests?agent=" + Uri.EscapeDataString(agent) + "&limit=" + limit + "&offset=" + offset;
            if (!string.IsNullOrEmpty(q)) url += "&q=" + Uri.EscapeDataString(q);
            string txt = HttpGet(url, 3000);
            Dictionary<string, object> d = JsonParser.D(JsonParser.Parse(txt));
            if (d == null) return res;
            List<object> rows = JsonParser.A(Get(d, "rows"));
            if (rows == null) return res;
            total = JsonParser.N(d, "total");
            foreach (object ro in rows)
            {
                Dictionary<string, object> rd = JsonParser.D(ro);
                if (rd == null) continue;
                var r = new RowInfo();
                r.ResponseId = JsonParser.S(rd, "response_id");
                r.Session = JsonParser.S(rd, "session");
                r.Kind = JsonParser.S(rd, "kind");
                r.Provider = JsonParser.S(rd, "provider");
                r.Host = JsonParser.S(rd, "host");
                r.T = JsonParser.S(rd, "t");
                r.RouteId = JsonParser.N(rd, "route_id");
                r.Cost = JsonParser.N(rd, "cost");
                r.Ms = JsonParser.N(rd, "ms");
                res.Add(r);
            }
            return res;
        }
    }

    // ------------------------------------------------------------------ skin
    static class Skin
    {
        public static readonly SolidColorBrush BarBg = new SolidColorBrush();
        public static readonly SolidColorBrush BarHover = new SolidColorBrush();
        public static readonly SolidColorBrush BarBorder = new SolidColorBrush();
        public static readonly SolidColorBrush PanelBg = new SolidColorBrush();
        public static readonly SolidColorBrush PanelBorder = new SolidColorBrush();
        public static readonly SolidColorBrush Text = new SolidColorBrush();
        public static readonly SolidColorBrush Sub = new SolidColorBrush();
        public static readonly SolidColorBrush Muted = new SolidColorBrush();
        public static readonly SolidColorBrush Green = new SolidColorBrush();
        public static readonly SolidColorBrush Blue = new SolidColorBrush();
        public static readonly SolidColorBrush Hover = new SolidColorBrush();
        public static readonly SolidColorBrush RowBg = new SolidColorBrush();
        public static readonly SolidColorBrush Hair = new SolidColorBrush();
        public static readonly SolidColorBrush ChipBg = new SolidColorBrush();
        public static readonly SolidColorBrush ChipBorder = new SolidColorBrush();
        public static readonly SolidColorBrush BalanceBg = new SolidColorBrush();
        public static readonly SolidColorBrush BalanceBorder = new SolidColorBrush();
        public static readonly SolidColorBrush SegIn = new SolidColorBrush();
        public static readonly SolidColorBrush SegCache = new SolidColorBrush();
        public static readonly SolidColorBrush SegOut = new SolidColorBrush();
        // v1.3.0 floating bar: soft gradient surface, quota progress track, level colours
        public static readonly LinearGradientBrush BarGrad = new LinearGradientBrush();
        public static readonly LinearGradientBrush BarGradHover = new LinearGradientBrush();
        public static readonly SolidColorBrush Track = new SolidColorBrush();
        public static readonly SolidColorBrush ProgGood = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
        public static readonly SolidColorBrush ProgWarn = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
        public static readonly SolidColorBrush ProgLow = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));

        static Color C(uint a, uint r, uint g, uint b) { return Color.FromArgb((byte)a, (byte)r, (byte)g, (byte)b); }
        public static void Apply(bool light)
        {
            if (light)
            {
                BarBg.Color = C(0xF6, 0xEE, 0xF3, 0xF9); BarHover.Color = C(0xF8, 0xE0, 0xEA, 0xF6); BarBorder.Color = C(0xFF, 0xC3, 0xD2, 0xE2);
                PanelBg.Color = C(0xFF, 0xFF, 0xFF, 0xFF); PanelBorder.Color = C(0xFF, 0xD2, 0xDB, 0xE6);
                Text.Color = C(0xFF, 0x1E, 0x29, 0x3B); Sub.Color = C(0xFF, 0x5B, 0x6B, 0x7F); Muted.Color = C(0xFF, 0x8A, 0x98, 0xA8);
                Green.Color = C(0xFF, 0x0A, 0x7A, 0x47); Blue.Color = C(0xFF, 0x1D, 0x4E, 0xD8);
                Hover.Color = C(0xFF, 0xDD, 0xE8, 0xF5); RowBg.Color = C(0xFF, 0xF5, 0xF8, 0xFB); Hair.Color = C(0xFF, 0xE2, 0xE8, 0xF0);
                ChipBg.Color = C(0xFF, 0xF3, 0xF6, 0xFA); ChipBorder.Color = C(0xFF, 0xDE, 0xE6, 0xEE);
                BalanceBg.Color = C(0xFF, 0xE9, 0xF6, 0xEE); BalanceBorder.Color = C(0xFF, 0xC3, 0xE3, 0xD0);
                SegIn.Color = C(0xFF, 0x5B, 0x93, 0xF0); SegCache.Color = C(0xFF, 0xC2, 0xD5, 0xEA); SegOut.Color = C(0xFF, 0x34, 0xB2, 0x7B);
                Track.Color = C(0xFF, 0xD9, 0xE3, 0xF0);
                BarGrad.StartPoint = new Point(0, 0); BarGrad.EndPoint = new Point(1, 0); BarGrad.GradientStops.Clear();
                BarGrad.GradientStops.Add(new GradientStop(C(0xFF, 0xFF, 0xFF, 0xFF), 0)); BarGrad.GradientStops.Add(new GradientStop(C(0xFF, 0xEC, 0xF3, 0xFC), 1));
                BarGradHover.StartPoint = new Point(0, 0); BarGradHover.EndPoint = new Point(1, 0); BarGradHover.GradientStops.Clear();
                BarGradHover.GradientStops.Add(new GradientStop(C(0xFF, 0xFF, 0xFF, 0xFF), 0)); BarGradHover.GradientStops.Add(new GradientStop(C(0xFF, 0xDF, 0xEB, 0xFA), 1));
            }
            else
            {
                BarBg.Color = C(0xF2, 0x1E, 0x23, 0x2B); BarHover.Color = C(0xF2, 0x2B, 0x35, 0x42); BarBorder.Color = C(0xFF, 0x3A, 0x45, 0x53);
                PanelBg.Color = C(0xFF, 0x16, 0x1A, 0x20); PanelBorder.Color = C(0xFF, 0x36, 0x42, 0x52);
                Text.Color = C(0xFF, 0xE6, 0xED, 0xF3); Sub.Color = C(0xFF, 0x9A, 0xA7, 0xB8); Muted.Color = C(0xFF, 0x6B, 0x7A, 0x8D);
                Green.Color = C(0xFF, 0x4C, 0xC3, 0x8A); Blue.Color = C(0xFF, 0x60, 0xA5, 0xFA);
                Hover.Color = C(0xFF, 0x2B, 0x35, 0x42); RowBg.Color = C(0xFF, 0x1E, 0x25, 0x30); Hair.Color = C(0xFF, 0x2C, 0x36, 0x44);
                ChipBg.Color = C(0xFF, 0x23, 0x2A, 0x33); ChipBorder.Color = C(0xFF, 0x35, 0x40, 0x4E);
                BalanceBg.Color = C(0xFF, 0x14, 0x28, 0x1E); BalanceBorder.Color = C(0xFF, 0x22, 0x45, 0x33);
                SegIn.Color = C(0xFF, 0x4C, 0x86, 0xE8); SegCache.Color = C(0xFF, 0x3A, 0x4C, 0x62); SegOut.Color = C(0xFF, 0x2E, 0xA8, 0x72);
                Track.Color = C(0xFF, 0x33, 0x40, 0x4F);
                BarGrad.StartPoint = new Point(0, 0); BarGrad.EndPoint = new Point(1, 0); BarGrad.GradientStops.Clear();
                BarGrad.GradientStops.Add(new GradientStop(C(0xFF, 0x22, 0x29, 0x35), 0)); BarGrad.GradientStops.Add(new GradientStop(C(0xFF, 0x1A, 0x20, 0x29), 1));
                BarGradHover.StartPoint = new Point(0, 0); BarGradHover.EndPoint = new Point(1, 0); BarGradHover.GradientStops.Clear();
                BarGradHover.GradientStops.Add(new GradientStop(C(0xFF, 0x2B, 0x35, 0x45), 0)); BarGradHover.GradientStops.Add(new GradientStop(C(0xFF, 0x21, 0x29, 0x36), 1));
            }
        }
        public static bool IsLightTheme()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k == null) return true;
                    object v = k.GetValue("AppsUseLightTheme");
                    if (v == null) return true;
                    return Convert.ToInt32(v) != 0;
                }
            }
            catch (Exception) { return true; }
        }
    }

    // ------------------------------------------------------------------ UI controller
    class Controller
    {
        // layout constants in DIPs (CSS-like px at 96 dpi, scaled by the Claude window's DPI)
        // v1.3.0 bar: wider, taller pill (680x30) with larger type; it never grows wider than the input box
        const double BAR_W = 680, BAR_H = 30, PANEL_W = 540, PANEL_H = 480, GAP = 6;
        const double BAR_W_BELOW = 300, BAR_H_BELOW = 24;   // compact bar when docked below the input box (current turn only, fits its content)
        const double BAR_BELOW_LEFT = 158;       // below-dock x offset from the input box's left edge: clear of 无文件夹 / 本地 on the left and the model label on the right
        const double BAR_FONT_BELOW = 11.0, BAR_FONT_LABEL_BELOW = 9.6, BAR_FONT_CARET_BELOW = 8.6;
        const double BAR_PAD = 13, BAR_PAD_BELOW = 9;        // left/right inner padding of the bar
        const double BAR_SEP_M = 11, BAR_SEP_M_BELOW = 7;    // spacing around the group separator
        const double BAR_DOT_M = 5, BAR_DOT_M_BELOW = 4;     // spacing around the "·" dot and label gap
        const double BAR_W_COLLAPSED = 152;      // max width of the collapsed pill (it hugs its content: speed + restore icon)
        const double SIDEBAR_W = 288;
        // positioning: by default the bar floats just ABOVE the chat input box, left-aligned with it;
        // the tray menu can move it just BELOW the input box instead (barBelow).
        const double BAR_ABOVE_GAP = 6;          // gap between the bar and the top edge of the input box (CSS px)
        const double BAR_BELOW_GAP = 6;          // gap between the bar and the bottom edge of the input box when moved below (CSS px)
        const double COMPOSER_W_FALLBACK = 767;  // input box width / height / bottom gap used when UI Automation has no rect yet
        const double COMPOSER_H_FALLBACK = 44, COMPOSER_BOTTOM_GAP = 46;
        const double BAR_FONT = 12.0, BAR_FONT_LABEL = 10.6, BAR_FONT_PLAN = 11.4, BAR_FONT_CARET = 9.5;

        readonly Application app;
        readonly Action<Snapshot> sink;
        DataEngine engine;
        DispatcherTimer posTimer;
        WF.NotifyIcon tray;
        Drawing.Icon trayIconOwned;
        WF.ToolStripMenuItem miWidgetToggle; bool widgetHidden = false;   // tray menu: 关闭/打开悬浮窗
        WF.ToolStripMenuItem miBarPos;
        bool barBelow = false;              // tray menu: 把悬浮条移到聊天框下方 (default: above the input box)
        bool appWindowOk;                   // the docked app window is on screen (not minimized / hidden)
        string trayTip = "";
        string barSig = "";
        Viewbox barViewbox;                 // wraps barPanel (padding changes between above / below dock)
        double belowFitCss;                 // content-hugging width of the compact below-dock bar (CSS px)
        double collapsedFitCss;             // content-hugging width of the collapsed speed pill (CSS px)
        double barFontVal = BAR_FONT, barFontLbl = BAR_FONT_LABEL, barFontCaret = BAR_FONT_CARET;
        double barSepM = BAR_SEP_M, barDotM = BAR_DOT_M;

        Window win; IntPtr hwnd = IntPtr.Zero, claudeHwnd = IntPtr.Zero;
        string activeApp = "claude";        // which app the widget is docked to: "claude" (Claude Desktop) or "codex" (ChatGPT app / Codex Desktop)
        int srOrig = 0; bool srChanged = false;
        Window chipsWin; IntPtr chipsHwnd = IntPtr.Zero, chipsOwner = IntPtr.Zero;
        Canvas chipsLayer; string chipsSig = "";
        int chipsLastX, chipsLastY, chipsLastW, chipsLastH;
        bool expanded;
        bool collapsed;                     // bar collapsed via its » icon: compact pill showing only the token speed
        Snapshot lastSnap;
        long lastDetailsVersion = -1;
        readonly List<TurnRowUi> rows = new List<TurnRowUi>();
        int lastX, lastY, lastW, lastH; IntPtr lastOwner = IntPtr.Zero;
        DateTime lastThemeCheck = DateTime.MinValue; bool lastLight;

        // UI elements
        Border barBorder, panel;
        StackPanel rootBox;
        StackPanel barPanel, turnsPanel;
        ScrollViewer turnsScroll;
        TextBlock hdrTitle, hdrSid, balValue, balMeta, compText, secHint;
        StackPanel plansPanel;
        StackPanel stripHead;
        readonly TextBlock[] tileVal = new TextBlock[4];
        readonly TextBlock[] tileSub = new TextBlock[4];

        readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Segoe UI, Arial");

        public Controller(Application app)
        {
            this.app = app;
            sink = OnSnapshotFromEngine;
            lastLight = Skin.IsLightTheme();
            Skin.Apply(lastLight);
        }
        public void Start()
        {
            if (DataEngine.Trace) DataEngine.TraceLog("start: ctor done");
            barBelow = LoadBarBelow();
            if (Environment.GetEnvironmentVariable("CLAUDESTATS_BELOW") == "1") barBelow = true;   // test hook: start below (not persisted)
            if (Environment.GetEnvironmentVariable("CLAUDESTATS_COLLAPSED") == "1") collapsed = true;   // test hook: start as the compact speed pill
            // Electron apps (ChatGPT / Codex Desktop) only publish their UI Automation tree while the Windows
            // "screen reader" flag is on: turn it on for the lifetime of the widget (restored on exit).
            try { srOrig = Native.GetScreenReader(); if (srOrig == 0) { Native.SetScreenReader(1); srChanged = true; } } catch (Exception) { }
            if (DataEngine.Trace) DataEngine.TraceLog("start: screenreader done");
            engine = new DataEngine(sink);
            engine.Start();
            if (DataEngine.Trace) DataEngine.TraceLog("start: engine started");
            posTimer = new DispatcherTimer(DispatcherPriority.Background);
            posTimer.Interval = TimeSpan.FromMilliseconds(200);
            posTimer.Tick += delegate { OnPosTick(); };
            posTimer.Start();
            // create + show the floating bar first; the tray icon is built right after the first frame so the
            // startup path stays as short as possible
            OnPosTick();
            if (DataEngine.Trace) DataEngine.TraceLog("start: first postick done");
            app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
            {
                if (tray == null) CreateTray();
                if (DataEngine.Trace) DataEngine.TraceLog("start: tray done");
            }));
        }
        void OnSnapshotFromEngine(Snapshot snap)
        {
            app.Dispatcher.BeginInvoke(new Action(delegate { ApplySnapshot(snap); }));
        }
        void ApplySnapshot(Snapshot s)
        {
            lastSnap = s;
            UpdateTray(s);
            if (win == null) return;
            UpdateBar(s);
            if (s.DetailsVersion != lastDetailsVersion) UpdateDetails(s);
            else RefreshRows(s);
            UpdateChips(s);
            UpdateVisibility();    // show only on a chat page (composer present), hide on settings etc.
            if (win.IsVisible) Reposition(false);     // snap to the composer rect right away once UIA delivers it
        }

        // The floating bar / panel / reply chips are shown only while the docked app window displays a chat
        // page: the window must be available (not minimized) and UI Automation must have found its composer.
        // Pages without a chat input box (Settings, etc.) keep the widget hidden.
        bool WantShowFloating()
        {
            return !widgetHidden && appWindowOk && lastSnap != null && lastSnap.ChatPage;
        }
        void UpdateVisibility()
        {
            if (win == null) return;
            if (WantShowFloating())
            {
                if (!win.IsVisible) { win.Show(); lastW = -1; if (engine != null) engine.RequestRefresh(); }
                if (chipsWin != null && !chipsWin.IsVisible) { chipsWin.Show(); chipsLastW = -1; OrderChipsBelowBar(); }
            }
            else
            {
                if (win.IsVisible) win.Hide();
                if (chipsWin != null && chipsWin.IsVisible) chipsWin.Hide();
            }
        }

        // ---- tray (taskbar notification-area icon) ------------------------------
        static Drawing.Drawing2D.GraphicsPath RoundedRect(Drawing.Rectangle r, int radius)
        {
            var p = new Drawing.Drawing2D.GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
        Drawing.Icon BuildTrayIcon()
        {
            try
            {
                const int S = 32;
                using (var bmp = new Drawing.Bitmap(S, S, Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (var g = Drawing.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Drawing.Color.Transparent);
                    var rect = new Drawing.Rectangle(1, 1, S - 2, S - 2);
                    using (Drawing.Drawing2D.GraphicsPath path = RoundedRect(rect, 9))
                    using (var lg = new Drawing.Drawing2D.LinearGradientBrush(rect, Drawing.Color.FromArgb(255, 37, 99, 235), Drawing.Color.FromArgb(255, 10, 122, 71), 50f))
                        g.FillPath(lg, path);
                    using (var f = new Drawing.Font("Microsoft YaHei UI", 16f, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel))
                    using (var sf = new Drawing.StringFormat())
                    {
                        sf.Alignment = Drawing.StringAlignment.Center;
                        sf.LineAlignment = Drawing.StringAlignment.Center;
                        g.DrawString("¥", f, Drawing.Brushes.White, new Drawing.RectangleF(0, -1, S, S), sf);
                    }
                    IntPtr h = bmp.GetHicon();
                    try
                    {
                        using (Drawing.Icon tmp = Drawing.Icon.FromHandle(h)) trayIconOwned = (Drawing.Icon)tmp.Clone();
                    }
                    finally { Native.DestroyIcon(h); }
                    return trayIconOwned;
                }
            }
            catch (Exception) { return Drawing.SystemIcons.Application; }
        }
        void CreateTray()
        {
            tray = new WF.NotifyIcon();
            tray.Icon = BuildTrayIcon();
            tray.Text = "ClaudeStats · 余额与 Token 统计";
            var menu = new WF.ContextMenuStrip();
            miWidgetToggle = new WF.ToolStripMenuItem("关闭悬浮窗");
            miWidgetToggle.Click += delegate { app.Dispatcher.BeginInvoke(new Action(delegate { ToggleWidgetVisible(); })); };
            miBarPos = new WF.ToolStripMenuItem(barBelow ? "悬浮条移回上方" : "悬浮条移到下方");
            miBarPos.Click += delegate { app.Dispatcher.BeginInvoke(new Action(delegate { ToggleBarPosition(); })); };
            var miToggle = new WF.ToolStripMenuItem("展开 / 收起详情");
            miToggle.Click += delegate { app.Dispatcher.BeginInvoke(new Action(delegate { ToggleExpand(); })); };
            var miCopy = new WF.ToolStripMenuItem("复制统计摘要");
            miCopy.Click += delegate { app.Dispatcher.BeginInvoke(new Action(delegate { CopySummary(); })); };
            var miExit = new WF.ToolStripMenuItem("退出 ClaudeStats");
            miExit.Click += delegate { app.Dispatcher.BeginInvoke(new Action(delegate { ExitApp(); })); };
            menu.Items.Add(miWidgetToggle);
            menu.Items.Add(miBarPos);
            menu.Items.Add(miToggle);
            menu.Items.Add(miCopy);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(miExit);
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object sender, WF.MouseEventArgs e)
            {
                if (e.Button == WF.MouseButtons.Left) app.Dispatcher.BeginInvoke(new Action(delegate { ToggleExpand(); }));
            };
            tray.Visible = true;
        }
        // tray menu: 关闭悬浮窗 / 打开悬浮窗 — hides or re-shows the floating bar + panel (+ reply chips);
        // the tray icon itself stays so it can be switched back on (left-click falls back to doing the same while hidden).
        void ToggleWidgetVisible()
        {
            widgetHidden = !widgetHidden;
            if (miWidgetToggle != null) miWidgetToggle.Text = widgetHidden ? "打开悬浮窗" : "关闭悬浮窗";
            if (widgetHidden)
            {
                appWindowOk = false;
                if (chipsWin != null && chipsWin.IsVisible) chipsWin.Hide();
                if (win != null && win.IsVisible) win.Hide();
                claudeHwnd = IntPtr.Zero;
                if (engine != null) { engine.AppHwnd = IntPtr.Zero; }
            }
            else
            {
                lastW = -1; chipsLastW = -1; chipsSig = "";
                OnPosTick();
                if (engine != null) engine.RequestRefresh();
            }
        }
        // tray menu: 把悬浮条移到聊天框下方 / 移回聊天框上方 — toggles the bar's anchor between the top edge
        // and the bottom edge of the chat input box; the details panel always opens upward from the bar.
        // The choice is kept in HKCU\Software\ClaudeStats (BarBelow) so it survives restarts.
        const string RegKey = @"Software\ClaudeStats";
        static bool LoadBarBelow()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegKey))
                {
                    if (k == null) return false;
                    object v = k.GetValue("BarBelow");
                    return v != null && Convert.ToInt32(v) != 0;
                }
            }
            catch (Exception) { return false; }
        }
        static void SaveBarBelow(bool below)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RegKey))
                {
                    if (k != null) k.SetValue("BarBelow", below ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch (Exception) { }
        }
        void ToggleBarPosition()
        {
            barBelow = !barBelow;
            SaveBarBelow(barBelow);
            if (miBarPos != null) miBarPos.Text = barBelow ? "悬浮条移回上方" : "悬浮条移到下方";
            barSig = "";                     // rebuild the bar: the plan segment is hidden below / shown above
            UpdateBar(lastSnap);
            lastW = -1;
            Reposition(true);
        }
        void UpdateTray(Snapshot s)
        {
            if (tray == null || s == null) return;
            string bal = "—";
            if (s.Balances != null && s.Balances.Count > 0)
            {
                var parts = new List<string>();
                foreach (QuotaItem b in s.Balances) parts.Add(Fmt.MoneyLabel(b.Text));
                bal = string.Join("/", parts.ToArray());
            }
            PlanQuota barPlan = PlanForBar(s);
            bool hasBal = s.Balances != null && s.Balances.Count > 0;
            string tip = hasBal ? "余额 " + bal : "";
            if (barPlan != null)
            {
                if (tip.Length > 0) tip += " | ";
                tip += "套餐 " + barPlan.Compact;
            }
            if (tip.Length == 0) { tip = "余额 —"; }
            if (s.HasSession)
            {
                tip += " | 会话 " + Fmt.Tok(s.TotalTok) + " token·" + Fmt.Money(s.TotalCost);
                if (s.Running && s.RunningTurn != null)
                {
                    tip += " · 本轮 " + Fmt.Dur(s.RunningTurn.DurationSec);
                }
                else if (s.Turns.Count > 0)
                {
                    TurnSnap lt = s.Turns[s.Turns.Count - 1];
                    tip += " · 末轮 " + Fmt.Dur(lt.DurationSec);
                }
            }
            else tip += " | 无活动会话";
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            if (tip != trayTip)
            {
                trayTip = tip;
                try { tray.Text = tip; } catch (Exception) { }
            }
        }
        void CopySummary()
        {
            Snapshot s = lastSnap;
            if (s == null) return;
            var sb = new StringBuilder();
            sb.AppendLine("ClaudeStats 统计摘要（" + DateTime.Now.ToString("HH:mm:ss") + "）");
            if (!string.IsNullOrEmpty(s.Title)) sb.AppendLine("会话：" + s.Title + (string.IsNullOrEmpty(s.Sid) ? "" : "（" + s.Sid.Substring(0, Math.Min(8, s.Sid.Length)) + "）"));
            var bal = new StringBuilder();
            if (s.Balances != null) foreach (QuotaItem b in s.Balances) { if (bal.Length > 0) bal.Append(" · "); bal.Append(Fmt.MoneyLabel(b.Text) + (string.IsNullOrEmpty(b.Name) ? "" : "（" + b.Name + "）")); }
            sb.AppendLine("余额：" + (bal.Length > 0 ? bal.ToString() : "—"));
            if (s.Plans != null && s.Plans.Count > 0)
            {
                var pl = new List<string>();
                foreach (PlanQuota p in s.Plans) pl.Add(p.FullLine);
                sb.AppendLine("套餐额度：" + string.Join(" · ", pl.ToArray()));
            }
            if (s.HasSession)
            {
                sb.AppendLine("会话合计：" + Fmt.Tok(s.TotalTok) + " token · 花费 " + Fmt.Money(s.TotalCost) + " · " + s.TotalReqs + " 次请求 · 用时 " + Fmt.Dur(s.TotalDurationSec) + " · 共 " + s.Turns.Count + " 段");
                sb.AppendLine("明细：输入 " + Fmt.Tok(s.TotalIn) + " · 缓存读 " + Fmt.Tok(s.TotalCacheRead) + " · 缓存写 " + Fmt.Tok(s.TotalCacheWrite) + " · 输出 " + Fmt.Tok(s.TotalOut));
                foreach (TurnSnap ts in s.Turns)
                {
                    sb.AppendLine("#" + ts.Index + " " + ts.Start.ToLocalTime().ToString("HH:mm:ss") + " · " + (ts.Running ? "进行中 " : "") + Fmt.Dur(ts.DurationSec)
                        + " · " + Fmt.Tok(ts.TotalTok) + " token · " + Fmt.SpeedTok(ts.Out, ts.ApiMs, ts.DurationSec, ts.Running) + " · " + Fmt.Money(ts.Cost)
                        + " · 输入 " + Fmt.Tok(ts.In) + " / 缓存读 " + Fmt.Tok(ts.CacheRead) + " / 输出 " + Fmt.Tok(ts.Out) + " · " + ts.Reqs + " 次请求"
                        + (string.IsNullOrEmpty(ts.Prompt) ? "" : " · " + ts.Prompt));
                }
            }
            else sb.AppendLine(s.App == "codex" ? "当前没有活动的 Codex 会话" : "当前没有活动的 Claude Desktop 会话");
            try { WF.Clipboard.SetText(sb.ToString()); } catch (Exception) { }
        }
        void ExitApp()
        {
            try { if (engine != null) engine.Stop(); } catch (Exception) { }
            try { if (srChanged) { Native.SetScreenReader(srOrig); srChanged = false; } } catch (Exception) { }
            try { if (tray != null) { tray.Visible = false; tray.Dispose(); } } catch (Exception) { }
            try { if (trayIconOwned != null) trayIconOwned.Dispose(); } catch (Exception) { }
            app.Shutdown();
        }

        // ---- window lifecycle ---------------------------------------------------
        static IntPtr FindClaudeWindow()
        {
            IntPtr best = IntPtr.Zero; long bestArea = 0;
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                if (pid == 0 || !IsClaudePid(pid)) return true;
                var cls = new StringBuilder(64); Native.GetClassName(h, cls, 64);
                if (cls.ToString() != "Chrome_WidgetWin_1") return true;
                var title = new StringBuilder(128); Native.GetWindowText(h, title, 128);
                if (title.Length == 0) return true;
                Native.RECT r; if (!Native.GetWindowRect(h, out r)) return true;
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea) { bestArea = area; best = h; }
                return true;
            }, IntPtr.Zero);
            return best;
        }
        static readonly Dictionary<uint, bool> pidIsClaude = new Dictionary<uint, bool>();
        static bool IsClaudePid(uint pid)
        {
            bool v;
            if (pidIsClaude.TryGetValue(pid, out v)) return v;
            try
            {
                using (Process p = Process.GetProcessById((int)pid)) v = p.ProcessName.ToLowerInvariant().StartsWith("claude");
            }
            catch (Exception) { v = false; }
            if (pidIsClaude.Count > 300) pidIsClaude.Clear();
            pidIsClaude[pid] = v;
            return v;
        }
        // Codex Desktop lives in the ChatGPT desktop app (process "ChatGPT", window title "ChatGPT")
        static IntPtr FindCodexWindow()
        {
            IntPtr best = IntPtr.Zero; long bestArea = 0;
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                if (pid == 0 || !IsChatGptPid(pid)) return true;
                var cls = new StringBuilder(64); Native.GetClassName(h, cls, 64);
                if (cls.ToString() != "Chrome_WidgetWin_1") return true;
                var title = new StringBuilder(128); Native.GetWindowText(h, title, 128);
                if (title.Length == 0) return true;
                Native.RECT r; if (!Native.GetWindowRect(h, out r)) return true;
                if (r.Right - r.Left < 400 || r.Bottom - r.Top < 300) return true;
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea) { bestArea = area; best = h; }
                return true;
            }, IntPtr.Zero);
            return best;
        }
        static readonly Dictionary<uint, bool> pidIsChatGpt = new Dictionary<uint, bool>();
        static bool IsChatGptPid(uint pid)
        {
            bool v;
            if (pidIsChatGpt.TryGetValue(pid, out v)) return v;
            try
            {
                using (Process p = Process.GetProcessById((int)pid)) v = p.ProcessName.ToLowerInvariant() == "chatgpt";
            }
            catch (Exception) { v = false; }
            if (pidIsChatGpt.Count > 300) pidIsChatGpt.Clear();
            pidIsChatGpt[pid] = v;
            return v;
        }

        void OnPosTick()
        {
            // theme follows Windows app mode / Claude light-dark appearance
            if ((DateTime.UtcNow - lastThemeCheck).TotalSeconds >= 2)
            {
                lastThemeCheck = DateTime.UtcNow;
                bool light = Skin.IsLightTheme();
                if (light != lastLight)
                {
                    lastLight = light; Skin.Apply(light);
                    if (win != null && lastSnap != null) { barSig = ""; UpdateBar(lastSnap); lastDetailsVersion = -1; UpdateDetails(lastSnap); }
                    chipsSig = "";
                    if (lastSnap != null) UpdateChips(lastSnap);
                }
            }
            // floating window switched off via the tray menu: keep the bar/panel/chips hidden (tray icon stays)
            if (widgetHidden)
            {
                appWindowOk = false;
                if (win != null && win.IsVisible) win.Hide();
                if (chipsWin != null && chipsWin.IsVisible) chipsWin.Hide();
                claudeHwnd = IntPtr.Zero;
                if (engine != null) { engine.AppHwnd = IntPtr.Zero; }
                return;
            }
            // both supported apps: Claude Desktop and Codex Desktop (ChatGPT app, Codex mode)
            IntPtr cc = FindClaudeWindow();
            IntPtr cw = FindCodexWindow();
            bool ccOk = cc != IntPtr.Zero && Native.IsWindow(cc) && Native.IsWindowVisible(cc) && !Native.IsIconic(cc);
            bool cwOk = cw != IntPtr.Zero && Native.IsWindow(cw) && Native.IsWindowVisible(cw) && !Native.IsIconic(cw);
            if (!ccOk && !cwOk)
            {
                appWindowOk = false;
                if (win != null && win.IsVisible) win.Hide();
                if (chipsWin != null && chipsWin.IsVisible) chipsWin.Hide();
                claudeHwnd = IntPtr.Zero;
                if (engine != null) { engine.AppHwnd = IntPtr.Zero; }
                return;
            }
            appWindowOk = true;
            // dock to the app that is in front; when neither is focused (our own widget, tray, other apps) keep the last one
            IntPtr fg = Native.GetForegroundWindow();
            string want = activeApp;
            if (ccOk && fg == cc) want = "claude";
            else if (cwOk && fg == cw) want = "codex";
            else if (want == "claude" && !ccOk) want = "codex";
            else if (want == "codex" && !cwOk) want = "claude";
            if (claudeHwnd == IntPtr.Zero) want = ccOk && !cwOk ? "claude" : (cwOk ? "codex" : want);
            bool appSwitched = want != activeApp;
            if (appSwitched) { activeApp = want; lastW = -1; chipsSig = ""; }
            IntPtr c = activeApp == "codex" ? cw : cc;
            bool attachedChanged = claudeHwnd != c;
            claudeHwnd = c;
            if (engine != null)
            {
                engine.AppHwnd = c; engine.ActiveApp = activeApp;
                // the app just launched / focus moved between Claude and Codex: refresh the snapshot right away
                if (appSwitched || attachedChanged) engine.RequestRefresh();
            }
            if (win == null) CreateWindow();
            if (win == null) return;
            if (lastOwner != c) { lastOwner = c; Native.SetWindowLongPtr(hwnd, Native.GWLP_HWNDPARENT, c); lastW = -1; }

            // click-through overlay that carries the per-reply usage chips (Claude Desktop and Codex Desktop)
            if (chipsWin == null) CreateChipsWindow();
            if (chipsWin != null && chipsHwnd != IntPtr.Zero && chipsOwner != c)
            {
                chipsOwner = c;
                Native.SetWindowLongPtr(chipsHwnd, Native.GWLP_HWNDPARENT, c);
                chipsLastW = -1;
            }
            // show the bar + chips only on a chat page (the snapshot's ChatPage flag comes from the engine)
            UpdateVisibility();
            if (win.IsVisible) Reposition(false);
            if (chipsWin != null && chipsWin.IsVisible) { OrderChipsBelowBar(); RepositionChips(c); }
        }

        TextBlock T(string text, double size, Brush fg)
        {
            var tb = new TextBlock();
            tb.Text = text; tb.FontSize = size; tb.Foreground = fg; tb.FontFamily = UiFont;
            tb.VerticalAlignment = VerticalAlignment.Center;
            TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Display);
            return tb;
        }

        void CreateWindow()
        {
            if (DataEngine.Trace) DataEngine.TraceLog("CreateWindow: begin");
            rows.Clear();
            var w = new Window();
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = true;
            w.Background = Brushes.Transparent;
            w.ShowInTaskbar = false;
            w.ShowActivated = false;
            w.ResizeMode = ResizeMode.NoResize;
            w.Topmost = false;
            w.SizeToContent = SizeToContent.Manual;
            w.Title = "ClaudeStats";
            w.Left = -20000; w.Top = -20000;
            w.Width = BAR_W; w.Height = BAR_H;
            if (DataEngine.Trace) DataEngine.TraceLog("CreateWindow: window object");

            // --- the bar (the details panel above it is built lazily by EnsurePanel on the first expand,
            //     so the floating bar appears as fast as possible at startup)
            barBorder = new Border();
            barBorder.CornerRadius = new CornerRadius(BAR_H / 2);
            barBorder.BorderThickness = new Thickness(1);
            barBorder.BorderBrush = Skin.BarBorder;
            barBorder.Background = Skin.BarGrad;
            barBorder.Height = BAR_H;
            barBorder.Width = BAR_W;
            barBorder.HorizontalAlignment = HorizontalAlignment.Left;
            barBorder.ClipToBounds = true;
            barBorder.Cursor = Cursors.Hand;
            barBorder.MouseEnter += delegate { if (!expanded) barBorder.Background = Skin.BarGradHover; };
            barBorder.MouseLeave += delegate { barBorder.Background = Skin.BarGrad; };
            barBorder.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { ToggleExpand(); e.Handled = true; };

            barPanel = new StackPanel();
            barPanel.Orientation = Orientation.Horizontal;
            barPanel.HorizontalAlignment = HorizontalAlignment.Center;
            barPanel.VerticalAlignment = VerticalAlignment.Center;
            var vb = new Viewbox();
            vb.Stretch = Stretch.Uniform;
            vb.StretchDirection = StretchDirection.DownOnly;
            vb.HorizontalAlignment = HorizontalAlignment.Center;
            vb.VerticalAlignment = VerticalAlignment.Center;
            vb.Margin = new Thickness(BAR_PAD, 0, BAR_PAD, 0);
            vb.Child = barPanel;
            barViewbox = vb;
            barBorder.Child = vb;
            if (DataEngine.Trace) DataEngine.TraceLog("CreateWindow: bar built");

            rootBox = new StackPanel();
            rootBox.Orientation = Orientation.Vertical;
            rootBox.Children.Add(barBorder);

            w.Content = rootBox;
            win = w;
            win.Closed += delegate { win = null; hwnd = IntPtr.Zero; rows.Clear(); panel = null; rootBox = null; barViewbox = null; };
            if (DataEngine.Trace) DataEngine.TraceLog("CreateWindow: content ready");

            win.Show();
            if (DataEngine.Trace) DataEngine.TraceLog("CreateWindow: shown");
            hwnd = new WindowInteropHelper(win).Handle;
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            ex |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
            lastDetailsVersion = -1;
            if (!expanded && Environment.GetEnvironmentVariable("CLAUDESTATS_EXPANDED") == "1") { expanded = true; win.Width = PANEL_W; win.Height = PANEL_H + GAP + BAR_H; lastW = -1; }
            if (lastSnap != null) UpdateBar(lastSnap);
            else UpdateBar(null);
            if (expanded) { EnsurePanel(); panel.Visibility = Visibility.Visible; if (lastSnap != null) UpdateDetails(lastSnap); }
        }

        // details panel above the bar — built on demand the first time the bar is expanded
        void EnsurePanel()
        {
            if (panel != null || rootBox == null) return;
            if (DataEngine.Trace) DataEngine.TraceLog("EnsurePanel: begin");
            panel = new Border();
            panel.CornerRadius = new CornerRadius(14);
            panel.BorderThickness = new Thickness(1);
            panel.BorderBrush = Skin.PanelBorder;
            panel.Background = Skin.PanelBg;
            panel.Padding = new Thickness(16, 12, 16, 10);
            panel.Height = PANEL_H;
            panel.Margin = new Thickness(0, 0, 0, GAP);
            panel.Visibility = Visibility.Collapsed;
            panel.ClipToBounds = true;
            panel.Width = PANEL_W;
            panel.HorizontalAlignment = HorizontalAlignment.Left;

            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                       // 0 header
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                       // 1 balance strip
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                       // 2 stat tiles
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                       // 3 breakdown line
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                       // 4 section header
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 5 turns

            // row 0: header
            var r0 = new DockPanel(); r0.LastChildFill = true; r0.Margin = new Thickness(0, 0, 0, 8);
            hdrSid = T("", 10.5, Skin.Muted); DockPanel.SetDock(hdrSid, Dock.Right); r0.Children.Add(hdrSid);
            hdrTitle = T("任务统计", 14.5, Skin.Text); hdrTitle.FontWeight = FontWeights.SemiBold; hdrTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            r0.Children.Add(hdrTitle);
            Grid.SetRow(r0, 0); g.Children.Add(r0);

            // row 1: balance strip
            var strip = new Border();
            strip.CornerRadius = new CornerRadius(10);
            strip.Background = Skin.BalanceBg;
            strip.BorderBrush = Skin.BalanceBorder;
            strip.BorderThickness = new Thickness(1);
            strip.Padding = new Thickness(12, 6, 12, 7);
            strip.Margin = new Thickness(0, 0, 0, 8);
            var stripRoot = new StackPanel();
            var headRow = new StackPanel(); headRow.Orientation = Orientation.Horizontal; headRow.VerticalAlignment = VerticalAlignment.Center;
            stripHead = headRow;
            var balLbl = T("余额", 11.5, Skin.Sub); balLbl.Margin = new Thickness(0, 0, 8, 0); headRow.Children.Add(balLbl);
            balValue = T("—", 17, Skin.Green); balValue.FontWeight = FontWeights.Bold; balValue.VerticalAlignment = VerticalAlignment.Center; headRow.Children.Add(balValue);
            balMeta = T("", 10.5, Skin.Muted); balMeta.Margin = new Thickness(7, 0, 0, 0); balMeta.VerticalAlignment = VerticalAlignment.Bottom; balMeta.Padding = new Thickness(0, 0, 0, 2); headRow.Children.Add(balMeta);
            stripRoot.Children.Add(headRow);
            // plan / subscription quotas (e.g. OpenCode Go: 5小时 / 7天 / 本月) as cards below the balance row
            plansPanel = new StackPanel();
            plansPanel.Margin = new Thickness(0, 2, 0, 0);
            plansPanel.Visibility = Visibility.Collapsed;
            stripRoot.Children.Add(plansPanel);
            strip.Child = stripRoot;
            Grid.SetRow(strip, 1); g.Children.Add(strip);

            // row 2: four stat tiles
            var tiles = new Grid(); tiles.Margin = new Thickness(0, 0, 0, 8);
            for (int ti = 0; ti < 4; ti++)
            {
                tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var tb = new Border();
                tb.CornerRadius = new CornerRadius(9);
                tb.Background = Skin.RowBg;
                tb.Padding = new Thickness(10, 6, 8, 7);
                tb.Margin = new Thickness(ti == 0 ? 0 : 3, 0, ti == 3 ? 0 : 3, 0);
                var tsp = new StackPanel();
                tileVal[ti] = T("—", 14.5, Skin.Text); tileVal[ti].FontWeight = FontWeights.SemiBold; tileVal[ti].TextTrimming = TextTrimming.CharacterEllipsis;
                tileSub[ti] = T("", 10.3, Skin.Muted); tileSub[ti].Margin = new Thickness(0, 1, 0, 0); tileSub[ti].TextTrimming = TextTrimming.CharacterEllipsis;
                tsp.Children.Add(tileVal[ti]); tsp.Children.Add(tileSub[ti]);
                tb.Child = tsp;
                Grid.SetColumn(tb, ti); tiles.Children.Add(tb);
            }
            Grid.SetRow(tiles, 2); g.Children.Add(tiles);

            // row 3: breakdown line
            compText = T("", 10.5, Skin.Muted); compText.Margin = new Thickness(1, 0, 0, 5); compText.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetRow(compText, 3); g.Children.Add(compText);

            // row 4: list header
            var r3 = new DockPanel(); r3.LastChildFill = true; r3.Margin = new Thickness(1, 0, 1, 6);
            secHint = T("", 10.3, Skin.Muted); DockPanel.SetDock(secHint, Dock.Right); r3.Children.Add(secHint);
            var v3 = T("每轮明细", 12, Skin.Sub); v3.FontWeight = FontWeights.SemiBold; r3.Children.Add(v3);
            Grid.SetRow(r3, 4); g.Children.Add(r3);

            // row 5: turns
            turnsPanel = new StackPanel();
            turnsScroll = new ScrollViewer();
            turnsScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            turnsScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            turnsScroll.CanContentScroll = false;
            turnsScroll.Padding = new Thickness(0, 0, 2, 0);
            turnsScroll.Content = turnsPanel;
            Grid.SetRow(turnsScroll, 5); g.Children.Add(turnsScroll);

            panel.Child = g;
            rootBox.Children.Insert(0, panel);
            lastDetailsVersion = -1;
            if (DataEngine.Trace) DataEngine.TraceLog("EnsurePanel: done");
        }

        // the » icon at the right end of the bar collapses it into a compact pill that shows only the token speed;
        // the « icon on that pill (or a click anywhere on the pill) restores the full bar.
        void SetCollapsed(bool value)
        {
            if (win == null || hwnd == IntPtr.Zero || collapsed == value) return;
            collapsed = value;
            if (collapsed && expanded)
            {
                expanded = false;
                if (panel != null) panel.Visibility = Visibility.Collapsed;
                win.Width = BAR_W; win.Height = BAR_H;
            }
            barBorder.Background = Skin.BarGrad;
            barSig = "";
            UpdateBar(lastSnap);
            lastW = -1;
            Reposition(true);
        }

        public void ToggleExpand()
        {
            // floating window is switched off in the tray menu: any "show" gesture (tray left-click, desktop shortcut, 展开/收起详情) turns it back on
            if (widgetHidden) { ToggleWidgetVisible(); return; }
            if (win == null || hwnd == IntPtr.Zero) return;
            if (collapsed) { SetCollapsed(false); return; }   // clicking the compact speed pill restores the full bar
            expanded = !expanded;
            if (expanded)
            {
                if (panel == null) EnsurePanel();
                if (panel != null) panel.Visibility = Visibility.Visible;
                win.Width = PANEL_W; win.Height = PANEL_H + GAP + BAR_H;
                if (lastSnap != null && lastDetailsVersion != lastSnap.DetailsVersion) UpdateDetails(lastSnap);
            }
            else
            {
                if (panel != null) panel.Visibility = Visibility.Collapsed;
                win.Width = BAR_W; win.Height = BAR_H;
            }
            barBorder.Background = Skin.BarGrad;
            if (lastSnap != null) UpdateBar(lastSnap);
            lastW = -1;
            Reposition(true);
        }

        void Reposition(bool force)
        {
            if (win == null || hwnd == IntPtr.Zero || claudeHwnd == IntPtr.Zero) return;
            Native.RECT rc;
            if (!Native.GetVisibleRect(claudeHwnd, out rc)) return;   // visible frame, not the invisible resize borders
            double scale = Native.GetDpiForWindow(claudeHwnd) / 96.0;
            if (scale < 0.5 || scale > 6) scale = 1.0;

            double winW = rc.Right - rc.Left;
            double cssW = winW / scale;
            double sidebarCss = cssW > 900 ? SIDEBAR_W : 0.0;
            double mainLeft = rc.Left + sidebarCss * scale;
            double mainW = winW - sidebarCss * scale;

            // anchor = the chat input box (composer): live rect from UI Automation, else an estimate
            int compL, compT, compB;
            double compWcss;
            Snapshot snap = lastSnap;
            if (snap != null && snap.HasComposer)
            {
                compL = snap.CompL; compT = snap.CompT; compB = snap.CompB; compWcss = Math.Max(200.0, (snap.CompR - snap.CompL) / scale);
            }
            else
            {
                // fallback estimates when UI Automation has not produced a composer rect yet
                double fbW = activeApp == "codex" ? 712 : COMPOSER_W_FALLBACK;
                double fbH = activeApp == "codex" ? 40 : COMPOSER_H_FALLBACK;
                double fbGap = activeApp == "codex" ? 58 : COMPOSER_BOTTOM_GAP;
                compWcss = Math.Min(fbW, mainW / scale - 60);
                compL = (int)Math.Round(mainLeft + mainW / 2.0 - compWcss * scale / 2.0);
                compT = (int)Math.Round(rc.Bottom - (fbGap + fbH) * scale);
                compB = (int)Math.Round(rc.Bottom - fbGap * scale);
            }

            // the bar is 680 CSS wide but never wider than the input box; docked below it hugs its (shorter,
            // plan-less) content up to BAR_W_BELOW and uses the compact BAR_H_BELOW height; the panel keeps 540
            // (shrinks with the chat column); collapsed it shrinks to a compact pill (only the token speed)
            double barHcss = barBelow ? BAR_H_BELOW : BAR_H;
            double maxBarCss = barBelow ? Math.Min(BAR_W_BELOW, belowFitCss > 0 ? belowFitCss : BAR_W_BELOW) : BAR_W;
            double fullBarCss = barBelow
                ? Math.Max(120.0, Math.Min(maxBarCss, compWcss))
                : Math.Max(240.0, Math.Min(BAR_W, compWcss));
            double barCss = collapsed
                ? Math.Min(fullBarCss, collapsedFitCss > 0 ? collapsedFitCss : BAR_W_COLLAPSED)
                : fullBarCss;
            double panelCss = Math.Min(PANEL_W, Math.Max(barCss, Math.Min(BAR_W, compWcss)));
            double padX = barBelow ? BAR_PAD_BELOW : BAR_PAD;
            if (barViewbox != null && Math.Abs(barViewbox.Margin.Left - padX) > 0.1) barViewbox.Margin = new Thickness(padX, 0, padX, 0);
            // above the input box: left-aligned with it; below the input box: starts past the left footer
            // controls (无文件夹 / 本地) so both those and the right model label stay uncovered
            if (barBorder != null)
            {
                if (Math.Abs(barBorder.Width - barCss) > 0.5) barBorder.Width = barCss;
                if (Math.Abs(barBorder.Height - barHcss) > 0.5) barBorder.Height = barHcss;
                double rad = barHcss / 2;
                if (Math.Abs(barBorder.CornerRadius.TopLeft - rad) > 0.1) barBorder.CornerRadius = new CornerRadius(rad);
                if (barBorder.HorizontalAlignment != HorizontalAlignment.Left) barBorder.HorizontalAlignment = HorizontalAlignment.Left;
            }
            if (panel != null)
            {
                if (Math.Abs(panel.Width - panelCss) > 0.5) panel.Width = panelCss;
                if (panel.HorizontalAlignment != HorizontalAlignment.Left) panel.HorizontalAlignment = HorizontalAlignment.Left;
            }

            int barW = (int)Math.Round(barCss * scale), barH = (int)Math.Round(barHcss * scale);
            int barLeft = barBelow ? compL + (int)Math.Round(BAR_BELOW_LEFT * scale) : compL;
            if (barBelow)
            {
                // never spill past the right edge of the input box
                int maxLeft = compL + (int)Math.Round(compWcss * scale) - barW;
                if (barLeft > maxLeft) barLeft = maxLeft;
            }
            int barTop;
            if (barBelow)
            {
                // vertically centered in the blank band between the bottom edge of the input box and the
                // visible bottom edge of the app window (rc is the DWM frame, so the gap above and below
                // the bar inside the footer row is equal)
                int minTop = compB + (int)Math.Round(BAR_BELOW_GAP * scale);
                int maxTop = rc.Bottom - (int)Math.Round(2 * scale) - barH;
                int centered = compB + (rc.Bottom - compB - barH) / 2;
                barTop = centered;
                if (barTop < minTop) barTop = minTop;
                if (barTop > maxTop) barTop = maxTop;
            }
            else barTop = compT - (int)Math.Round(BAR_ABOVE_GAP * scale) - barH;

            int x, y, w, h;
            if (!expanded || collapsed) { x = barLeft; y = barTop; w = barW; h = barH; }
            else
            {
                w = (int)Math.Round(Math.Max(barCss, panelCss) * scale);
                h = (int)Math.Round((PANEL_H + GAP + barHcss) * scale);
                x = barLeft;                                  // panel and bar share the same left edge
                int minX = rc.Left + (int)Math.Round(8 * scale);
                int maxX = rc.Right - w - (int)Math.Round(8 * scale);
                if (x > maxX) x = maxX;
                if (x < minX) x = minX;
                y = barTop + barH - h;                        // the details panel always opens upward from the bar
                int minY = rc.Top + (int)Math.Round(8 * scale);
                if (y < minY) y = minY;
                if (barBelow)
                {
                    int maxY = rc.Bottom - (int)Math.Round(8 * scale) - h;
                    if (y > maxY) y = maxY;
                }
            }
            if (!force && x == lastX && y == lastY && w == lastW && h == lastH) return;
            lastX = x; lastY = y; lastW = w; lastH = h;
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }

        // ---- per-reply chips (click-through overlay above the chat, below the bar/panel) -------
        void CreateChipsWindow()
        {
            var w = new Window();
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = true;
            w.Background = Brushes.Transparent;
            w.ShowInTaskbar = false;
            w.ShowActivated = false;
            w.ResizeMode = ResizeMode.NoResize;
            w.Topmost = false;
            w.SizeToContent = SizeToContent.Manual;
            w.Title = "ClaudeStatsChips";
            w.Left = -20000; w.Top = -20000;
            w.Width = 400; w.Height = 200;
            chipsLayer = new Canvas();
            chipsLayer.Background = Brushes.Transparent;
            chipsLayer.IsHitTestVisible = false;
            chipsLayer.ClipToBounds = true;
            w.Content = chipsLayer;
            chipsWin = w;
            chipsOwner = IntPtr.Zero;
            chipsSig = "";
            w.Closed += delegate { chipsWin = null; chipsHwnd = IntPtr.Zero; chipsLayer = null; chipsOwner = IntPtr.Zero; chipsSig = ""; };
            w.Show();
            chipsHwnd = new WindowInteropHelper(w).Handle;
            long ex = Native.GetWindowLongPtr(chipsHwnd, Native.GWL_EXSTYLE).ToInt64();
            ex |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
            Native.SetWindowLongPtr(chipsHwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
            chipsLastW = -1;
        }
        void OrderChipsBelowBar()
        {
            if (chipsHwnd == IntPtr.Zero || hwnd == IntPtr.Zero) return;
            Native.SetWindowPos(chipsHwnd, hwnd, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        void RepositionChips(IntPtr c)
        {
            if (chipsWin == null || chipsHwnd == IntPtr.Zero) return;
            Native.RECT rc;
            if (!Native.GetWindowRect(c, out rc)) return;
            int x = rc.Left, y = rc.Top, w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
            if (x == chipsLastX && y == chipsLastY && w == chipsLastW && h == chipsLastH) return;
            chipsLastX = x; chipsLastY = y; chipsLastW = w; chipsLastH = h;
            Native.SetWindowPos(chipsHwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }
        void UpdateChips(Snapshot s)
        {
            if (chipsWin == null || chipsLayer == null || claudeHwnd == IntPtr.Zero) return;
            if (s == null) return;
            var sb = new StringBuilder();
            sb.Append(s.DetailsVersion);
            foreach (ChipInfo ci in s.Chips) sb.Append('|').Append(ci.Turn).Append(',').Append((long)Math.Round(ci.RowTop)).Append(',').Append((long)Math.Round(ci.RowRight)).Append(',').Append((long)Math.Round(ci.RowH));
            string sig = sb.ToString();
            if (sig == chipsSig) return;
            chipsSig = sig;

            Native.RECT rc;
            if (!Native.GetWindowRect(claudeHwnd, out rc)) return;
            double scale = Native.GetDpiForWindow(claudeHwnd) / 96.0;
            if (scale < 0.5 || scale > 6) scale = 1.0;
            var byIndex = new Dictionary<int, TurnSnap>();
            foreach (TurnSnap ts in s.Turns) byIndex[ts.Index] = ts;

            chipsLayer.Children.Clear();
            foreach (ChipInfo ci in s.Chips)
            {
                TurnSnap ts;
                if (!byIndex.TryGetValue(ci.Turn, out ts)) continue;
                Border box = BuildChip(ts);
                Canvas.SetRight(box, (rc.Right - ci.RowRight) / scale);
                Canvas.SetTop(box, (ci.RowTop + ci.RowH / 2.0 - rc.Top) / scale - 11.0);
                chipsLayer.Children.Add(box);
            }
        }
        Border BuildChip(TurnSnap ts)
        {
            var b = new Border();
            b.CornerRadius = new CornerRadius(11);
            b.Height = 22;
            b.Padding = new Thickness(7, 0, 10, 0);
            b.Background = Skin.ChipBg;
            b.BorderBrush = Skin.ChipBorder;
            b.BorderThickness = new Thickness(1);
            b.IsHitTestVisible = false;
            var cp = new StackPanel(); cp.Orientation = Orientation.Horizontal; cp.VerticalAlignment = VerticalAlignment.Center;
            var accent = new Shapes.Rectangle(); accent.Width = 3; accent.Height = 12; accent.RadiusX = 1.5; accent.RadiusY = 1.5; accent.Fill = Skin.Blue; accent.Margin = new Thickness(0, 0, 7, 0); accent.VerticalAlignment = VerticalAlignment.Center;
            cp.Children.Add(accent);
            var tb = new TextBlock();
            tb.FontFamily = UiFont; tb.FontSize = 10.6; tb.VerticalAlignment = VerticalAlignment.Center;
            TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Display);
            AddRun(tb.Inlines, Fmt.Tok(ts.TotalTok) + " token", Skin.Text, true);
            AddRun(tb.Inlines, "  ·  ", Skin.Muted, false);
            AddRun(tb.Inlines, Fmt.Dur(ts.DurationSec), Skin.Sub, true);
            AddRun(tb.Inlines, "  ·  ", Skin.Muted, false);
            AddRun(tb.Inlines, Fmt.SpeedTok(ts.Out, ts.ApiMs, ts.DurationSec, ts.Running), Skin.Blue, true);
            AddRun(tb.Inlines, "  ·  ", Skin.Muted, false);
            AddRun(tb.Inlines, Fmt.Money(ts.Cost), Skin.Green, true);
            cp.Children.Add(tb);
            b.Child = cp;
            return b;
        }

        // ---- bar rendering (v1.3.0 redesign) -------------------------------------
        // one-line pill, 680x30, three groups separated by hairlines, reading order:
        //   [● 本轮 1565.2万 token · 13分53秒 · 46.7 token/秒] │ [会话 1.2亿 token · 0.845元] │ [▰▰▰ OpenCode Go 5小时 剩96%] ▾
        // live turn first (what is happening now), then the session total, then quota (balance / plan with a tiny
        // remaining-% progress bar that turns amber <=30% and red <=10%).
        void BarLabel(string text, Brush fg)
        {
            TextBlock tb = T(text, barFontLbl, fg); tb.Margin = new Thickness(0, 0, barDotM, 0);
            barPanel.Children.Add(tb);
        }
        void BarValue(string text, Brush fg, bool bold)
        {
            TextBlock tb = T(text, barFontVal, fg); if (bold) tb.FontWeight = FontWeights.SemiBold;
            barPanel.Children.Add(tb);
        }
        void BarDot()
        {
            TextBlock d = T("·", barFontLbl, Skin.Muted); d.Margin = new Thickness(barDotM, 0, barDotM, 0);
            barPanel.Children.Add(d);
        }
        void BarSep()
        {
            var r = new Shapes.Rectangle();
            r.Width = 1; r.Height = barBelow ? 12 : 15; r.Fill = Skin.Hair; r.Margin = new Thickness(barSepM, 0, barSepM, 0);
            r.VerticalAlignment = VerticalAlignment.Center;
            barPanel.Children.Add(r);
        }
        // plan shown in the bar / tray: OpenCode Go first, else the first plan account
        static PlanQuota PlanForBar(Snapshot s)
        {
            if (s == null || s.Plans == null || s.Plans.Count == 0) return null;
            foreach (PlanQuota p in s.Plans) if (string.Equals(p.Provider, "opencode-go", StringComparison.OrdinalIgnoreCase)) return p;
            return s.Plans[0];
        }
        // token speed shown by the collapsed pill: live turn while generating, else the last turn
        static string CollapsedSpeed(Snapshot s)
        {
            if (s == null || !s.HasSession) return "—";
            if (s.Running && s.RunningTurn != null) return Fmt.SpeedTok(s.RunningTurn.Out, s.RunningTurn.ApiMs, s.RunningTurn.DurationSec, true);
            if (s.Turns.Count > 0)
            {
                TurnSnap lt = s.Turns[s.Turns.Count - 1];
                return Fmt.SpeedTok(lt.Out, lt.ApiMs, lt.DurationSec, false);   // same figure as the full bar's 末轮 speed
            }
            return "—";
        }
        // small round icon button at the end of the bar: » collapses the bar to the speed-only pill, « restores it
        FrameworkElement BarIcon(bool restore)
        {
            var btn = new Border();
            btn.Width = 20; btn.Height = 20; btn.CornerRadius = new CornerRadius(10);
            btn.Background = Brushes.Transparent;
            btn.VerticalAlignment = VerticalAlignment.Center;
            btn.Cursor = Cursors.Hand;
            var path = new Shapes.Path();
            path.Data = Geometry.Parse(restore
                ? "M 7.6,1.9 L 4.0,5.5 L 7.6,9.1 M 4.0,1.9 L 0.4,5.5 L 4.0,9.1"
                : "M 1.2,1.9 L 4.8,5.5 L 1.2,9.1 M 4.8,1.9 L 8.4,5.5 L 4.8,9.1");
            path.Stroke = Skin.Sub; path.StrokeThickness = 1.5;
            path.StrokeStartLineCap = PenLineCap.Round; path.StrokeEndLineCap = PenLineCap.Round; path.StrokeLineJoin = PenLineJoin.Round;
            path.HorizontalAlignment = HorizontalAlignment.Center; path.VerticalAlignment = VerticalAlignment.Center;
            btn.Child = path;
            btn.MouseEnter += delegate { btn.Background = Skin.Hover; };
            btn.MouseLeave += delegate { btn.Background = Brushes.Transparent; };
            btn.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                SetCollapsed(!collapsed);
                e.Handled = true;    // keep the click from reaching the bar's own expand/collapse-details handler
            };
            return btn;
        }
        // what the bar currently shows; rebuilding the WPF elements is skipped when nothing changed
        string BarSignature(Snapshot s)
        {
            var sb = new StringBuilder();
            if (collapsed) return sb.Append("C|").Append(CollapsedSpeed(s)).ToString();
            sb.Append('F').Append(expanded ? '1' : '0');
            bool hasSession = s != null && s.HasSession;
            bool hasBal = s != null && s.Balances != null && s.Balances.Count > 0;
            PlanQuota barPlan = PlanForBar(s);
            // docked below the chat box the bar stays short: only the current/last turn segment is shown —
            // the session total, balance and plan name/month-remaining segments are hidden (the details panel
            // and the tray tooltip still show them)
            sb.Append('|').Append(barBelow ? 'b' : 'a');
            sb.Append('|').Append(hasSession ? '1' : '0');
            if (hasSession)
            {
                if (s.Running && s.RunningTurn != null)
                {
                    TurnSnap t = s.RunningTurn;
                    sb.Append("|R,").Append(Fmt.Tok(t.TotalTok)).Append(',').Append(Fmt.Dur(t.DurationSec)).Append(',').Append(Fmt.SpeedTok(t.Out, t.ApiMs, t.DurationSec, true));
                }
                else if (s.Turns.Count > 0)
                {
                    TurnSnap lt = s.Turns[s.Turns.Count - 1];
                    sb.Append("|L,").Append(Fmt.Tok(lt.TotalTok)).Append(',').Append(Fmt.Dur(lt.DurationSec)).Append(',').Append(Fmt.SpeedTok(lt.Out, lt.ApiMs, lt.DurationSec, false));
                }
                else sb.Append("|N");
            }
            if (barBelow) return sb.ToString();
            if (hasSession) sb.Append("|S,").Append(Fmt.Tok(s.TotalTok)).Append(',').Append(Fmt.Money(s.TotalCost));
            if (hasBal)
            {
                sb.Append("|B,");
                foreach (QuotaItem b in s.Balances) sb.Append(Fmt.MoneyLabel(b.Text)).Append('/');
            }
            if (barPlan != null) sb.Append("|P,").Append(barPlan.Name).Append(',').Append(barPlan.Compact).Append(',').Append((int)Math.Round(barPlan.BarRemaining));
            return sb.ToString();
        }
        void UpdateBar(Snapshot s)
        {
            if (barPanel == null) return;
            string sig = BarSignature(s);
            if (sig == barSig) return;
            barSig = sig;
            // below the chat box the bar uses a compact style: smaller type, tighter spacing, less padding
            barFontVal = barBelow ? BAR_FONT_BELOW : BAR_FONT;
            barFontLbl = barBelow ? BAR_FONT_LABEL_BELOW : BAR_FONT_LABEL;
            barFontCaret = barBelow ? BAR_FONT_CARET_BELOW : BAR_FONT_CARET;
            barSepM = barBelow ? BAR_SEP_M_BELOW : BAR_SEP_M;
            barDotM = barBelow ? BAR_DOT_M_BELOW : BAR_DOT_M;
            barPanel.Children.Clear();
            if (collapsed)
            {
                // collapsed pill: token speed only, plus the « icon that brings the full bar back
                TextBlock sp = T(CollapsedSpeed(s), barFontVal, Skin.Blue);
                sp.FontWeight = FontWeights.SemiBold; sp.Margin = new Thickness(0, 0, 4, 0);
                barPanel.Children.Add(sp);
                barPanel.Children.Add(BarIcon(true));
                // hug the content (speed text + restore icon + side padding) instead of a fixed width
                barPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double cnat = barPanel.DesiredSize.Width;
                double cpad = barBelow ? BAR_PAD_BELOW : BAR_PAD;
                if (double.IsNaN(cnat) || double.IsInfinity(cnat) || cnat <= 0) cnat = BAR_W_COLLAPSED - 2 * cpad;
                collapsedFitCss = Math.Max(72.0, Math.Min(BAR_W_COLLAPSED, Math.Ceiling(cnat + 2 * cpad + 1)));
                return;
            }
            bool hasSession = s != null && s.HasSession;
            bool hasBal = s != null && s.Balances != null && s.Balances.Count > 0;
            PlanQuota barPlan = PlanForBar(s);
            // docked below the chat box only the current/last turn segment is shown (no session total / balance / plan)
            if (barBelow) barPlan = null;
            bool first = true;

            // 1) current turn (live) — 本轮 while generating, 末轮 when idle
            if (hasSession)
            {
                if (s.Running && s.RunningTurn != null)
                {
                    var dot = new Shapes.Ellipse(); dot.Width = 7; dot.Height = 7; dot.Fill = Skin.Green; dot.Margin = new Thickness(0, 0, 5, 0); dot.VerticalAlignment = VerticalAlignment.Center;
                    barPanel.Children.Add(dot);
                    BarLabel("本轮", Skin.Green);
                    BarValue(Fmt.Tok(s.RunningTurn.TotalTok) + " token", Skin.Text, true);
                    BarDot(); BarValue(Fmt.Dur(s.RunningTurn.DurationSec), Skin.Text, true);
                    BarDot(); BarValue(Fmt.SpeedTok(s.RunningTurn.Out, s.RunningTurn.ApiMs, s.RunningTurn.DurationSec, true), Skin.Blue, true);
                }
                else if (s.Turns.Count > 0)
                {
                    TurnSnap lt = s.Turns[s.Turns.Count - 1];
                    BarLabel("末轮", Skin.Sub);
                    BarValue(Fmt.Tok(lt.TotalTok) + " token", Skin.Text, true);
                    BarDot(); BarValue(Fmt.Dur(lt.DurationSec), Skin.Text, true);
                    BarDot(); BarValue(Fmt.SpeedTok(lt.Out, lt.ApiMs, lt.DurationSec, false), Skin.Blue, true);
                }
                else
                {
                    BarLabel("本轮", Skin.Sub); BarValue("—", Skin.Text, false);
                }
                first = false;
            }
            else if (barBelow)
            {
                BarLabel("本轮", Skin.Sub); BarValue("—", Skin.Text, false);
                first = false;
            }

            // 2) session total (hidden when docked below the chat box)
            if (!barBelow && (hasSession || hasBal || barPlan != null))
            {
                if (!first) BarSep();
                if (hasSession)
                {
                    BarLabel("会话", Skin.Sub);
                    BarValue(Fmt.Tok(s.TotalTok) + " token", Skin.Text, true);
                    BarDot(); BarValue(Fmt.Money(s.TotalCost), Skin.Green, true);
                }
                else
                {
                    BarLabel("会话", Skin.Sub); BarValue("无活动会话", Skin.Sub, false);
                }
                first = false;
            }

            // 3) quota: balance and/or plan (with a tiny remaining-% progress bar); hidden when docked below
            if (!barBelow && (hasBal || barPlan != null))
            {
                if (!first) BarSep();
                if (hasBal)
                {
                    var parts = new List<string>();
                    foreach (QuotaItem b in s.Balances) parts.Add(Fmt.MoneyLabel(b.Text));
                    BarLabel("余额", Skin.Sub);
                    BarValue(string.Join("/", parts.ToArray()), Skin.Green, true);
                    if (barPlan != null) BarDot();
                }
                if (barPlan != null)
                {
                    double rem = barPlan.BarRemaining; if (rem < 0) rem = 0; if (rem > 100) rem = 100;
                    Brush level = rem <= 10 ? (Brush)Skin.ProgLow : (rem <= 30 ? (Brush)Skin.ProgWarn : (Brush)Skin.ProgGood);
                    var track = new Border();
                    track.Width = 44; track.Height = 6; track.CornerRadius = new CornerRadius(3);
                    track.Background = Skin.Track; track.VerticalAlignment = VerticalAlignment.Center;
                    track.Margin = new Thickness(0, 0, 8, 0); track.ClipToBounds = true;
                    var fill = new Shapes.Rectangle();
                    fill.Width = Math.Max(4.0, 44.0 * rem / 100.0); fill.Height = 6; fill.RadiusX = 3; fill.RadiusY = 3;
                    fill.HorizontalAlignment = HorizontalAlignment.Left; fill.Fill = level;
                    track.Child = fill;
                    barPanel.Children.Add(track);
                    if (!string.IsNullOrEmpty(barPlan.Name))
                    {
                        TextBlock pn = T(barPlan.Name, BAR_FONT_PLAN, Skin.Text); pn.FontWeight = FontWeights.SemiBold; pn.Margin = new Thickness(0, 0, 6, 0);
                        barPanel.Children.Add(pn);
                    }
                    TextBlock pc = T(barPlan.Compact, BAR_FONT, Skin.Blue); pc.FontWeight = FontWeights.SemiBold;
                    if (rem <= 30) pc.Foreground = level;
                    barPanel.Children.Add(pc);
                }
            }

            TextBlock caret = T(expanded ? "▴" : "▾", barFontCaret, Skin.Muted);
            caret.Margin = new Thickness(barBelow ? 7 : 10, 0, 0, 0);
            barPanel.Children.Add(caret);

            // collapse icon » at the right end: shrinks the bar to the speed-only pill
            FrameworkElement collapseBtn = BarIcon(false);
            collapseBtn.Margin = new Thickness(-2, 0, 0, 0);
            barPanel.Children.Add(collapseBtn);

            // below the chat box the bar hugs its content (no fixed-width blank): measure the natural width
            if (barBelow && barPanel != null)
            {
                barPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double nat = barPanel.DesiredSize.Width;
                if (double.IsNaN(nat) || double.IsInfinity(nat) || nat <= 0) nat = BAR_W_BELOW - 2 * BAR_PAD_BELOW;
                belowFitCss = Math.Max(120.0, Math.Min(BAR_W_BELOW, Math.Ceiling(nat + 2 * BAR_PAD_BELOW + 1)));
            }
        }

        // ---- details rendering ----------------------------------------------------
        void AddRun(InlineCollection inl, string text, Brush fg, bool bold)
        {
            var r = new Run(text); r.Foreground = fg;
            if (bold) r.FontWeight = FontWeights.SemiBold;
            inl.Add(r);
        }
        // plan quota card (v1.3.1): header (● name + 套餐额度 tag) + one column per window:
        //   [5小时 ......... 03:08重置]   [7天 ....... 12月28日 08:00重置]   [本月 ...]
        //   [剩余 92%]                    [剩余 97%]                        [剩余 99%]
        //   [▰▰▰▰▰▰▰▰▰▱]                  [▰▰▰▰▰▰▰▰▰▰]                    [▰▰▰▰▰▰▰▰▰▰]
        // every window gets its own cell so label / remaining% / reset time / bar never get clipped.
        static Brush RemainingBrush(double rem)
        {
            if (rem <= 10) return Skin.ProgLow;
            if (rem <= 30) return Skin.ProgWarn;
            return Skin.Green;
        }
        FrameworkElement BuildPlanCard(PlanQuota p)
        {
            var card = new Border();
            card.CornerRadius = new CornerRadius(10);
            card.Background = Skin.PanelBg;
            card.BorderBrush = Skin.BalanceBorder;
            card.BorderThickness = new Thickness(1);
            card.Padding = new Thickness(11, 7, 11, 9);
            card.Margin = new Thickness(0, 5, 0, 0);
            var root = new StackPanel();

            // header: level dot + plan name + tag
            var head = new StackPanel(); head.Orientation = Orientation.Horizontal; head.Margin = new Thickness(0, 0, 0, 6);
            var dot = new Shapes.Ellipse(); dot.Width = 7; dot.Height = 7; dot.Fill = RemainingBrush(p.BarRemaining); dot.Margin = new Thickness(0, 0, 6, 0); dot.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(dot);
            TextBlock nm = T(p.Name, 11.8, Skin.Text); nm.FontWeight = FontWeights.SemiBold; head.Children.Add(nm);
            var tag = new Border(); tag.CornerRadius = new CornerRadius(6); tag.Background = Skin.BarBg; tag.BorderBrush = Skin.BarBorder; tag.BorderThickness = new Thickness(1);
            tag.Padding = new Thickness(5, 0, 5, 1); tag.Margin = new Thickness(8, 0, 0, 0); tag.VerticalAlignment = VerticalAlignment.Center;
            tag.Child = T("套餐额度", 9.2, Skin.Sub); head.Children.Add(tag);
            root.Children.Add(head);

            int n = p.Windows.Count;
            if (n > 0)
            {
                var grid = new Grid();
                for (int j = 0; j < n; j++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int j = 0; j < n; j++)
                {
                    PlanWindow pw = p.Windows[j];
                    var cell = new StackPanel();
                    if (j > 0) cell.Margin = new Thickness(12, 0, 0, 0);
                    Grid.SetColumn(cell, j); grid.Children.Add(cell);

                    // line 1: window label (left) + reset time (right)
                    var top = new DockPanel(); top.LastChildFill = true;
                    TextBlock rst = T(pw.ResetLabel, 9.2, Skin.Muted); rst.HorizontalAlignment = HorizontalAlignment.Right; rst.VerticalAlignment = VerticalAlignment.Center;
                    rst.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(rst, Dock.Right); top.Children.Add(rst);
                    TextBlock lbl = T(pw.Label, 10.6, Skin.Sub); lbl.FontWeight = FontWeights.SemiBold; lbl.TextTrimming = TextTrimming.CharacterEllipsis;
                    top.Children.Add(lbl);
                    cell.Children.Add(top);

                    if (pw.Display.Length > 0)
                    {
                        // non-numeric window (e.g. "582 / 1,700 额度"): show its display text, keep row height aligned
                        TextBlock dv = T(pw.Display, 12.2, Skin.Blue); dv.FontWeight = FontWeights.SemiBold; dv.Margin = new Thickness(0, 3, 0, 0);
                        dv.TextTrimming = TextTrimming.CharacterEllipsis;
                        cell.Children.Add(dv);
                        var spacer = new Border(); spacer.Height = 4; spacer.Margin = new Thickness(0, 5, 0, 0);
                        cell.Children.Add(spacer);
                    }
                    else
                    {
                        double rem = pw.Remaining; if (rem < 0) rem = 0; if (rem > 100) rem = 100;
                        Brush level = RemainingBrush(rem);
                        var pl = new StackPanel(); pl.Orientation = Orientation.Horizontal; pl.Margin = new Thickness(0, 2, 0, 0);
                        TextBlock sl = T("剩余", 10.2, Skin.Sub); sl.VerticalAlignment = VerticalAlignment.Bottom; sl.Margin = new Thickness(0, 0, 3, 2);
                        TextBlock pv = T(Fmt.Pct(rem), 15.5, level); pv.FontWeight = FontWeights.Bold; pv.VerticalAlignment = VerticalAlignment.Center;
                        pl.Children.Add(sl); pl.Children.Add(pv); cell.Children.Add(pl);
                        // thin progress bar: filled part (level colour) + track
                        var track = new Border(); track.Height = 4; track.CornerRadius = new CornerRadius(2); track.Background = Skin.Track; track.ClipToBounds = true;
                        track.Margin = new Thickness(0, 6, 0, 0);
                        var bg = new Grid();
                        bg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(rem, 0.5), GridUnitType.Star) });
                        bg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - rem, 0.5), GridUnitType.Star) });
                        var fill = new Border(); fill.Background = level; fill.CornerRadius = new CornerRadius(2); Grid.SetColumn(fill, 0); bg.Children.Add(fill);
                        var rest = new Border(); Grid.SetColumn(rest, 1); bg.Children.Add(rest);
                        track.Child = bg;
                        cell.Children.Add(track);
                    }
                }
                root.Children.Add(grid);
            }
            card.Child = root;
            return card;
        }
        void UpdateDetails(Snapshot s)
        {
            if (panel == null) return;
            lastDetailsVersion = s.DetailsVersion;

            hdrTitle.Text = string.IsNullOrEmpty(s.Title) ? "任务统计" : "任务统计 · " + s.Title;
            string sidShort = string.IsNullOrEmpty(s.Sid) ? "" : s.Sid.Substring(0, Math.Min(8, s.Sid.Length));
            InlineCollection hi = hdrSid.Inlines; hi.Clear();
            string appTag = s.App == "codex" ? "Codex · " : "";
            if (sidShort.Length > 0) AddRun(hi, appTag + sidShort + "  ", Skin.Muted, false);
            if (s.HasSession && s.Running) AddRun(hi, "● 生成中", Skin.Green, true);
            else if (s.HasSession) AddRun(hi, "已空闲", Skin.Muted, false);

            // balance strip
            if (s.Balances != null && s.Balances.Count > 0)
            {
                balValue.Text = Fmt.MoneyLabel(s.Balances[0].Text);
                balMeta.Text = string.IsNullOrEmpty(s.Balances[0].Name) ? "" : s.Balances[0].Name;
                if (s.Balances.Count > 1)
                {
                    var extra = new List<string>();
                    for (int k = 1; k < s.Balances.Count; k++) extra.Add(Fmt.MoneyLabel(s.Balances[k].Text));
                    balMeta.Text += " 等 " + string.Join(" / ", extra.ToArray());
                }
            }
            else { balValue.Text = "—"; balMeta.Text = ""; }

            // plan / subscription quota cards (OpenCode Go: 5小时 / 7天 / 本月 …) — structured cell layout
            plansPanel.Children.Clear();
            if (s.Plans != null && s.Plans.Count > 0)
            {
                foreach (PlanQuota p in s.Plans) plansPanel.Children.Add(BuildPlanCard(p));
                plansPanel.Visibility = Visibility.Visible;
            }
            else plansPanel.Visibility = Visibility.Collapsed;
            // when only plan quotas exist (no cash balance), let the plan cards lead the green strip
            bool hasBal = s.Balances != null && s.Balances.Count > 0;
            if (stripHead != null) stripHead.Visibility = (!hasBal && s.Plans != null && s.Plans.Count > 0) ? Visibility.Collapsed : Visibility.Visible;

            if (!s.HasSession)
            {
                tileVal[0].Text = "—"; tileSub[0].Text = "token 总量";
                tileVal[1].Text = "—"; tileSub[1].Text = "输出 token";
                tileVal[2].Text = "—"; tileSub[2].Text = "花费";
                tileVal[3].Text = "—"; tileSub[3].Text = "用时";
                compText.Text = s.App == "codex"
                    ? "当前没有活动的 Codex 会话 — 在 Codex 里打开任意对话即可看到统计"
                    : "当前没有活动的 Claude Desktop 会话 — 在 Claude 里打开任意对话即可看到统计";
                secHint.Text = "";
            }
            else
            {
                tileVal[0].Text = Fmt.Tok(s.TotalTok); tileSub[0].Text = "token 总量";
                tileVal[1].Text = Fmt.Tok(s.TotalOut); tileSub[1].Text = "输出 token";
                tileVal[2].Text = Fmt.Money(s.TotalCost); tileSub[2].Text = s.TotalReqs + " 次请求";
                tileVal[3].Text = Fmt.Dur(s.TotalDurationSec); tileSub[3].Text = "共 " + s.Turns.Count + " 段";
                compText.Text = "输入 " + Fmt.Tok(s.TotalIn) + "  ·  缓存读 " + Fmt.Tok(s.TotalCacheRead) + "  ·  缓存写 " + Fmt.Tok(s.TotalCacheWrite)
                              + "  ·  输出 " + Fmt.Tok(s.TotalOut) + "  ·  更新 " + s.UpdatedLocal.ToString("HH:mm:ss");
                secHint.Text = "会话均速 " + Fmt.SpeedTok(s.TotalOut, s.TotalApiMs, s.TotalDurationSec, false) + "  ·  点击统计条收起";
            }

            // per-turn cards (newest first)
            turnsPanel.Children.Clear();
            rows.Clear();
            for (int k = s.Turns.Count - 1; k >= 0; k--)
            {
                TurnSnap ts = s.Turns[k];
                var item = new Border();
                item.CornerRadius = new CornerRadius(10);
                item.Padding = new Thickness(10, 7, 10, 8);
                item.Margin = new Thickness(0, 0, 0, 6);
                item.Background = Skin.RowBg;

                var sp = new StackPanel();

                // line 1: [pill #N]  time  [duration pill]   ...   tokens · money
                var l1 = new DockPanel(); l1.LastChildFill = true;
                TextBlock right = T("", 11.4, Skin.Text); right.FontWeight = FontWeights.SemiBold; right.HorizontalAlignment = HorizontalAlignment.Right;
                DockPanel.SetDock(right, Dock.Right); l1.Children.Add(right);
                var left = new StackPanel(); left.Orientation = Orientation.Horizontal;
                var numPill = new Border(); numPill.CornerRadius = new CornerRadius(6); numPill.Background = Skin.BarBg; numPill.BorderBrush = Skin.BarBorder; numPill.BorderThickness = new Thickness(1); numPill.Padding = new Thickness(6, 0, 6, 1); numPill.VerticalAlignment = VerticalAlignment.Center;
                numPill.Child = T("#" + ts.Index, 10.6, Skin.Sub);
                left.Children.Add(numPill);
                var timeTb = T(ts.Start.ToLocalTime().ToString("HH:mm:ss"), 11, Skin.Sub); timeTb.Margin = new Thickness(8, 0, 8, 0);
                left.Children.Add(timeTb);
                var pill = new Border(); pill.CornerRadius = new CornerRadius(8); pill.BorderThickness = new Thickness(1); pill.Padding = new Thickness(7, 0, 7, 1); pill.VerticalAlignment = VerticalAlignment.Center;
                TextBlock dur = T("", 10.6, Skin.Sub); dur.FontWeight = FontWeights.SemiBold;
                pill.Child = dur;
                left.Children.Add(pill);
                l1.Children.Add(left);
                sp.Children.Add(l1);

                // line 2: metrics (colored key/value runs, wraps)
                TextBlock metrics = T("", 10.5, Skin.Sub); metrics.Margin = new Thickness(0, 5, 0, 0); metrics.TextWrapping = TextWrapping.Wrap;
                sp.Children.Add(metrics);

                // line 3: prompt
                TextBlock l3 = T(ts.Prompt, 10.5, Skin.Muted); l3.Margin = new Thickness(0, 4, 0, 0);
                l3.TextTrimming = TextTrimming.CharacterEllipsis; l3.TextWrapping = TextWrapping.NoWrap;
                sp.Children.Add(l3);

                // line 4: token composition bar (input / cache / output)
                if (ts.TotalTok > 0)
                {
                    var comp = new Grid(); comp.Height = 3;
                    double wIn = Math.Max(ts.In, 0), wCache = Math.Max(ts.CacheRead + ts.CacheWrite, 0), wOut = Math.Max(ts.Out, 0);
                    double tot = wIn + wCache + wOut; if (tot <= 0) tot = 1;
                    if (wIn > 0) { comp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(wIn / tot, GridUnitType.Star) }); var r = new Shapes.Rectangle(); r.Fill = Skin.SegIn; Grid.SetColumn(r, comp.ColumnDefinitions.Count - 1); comp.Children.Add(r); }
                    if (wCache > 0) { comp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(wCache / tot, GridUnitType.Star) }); var r = new Shapes.Rectangle(); r.Fill = Skin.SegCache; Grid.SetColumn(r, comp.ColumnDefinitions.Count - 1); comp.Children.Add(r); }
                    if (wOut > 0) { comp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(wOut / tot, GridUnitType.Star) }); var r = new Shapes.Rectangle(); r.Fill = Skin.SegOut; Grid.SetColumn(r, comp.ColumnDefinitions.Count - 1); comp.Children.Add(r); }
                    var wrap = new Border(); wrap.CornerRadius = new CornerRadius(1.5); wrap.ClipToBounds = true; wrap.Background = Skin.Hair; wrap.Margin = new Thickness(0, 7, 0, 0);
                    wrap.Child = comp;
                    sp.Children.Add(wrap);
                }

                item.Child = sp;
                item.MouseEnter += delegate { item.Background = Skin.Hover; };
                item.MouseLeave += delegate { item.Background = Skin.RowBg; };
                turnsPanel.Children.Add(item);

                var ru = new TurnRowUi();
                ru.Index = ts.Index; ru.Dur = dur; ru.Pill = pill; ru.Right = right; ru.Metrics = metrics; ru.Item = item;
                rows.Add(ru);
                ApplyRow(ru, ts);
            }
            turnsScroll.ScrollToTop();
        }
        class TurnRowUi
        {
            public int Index; public TextBlock Dur, Right, Metrics; public Border Pill, Item; public string Sig = "";
        }
        void ApplyRow(TurnRowUi ru, TurnSnap ts)
        {
            // skip rebuilding the inline runs when nothing shown on this row changed
            string sig = (ts.Running ? "1" : "0") + "|" + Fmt.Dur(ts.DurationSec) + "|" + Fmt.Tok(ts.TotalTok) + "|" + Fmt.Money(ts.Cost) + "|"
                + Fmt.SpeedTok(ts.Out, ts.ApiMs, ts.DurationSec, ts.Running) + "|" + Fmt.Tok(ts.In) + "|" + Fmt.Tok(ts.CacheRead) + "|" + Fmt.Tok(ts.CacheWrite)
                + "|" + Fmt.Tok(ts.Out) + "|" + ts.Reqs + "|" + (ts.ApiMs > 0 ? Fmt.Dur(ts.ApiMs / 1000.0) : "");
            if (sig == ru.Sig) return;
            ru.Sig = sig;
            if (ru.Pill != null)
            {
                ru.Pill.Background = ts.Running ? Skin.BalanceBg : Skin.BarBg;
                ru.Pill.BorderBrush = ts.Running ? Skin.BalanceBorder : Skin.BarBorder;
            }
            ru.Dur.Text = (ts.Running ? "● 进行中 " : "") + Fmt.Dur(ts.DurationSec);
            ru.Dur.Foreground = ts.Running ? Skin.Green : Skin.Sub;

            InlineCollection ri = ru.Right.Inlines; ri.Clear();
            AddRun(ri, Fmt.Tok(ts.TotalTok) + " token", Skin.Text, true);
            AddRun(ri, "  ·  ", Skin.Muted, false);
            AddRun(ri, Fmt.Money(ts.Cost), Skin.Green, true);

            InlineCollection mi = ru.Metrics.Inlines; mi.Clear();
            AddRun(mi, "速度 ", Skin.Muted, false); AddRun(mi, Fmt.SpeedTok(ts.Out, ts.ApiMs, ts.DurationSec, ts.Running), Skin.Blue, true);
            AddRun(mi, "  ·  输入 ", Skin.Muted, false); AddRun(mi, Fmt.Tok(ts.In), Skin.Text, true);
            AddRun(mi, "  ·  缓存读 ", Skin.Muted, false); AddRun(mi, Fmt.Tok(ts.CacheRead), Skin.Text, true);
            if (ts.CacheWrite > 0) { AddRun(mi, "  ·  缓存写 ", Skin.Muted, false); AddRun(mi, Fmt.Tok(ts.CacheWrite), Skin.Text, true); }
            AddRun(mi, "  ·  输出 ", Skin.Muted, false); AddRun(mi, Fmt.Tok(ts.Out), Skin.Text, true);
            AddRun(mi, "  ·  ", Skin.Muted, false); AddRun(mi, ts.Reqs + " 次请求", Skin.Sub, true);
            if (ts.ApiMs > 0) { AddRun(mi, "  ·  接口 ", Skin.Muted, false); AddRun(mi, Fmt.Dur(ts.ApiMs / 1000.0), Skin.Sub, true); }
        }
        void RefreshRows(Snapshot s)
        {
            if (rows.Count != s.Turns.Count) return;
            var map = new Dictionary<int, TurnSnap>();
            foreach (TurnSnap ts in s.Turns) map[ts.Index] = ts;
            foreach (TurnRowUi ru in rows)
            {
                TurnSnap ts; if (map.TryGetValue(ru.Index, out ts)) ApplyRow(ru, ts);
            }
        }
    }

    // ------------------------------------------------------------------ entry
    static class Program
    {
        const string MutexName = "Local\\ClaudeStatsWidget_v1";
        const string ShowEventName = "Local\\ClaudeStatsShow_v1";

        public static readonly Stopwatch Clock = Stopwatch.StartNew();
        [STAThread]
        static void Main()
        {
            if (DataEngine.Trace) DataEngine.TraceLog("main: entry");
            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    // already running (e.g. clicking the desktop shortcut again):
                    // ask the running instance to expand / collapse its details panel
                    for (int i = 0; i < 20; i++)
                    {
                        try
                        {
                            using (EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowEventName)) { ev.Set(); }
                            return;
                        }
                        catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(100); }
                        catch (Exception) { return; }
                    }
                    return;
                }
                EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var controller = new Controller(app);
                controller.Start();
                var waiter = new Thread(delegate()
                {
                    while (true)
                    {
                        try { showEvent.WaitOne(); } catch (Exception) { break; }
                        try { app.Dispatcher.BeginInvoke(new Action(delegate { controller.ToggleExpand(); })); } catch (Exception) { }
                    }
                });
                waiter.IsBackground = true;
                waiter.Start();
                app.Run();
            }
        }
    }
}
