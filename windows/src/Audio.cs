// 音樂讓路：讀取每個程式目前的音量（Windows Core Audio）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MusicYield
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr a, IntPtr b);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr a, IntPtr b);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(IntPtr a, IntPtr b);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out int pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6F24A2C04C2B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute(bool mute, ref Guid ctx);
        [PreserveSig] int GetMute(out bool mute);
    }

    public class AudioMonitor : IDisposable
    {
        const int eRender = 0, DEVICE_STATE_ACTIVE = 1, CLSCTX_ALL = 23, AudioSessionStateActive = 1;
        IMMDeviceEnumerator enumerator;
        List<IAudioSessionManager2> managers = new List<IAudioSessionManager2>();
        DateTime devicesAt = DateTime.MinValue;
        readonly Dictionary<int, string[]> procCache = new Dictionary<int, string[]>();
        DateTime procCacheAt = DateTime.Now;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetPackageFamilyName(IntPtr process, ref int length, StringBuilder name);

        public AudioMonitor()
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        }

        void RefreshDevices()
        {
            foreach (var m in managers) Marshal.ReleaseComObject(m);
            managers.Clear();
            IMMDeviceCollection col;
            if (enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out col) != 0 || col == null) return;
            int n; col.GetCount(out n);
            var iid = typeof(IAudioSessionManager2).GUID;
            for (int i = 0; i < n; i++)
            {
                IMMDevice dev;
                if (col.Item(i, out dev) != 0 || dev == null) continue;
                object o;
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out o) == 0 && o != null)
                    managers.Add((IAudioSessionManager2)o);
                Marshal.ReleaseComObject(dev);
            }
            Marshal.ReleaseComObject(col);
            devicesAt = DateTime.Now;
        }

        string[] ProcessInfo(int pid)
        {
            if ((DateTime.Now - procCacheAt).TotalSeconds > 30) { procCache.Clear(); procCacheAt = DateTime.Now; }
            string[] info;
            if (procCache.TryGetValue(pid, out info)) return info;
            string name = "", family = "";
            try { using (var p = Process.GetProcessById(pid)) name = p.ProcessName; } catch { }
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h != IntPtr.Zero)
            {
                int len = 256; var sb = new StringBuilder(len);
                if (GetPackageFamilyName(h, ref len, sb) == 0) family = sb.ToString();
                CloseHandle(h);
            }
            info = new[] { name, family };
            procCache[pid] = info;
            return info;
        }

        // 取得現在所有「正在使用喇叭」的程式和音量
        public List<SoundSource> Snapshot()
        {
            if (managers.Count == 0 || (DateTime.Now - devicesAt).TotalSeconds > 5) RefreshDevices();
            var list = new List<SoundSource>();
            foreach (var mgr in managers)
            {
                IAudioSessionEnumerator en;
                if (mgr.GetSessionEnumerator(out en) != 0 || en == null) { devicesAt = DateTime.MinValue; continue; }
                int count; en.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl2 ctl;
                    if (en.GetSession(i, out ctl) != 0 || ctl == null) continue;
                    try
                    {
                        int state; ctl.GetState(out state);
                        if (state != AudioSessionStateActive) continue;
                        var src = new SoundSource();
                        ctl.GetProcessId(out src.Pid);
                        src.IsSystem = ctl.IsSystemSoundsSession() == 0;
                        var meter = ctl as IAudioMeterInformation;
                        if (meter != null) meter.GetPeakValue(out src.Peak);
                        var vol = ctl as ISimpleAudioVolume;
                        if (vol != null)
                        {
                            bool mute; float level;
                            if (vol.GetMute(out mute) == 0 && mute) src.Muted = true;
                            if (vol.GetMasterVolume(out level) == 0 && level <= 0.0001f) src.Muted = true;
                        }
                        if (!src.IsSystem && src.Pid > 0)
                        {
                            var info = ProcessInfo(src.Pid);
                            src.ProcessName = info[0]; src.PackageFamily = info[1];
                        }
                        list.Add(src);
                    }
                    finally { Marshal.ReleaseComObject(ctl); }
                }
                Marshal.ReleaseComObject(en);
            }
            return list;
        }

        public void Dispose()
        {
            foreach (var m in managers) Marshal.ReleaseComObject(m);
            managers.Clear();
            if (enumerator != null) { Marshal.ReleaseComObject(enumerator); enumerator = null; }
        }
    }
}
