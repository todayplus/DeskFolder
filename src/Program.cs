using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("바탕화면 폴더")]
[assembly: AssemblyDescription("바탕화면 바로가기를 갤럭시 폴더처럼 묶어 주는 앱")]
[assembly: AssemblyProduct("DeskFolder")]
[assembly: AssemblyCopyright("© 2026 jkwoo")]
[assembly: AssemblyVersion("1.1.6.0")]
[assembly: AssemblyFileVersion("1.1.6.0")]

namespace DeskFolder
{
    internal static class Program
    {
        const string MutexName = "DeskFolder.jkwoo.SingleInstance";
        const string ShowEventName = "DeskFolder.jkwoo.Show";

        [STAThread]
        static void Main(string[] args)
        {
            try { Native.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Report(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e) { Report(e.ExceptionObject as Exception); };
            bool fromStartup = Array.IndexOf(args, "/startup") >= 0;

            bool created;
            using (Mutex mtx = new Mutex(true, MutexName, out created))
            {
                if (!created && !TakeOver(mtx, fromStartup)) return;

                AppContext ctx = new AppContext(fromStartup);
                EventWaitHandle showEv = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                Thread t = new Thread(delegate ()
                {
                    while (true)
                    {
                        showEv.WaitOne();
                        try { ctx.PostBringToFront(); } catch { }
                    }
                });
                t.IsBackground = true;
                t.Start();
                Application.Run(ctx);
                GC.KeepAlive(showEv);
                try { mtx.ReleaseMutex(); } catch { }
            }
        }

        // ───── 이미 실행 중일 때: 정상이면 그 실행에 '앞으로 보여 줘' 신호, 멈췄거나 이전 버전이면 끝내고 새로 시작 ─────

        static bool TakeOver(Mutex mtx, bool fromStartup)
        {
            List<Process> others = OtherInstances();
            bool hung = false;
            string otherVer = null;
            foreach (Process p in others)
            {
                if (IsHung(p)) hung = true;
                if (otherVer == null) otherVer = VersionOf(p);
            }
            string myVer = MyVersion();
            string question = null;
            if (others.Count > 0 && hung)
                question = "이미 실행 중인 바탕화면 폴더" + (otherVer != null ? " " + Short(otherVer) : "") + "이(가) 응답하지 않습니다.\n\n끝내고 새로 시작할까요?";
            else if (others.Count > 0 && otherVer != null && myVer != null && otherVer != myVer)
                question = "바탕화면 폴더 " + Short(otherVer) + "이(가) 이미 실행 중입니다.\n\n끝내고 " + Short(myVer) + " 버전으로 새로 시작할까요?";

            if (question == null || fromStartup)
            {
                try { EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowEventName); ev.Set(); } catch { }
                if (others.Count == 0 && !fromStartup)
                    MessageBox.Show("바탕화면 폴더가 이미 실행 중인 것 같습니다.\n알림 영역(화면 오른쪽 아래)의 아이콘을 확인해 주세요.\n\n계속 보이지 않으면 컴퓨터를 다시 시작한 뒤 실행해 보세요.",
                        Dialogs.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            if (MessageBox.Show(question, Dialogs.AppTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
            foreach (Process p in others)
            {
                try { p.Kill(); p.WaitForExit(5000); } catch { }
            }
            try
            {
                if (!mtx.WaitOne(5000))
                {
                    MessageBox.Show("이전 실행을 끝내지 못했습니다.\n작업 관리자(Ctrl+Shift+Esc)에서 DeskFolder를 끝낸 뒤 다시 실행해 주세요.",
                        Dialogs.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            catch (AbandonedMutexException) { } // 끝낸 실행이 놓고 간 잠금: 이제 이 실행이 갖는다
            return true;
        }

        static List<Process> OtherInstances()
        {
            List<Process> list = new List<Process>();
            int me = Process.GetCurrentProcess().Id;
            string myName = Process.GetCurrentProcess().ProcessName;
            foreach (Process p in Process.GetProcessesByName(myName))
                if (p.Id != me) list.Add(p);
            if (list.Count == 0)
            {
                // 실행 파일 이름을 바꿔 둔 경우: 제품 이름으로 찾는다
                foreach (Process p in Process.GetProcesses())
                {
                    if (p.Id == me) continue;
                    try
                    {
                        if (FileVersionInfo.GetVersionInfo(p.MainModule.FileName).ProductName == "DeskFolder") list.Add(p);
                    }
                    catch { }
                }
            }
            return list;
        }

        static bool IsHung(Process p)
        {
            try
            {
                if ((DateTime.Now - p.StartTime).TotalSeconds < 10) return false; // 방금 켜진 실행은 기다려 준다
                List<IntPtr> wins = Native.WindowsOfProcess(p.Id);
                if (wins.Count == 0) return true; // 정상 실행이면 숨은 창이라도 있다
                int n = 0;
                foreach (IntPtr h in wins)
                {
                    IntPtr r;
                    if (Native.SendMessageTimeout(h, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero, Native.SMTO_ABORTIFHUNG, 2000, out r) == IntPtr.Zero) return true;
                    if (++n >= 3) break;
                }
                return false;
            }
            catch { return false; }
        }

        static string VersionOf(Process p)
        {
            try { return FileVersionInfo.GetVersionInfo(p.MainModule.FileName).FileVersion; }
            catch { return null; }
        }

        static string MyVersion()
        {
            try { return FileVersionInfo.GetVersionInfo(Application.ExecutablePath).FileVersion; }
            catch { return null; }
        }

        static string Short(string v)
        {
            return v != null && v.EndsWith(".0") ? v.Substring(0, v.Length - 2) : v;
        }

        static int reported;

        static void Report(Exception ex)
        {
            if (ex == null) return;
            Store.Log(ex.ToString());
            if (Interlocked.Increment(ref reported) > 3) return;
            try
            {
                MessageBox.Show("오류가 발생했습니다. 계속 사용할 수 있지만, 같은 문제가 반복되면 아래 파일을 보내 주세요.\n\n" +
                    ex.Message + "\n\n기록 파일: " + (Store.DataDir ?? "") + "\\error.log", Dialogs.AppTitle,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }
        }
    }
}
