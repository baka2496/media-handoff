// 音樂讓路：判斷邏輯的自動測試（build.ps1 會執行）
using System;
using System.Collections.Generic;
using MusicYield;

static class LogicTests
{
    static int failed, passed;

    static void Check(bool ok, string name)
    {
        if (ok) { passed++; Console.WriteLine("  通過  " + name); }
        else { failed++; Console.WriteLine("  失敗  " + name); }
    }

    static SoundSource Src(string proc, float peak) { var s = new SoundSource(); s.ProcessName = proc; s.Pid = proc.Length + 100; s.Peak = peak; return s; }
    static SoundSource Sys(float peak) { var s = new SoundSource(); s.IsSystem = true; s.Peak = peak; return s; }

    // 用固定時間間隔模擬：每 100ms 呼叫一次 Tick
    static List<Command> Run(Decider d, Settings s, ref long t, int ms, string candidate, PausedState ps, bool loud)
    {
        var cmds = new List<Command>();
        for (int i = 0; i < ms; i += 100)
        {
            var c = d.Tick(t, s, d.PausedId != null ? null : candidate, d.PausedId != null ? ps : PausedState.None, loud);
            if (c.Kind != CommandKind.None) cmds.Add(c);
            t += 100;
        }
        return cmds;
    }

    static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var s = new Settings();

        Console.WriteLine("辨認音樂屬於哪個程式");
        Check(Names.SessionMatchesProcess("Chrome", "chrome", ""), "Chrome 工作階段 = chrome.exe");
        Check(Names.SessionMatchesProcess("Spotify.exe", "Spotify", ""), "Spotify.exe = Spotify");
        Check(Names.SessionMatchesProcess("MSEdge", "msedge", ""), "MSEdge = msedge");
        Check(Names.SessionMatchesProcess("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0"), "商店版 Spotify（套件名稱）");
        Check(Names.SessionMatchesProcess("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Microsoft.Media.Player", "Microsoft.ZuneMusic_8wekyb3d8bbwe"), "媒體播放器（套件名稱對得上）");
        Check(!Names.SessionMatchesProcess("Chrome", "msedge", ""), "Chrome 不等於 Edge");
        Check(!Names.SessionMatchesProcess("Spotify.exe", "Discord", ""), "Spotify 不等於 Discord");
        Check(!Names.SessionMatchesProcess("", "chrome", ""), "空的 ID 不配對");

        Console.WriteLine("什麼算「其他聲音」");
        string who;
        Check(!Decider.OtherIsLoud(new List<SoundSource> { Src("chrome", 0.5f) }, "Chrome", s, 1, out who), "音樂自己的聲音不算");
        Check(Decider.OtherIsLoud(new List<SoundSource> { Src("chrome", 0.5f), Src("Discord", 0.2f) }, "Chrome", s, 1, out who) && who == "Discord", "Discord 有聲音 → 算，而且記得是誰");
        Check(!Decider.OtherIsLoud(new List<SoundSource> { Src("Discord", 0.005f) }, "Chrome", s, 1, out who), "低於門檻的雜訊不算");
        var muted = Src("Discord", 0.5f); muted.Muted = true;
        Check(!Decider.OtherIsLoud(new List<SoundSource> { muted }, "Chrome", s, 1, out who), "被靜音的程式不算");
        Check(Decider.OtherIsLoud(new List<SoundSource> { Sys(0.3f) }, "Chrome", s, 1, out who) && who == "系統音效", "Windows 通知音預設算");
        var noSys = Settings.Parse("include_system_sounds=false");
        Check(!Decider.OtherIsLoud(new List<SoundSource> { Sys(0.3f) }, "Chrome", noSys, 1, out who), "關掉系統音效後不算");
        var ign = Settings.Parse("ignore_processes=Discord.exe, teams");
        Check(!Decider.OtherIsLoud(new List<SoundSource> { Src("Discord", 0.5f), Src("Teams", 0.5f) }, "Chrome", ign, 1, out who), "ignore_processes 裡的程式不算");
        var self = Src("MusicYield", 0.5f); self.Pid = 42;
        Check(!Decider.OtherIsLoud(new List<SoundSource> { self }, "Chrome", s, 42, out who), "自己這個程式不算");

        Console.WriteLine("選哪一個當音樂");
        var since = new Dictionary<string, long>();
        var sess = new List<MediaInfo> { new MediaInfo("Spotify.exe", true) };
        Decider.UpdatePlayingSince(sess, since, 0);
        sess.Add(new MediaInfo("Chrome", true));
        Decider.UpdatePlayingSince(sess, since, 5000);
        Check(Decider.PickMusic(sess, since, new string[0], null) == "Spotify.exe", "兩個都在播 → 先播的是音樂");
        Check(Decider.PickMusic(sess, since, Settings.Parse("music_apps=chrome").MusicApps, null) == "Chrome", "music_apps 指定優先");
        Check(Decider.PickMusic(new List<MediaInfo> { new MediaInfo("Chrome", false) }, since, new string[0], null) == null, "沒有在播就沒有音樂");

