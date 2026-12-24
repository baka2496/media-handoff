// 自動恢復：請 Windows 工作排程器看著音樂讓路，被關掉或當掉時 1 分鐘內開回來
// 2026-12-23 的教訓：它被別的程式更新時一起關掉，停了 9 小時都沒有人發現
using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace MusicYield
{
    // 連續看幾次都沒有前進，就是卡住了。
    // 用「看了幾次」而不是「過了幾秒」：電腦睡眠時時鐘照走，用秒數算，一醒來就會誤判成卡住。
    public class Watchdog
    {
        readonly int limit;
        long last = long.MinValue;
        int same;
        public Watchdog(int checksBeforeStuck) { limit = checksBeforeStuck; }

        public bool Check(long progress)
        {
            if (progress != last) { last = progress; same = 0; return false; }
            same++;
            return same >= limit;
        }
    }

    public static class Guard
    {
        // 讓程式可以用全部的 CPU 核心；本來就可以用全部時不動它，傳回 false
        public static bool WidenCores(Process process)
        {
            // 超過 64 個執行緒的電腦會分組，那裡不能這樣算，直接略過
            if (Environment.ProcessorCount >= 64) return false;
            long all = (1L << Environment.ProcessorCount) - 1;
            if (process.ProcessorAffinity.ToInt64() == all) return false;
            process.ProcessorAffinity = new IntPtr(all);
            return true;
        }

        public const string TaskName = "MusicYield";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "MusicYield";

        static string Exe { get { return Process.GetCurrentProcess().MainModule.FileName; } }

        // 排程內容。程式本身就是排程的工作：它還在跑，Windows 就略過每分鐘的檢查，不花資源；一不見就開新的。
        public static string TaskXml(string exe, string userSid)
        {
            var e = SecurityElement.Escape(exe);
            var dir = SecurityElement.Escape(Path.GetDirectoryName(exe));
            return
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>音樂讓路：登入時啟動；被關掉或當掉時，1 分鐘內自動開回來。要停用請在它的選單取消勾選。</Description></RegistrationInfo>\r\n" +
"  <Triggers>\r\n" +
"    <LogonTrigger><Enabled>true</Enabled><UserId>" + userSid + "</UserId></LogonTrigger>\r\n" +
"    <TimeTrigger><Repetition><Interval>PT1M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>" +
"<StartBoundary>2026-01-01T00:00:00</StartBoundary><Enabled>true</Enabled></TimeTrigger>\r\n" +
"  </Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + userSid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +   // 預設拔掉充電線就不啟動
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +           // 預設拔掉充電線就關掉
"    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +                    // 預設跑滿 3 天就關掉
"    <Priority>5</Priority>\r\n" +                                          // 預設是「低於正常」，電腦忙時反應會變慢
"    <Enabled>true</Enabled>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + e + "</Command><Arguments>--auto</Arguments><WorkingDirectory>" + dir + "</WorkingDirectory></Exec></Actions>\r\n" +
"</Task>\r\n";
        }

        // 排程有沒有指向這個執行檔（資料夾搬過家就要重設）
        public static bool PointsTo(string taskXml, string exe)
        {
            return taskXml != null && taskXml.IndexOf("<Command>" + SecurityElement.Escape(exe) + "</Command>", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // 使用者這次登入後自己按過「結束」→ 不要自動開回來；重新登入後就恢復
        public static bool StayClosed(DateTime? exitedAt, DateTime loggedOnAt)
        {
            return exitedAt.HasValue && exitedAt.Value > loggedOnAt;
        }

        static string ExitedPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "exited-by-user.txt"); } }

        public static void NoteUserExit()
        {
            try { File.WriteAllText(ExitedPath, "你從選單按了「結束」，所以這次登入期間不會自動開回來。重新打開音樂讓路就會恢復。\r\n", new UTF8Encoding(true)); }
            catch (Exception e) { Log.Write("記錄「結束」失敗：" + e.Message); }
        }

        public static void ClearUserExit()
        {
            try { if (File.Exists(ExitedPath)) File.Delete(ExitedPath); } catch { }
        }

        public static bool UserExitedThisSession()
        {
            try
            {
                if (!File.Exists(ExitedPath)) return false;
                return StayClosed(File.GetLastWriteTime(ExitedPath), LoggedOnAt());
            }
            catch { return false; }
        }

        // 這次登入的時間：桌面程式裡最早啟動的那個
        static DateTime LoggedOnAt()
        {
            int session = Process.GetCurrentProcess().SessionId;
            var first = DateTime.MaxValue;
            foreach (var name in new[] { "sihost", "explorer" })
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { if (p.SessionId == session && p.StartTime < first) first = p.StartTime; } catch { }
                    p.Dispose();
                }
            return first == DateTime.MaxValue ? DateTime.MinValue : first;
        }

        static int Schtasks(string args, out string output)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0) output = err.Result.Trim();
                return p.ExitCode;
            }
        }

        static string CurrentTask()
        {
            string o;
            try { return Schtasks("/query /xml /tn " + TaskName, out o) == 0 ? o : null; } catch { return null; }
        }

        public static bool Installed { get { return CurrentTask() != null; } }

        public static void Install()
        {
            var xml = Path.Combine(Path.GetTempPath(), "MusicYield-task.xml");
            File.WriteAllText(xml, TaskXml(Exe, WindowsIdentity.GetCurrent().User.Value), Encoding.Unicode);
            string o;
            int code = Schtasks("/create /f /tn " + TaskName + " /xml \"" + xml + "\"", out o);
            File.Delete(xml);
            if (code != 0) throw new Exception("工作排程器不接受：" + o);
            Log.Write("已設定自動恢復：登入時啟動，被關掉 1 分鐘內開回來");
        }

        public static void Remove()
        {
            string o;
            if (Installed && Schtasks("/delete /f /tn " + TaskName, out o) != 0) throw new Exception(o);
            RemoveOldRunEntry();
        }

        public static bool RunNow()
        {
            string o;
            try { return Schtasks("/run /tn " + TaskName, out o) == 0; } catch { return false; }
        }

        // 1.x 版用的「開機時自動執行」登錄檔項目，只會在登入時啟動一次
        public static bool HasOldRunEntry()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunValue) != null;
        }

        public static void RemoveOldRunEntry()
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.DeleteValue(RunValue, false);
        }

        // 手動打開時：設定過自動執行，就改由工作排程器啟動（這樣不管是從哪個程式打開的，都不會跟著它一起被關掉）
        public static bool HandOver()
        {
            try
            {
                var task = CurrentTask();
                if (task == null && !HasOldRunEntry()) return false;
                if (!PointsTo(task, Exe)) Install();
                return RunNow();
            }
            catch (Exception e) { Log.Write("設定自動恢復失敗，先照一般方式執行：" + e.Message); return false; }
        }
    }
}
