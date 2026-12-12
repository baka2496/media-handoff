// 音樂讓路：透過 Windows 媒體控制（音量鍵旁邊出現的那個播放面板）暫停、播放
using System;
using System.Collections.Generic;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;

namespace MusicYield
{
    public class MediaControl
    {
        GlobalSystemMediaTransportControlsSessionManager mgr;

        static T Wait<T>(IAsyncOperation<T> op, int timeoutMs)
        {
            var start = Environment.TickCount;
            while (op.Status == AsyncStatus.Started)
            {
                if (Environment.TickCount - start > timeoutMs) { op.Cancel(); throw new TimeoutException("Windows 媒體控制沒有回應"); }
                Thread.Sleep(5);
            }
            if (op.Status != AsyncStatus.Completed) throw new InvalidOperationException("Windows 媒體控制失敗：" + op.Status);
            return op.GetResults();
        }

        GlobalSystemMediaTransportControlsSessionManager Manager()
        {
            if (mgr == null) mgr = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), 5000);
            return mgr;
        }

        public List<MediaInfo> Sessions()
        {
            var list = new List<MediaInfo>();
            foreach (var s in Manager().GetSessions())
            {
                bool playing = false, video = false;
                try
                {
                    var info = s.GetPlaybackInfo();
                    playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    // 播放器自己告訴 Windows 這是影片還是音樂（媒體播放器播影片 = Video，Chrome 聽歌 = Music）
                    video = info.PlaybackType.HasValue && info.PlaybackType.Value == Windows.Media.MediaPlaybackType.Video;
                }
                catch { }
                list.Add(new MediaInfo(s.SourceAppUserModelId, playing, video));
            }
            return list;
        }

        GlobalSystemMediaTransportControlsSession Find(string id)
        {
            foreach (var s in Manager().GetSessions())
                if (s.SourceAppUserModelId == id) return s;
            return null;
        }

        public bool Pause(string id)
        {
            var s = Find(id);
            return s != null && Wait(s.TryPauseAsync(), 3000);
        }

        public bool Play(string id)
        {
            var s = Find(id);
            return s != null && Wait(s.TryPlayAsync(), 3000);
        }

        public void Reset() { mgr = null; }
    }
}