        Console.WriteLine("暫停與接播的時機");
        {
            var d = new Decider(); long t = 0;
            var c = Run(d, s, ref t, 1000, "Chrome", PausedState.None, false);
            Check(c.Count == 0, "沒有其他聲音 → 不動作");
            c = Run(d, s, ref t, 100, "Chrome", PausedState.None, true);
            Check(c.Count == 0, "其他聲音才 0.1 秒 → 還不暫停");
            c = Run(d, s, ref t, 200, "Chrome", PausedState.None, true);
            Check(c.Count == 1 && c[0].Kind == CommandKind.Pause && c[0].SessionId == "Chrome", "其他聲音滿 0.2 秒 → 暫停音樂");
            c = Run(d, s, ref t, 3000, "Chrome", PausedState.Paused, true);
            Check(c.Count == 0, "其他聲音持續中 → 保持暫停");
            c = Run(d, s, ref t, 1500, "Chrome", PausedState.Paused, false);
            Check(c.Count == 0, "安靜 1.5 秒 → 還不接播");
            c = Run(d, s, ref t, 600, "Chrome", PausedState.Paused, false);
            Check(c.Count == 1 && c[0].Kind == CommandKind.Play && c[0].SessionId == "Chrome", "安靜滿 2 秒 → 接播");
            Check(d.PausedId == null, "接播後清除暫停記錄");
        }
        {
            var d = new Decider(); long t = 0;
            Run(d, s, ref t, 300, "Chrome", PausedState.None, true);
            var c = Run(d, s, ref t, 500, "Chrome", PausedState.Playing, true);
            Check(c.Count == 0 && d.PausedId == "Chrome", "剛送出暫停、狀態還沒更新 → 不誤判成使用者按播放");
            c = Run(d, s, ref t, 1500, "Chrome", PausedState.Playing, true);
            Check(c.Count == 0 && d.PausedId == null && d.WaitingForQuiet, "使用者自己按播放 → 放手，不再暫停");
            c = Run(d, s, ref t, 3000, "Chrome", PausedState.None, true);
            Check(c.Count == 0, "同一段其他聲音還在 → 不會再暫停一次");
            c = Run(d, s, ref t, 2500, "Chrome", PausedState.None, false);
            c = Run(d, s, ref t, 300, "Chrome", PausedState.None, true);
            Check(c.Count == 1 && c[0].Kind == CommandKind.Pause, "等其他聲音停過一次、又出現新聲音 → 再暫停");
        }
        {
            var d = new Decider(); long t = 0;
            Run(d, s, ref t, 300, "Chrome", PausedState.None, true);
            var c = Run(d, s, ref t, 1000, null, PausedState.Missing, true); // 分頁關掉後也不會再是候選音樂
            Check(d.PausedId == null && c.Count == 0, "音樂分頁被關掉 → 放棄接播");
        }
        {
            var d = new Decider(); long t = 0;
            Run(d, s, ref t, 300, null, PausedState.None, true);
            Check(d.PausedId == null, "沒有在播音樂 → 有聲音也不動作");
        }
        {
            var d = new Decider(); long t = 0;
            Run(d, s, ref t, 300, "Chrome", PausedState.None, true);
            var off = Settings.Parse("enabled=false");
            var c = Run(d, off, ref t, 100, "Chrome", PausedState.Paused, true);
            Check(c.Count == 1 && c[0].Kind == CommandKind.Play, "暫停中被停用 → 把音樂放回來");
            c = Run(d, off, ref t, 1000, "Chrome", PausedState.None, true);
            Check(c.Count == 0, "停用時完全不動作");
        }
        {
            // 音樂其實是「其他聲音」本身（辨認錯程式）→ 會一直暫停、接播，應自動停手
            var d = new Decider(); long t = 0; int pauses = 0;
            for (int round = 0; round < 6; round++)
            {
                foreach (var c in Run(d, s, ref t, 300, "Weird", PausedState.None, true)) if (c.Kind == CommandKind.Pause) pauses++;
                Run(d, s, ref t, 2200, "Weird", PausedState.Paused, false);
            }
            Check(d.Blocked.Contains("Weird") && pauses <= 4, "暫停/接播無限循環 → 自動停止控制（暫停了 " + pauses + " 次）");
        }
        {
            // 正常情況：每隔一陣子來一個通知音，不應被誤判成循環
            var d = new Decider(); long t = 0; int pauses = 0;
            for (int round = 0; round < 6; round++)
            {
                foreach (var c in Run(d, s, ref t, 500, "Chrome", PausedState.Paused, true)) if (c.Kind == CommandKind.Pause) pauses++;
                Run(d, s, ref t, 2200, "Chrome", PausedState.Paused, false);
                Run(d, s, ref t, 10000, "Chrome", PausedState.None, false);
            }
            Check(!d.Blocked.Contains("Chrome") && pauses == 6, "間隔出現的通知音每次都暫停（" + pauses + " 次），不會被停止控制");
        }

        Console.WriteLine("設定檔");
        var def = Settings.Parse(Settings.DefaultFileText);
        Check(def.MinSoundMs == 200 && def.ResumeAfterMs == 2000 && Math.Abs(def.PeakThreshold - 0.01f) < 1e-6 && def.IncludeSystemSounds, "預設設定檔讀得回預設值");
        var custom = Settings.Parse("min_sound_ms=1000\nresume_after_ms=500\npeak_threshold=0.05\nmusic_apps=Spotify.exe，chrome");
        Check(custom.MinSoundMs == 1000 && custom.ResumeAfterMs == 500 && Math.Abs(custom.PeakThreshold - 0.05f) < 1e-6, "自訂數值");
        Check(custom.MusicApps.Length == 2 && custom.MusicApps[0] == "spotify" && custom.MusicApps[1] == "chrome", "清單可用中英文逗號、自動去掉 .exe");
        var bad = Settings.Parse("min_sound_ms=abc\npeak_threshold=5");
        Check(bad.MinSoundMs == 200 && Math.Abs(bad.PeakThreshold - 0.01f) < 1e-6, "亂填的數值改用預設");
        Check(Program.Friendly("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") == "Spotify" && Program.Friendly("MSEdge") == "Edge", "狀態顯示用好讀的名稱");

        Console.WriteLine();
        Console.WriteLine("結果：通過 " + passed + "，失敗 " + failed);
        return failed == 0 ? 0 : 1;
    }
}
