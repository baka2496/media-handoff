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

    static List<Command> RunW(Decider d, Settings s, ref long t, int ms, string candidate, PausedState ps, bool loud, string who, bool heard)
    {
        var cmds = new List<Command>();
        for (int i = 0; i < ms; i += 100)
        {
            var c = d.Tick(t, s, d.PausedId != null ? null : candidate, d.PausedId != null ? ps : PausedState.None, loud, loud ? who : null, heard);
            if (c.Kind != CommandKind.None) cmds.Add(c);
            t += 100;
        }
        return cmds;
    }

    // 跟程式一樣每 20ms 一次；學到之後，下一次檢查起它的聲音就不算「其他聲音」（OtherIsLoud 會排除它）
    static int RunLearning(Decider d, Settings s, ref long t, int ms, string id, string who)
    {
        int pauses = 0;
        for (int i = 0; i < ms; i += 20)
        {
            bool counted = d.LearnedFor(id) == null;
            var c = d.Tick(t, s, d.PausedId != null ? null : id, d.PausedId != null ? PausedState.Paused : PausedState.None, counted, counted ? who : null, !counted);
            if (c.Kind == CommandKind.Pause) pauses++;
            t += 20;
        }
        return pauses;
    }

    static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var s = Settings.Parse("min_sound_ms=200\nresume_after_ms=2000"); // 時機測試沿用 0.2 秒 / 2 秒，數字好讀；預設值另外測

        Console.WriteLine("辨認音樂屬於哪個程式");
        Check(Names.SessionMatchesProcess("Chrome", "chrome", ""), "Chrome 工作階段 = chrome.exe");
        Check(Names.SessionMatchesProcess("Spotify.exe", "Spotify", ""), "Spotify.exe = Spotify");
        Check(Names.SessionMatchesProcess("MSEdge", "msedge", ""), "MSEdge = msedge");
        Check(Names.SessionMatchesProcess("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0"), "商店版 Spotify（套件名稱）");
        Check(Names.SessionMatchesProcess("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Microsoft.Media.Player", "Microsoft.ZuneMusic_8wekyb3d8bbwe"), "媒體播放器（套件名稱對得上）");
        Check(!Names.SessionMatchesProcess("Chrome", "msedge", ""), "Chrome 不等於 Edge");
        Check(!Names.SessionMatchesProcess("Spotify.exe", "Discord", ""), "Spotify 不等於 Discord");
        Check(!Names.SessionMatchesProcess("", "chrome", ""), "空的 ID 不配對");
        Check(Names.SessionMatchesProcess("Telegram.TelegramDesktop", "Telegram", ""), "Telegram.TelegramDesktop = Telegram（2026-12-12 誤暫停的原因）");
        Check(Names.SessionMatchesProcess("com.squirrel.Discord.Discord", "Discord", ""), "com.squirrel.Discord.Discord = Discord");
        Check(!Names.SessionMatchesProcess("Telegram.TelegramDesktop", "Discord", ""), "Telegram 不等於 Discord");
        Check(!Names.SessionMatchesProcess("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "msedge", ""), "媒體播放器不等於 Edge");
        Check(!Names.SessionMatchesProcess("Chrome", "chr", ""), "太短的名字不亂配對");

        Console.WriteLine("什麼算「其他聲音」");
        string who;
        Check(!Decider.OtherIsLoud(new List<SoundSource> { Src("chrome", 0.5f) }, "Chrome", s, 1, null, out who), "音樂自己的聲音不算");
        Check(Decider.OtherIsLoud(new List<SoundSource> { Src("chrome", 0.5f), Src("Discord", 0.2f) }, "Chrome", s, 1, null, out who) && who == "Discord", "Discord 有聲音 → 算，而且記得是誰");
        Check(!Decider.OtherIsLoud(new List<SoundSource> { Src("Discord", 0.005f) }, "Chrome", s, 1, null, out who), "低於門檻的雜訊不算");
        var muted = Src("Discord", 0.5f); muted.Muted = true;
        Check(!Decider.OtherIsLoud(new List<SoundSource> { muted }, "Chrome", s, 1, null, out who), "被靜音的程式不算");
        Check(Decider.OtherIsLoud(new List<SoundSource> { Sys(0.3f) }, "Chrome", s, 1, null, out who) && who == "系統音效", "Windows 通知音預設算");
        var noSys = Settings.Parse("include_system_sounds=false");
        Check(!Decider.OtherIsLoud(new List<SoundSource> { Sys(0.3f) }, "Chrome", noSys, 1, null, out who), "關掉系統音效後不算");
        var ign = Settings.Parse("ignore_processes=Discord.exe, teams");
        Check(!Decider.OtherIsLoud(new List<SoundSource> { Src("Discord", 0.5f), Src("Teams", 0.5f) }, "Chrome", ign, 1, null, out who), "ignore_processes 裡的程式不算");
        var self = Src("MusicYield", 0.5f); self.Pid = 42;
        Check(!Decider.OtherIsLoud(new List<SoundSource> { self }, "Chrome", s, 42, null, out who), "自己這個程式不算");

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

        Console.WriteLine("自動學習：其實是音樂自己的聲音");
        {
            // 重現 2026-12-12 的紀錄：一暫停聲音就停、一接播約 1.7 秒後又出聲，一直循環
            var d = new Decider(); long t = 0; int pauses = 0;
            for (int round = 0; round < 8; round++)
            {
                foreach (var c in RunW(d, s, ref t, 1700, "Odd.MusicApp", PausedState.Paused, false, null, false)) { }
                pauses += RunLearning(d, s, ref t, 300, "Odd.MusicApp", "oddplayer");
                foreach (var c in RunW(d, s, ref t, 2200, "Odd.MusicApp", PausedState.Paused, false, null, false)) { }
            }
            var learned = d.LearnedFor("Odd.MusicApp");
            Check(learned != null && learned.Contains("oddplayer"), "循環幾次後學到 oddplayer 就是音樂自己");
            Check(pauses <= 2, "最多只誤暫停 2 次就停手（實際 " + pauses + " 次）");
            Check(!d.Blocked.Contains("Odd.MusicApp"), "學會之後音樂照常受控制，不是直接放棄");
            var src = new List<SoundSource> { Src("oddplayer", 0.5f) };
            Check(!Decider.OtherIsLoud(src, "Odd.MusicApp", s, 1, learned, out who), "學到之後，它的聲音不再算其他聲音");
            Check(Decider.OtherIsLoud(new List<SoundSource> { Src("oddplayer", 0.5f), Src("Discord", 0.5f) }, "Odd.MusicApp", s, 1, learned, out who) && who == "Discord", "學到之後，真正的其他聲音還是會暫停");
        }
        {
            // 在 Chrome 聽歌時連續來 Discord 訊息：音樂自己有聲音 → 不可以把 Discord 學成音樂
            var d = new Decider(); long t = 0; int pauses = 0;
            for (int round = 0; round < 6; round++)
            {
                foreach (var c in RunW(d, s, ref t, 500, "Chrome", PausedState.Paused, true, "Discord", true)) if (c.Kind == CommandKind.Pause) pauses++;
                RunW(d, s, ref t, 2200, "Chrome", PausedState.Paused, false, null, true);
                RunW(d, s, ref t, 500, "Chrome", PausedState.None, false, null, true);
            }
            Check(d.LearnedFor("Chrome") == null && !d.Blocked.Contains("Chrome") && pauses == 6, "連續訊息提示音每次都暫停（" + pauses + " 次），不會被誤學");
        }
        foreach (bool everHeard in new[] { false, true })
        {
            // 重現 2026-12-21 23:18 的紀錄：在 Chrome 聽歌、GGnet 短音效每隔幾秒響一次，響的瞬間 Chrome 剛接播還沒出聲
            var fast = new Settings();
            var d = new Decider(); long t = 0; int pauses = 0;
            if (everHeard) d.NoteOwnSound("Chrome");
            for (int round = 0; round < 10; round++)
                for (int i = 0; i < 2500; i += 20, t += 20)
                {
                    var learned = d.LearnedFor("Chrome");
                    bool loud = i < 200 && !(learned != null && learned.Contains("ggnet"));
                    var c = d.Tick(t, fast, d.PausedId != null ? null : "Chrome", d.PausedId != null ? PausedState.Paused : PausedState.None, loud, loud ? "GGnet" : null, false);
                    if (c.Kind == CommandKind.Pause) pauses++;
                }
            if (everHeard) Check(d.LearnedFor("Chrome") == null && !d.Blocked.Contains("Chrome") && pauses == 10, "聽過 Chrome 自己的聲音 → GGnet 每次響都暫停（" + pauses + " / 10 次），不會被誤學");
            else Check(d.LearnedFor("Chrome") != null && pauses < 10, "對照：沒聽過 Chrome 的聲音時會被誤學（只暫停 " + pauses + " / 10 次），確認這個測試抓得到問題");
        }
        {
            // 之前已經學錯的，聽到音樂自己的聲音後自動忘掉；別的音樂學到的不受影響
            var d = new Decider(); d.Learn("Chrome", "GGnet"); d.Learn("Odd.MusicApp", "oddplayer");
            Check(d.NoteOwnSound("Chrome") && d.LearnedFor("Chrome") == null, "之前誤學的 Chrome|ggnet 會自動忘掉");
            Check(!d.NoteOwnSound("Chrome") && d.LearnedFor("Odd.MusicApp") != null, "只忘掉一次，其他正確學到的保留");
            Check(!Decider.MusicIsHeard(new List<SoundSource> { Src("oddplayer", 0.5f) }, "Odd.MusicApp", s, null), "靠學習才對得上的程式，不算「音樂自己的聲音」，不會被誤刪");
        }
        {
            // 真的別人在講話（暫停後聲音沒有馬上停）→ 不算循環
            var d = new Decider(); long t = 0; int pauses = 0;
            for (int round = 0; round < 5; round++)
            {
                foreach (var c in RunW(d, s, ref t, 3000, "X.Player", PausedState.Paused, true, "LINE", false)) if (c.Kind == CommandKind.Pause) pauses++;
                RunW(d, s, ref t, 2200, "X.Player", PausedState.Paused, false, null, false);
            }
            Check(d.LearnedFor("X.Player") == null && pauses == 5, "LINE 通話斷斷續續：每次都暫停（" + pauses + " 次），不會被誤學");
        }

        Console.WriteLine("預設速度（比第一版快 5 倍以上）");
        {
            var fast = new Settings();
            Check(fast.MinSoundMs * 5 <= 200 && fast.ResumeAfterMs * 5 <= 2000, "預設值至少快 5 倍（200→" + fast.MinSoundMs + "ms、2000→" + fast.ResumeAfterMs + "ms）");
            Check(MusicYield.Program.AudioPollMs * 10 == 100, "音量每 10ms 檢查一次（第一版 100ms）");
            var d = new Decider(); long t = 0; long pauseAt = -1, playAt = -1;
            const int step = 20; // 跟程式一樣每 20ms 一次
            for (; t < 1000; t += step) d.Tick(t, fast, "Chrome", PausedState.None, false);
            long soundStart = t;
            for (; t < soundStart + 1000; t += step)
            {
                var c = d.Tick(t, fast, d.PausedId != null ? null : "Chrome", d.PausedId != null ? PausedState.Paused : PausedState.None, true, "Discord");
                if (c.Kind == CommandKind.Pause && pauseAt < 0) pauseAt = t;
            }
            long soundEnd = t;
            for (; t < soundEnd + 2000; t += step)
            {
                var c = d.Tick(t, fast, d.PausedId != null ? null : "Chrome", d.PausedId != null ? PausedState.Paused : PausedState.None, false);
                if (c.Kind == CommandKind.Play && playAt < 0) playAt = t;
            }
            Check(pauseAt >= 0 && pauseAt - soundStart <= 60, "其他聲音出現後 " + (pauseAt - soundStart) + "ms 就暫停（要 ≤ 60ms）");
            Check(playAt >= 0 && playAt - soundEnd >= 400 && playAt - soundEnd <= 420, "安靜後 " + (playAt - soundEnd) + "ms 接播（要 400~420ms）");
        }
        {
            // 加快後，Telegram 那種「自己暫停自己」的循環仍然要能自動學會
            var fast = new Settings();
            var d = new Decider(); long t = 0; int pauses = 0;
            for (int round = 0; round < 8; round++)
            {
                RunW(d, fast, ref t, 1700, "Odd.MusicApp", PausedState.Paused, false, null, false);
                pauses += RunLearning(d, fast, ref t, 300, "Odd.MusicApp", "oddplayer");
                RunW(d, fast, ref t, 600, "Odd.MusicApp", PausedState.Paused, false, null, false);
            }
            var l = d.LearnedFor("Odd.MusicApp");
            Check(l != null && l.Contains("oddplayer") && pauses <= 2, "加快後，自己暫停自己的循環一樣在 2 次內學會（" + pauses + " 次）");
        }

        Console.WriteLine("影片不是音樂（2026-12-12 23:12 影片被暫停的問題）");
        {
            var vsince = new Dictionary<string, long>();
            var list = new List<MediaInfo> { new MediaInfo("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", true, true) };
            Decider.UpdatePlayingSince(list, vsince, 0);
            list.Add(new MediaInfo("Chrome", true, false));
            Decider.UpdatePlayingSince(list, vsince, 5000);
            Check(Decider.PickMusic(list, vsince, new string[0], null) == "Chrome", "影片比較早開始播，也不會被當成音樂；音樂是 Chrome");
            Check(Decider.PickMusic(new List<MediaInfo> { list[0] }, vsince, new string[0], null) == null, "只有影片在播 → 沒有可暫停的音樂（影片不會被暫停）");
        }
        {
            // 重現：Chrome 聽歌，媒體播放器播影片，影片中間常有超過 0.4 秒的安靜
            var fast = new Settings();
            var d = new Decider(); long t = 0; int pauses = 0, plays = 0;
            Func<bool, bool, List<Command>> tick = (loud, videoPlaying) =>
            {
                var cs = new List<Command>();
                var c = d.Tick(t, fast, d.PausedId != null ? null : "Chrome", d.PausedId != null ? PausedState.Paused : PausedState.None, loud, loud ? "Microsoft.Media.Player" : null, true, videoPlaying);
                if (c.Kind == CommandKind.Pause) pauses++;
                if (c.Kind == CommandKind.Play) plays++;
                t += 10; return cs;
            };
            for (int i = 0; i < 100; i++) tick(false, false);           // 只有音樂
            for (int seg = 0; seg < 10; seg++)                           // 影片：講話 2 秒、安靜 1.5 秒，重複
            {
                for (int i = 0; i < 200; i++) tick(true, true);
                for (int i = 0; i < 150; i++) tick(false, true);
            }
            Check(pauses == 1 && plays == 0 && d.PausedId == "Chrome", "影片播放中：音樂只暫停 1 次，影片安靜時也不接播（暫停 " + pauses + "、接播 " + plays + "）");
            for (int i = 0; i < 30; i++) tick(false, false);            // 影片暫停 0.3 秒
            Check(plays == 0, "影片剛停 0.3 秒 → 還不接播");
            for (int i = 0; i < 20; i++) tick(false, false);
            Check(plays == 1 && d.PausedId == null, "影片停了 0.4 秒 → 音樂接播");
        }
        {
            // 保險：別的程式一直說自己在播、卻完全沒聲音 30 秒 → 還是要把音樂放回來
            var fast = new Settings();
            var d = new Decider(); long t = 0; int plays = 0;
            for (int i = 0; i < 10; i++, t += 10) d.Tick(t, fast, "Chrome", PausedState.None, true, "X", true, false);
            for (int i = 0; i < 2900; i++, t += 10) if (d.Tick(t, fast, null, PausedState.Paused, false, null, true, true).Kind == CommandKind.Play) plays++;
            Check(plays == 0, "卡住的「播放中」：29 秒內不接播");
            for (int i = 0; i < 200; i++, t += 10) if (d.Tick(t, fast, null, PausedState.Paused, false, null, true, true).Kind == CommandKind.Play) plays++;
            Check(plays == 1, "卡住的「播放中」：滿 30 秒安靜後接播");
        }
        {
            // 沒有其他媒體在播（例如 Discord 提示音）→ 照舊 0.4 秒接播
            var fast = new Settings();
            var d = new Decider(); long t = 0; long pauseAt = -1, playAt = -1;
            for (int i = 0; i < 10; i++, t += 10) if (d.Tick(t, fast, "Chrome", PausedState.None, true, "Discord", true, false).Kind == CommandKind.Pause) pauseAt = t;
            long q = t;
            for (int i = 0; i < 100; i++, t += 10) if (d.Tick(t, fast, null, PausedState.Paused, false, null, true, false).Kind == CommandKind.Play && playAt < 0) playAt = t;
            Check(pauseAt >= 0 && playAt - q == 400, "一般提示音：安靜 " + (playAt - q) + "ms 就接播（不受影片規則影響）");
        }
        Check(Program.Friendly("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic") == "媒體播放器", "狀態顯示「媒體播放器」");

        Console.WriteLine("設定檔");
        var def = Settings.Parse(Settings.DefaultFileText);
        Check(def.MinSoundMs == 30 && def.ResumeAfterMs == 400 && Math.Abs(def.PeakThreshold - 0.01f) < 1e-6 && def.IncludeSystemSounds, "預設設定檔讀得回預設值");
        var custom = Settings.Parse("min_sound_ms=1000\nresume_after_ms=500\npeak_threshold=0.05\nmusic_apps=Spotify.exe，chrome");
        Check(custom.MinSoundMs == 1000 && custom.ResumeAfterMs == 500 && Math.Abs(custom.PeakThreshold - 0.05f) < 1e-6, "自訂數值");
        Check(custom.MusicApps.Length == 2 && custom.MusicApps[0] == "spotify" && custom.MusicApps[1] == "chrome", "清單可用中英文逗號、自動去掉 .exe");
        var bad = Settings.Parse("min_sound_ms=abc\npeak_threshold=5");
        Check(bad.MinSoundMs == 30 && Math.Abs(bad.PeakThreshold - 0.01f) < 1e-6, "亂填的數值改用預設");
        Check(Program.Friendly("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") == "Spotify" && Program.Friendly("MSEdge") == "Edge", "狀態顯示用好讀的名稱");

        Console.WriteLine("自動恢復");
        {
            var w = new Watchdog(3);
            Check(!w.Check(1) && !w.Check(2) && !w.Check(3) && !w.Check(4), "一直有在前進 → 不算卡住");
            Check(!w.Check(4) && !w.Check(4) && w.Check(4), "連續 3 次沒前進 → 卡住");
            var again = new Watchdog(3);
            again.Check(1); again.Check(1); again.Check(1);
            Check(!again.Check(2) && !again.Check(2), "中間又動了 → 重新計算");
            // 睡眠醒來：時鐘跳了好幾小時，但只多看了一次 → 不能誤判
            var sleep = new Watchdog(12);
            sleep.Check(500);
            Check(!sleep.Check(500) && !sleep.Check(501), "電腦睡醒 → 不會誤判成卡住");
        }
        {
            var logon = new DateTime(2026, 12, 23, 8, 0, 0);
            Check(!Guard.StayClosed(null, logon), "不是使用者關的（當掉、被別的程式關掉）→ 自動開回來");
            Check(Guard.StayClosed(logon.AddHours(1), logon), "使用者自己按了「結束」→ 尊重他，不開回來");
            Check(!Guard.StayClosed(logon.AddHours(-1), logon), "上次登入時按的「結束」→ 這次登入照常啟動");
        }
        {
            var xml = Guard.TaskXml(@"C:\A & B\MusicYield.exe", "S-1-5-21-1");
            var doc = new System.Xml.XmlDocument(); doc.LoadXml(xml);
            Check(xml.Contains("<Command>C:\\A &amp; B\\MusicYield.exe</Command>") && xml.Contains("<Arguments>--auto</Arguments>"), "路徑有 & 也能正確設定");
            Check(xml.Contains("<Interval>PT1M</Interval>") && xml.Contains("IgnoreNew"), "每分鐘檢查一次，已經在跑就略過");
            Check(xml.Contains("<Priority>5</Priority>"), "用正常優先權（預設偏低，電腦忙時會變慢）");
            Check(xml.Contains("<StopIfGoingOnBatteries>false") && xml.Contains("<DisallowStartIfOnBatteries>false") && xml.Contains("<ExecutionTimeLimit>PT0S<"), "拔掉充電線、連續跑超過 3 天都不會被關掉");
            Check(Guard.PointsTo(xml, @"c:\a & b\musicyield.exe") && !Guard.PointsTo(xml, @"D:\MusicYield.exe") && !Guard.PointsTo(null, "x"), "資料夾搬家後會重新設定");
        }
        {
            // 2026-12-20：OMEN Gaming Hub 把 Gemini 當成遊戲，其他程式全被擠到 4 個執行緒，4 天沒有還原
            var me = System.Diagnostics.Process.GetCurrentProcess();
            var before = me.ProcessorAffinity;
            me.ProcessorAffinity = new IntPtr(1);
            Check(Guard.WidenCores(me) && me.ProcessorAffinity.ToInt64() == (1L << Environment.ProcessorCount) - 1, "被限制只能用部分 CPU 核心 → 解除");
            Check(!Guard.WidenCores(me), "本來就能用全部核心 → 不動它");
            me.ProcessorAffinity = before;
        }

        Console.WriteLine();
        Console.WriteLine("結果：通過 " + passed + "，失敗 " + failed);
        return failed == 0 ? 0 : 1;
    }
}
