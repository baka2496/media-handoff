// 音樂讓路：判斷邏輯（不碰系統，方便測試）
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MusicYield
{
    public class Settings
    {
        public bool Enabled = true;
        public int MinSoundMs = 200;        // 其他聲音持續多久才暫停音樂
        public int ResumeAfterMs = 2000;     // 其他聲音安靜多久才接著播
        public float PeakThreshold = 0.01f;  // 音量門檻（0~1），低於這個當作沒聲音
        public bool IncludeSystemSounds = true; // Windows 通知音也算
        public string[] IgnoreProcesses = new string[0];
        public string[] MusicApps = new string[0];

        public const string DefaultFileText =
"# 音樂讓路 設定檔（改完存檔就會生效，不用重開）\r\n" +
"# 其他聲音持續多少毫秒才暫停音樂（1000 = 1 秒）\r\n" +
"min_sound_ms=200\r\n" +
"# 其他聲音安靜多少毫秒後，音樂接著播\r\n" +
"resume_after_ms=2000\r\n" +
"# 音量門檻，0 到 1 之間。數字越小越敏感\r\n" +
"peak_threshold=0.01\r\n" +
"# Windows 通知音、系統提示音也要暫停音樂嗎？true = 要，false = 不要\r\n" +
"include_system_sounds=true\r\n" +
"# 不要理會的程式（程式名稱，用逗號分隔），例如：discord,teams\r\n" +
"ignore_processes=\r\n" +
"# 只把這些當作音樂（留空 = 自動判斷：最先開始播放的那個）。例如：spotify,chrome\r\n" +
"music_apps=\r\n";

        public static Settings Parse(string text)
        {
            var s = new Settings();
            if (text == null) return s;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line.Substring(0, eq).Trim().ToLowerInvariant();
                var val = line.Substring(eq + 1).Trim();
                int i; float f;
                switch (key)
                {
                    case "min_sound_ms": if (int.TryParse(val, out i) && i >= 0) s.MinSoundMs = i; break;
                    case "resume_after_ms": if (int.TryParse(val, out i) && i >= 0) s.ResumeAfterMs = i; break;
                    case "peak_threshold":
                        if (float.TryParse(val, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out f) && f > 0 && f < 1) s.PeakThreshold = f;
                        break;
                    case "include_system_sounds": s.IncludeSystemSounds = ParseBool(val, s.IncludeSystemSounds); break;
                    case "enabled": s.Enabled = ParseBool(val, s.Enabled); break;
                    case "ignore_processes": s.IgnoreProcesses = SplitList(val); break;
                    case "music_apps": s.MusicApps = SplitList(val); break;
                }
            }
            return s;
        }

        static bool ParseBool(string v, bool fallback)
        {
            v = v.ToLowerInvariant();
            if (v == "true" || v == "1" || v == "yes" || v == "是") return true;
            if (v == "false" || v == "0" || v == "no" || v == "否") return false;
            return fallback;
        }

        static string[] SplitList(string v)
        {
            var list = new List<string>();
            foreach (var p in v.Split(new[] { ',', '，', ';' }))
            {
                var t = Names.Normalize(p);
                if (t.Length > 0) list.Add(t);
            }
            return list.ToArray();
        }
    }

    public static class Names
    {
        // 統一大小寫、去掉 .exe
        public static string Normalize(string name)
        {
            if (name == null) return "";
            var n = name.Trim().ToLowerInvariant();
            if (n.EndsWith(".exe")) n = n.Substring(0, n.Length - 4);
            return n;
        }

        // 媒體工作階段的 App ID（例如 Chrome、Spotify.exe、
        // SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify）是不是屬於這個程式
        public static bool SessionMatchesProcess(string appId, string processName, string packageFamily)
        {
            if (string.IsNullOrEmpty(appId)) return false;
            var id = appId.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(packageFamily))
            {
                var fam = packageFamily.ToLowerInvariant();
                if (id == fam || id.StartsWith(fam + "!")) return true;
            }
            var proc = Normalize(processName);
            if (proc.Length == 0) return false;
            // 只取最後一段：路徑的檔名、或 ! 之後的部分
            var tail = id;
            int bang = tail.LastIndexOf('!');
            if (bang >= 0) tail = tail.Substring(bang + 1);
            int slash = Math.Max(tail.LastIndexOf('\\'), tail.LastIndexOf('/'));
            if (slash >= 0) tail = tail.Substring(slash + 1);
            tail = Normalize(tail);
            if (tail == proc) return true;
            // 已知別名
            if (proc == "msedge" && (tail == "msedge" || tail == "microsoftedge")) return true;
            if (proc == "chrome" && tail == "google chrome") return true;
            return false;
        }

        // 使用者在 music_apps 寫的名字有沒有對到這個工作階段
        public static bool MatchesAny(string appId, string[] names)
        {
            if (names == null || appId == null) return false;
            var id = appId.ToLowerInvariant();
            var norm = Normalize(appId);
            foreach (var n in names)
            {
                if (n.Length == 0) continue;
                if (norm == n || id.Contains(n)) return true;
            }
            return false;
        }
    }

    // 目前電腦上的一個發聲來源
    public class SoundSource
    {
        public int Pid;
        public string ProcessName = "";
        public string PackageFamily = "";
        public bool IsSystem;
        public float Peak;
        public bool Muted;
    }

    public class MediaInfo
    {
        public string Id;
        public bool Playing;
        public MediaInfo(string id, bool playing) { Id = id; Playing = playing; }
    }

    public enum PausedState { None, Missing, Playing, Paused }

    public enum CommandKind { None, Pause, Play }

    public struct Command
    {
        public CommandKind Kind;
        public string SessionId;
        public static readonly Command Nothing = new Command();
        public static Command Make(CommandKind k, string id) { var c = new Command(); c.Kind = k; c.SessionId = id; return c; }
    }

    // 判斷什麼時候暫停、什麼時候接播
    public class Decider
    {
        public string PausedId;          // 由我們暫停的音樂
        long pausedAt;
        long loudSince = -1;
        long quietSince = 0;
        bool waitForQuiet;               // 使用者手動繼續播放後，等其他聲音停了才再管
        public readonly HashSet<string> Blocked = new HashSet<string>(); // 偵測到自己跟自己打架的音樂
        readonly Dictionary<string, long> lastPlayAt = new Dictionary<string, long>();
        readonly Dictionary<string, int> loopCount = new Dictionary<string, int>();
        public const int PauseSettleMs = 1500; // 暫停指令送出後，播放狀態變更的緩衝時間

        public bool WaitingForQuiet { get { return waitForQuiet; } }

        // 選出「音樂」：正在播放中、最早開始播的那一個
        public static string PickMusic(List<MediaInfo> sessions, Dictionary<string, long> playingSince, string[] musicApps, HashSet<string> blocked)
        {
            string best = null; long bestAt = long.MaxValue;
            foreach (var m in sessions)
            {
                if (!m.Playing || m.Id == null) continue;
                if (blocked != null && blocked.Contains(m.Id)) continue;
                if (musicApps != null && musicApps.Length > 0 && !Names.MatchesAny(m.Id, musicApps)) continue;
                long at;
                if (!playingSince.TryGetValue(m.Id, out at)) at = long.MaxValue - 1;
                if (at < bestAt) { bestAt = at; best = m.Id; }
            }
            return best;
        }

        // 記錄每個工作階段從什麼時候開始播
        public static void UpdatePlayingSince(List<MediaInfo> sessions, Dictionary<string, long> playingSince, long now)
        {
            var playing = new HashSet<string>();
            foreach (var m in sessions) if (m.Playing && m.Id != null) playing.Add(m.Id);
            foreach (var id in playing) if (!playingSince.ContainsKey(id)) playingSince[id] = now;
            var gone = new List<string>();
            foreach (var id in playingSince.Keys) if (!playing.Contains(id)) gone.Add(id);
            foreach (var id in gone) playingSince.Remove(id);
        }

        // 有沒有「音樂以外」的聲音
        public static bool OtherIsLoud(List<SoundSource> sources, string musicId, Settings s, int selfPid, out string who)
        {
            who = null;
            foreach (var src in sources)
            {
                if (src.Muted || src.Peak < s.PeakThreshold) continue;
                if (src.Pid == selfPid && !src.IsSystem) continue;
                if (src.IsSystem && !s.IncludeSystemSounds) continue;
                var name = Names.Normalize(src.ProcessName);
                if (!src.IsSystem && Array.IndexOf(s.IgnoreProcesses, name) >= 0) continue;
                if (musicId != null && !src.IsSystem && Names.SessionMatchesProcess(musicId, src.ProcessName, src.PackageFamily)) continue;
                who = src.IsSystem ? "系統音效" : (src.ProcessName.Length > 0 ? src.ProcessName : ("程式 " + src.Pid));
                return true;
            }
            return false;
        }

        public void Reset() { PausedId = null; waitForQuiet = false; loudSince = -1; }

        public Command Tick(long now, Settings s, string candidate, PausedState pausedState, bool otherLoud)
        {
            if (otherLoud) { if (loudSince < 0) loudSince = now; quietSince = -1; }
            else { if (quietSince < 0) quietSince = now; loudSince = -1; }
            bool quietLongEnough = !otherLoud && quietSince >= 0 && now - quietSince >= s.ResumeAfterMs;

            if (!s.Enabled)
            {
                waitForQuiet = false;
                if (PausedId != null)
                {
                    var id = PausedId; PausedId = null;
                    if (pausedState == PausedState.Paused) return Command.Make(CommandKind.Play, id);
                }
                return Command.Nothing;
            }

            if (PausedId != null)
            {
                if (pausedState == PausedState.Missing || pausedState == PausedState.None) { PausedId = null; return Command.Nothing; }
                if (pausedState == PausedState.Playing && now - pausedAt > PauseSettleMs)
                {
                    // 使用者自己按了播放：尊重他，等這段其他聲音結束後才再管
                    PausedId = null; waitForQuiet = otherLoud; return Command.Nothing;
                }
                if (quietLongEnough)
                {
                    var id = PausedId; PausedId = null;
                    lastPlayAt[id] = now;
                    return Command.Make(CommandKind.Play, id);
                }
                return Command.Nothing;
            }

            if (waitForQuiet)
            {
                if (quietLongEnough) waitForQuiet = false; else return Command.Nothing;
            }

            if (candidate != null && Blocked.Contains(candidate)) return Command.Nothing;
            if (candidate != null && otherLoud && loudSince >= 0 && now - loudSince >= s.MinSoundMs)
            {
                // 防呆：音樂一接播，「其他聲音」就馬上出現 → 很可能其實是音樂自己的聲音
                long lp;
                if (lastPlayAt.TryGetValue(candidate, out lp) && now - lp < s.MinSoundMs + 1200)
                {
                    int c; loopCount.TryGetValue(candidate, out c); c++; loopCount[candidate] = c;
                    if (c >= 3) { Blocked.Add(candidate); return Command.Nothing; }
                }
                else loopCount[candidate] = 0;
                PausedId = candidate; pausedAt = now;
                return Command.Make(CommandKind.Pause, candidate);
            }
            return Command.Nothing;
        }
    }

    public static class Log
    {
        static readonly object gate = new object();
        public static string FilePath;
        public static void Write(string msg)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + msg;
            if (FilePath == null) { Console.WriteLine(line); return; }
            lock (gate)
            {
                try
                {
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        var old = FilePath + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, line + "\r\n", Encoding.UTF8);
                }
                catch { }
            }
        }
    }
}
