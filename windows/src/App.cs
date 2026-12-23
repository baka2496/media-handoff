// 音樂讓路：工作列右下角的小圖示 + 背景偵測
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MusicYield
{
    public static class Program
    {
        public const string AppName = "音樂讓路";

        public const int AudioPollMs = 10;   // 多久看一次各程式音量
        // Windows 預設計時器約 15.6ms 才跳一次，Sleep(10) 實際會睡 15~31ms；開 1ms 精度才準
        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
        public const int MediaPollMs = 100;  // 多久讀一次媒體播放狀態
        static string baseDir;
        static string settingsPath;
        static Settings settings = new Settings();
        static DateTime settingsStamp = DateTime.MinValue;
        static volatile string status = "啟動中…";
        static volatile bool paused;
        static volatile bool stopping;
        static long loops, goodLoops;   // 偵測迴圈跑了幾次、成功幾次（看有沒有卡住）

        [STAThread]
        public static int Main(string[] args)
        {
            baseDir = AppDomain.CurrentDomain.BaseDirectory;
            settingsPath = Path.Combine(baseDir, "settings.ini");
            bool console = Array.IndexOf(args, "--console") >= 0;
            if (console || Array.IndexOf(args, "--dump") >= 0) {
                // 視窗程式沒有主控台，直接用 UTF-8 寫到標準輸出（給 PowerShell 轉存或除錯用）
                var w = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                w.AutoFlush = true;
                Console.SetOut(w);
            }
            if (Array.IndexOf(args, "--dump") >= 0) return Dump();

            // --auto：工作排程器啟動的；--restart：偵測到自己卡住，重新啟動的
            bool auto = Array.IndexOf(args, "--auto") >= 0, restart = Array.IndexOf(args, "--restart") >= 0;
            if (!console) Log.FilePath = Path.Combine(baseDir, "log.txt");
            if (auto && Guard.UserExitedThisSession()) return 0;
            if (!console && !auto && !restart)
            {
                Mutex other;
                if (Mutex.TryOpenExisting(MutexName, out other))
                {
                    other.Dispose();
                    MessageBox.Show(AppName + " 已經在執行了，請看工作列右下角的圖示。", AppName);
                    return 1;
                }
                Guard.ClearUserExit();
                if (Guard.HandOver()) return 0;
            }

            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created && restart)
                {
                    try { created = mutex.WaitOne(15000); } catch (AbandonedMutexException) { created = true; }
                }
                if (!created) return auto ? 0 : 1;
                if (auto) try { if (Guard.HasOldRunEntry()) Guard.RemoveOldRunEntry(); } catch { }
                AppDomain.CurrentDomain.UnhandledException += delegate(object o, UnhandledExceptionEventArgs e)
                {
                    Log.Write("當掉了：" + e.ExceptionObject);
                    if (!console) Restart();
                };
                LoadSettings(true);
                Log.Write(auto ? "啟動（由工作排程器）" : "啟動");
                UseAllCores();
                var worker = new Thread(Worker);
                worker.IsBackground = true;
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
                if (!console)
                {
                    var watch = new Thread(Watch);
                    watch.IsBackground = true;
                    watch.Start();
                }

                if (console)
                {
                    Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e) { e.Cancel = true; stopping = true; };
                    while (!stopping) Thread.Sleep(200);
                }
                else RunTray();
                stopping = true;
                worker.Join(3000);
                Log.Write("結束");
            }
            return 0;
        }

        const string MutexName = "MusicYield.SingleInstance";

        // 每 5 秒看一次偵測有沒有在前進：停住 1 分鐘、或連續 5 分鐘都出錯，就重新啟動自己
        static void Watch()
        {
            var stuck = new Watchdog(12);
            var failing = new Watchdog(60);
            while (!stopping)
            {
                Thread.Sleep(5000);
                UseAllCores();
                bool isStuck = stuck.Check(Interlocked.Read(ref loops)), isFailing = failing.Check(Interlocked.Read(ref goodLoops));
                if (stopping || (!isStuck && !isFailing)) continue;
                Log.Write(isStuck ? "偵測卡住 1 分鐘，自動重新啟動" : "連續 5 分鐘讀不到聲音狀態，自動重新啟動");
                Restart();
            }
        }

        // 遊戲加速軟體（例如 OMEN Gaming Hub）會把其他程式擠到少數幾個核心，擠滿時反應會忽快忽慢，
        // 而且遊戲關掉後不一定會還原。這裡只解除自己的限制，不動別的程式。
        static void UseAllCores()
        {
            try
            {
                using (var me = Process.GetCurrentProcess())
                {
                    long before = me.ProcessorAffinity.ToInt64();
                    if (!Guard.WidenCores(me)) return;
                    Log.Write("被限制只能用部分 CPU 核心（" + before.ToString("X") + "），已解除");
                }
            }
            catch { }
        }

        static void Restart()
        {
            // 有設定自動恢復就交給工作排程器開回來，沒有就自己開一個新的
            try { if (!Guard.Installed) Process.Start(Application.ExecutablePath, "--restart"); }
            catch (Exception e) { Log.Write("重新啟動失敗：" + e.Message); }
            Process.GetCurrentProcess().Kill();
        }

        static void LoadSettings(bool force)
        {
            try
            {
                if (!File.Exists(settingsPath)) File.WriteAllText(settingsPath, Settings.DefaultFileText, new UTF8Encoding(true));
                var stamp = File.GetLastWriteTimeUtc(settingsPath);
                if (!force && stamp == settingsStamp) return;
                var enabled = settings.Enabled;
                settings = Settings.Parse(File.ReadAllText(settingsPath, Encoding.UTF8));
                if (!force) settings.Enabled = enabled; // 啟用/停用以選單為準
                settingsStamp = stamp;
                if (!force) Log.Write("已重新讀取設定");
            }
            catch (Exception e) { Log.Write("讀取設定失敗：" + e.Message); }
        }

        public static string Friendly(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return "";
            var t = appId;
            int bang = t.LastIndexOf('!'); if (bang >= 0) t = t.Substring(bang + 1);
            int slash = Math.Max(t.LastIndexOf('\\'), t.LastIndexOf('/')); if (slash >= 0) t = t.Substring(slash + 1);
            if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 4);
            if (t.Equals("MSEdge", StringComparison.OrdinalIgnoreCase)) return "Edge";
            if (t.Equals("Microsoft.ZuneMusic", StringComparison.OrdinalIgnoreCase)) return "媒體播放器";
            if (t.StartsWith("Telegram", StringComparison.OrdinalIgnoreCase)) return "Telegram";
            return t;
        }

        // 自動學到的「音樂 → 發聲程式」存在 learned.txt，一行一筆：音樂ID|程式名稱
        static string LearnedPath { get { return Path.Combine(baseDir, "learned.txt"); } }

        static void LoadLearned(Decider d)
        {
            try
            {
                if (!File.Exists(LearnedPath)) return;
                foreach (var line in File.ReadAllLines(LearnedPath, Encoding.UTF8))
                {
                    var t = line.Trim();
                    if (t.Length == 0 || t.StartsWith("#")) continue;
                    int bar = t.LastIndexOf('|');
                    if (bar > 0) d.Learn(t.Substring(0, bar), t.Substring(bar + 1));
                }
            }
            catch (Exception e) { Log.Write("讀取 learned.txt 失敗：" + e.Message); }
        }

        static void SaveLearned(Decider d)
        {
            try
            {
                var sb = new StringBuilder("# 音樂讓路自動學到的：左邊的音樂，聲音其實是右邊的程式發出的。刪掉這行就會忘記。\r\n");
                foreach (var kv in d.Learned)
                    foreach (var p in kv.Value) sb.Append(kv.Key).Append('|').Append(p).Append("\r\n");
                File.WriteAllText(LearnedPath, sb.ToString(), new UTF8Encoding(true));
            }
            catch (Exception e) { Log.Write("儲存 learned.txt 失敗：" + e.Message); }
        }

        static void Worker()
        {
            var audio = new AudioMonitor();
            var media = new MediaControl();
            var decider = new Decider();
            LoadLearned(decider);
            var since = new Dictionary<string, long>();
            int selfPid = Process.GetCurrentProcess().Id;
            var clock = Stopwatch.StartNew();
            long lastSettingsCheck = 0;
            string lastWho = null, lastStatus = null;
            int errors = 0;
            List<MediaInfo> sessions = null;
            long sessionsAt = 0;
            timeBeginPeriod(1);

            while (!stopping)
            {
                try
                {
                    long now = clock.ElapsedMilliseconds;
                    if (now - lastSettingsCheck > 2000) { LoadSettings(false); lastSettingsCheck = now; }
                    var s = settings;

                    // 音量每 20ms 看一次；媒體播放狀態變化較慢，每 100ms 讀一次就好（剛送出指令後馬上重讀）
                    if (sessions == null || now - sessionsAt >= MediaPollMs) { sessions = media.Sessions(); sessionsAt = now; }
                    Decider.UpdatePlayingSince(sessions, since, now);
                    string candidate = Decider.PickMusic(sessions, since, s.MusicApps, decider.Blocked);

                    PausedState ps = PausedState.None;
                    if (decider.PausedId != null)
                    {
                        ps = PausedState.Missing;
                        foreach (var m in sessions) if (m.Id == decider.PausedId) ps = m.Playing ? PausedState.Playing : PausedState.Paused;
                    }
                    string musicId = decider.PausedId != null ? decider.PausedId : candidate;

                    var sources = audio.Snapshot();
                    // 只看名字直接對得上的程式（不算自動學到的）
                    if (Decider.MusicIsHeard(sources, musicId, s, null) && decider.NoteOwnSound(musicId))
                    {
                        Log.Write("更正：" + musicId + " 有自己的聲音，之前自動學到的其他程式不算它的，已忘掉。");
                        SaveLearned(decider);
                    }
                    string who;
                    bool loud = Decider.OtherIsLoud(sources, musicId, s, selfPid, decider.LearnedFor(musicId), out who);
                    if (loud) lastWho = who;

                    int blockedBefore = decider.Blocked.Count;
                    bool heard = Decider.MusicIsHeard(sources, musicId, s, decider.LearnedFor(musicId));
                    // 音樂被我們暫停時，有沒有別的媒體（影片）正在播 → 有就等它停了才接播
                    bool otherMedia = false; string otherMediaName = null;
                    if (decider.PausedId != null)
                        foreach (var m in sessions)
                            if (m.Playing && m.Id != decider.PausedId) { otherMedia = true; otherMediaName = m.Id; break; }
                    var cmd = decider.Tick(now, s, candidate, ps, loud, who, heard, otherMedia);
                    if (decider.JustLearned != null)
                    {
                        var parts = decider.JustLearned.Split('|');
                        Log.Write("學到了：" + parts[1] + " 的聲音就是 " + parts[0] + " 自己的聲音，之後不會再因為它暫停。");
                        SaveLearned(decider);
                        decider.JustLearned = null;
                    }
                    if (decider.Blocked.Count > blockedBefore)
                        Log.Write("停止控制 " + candidate + "：它一接播就又有聲音，可能是辨認錯了音樂是哪個程式。可在設定檔 ignore_processes 加入干擾的程式。");

                    if (cmd.Kind == CommandKind.Pause)
                    {
                        long heardAt = decider.LoudSince, sendAt = clock.ElapsedMilliseconds;
                        bool ok = media.Pause(cmd.SessionId);
                        long doneAt = clock.ElapsedMilliseconds;
                        Log.Write((ok ? "暫停 " : "暫停失敗 ") + cmd.SessionId + "（因為 " + who + " 有聲音；聽到後 " +
                            (sendAt - heardAt) + "ms 送出，暫停指令花 " + (doneAt - sendAt) + "ms，本輪讀狀態花 " + (sendAt - now) + "ms）");
                        if (!ok) decider.Reset();
                        sessions = null;
                    }
                    else if (cmd.Kind == CommandKind.Play)
                    {
                        bool ok = media.Play(cmd.SessionId);
                        Log.Write((ok ? "接播 " : "接播失敗 ") + cmd.SessionId);
                        sessions = null;
                    }

                    string st;
                    if (!s.Enabled) st = "已停用";
                    else if (decider.PausedId != null && decider.HoldingForMedia && otherMediaName != null)
                        st = "已暫停 " + Friendly(decider.PausedId) + "（" + Friendly(otherMediaName) + " 播放中，停了才接播）";
                    else if (decider.PausedId != null) st = "已暫停 " + Friendly(decider.PausedId) + "（" + lastWho + " 有聲音）";
                    else if (candidate != null) st = "正在聽 " + Friendly(candidate) + "，有其他聲音就暫停";
                    else st = "待命中（沒有正在播放的音樂）";
                    paused = decider.PausedId != null;
                    status = st;
                    if (st != lastStatus) { if (lastStatus != null && !st.StartsWith("已暫停")) Log.Write("狀態：" + st); lastStatus = st; }
                    errors = 0;
                    Interlocked.Increment(ref goodLoops);
                }
                catch (Exception e)
                {
                    errors++;
                    if (errors <= 3 || errors % 100 == 0) Log.Write("錯誤：" + e.Message);
                    media.Reset();
                    sessions = null;
                    if (errors > 3) Thread.Sleep(1000);
                }
                Interlocked.Increment(ref loops);
                Thread.Sleep(AudioPollMs);
            }
            timeEndPeriod(1);
            audio.Dispose();
        }

        // ---- 工作列圖示 ----
        static Icon MakeIcon(Color color)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    using (var b = new SolidBrush(color)) g.FillEllipse(b, 1, 1, 30, 30);
                    using (var f = new Font("Segoe UI Symbol", 17, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var w = new SolidBrush(Color.White))
                    {
                        var sf = new StringFormat(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                        g.DrawString("♪", f, w, new RectangleF(0, 1, 32, 32), sf);
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        static void RunTray()
        {
            Application.EnableVisualStyles();
            // 選單或圖示出錯時只寫紀錄，不要跳出錯誤視窗把程式停在那裡
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object o, ThreadExceptionEventArgs e) { Log.Write("圖示錯誤：" + e.Exception.Message); };
            var normal = MakeIcon(Color.FromArgb(37, 99, 235));
            var pausedIcon = MakeIcon(Color.FromArgb(217, 119, 6));
            var offIcon = MakeIcon(Color.FromArgb(120, 120, 120));

            var tray = new NotifyIcon();
            tray.Icon = normal;
            tray.Text = AppName;
            var menu = new ContextMenuStrip();
            var statusItem = new ToolStripMenuItem(status); statusItem.Enabled = false;
            var enabledItem = new ToolStripMenuItem("自動暫停與接播"); enabledItem.CheckOnClick = true; enabledItem.Checked = settings.Enabled;
            enabledItem.CheckedChanged += delegate { settings.Enabled = enabledItem.Checked; Log.Write(enabledItem.Checked ? "使用者啟用" : "使用者停用"); };
            var autoItem = new ToolStripMenuItem("開機自動執行，被關掉會自動恢復"); autoItem.CheckOnClick = true;
            try { autoItem.Checked = Guard.Installed; } catch { }
            autoItem.CheckedChanged += delegate { try { if (autoItem.Checked) Guard.Install(); else Guard.Remove(); } catch (Exception e) { MessageBox.Show("無法設定：" + e.Message, AppName); } };
            var settingsItem = new ToolStripMenuItem("打開設定檔");
            settingsItem.Click += delegate { LoadSettings(false); Process.Start("notepad.exe", "\"" + settingsPath + "\""); };
            var logItem = new ToolStripMenuItem("查看紀錄");
            logItem.Click += delegate { if (File.Exists(Log.FilePath)) Process.Start("notepad.exe", "\"" + Log.FilePath + "\""); };
            var exitItem = new ToolStripMenuItem("結束");
            exitItem.Click += delegate { Guard.NoteUserExit(); tray.Visible = false; Application.Exit(); };
            menu.Items.AddRange(new ToolStripItem[] { statusItem, new ToolStripSeparator(), enabledItem, autoItem, settingsItem, logItem, new ToolStripSeparator(), exitItem });
            tray.ContextMenuStrip = menu;
            // 左鍵點一下也打開選單
            tray.MouseUp += delegate(object o, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                var show = typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (show != null) show.Invoke(tray, null);
            };
            tray.Visible = true;

            var timer = new System.Windows.Forms.Timer();
            timer.Interval = 300;
            timer.Tick += delegate
            {
                var st = status;
                statusItem.Text = st;
                var tip = AppName + "：" + st;
                tray.Text = tip.Length > 63 ? tip.Substring(0, 62) + "…" : tip;
                tray.Icon = !settings.Enabled ? offIcon : (paused ? pausedIcon : normal);
            };
            timer.Start();
            Application.Run();
            timer.Stop();
            tray.Visible = false;
            tray.Dispose();
        }

        // ---- 診斷：列出目前的媒體與發聲程式 ----
        static int Dump()
        {
            var media = new MediaControl();
            Console.WriteLine("媒體工作階段：");
            foreach (var m in media.Sessions()) Console.WriteLine("  " + m.Id + (m.Playing ? "  [播放中]" : "  [未播放]"));
            using (var audio = new AudioMonitor())
            {
                audio.Snapshot(); Thread.Sleep(150);
                Console.WriteLine("發聲中的程式：");
                foreach (var s in audio.Snapshot())
                    Console.WriteLine("  " + (s.IsSystem ? "系統音效" : s.ProcessName) + "  pid=" + s.Pid + "  音量=" + s.Peak.ToString("0.000") +
                        (s.Muted ? "  [靜音]" : "") + (s.PackageFamily.Length > 0 ? "  套件=" + s.PackageFamily : ""));
            }
            return 0;
        }
    }
}
