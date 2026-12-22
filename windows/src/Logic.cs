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
        public int MinSoundMs = 30;         // 其他聲音持續多久才暫停音樂
        public int ResumeAfterMs = 400;      // 其他聲音安靜多久才接著播
        public float PeakThreshold = 0.01f;  // 音量門檻（0~1），低於這個當作沒聲音
        public bool IncludeSystemSounds = true; // Windows 通知音也算
        public string[] IgnoreProcesses = new string[0];
        public string[] MusicApps = new string[0];

        public const string DefaultFileText =
"# 音樂讓路 設定檔（改完存檔就會生效，不用重開）\r\n" +
"# 其他聲音持續多少毫秒才暫停音樂（1000 = 1 秒）\r\n" +
"min_sound_ms=30\r\n" +
"# 其他聲音安靜多少毫秒後，音樂接著播\r\n" +
"resume_after_ms=400\r\n" +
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
            // 拆成小段再比：Telegram.TelegramDesktop → telegram、telegramdesktop
            var path = id;
            int lastSlash = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            if (lastSlash >= 0) path = path.Substring(lastSlash + 1);
            foreach (var part in path.Split(new[] { '.', '!', '_', ' ', '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == "exe") continue;
                if (part == proc) return true;
                if (proc.Length >= 4 && part.StartsWith(proc)) return true;
            }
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
        public bool IsVideo;   // Windows 標記這是影片（例如媒體播放器播影片）→ 絕不當成音樂去暫停
        public MediaInfo(string id, bool playing) { Id = id; Playing = playing; }
        public MediaInfo(string id, bool playing, bool isVideo) { Id = id; Playing = playing; IsVideo = isVideo; }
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
        string pauseWho;                 // 是誰的聲音讓我們暫停
        long firstQuietAfterPause = -1;
        long loudSince = -1;
        long quietSince = 0;
        bool waitForQuiet;               // 使用者手動繼續播放後，等其他聲音停了才再管
        public readonly HashSet<string> Blocked = new HashSet<string>(); // 自己跟自己打架、又學不會的音樂
        // 自動學到的：這個音樂的聲音其實是哪些程式發出的（例如 Telegram.TelegramDesktop → telegram）
        public readonly Dictionary<string, HashSet<string>> Learned = new Dictionary<string, HashSet<string>>();
        // 聽過「它自己的程式」出聲的音樂：來源已經確定，別的程式的聲音就一定是別人，不必再猜
        readonly HashSet<string> ownSound = new HashSet<string>();
        public string JustLearned;       // 剛學到的「音樂|程式」，給外面寫紀錄、存檔
        readonly Dictionary<string, long> lastPlayAt = new Dictionary<string, long>();
        readonly Dictionary<string, bool> lastQuickQuiet = new Dictionary<string, bool>();
        readonly Dictionary<string, string> lastWho = new Dictionary<string, string>();
        readonly Dictionary<string, int> loopCount = new Dictionary<string, int>();
        public const int PauseSettleMs = 1500; // 暫停指令送出後，播放狀態變更的緩衝時間
        public const int QuickQuietMs = 1000;  // 一暫停，那個聲音在這時間內就停 → 很可能就是音樂自己
        public const int LoopWindowMs = 4000;  // 接播後這段時間內又被同一個聲音打斷 → 算一次循環

        public HashSet<string> LearnedFor(string musicId)
        {
            HashSet<string> set;
            if (musicId != null && Learned.TryGetValue(musicId, out set)) return set;
            return null;
        }

        public void Learn(string musicId, string process)
        {
            HashSet<string> set;
            if (!Learned.TryGetValue(musicId, out set)) { set = new HashSet<string>(); Learned[musicId] = set; }
            set.Add(Names.Normalize(process));
        }

        // 聽到音樂自己的程式出聲時呼叫。之前若猜錯、學到別的程式，在這裡忘掉；有忘掉東西就回傳 true
        public bool NoteOwnSound(string musicId)
        {
            if (musicId == null) return false;
            ownSound.Add(musicId);
            return Learned.Remove(musicId);
        }

        public bool WaitingForQuiet { get { return waitForQuiet; } }
        public long LoudSince { get { return loudSince; } }
        public bool HoldingForMedia;            // 現在是因為影片還在播而不接播
        bool sawOtherMedia;                     // 這次暫停期間有沒有看到別的媒體在播
        long mediaStoppedSince = -1;
        public const int MediaHoldMaxQuietMs = 30000;

        // 選出「音樂」：正在播放中、最早開始播的那一個
        public static string PickMusic(List<MediaInfo> sessions, Dictionary<string, long> playingSince, string[] musicApps, HashSet<string> blocked)
        {
            string best = null; long bestAt = long.MaxValue;
            foreach (var m in sessions)
            {
                if (!m.Playing || m.Id == null) continue;
                if (m.IsVideo) continue; // 影片不是音樂，不暫停它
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
        public static bool OtherIsLoud(List<SoundSource> sources, string musicId, Settings s, int selfPid, HashSet<string> learned, out string who)
        {
            who = null;
            foreach (var src in sources)
            {
                if (src.Muted || src.Peak < s.PeakThreshold) continue;
                if (src.Pid == selfPid && !src.IsSystem) continue;
                if (src.IsSystem && !s.IncludeSystemSounds) continue;
                var name = Names.Normalize(src.ProcessName);
                if (!src.IsSystem && Array.IndexOf(s.IgnoreProcesses, name) >= 0) continue;
                if (!src.IsSystem && learned != null && learned.Contains(name)) continue;
                if (musicId != null && !src.IsSystem && Names.SessionMatchesProcess(musicId, src.ProcessName, src.PackageFamily)) continue;
                who = src.IsSystem ? "系統音效" : (src.ProcessName.Length > 0 ? src.ProcessName : ("程式 " + src.Pid));
                return true;
            }
            return false;
        }

        // 音樂自己現在有沒有聲音（有對到程式，或是學到的程式）
        public static bool MusicIsHeard(List<SoundSource> sources, string musicId, Settings s, HashSet<string> learned)
        {
            if (musicId == null) return false;
            foreach (var src in sources)
            {
                if (src.IsSystem || src.Muted || src.Peak < s.PeakThreshold) continue;
                if (Names.SessionMatchesProcess(musicId, src.ProcessName, src.PackageFamily)) return true;
                if (learned != null && learned.Contains(Names.Normalize(src.ProcessName))) return true;
            }
            return false;
        }

        public void Reset() { PausedId = null; waitForQuiet = false; loudSince = -1; }

        public Command Tick(long now, Settings s, string candidate, PausedState pausedState, bool otherLoud, string who = null, bool musicHeard = false, bool otherMediaPlaying = false)
        {
            if (otherLoud) { if (loudSince < 0) loudSince = now; quietSince = -1; }
            else { if (quietSince < 0) quietSince = now; loudSince = -1; }
            bool quietLongEnough = !otherLoud && quietSince >= 0 && now - quietSince >= s.ResumeAfterMs;
            if (otherMediaPlaying) { sawOtherMedia = true; mediaStoppedSince = -1; }
            else if (sawOtherMedia && mediaStoppedSince < 0) mediaStoppedSince = now;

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
                if (!otherLoud && firstQuietAfterPause < 0) firstQuietAfterPause = quietSince;
                if (pausedState == PausedState.Missing || pausedState == PausedState.None) { PausedId = null; return Command.Nothing; }
                if (pausedState == PausedState.Playing && now - pausedAt > PauseSettleMs)
                {
                    // 使用者自己按了播放：尊重他，等這段其他聲音結束後才再管
                    PausedId = null; waitForQuiet = otherLoud; return Command.Nothing;
                }
                // 影片（或其他媒體）還在播：中間安靜的片段不算結束，等它暫停或播完才接播。
                // 保險：如果它說在播、卻已經 30 秒完全沒聲音，就當作結束了。
                bool holdForMedia = otherMediaPlaying && !(quietSince >= 0 && now - quietSince >= MediaHoldMaxQuietMs);
                // 影片停下後也要再等 resume_after_ms（例如換下一集、短暫緩衝，不要馬上接播）
                if (!otherMediaPlaying && mediaStoppedSince >= 0 && now - mediaStoppedSince < s.ResumeAfterMs) holdForMedia = true;
                HoldingForMedia = holdForMedia;
                if (quietLongEnough && !holdForMedia)
                {
                    var id = PausedId; PausedId = null;
                    lastPlayAt[id] = now;
                    lastQuickQuiet[id] = firstQuietAfterPause >= 0 && firstQuietAfterPause - pausedAt < QuickQuietMs;
                    lastWho[id] = pauseWho;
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
                // 防呆：上次一暫停那個聲音就停、一接播它又馬上出現 → 那個聲音其實就是音樂自己
                long lp; bool quick; string prevWho;
                // 只在「聽不到音樂自己的聲音」時才懷疑：音樂有自己的聲音，代表其他聲音是真的別人（例如連續來訊息的提示音）
                // 剛接播的瞬間音樂常常還沒出聲，所以只要「曾經」聽過它自己的聲音就不懷疑（2026-12-21 把 GGnet 誤認成 Chrome）
                bool looksLikeLoop = !musicHeard && !ownSound.Contains(candidate) && lastPlayAt.TryGetValue(candidate, out lp) && now - lp < LoopWindowMs
                    && lastQuickQuiet.TryGetValue(candidate, out quick) && quick;
                if (looksLikeLoop)
                {
                    int c; loopCount.TryGetValue(candidate, out c); c++; loopCount[candidate] = c;
                    lastWho.TryGetValue(candidate, out prevWho);
                    if (c >= 2 && who != null && who == prevWho && who != "系統音效")
                    {
                        Learn(candidate, who);
                        JustLearned = candidate + "|" + who;
                        loopCount[candidate] = 0;
                        return Command.Nothing;
                    }
                    if (c >= 4) { Blocked.Add(candidate); return Command.Nothing; }
                }
                else loopCount[candidate] = 0;
                PausedId = candidate; pausedAt = now; pauseWho = who; firstQuietAfterPause = -1;
                sawOtherMedia = otherMediaPlaying; mediaStoppedSince = -1;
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
