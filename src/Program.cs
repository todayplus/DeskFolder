using System;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("바탕화면 폴더")]
[assembly: AssemblyDescription("바탕화면 바로가기를 갤럭시 폴더처럼 묶어 주는 앱")]
[assembly: AssemblyProduct("DeskFolder")]
[assembly: AssemblyCopyright("© 2026 jkwoo")]
[assembly: AssemblyVersion("1.1.2.0")]
[assembly: AssemblyFileVersion("1.1.2.0")]

namespace DeskFolder
{
    internal static class Program
    {
        const string MutexName = "DeskFolder.jkwoo.SingleInstance";
        const string ShowEventName = "DeskFolder.jkwoo.Show";

        [STAThread]
        static void Main()
        {
            bool created;
            using (Mutex mtx = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    // 이미 실행 중이면 그 앱의 폴더들을 앞으로 불러오고 끝낸다
                    try { EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowEventName); ev.Set(); } catch { }
                    return;
                }
                try { Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Report(e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e) { Report(e.ExceptionObject as Exception); };

                AppContext ctx = new AppContext();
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
            }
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
