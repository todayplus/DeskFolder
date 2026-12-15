using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeskFolder
{
    // 앱 전체: 폴더 창들, 트레이 아이콘, 단축키, 탐색기 재시작 대응
    internal class AppContext : ApplicationContext
    {
        public const string Version = "1.1.6";
        public float Scale = 1f;
        public bool InternalDrop;
        readonly List<FolderForm> forms = new List<FolderForm>();
        NotifyIcon tray;
        MsgWindow msg;
        System.Windows.Forms.Timer watchdog;
        SynchronizationContext sync;
        int uiThreadId;
        bool offThreadLogged;
        bool allHidden;
        Icon appIcon;
        Native.WinEventDelegate fgProc; // 가비지 수집되지 않도록 붙잡아 둔다
        IntPtr fgHook;
        bool desktopShown;

        static readonly string[] ShellUiClasses = new string[] {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "Windows.UI.Core.CoreWindow",
            "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow", "ForegroundStaging",
            "MultitaskingViewFrame", "TaskSwitcherWnd" };

        // 전경 창이 바뀔 때: 바탕화면이 앞에 오면 폴더를 보이게, 다른 프로그램이 앞에 오면 그 뒤로
        void OnForegroundChanged(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                if (hwnd == IntPtr.Zero) return;
                string cls = Native.ClassOf(hwnd);
                if (cls == "WorkerW" || cls == "Progman")
                {
                    desktopShown = true;
                    foreach (FolderForm f in forms.ToArray()) if (!f.IsDisposed) f.SetDesktopLayer(true, IntPtr.Zero);
                    return;
                }
                if (Array.IndexOf(ShellUiClasses, cls) >= 0) return; // 작업 표시줄·시작 메뉴 등은 무시
                if (!desktopShown) return;
                desktopShown = false;
                foreach (FolderForm f in forms.ToArray()) if (!f.IsDisposed) f.SetDesktopLayer(false, hwnd);
            }
            catch (Exception ex) { Store.Log("전경 창 처리 오류: " + ex.Message); }
        }

        public AppContext(bool fromStartup)
        {
            // 가장 먼저: 나중에 실행할 일(메뉴 동작 등)을 UI 스레드로 보내는 통로를 직접 만든다.
            // (SynchronizationContext.Current를 그대로 쓰면, Screen 등이 먼저 끼워 넣은 '작업용 스레드로 보내는' 통로가
            //  잡혀 메뉴 동작이 다른 스레드에서 실행되고 오류가 났다)
            uiThreadId = Thread.CurrentThread.ManagedThreadId;
            sync = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(sync);

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Scale = Math.Max(1f, g.DpiX / 96f);
            Store.Init();
            Store.Log("시작 v" + Version + (fromStartup ? " (윈도우 시작 시 자동 실행)" : "") + " · 폴더 " + Store.Config.Folders.Count +
                "개 · 화면 " + Screen.PrimaryScreen.Bounds.Width + "x" + Screen.PrimaryScreen.Bounds.Height + " · 배율 " + Scale);
            appIcon = LoadAppIcon();

            bool firstRun = !Store.Config.FirstRunDone;
            if (Store.Config.Folders.Count == 0) CreateDefaultFolder();
            foreach (FolderData f in Store.Config.Folders.ToArray()) OpenForm(f);

            tray = new NotifyIcon();
            tray.Icon = appIcon;
            tray.Text = "바탕화면 폴더";
            tray.ContextMenuStrip = new ContextMenuStrip();
            tray.ContextMenuStrip.Font = new Font(Painter.FontName, 9.5f);
            tray.ContextMenuStrip.Opening += delegate { FillTrayMenu(tray.ContextMenuStrip); };
            FillTrayMenu(tray.ContextMenuStrip);
            tray.MouseClick += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) BringAllToFront(); };
            tray.Visible = true;

            msg = new MsgWindow(this);
            fgProc = OnForegroundChanged;
            try
            {
                fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, fgProc, 0, 0,
                    Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
            }
            catch (Exception ex) { Store.Log("전경 창 감시 등록 실패: " + ex.Message); }

            watchdog = new System.Windows.Forms.Timer();
            watchdog.Interval = 3000;
            watchdog.Tick += delegate { Watchdog(); };
            watchdog.Start();

            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            SystemEvents.SessionEnding += OnSessionEnding;
            Application.ApplicationExit += delegate { Cleanup(); };

            List<string> shown = new List<string>();
            foreach (FolderForm f in forms)
                shown.Add(f.Data.Name + (f.IsHandleCreated && f.Visible ? " " + f.Bounds : " (표시 안 됨)"));
            Store.Log("폴더 창: " + string.Join(" / ", shown.ToArray()));
            Defer(delegate { Store.Log("UI 스레드 전달 확인: " + (Thread.CurrentThread.ManagedThreadId == uiThreadId ? "정상" : "비정상")); });

            if (Store.StartupEnabled) Store.StartupEnabled = true; // 실행 파일을 옮겼어도 시작 프로그램 경로를 지금 위치로 맞춤

            if (firstRun)
            {
                Store.Config.FirstRunDone = true;
                Store.SaveSoon();
                tray.ShowBalloonTip(6000, "바탕화면 폴더",
                    "바탕화면의 바로가기 아이콘을 폴더로 끌어다 놓으세요.\n폴더를 오른쪽 클릭하면 메뉴가 열립니다.", ToolTipIcon.Info);
            }
            else if (!fromStartup)
            {
                // 직접 실행했을 때는 켜졌다는 것을 알려 준다
                tray.ShowBalloonTip(4000, "바탕화면 폴더 " + Version + " 실행 중",
                    "폴더가 보이지 않으면 알림 영역의 이 아이콘을 클릭하세요.", ToolTipIcon.Info);
            }
        }

        static Icon LoadAppIcon()
        {
            try
            {
                Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("DeskFolder.app.ico");
                if (s != null) return new Icon(s, SystemInformation.SmallIconSize);
            }
            catch { }
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { return SystemIcons.Application; }
        }

        void CreateDefaultFolder()
        {
            FolderData f = new FolderData();
            f.Name = "내 폴더";
            Size sz = FolderLayout.SizeFor(f, 4, 2, Scale);
            f.Width = sz.Width; f.Height = sz.Height;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            f.X = wa.Left + (int)(120 * Scale);
            f.Y = wa.Top + (int)(80 * Scale);
            Store.Config.Folders.Add(f);
            Store.SaveSoon();
        }

        FolderForm OpenForm(FolderData f)
        {
            FolderForm ff = new FolderForm(this, f);
            forms.Add(ff);
            if (!allHidden) ff.Show();
            return ff;
        }

        public FolderForm FormFor(FolderData d)
        {
            foreach (FolderForm f in forms) if (f.Data == d && !f.IsDisposed) return f;
            return null;
        }

        string NextFolderName()
        {
            for (int i = 1; ; i++)
            {
                string n = i == 1 ? "새 폴더" : "새 폴더 " + i;
                bool used = false;
                foreach (FolderData f in Store.Config.Folders) if (f.Name == n) { used = true; break; }
                if (!used) return n;
            }
        }

        public FolderData CreateFolder(Rectangle near, bool askName)
        {
            FolderData f = new FolderData();
            f.Name = NextFolderName();
            Size sz = FolderLayout.SizeFor(f, 4, 2, Scale);
            f.Width = sz.Width; f.Height = sz.Height;
            if (near.Width > 0)
            {
                Rectangle wa = Screen.FromRectangle(near).WorkingArea;
                int gap = (int)(16 * Scale);
                f.X = near.Right + gap; f.Y = near.Top;
                if (f.X + sz.Width > wa.Right) { f.X = near.Left - gap - sz.Width; }
                if (f.X < wa.Left) { f.X = near.Left + (int)(40 * Scale); f.Y = near.Top + (int)(40 * Scale); }
            }
            else
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                int k = Store.Config.Folders.Count % 6;
                f.X = wa.Left + (int)((160 + 36 * k) * Scale);
                f.Y = wa.Top + (int)((110 + 36 * k) * Scale);
            }
            Store.Config.Folders.Add(f);
            FolderForm ff = OpenForm(f);
            Store.SaveSoon();
            if (askName && ff != null)
            {
                ff.PopToFront();
                ff.RenameFolder();
            }
            return f;
        }

        public void DeleteFolder(FolderForm form, bool takeOut)
        {
            FolderData d = form.Data;
            List<string> errors = new List<string>();
            foreach (ItemData it in d.Items.ToArray())
            {
                try
                {
                    if (takeOut) Shell.MoveOutToDesktop(it);
                    else if (it.Owned) Shell.Recycle(it.Path);
                    Shell.RemoveCustomIcon(it);
                }
                catch (Exception ex) { errors.Add(it.Name + ": " + ex.Message); }
            }
            Store.Config.Folders.Remove(d);
            forms.Remove(form);
            form.ClosingByUser = true;
            form.Close();
            form.Dispose();
            Store.SaveNow();
            if (errors.Count > 0)
                Dialogs.Info(null, "일부 항목을 처리하지 못했습니다.\n\n" + string.Join("\n", errors.ToArray()));
        }

        // 끌어 놓기로 항목 옮기기 (key = 폴더Id|항목Id)
        public void MoveItem(string key, FolderForm target, int insertAt)
        {
            if (string.IsNullOrEmpty(key)) return;
            string[] parts = key.Split(new char[] { '|' });
            if (parts.Length != 2) return;
            FolderData src = Store.Config.Folders.Find(x => x.Id == parts[0]);
            if (src == null) return;
            ItemData it = src.Items.Find(x => x.Id == parts[1]);
            if (it == null) return;
            int old = src.Items.IndexOf(it);
            src.Items.RemoveAt(old);
            if (src == target.Data && old < insertAt) insertAt--;
            insertAt = Math.Max(0, Math.Min(target.Data.Items.Count, insertAt));
            target.Data.Items.Insert(insertAt, it);
            FolderForm sf = FormFor(src);
            if (sf != null && sf != target) sf.ItemsChanged();
            target.ItemsChanged();
        }

        public void MoveItemTo(ItemData it, FolderData from, FolderData to)
        {
            if (from == to || !from.Items.Contains(it)) return;
            from.Items.Remove(it);
            to.Items.Add(it);
            FolderForm a = FormFor(from), b = FormFor(to);
            if (a != null) a.ItemsChanged();
            if (b != null) b.ItemsChanged();
        }

        // ───────────── 트레이 메뉴 ─────────────

        ToolStripMenuItem MI(string text, Action onClick)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            if (onClick != null) mi.Click += delegate { Defer(onClick); };
            return mi;
        }

        // 닫힌 메뉴를 몇 초 뒤에 정리(바로 지우면 하위 메뉴를 다루던 윈도우가 지워진 메뉴를 건드려 오류가 난다)
        public void DisposeMenuLater(ContextMenuStrip m)
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 5000;
            t.Tick += delegate
            {
                t.Stop();
                t.Dispose();
                try
                {
                    if (m.IsDisposed) return;
                    if (m.Visible) { DisposeMenuLater(m); return; } // 아직 열려 있으면 다음에
                    m.Dispose();
                }
                catch (Exception ex) { Store.Log("메뉴 정리 오류: " + ex.Message); }
            };
            t.Start();
        }

        // 지금 처리 중인 메시지(메뉴 클릭 등)가 끝난 뒤 실행
        public void Defer(Action a)
        {
            sync.Post(delegate
            {
                if (Thread.CurrentThread.ManagedThreadId != uiThreadId && !offThreadLogged)
                {
                    offThreadLogged = true;
                    Store.Log("경고: 나중 실행 작업이 UI 스레드가 아닌 곳에서 실행됨");
                }
                try { a(); }
                catch (Exception ex) { Store.Log(ex.ToString()); Dialogs.Info(null, "오류가 발생했습니다.\n" + ex.Message); }
            }, null);
        }

        void FillTrayMenu(ContextMenuStrip m)
        {
            m.Items.Clear();
            m.ShowImageMargin = false;
            m.ShowCheckMargin = true;
            ToolStripMenuItem head = MI("바탕화면 폴더 " + Version, null);
            head.Enabled = false;
            m.Items.Add(head);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(MI("새 폴더 만들기", delegate { CreateFolder(Rectangle.Empty, true); }));
            m.Items.Add(MI("모든 폴더 앞으로 가져오기" + (msg != null && msg.HotkeyOk ? "  (Ctrl+Alt+F)" : ""), delegate { BringAllToFront(); }));
            m.Items.Add(MI("모든 폴더 펼치기", delegate { foreach (FolderForm f in forms.ToArray()) if (!f.IsDisposed) f.SetCollapsed(false, true); }));
            m.Items.Add(MI("모든 폴더 접기", delegate { foreach (FolderForm f in forms.ToArray()) if (!f.IsDisposed) f.SetCollapsed(true, false); }));
            ToolStripMenuItem hide = MI("폴더 숨기기", delegate { SetAllHidden(!allHidden); });
            hide.Checked = allHidden;
            m.Items.Add(hide);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(BuildSettingsMenu());
            m.Items.Add(MI("아이콘 새로 고침", delegate { IconLoader.Clear(); foreach (FolderForm f in forms) if (!f.IsDisposed) f.Render(); }));
            m.Items.Add(MI("사용법", delegate { ShowHelp(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(MI("끝내기", delegate { ExitApp(); }));
        }

        public ToolStripMenuItem BuildSettingsMenu()
        {
            ToolStripMenuItem s = new ToolStripMenuItem("환경설정");
            ToolStripMenuItem a = MI("윈도우 시작 시 자동 실행", delegate { Store.StartupEnabled = !Store.StartupEnabled; });
            a.Checked = Store.StartupEnabled;
            ToolStripMenuItem b = MI("바탕화면 바로가기를 넣으면 원본 옮기기 (바탕화면 정리)", delegate { Store.Config.MoveShortcutsOnDrop = !Store.Config.MoveShortcutsOnDrop; Store.SaveSoon(); });
            b.Checked = Store.Config.MoveShortcutsOnDrop;
            ToolStripMenuItem c = MI("한 번 클릭으로 실행", delegate { Store.Config.SingleClickLaunch = !Store.Config.SingleClickLaunch; Store.SaveSoon(); });
            c.Checked = Store.Config.SingleClickLaunch;
            s.DropDownItems.Add(a);
            s.DropDownItems.Add(b);
            s.DropDownItems.Add(c);
            s.DropDownItems.Add(new ToolStripSeparator());
            s.DropDownItems.Add(MI("백업 파일로 내보내기...", delegate { ExportBackup(); }));
            s.DropDownItems.Add(MI("백업 파일에서 복원...", delegate { ImportBackup(); }));
            s.DropDownItems.Add(new ToolStripSeparator());
            s.DropDownItems.Add(MI("데이터 폴더 열기", delegate { try { Process.Start("explorer.exe", "\"" + Store.DataDir + "\""); } catch { } }));
            return s;
        }

        // ───────────── 백업 · 복원 ─────────────

        void ExportBackup()
        {
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "폴더 구성 백업 파일 저장";
                dlg.Filter = "바탕화면 폴더 백업 (*.zip)|*.zip";
                dlg.FileName = "바탕화면폴더_백업_" + DateTime.Now.ToString("yyyyMMdd") + ".zip";
                dlg.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (dlg.ShowDialog() != DialogResult.OK) return;
                try
                {
                    Backup.Export(dlg.FileName);
                    Dialogs.Info(null, "백업 파일을 저장했습니다.\n" + dlg.FileName +
                        "\n\n다른 PC에서는 환경설정 → '백업 파일에서 복원'으로 불러오면 됩니다.");
                }
                catch (Exception ex)
                {
                    Store.Log("백업 실패: " + ex);
                    Dialogs.Info(null, "백업하지 못했습니다.\n" + ex.Message);
                }
            }
        }

        void ImportBackup()
        {
            string path;
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "복원할 백업 파일 고르기";
                dlg.Filter = "바탕화면 폴더 백업 (*.zip)|*.zip";
                dlg.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (dlg.ShowDialog() != DialogResult.OK) return;
                path = dlg.FileName;
            }
            int count;
            try { count = Backup.Peek(path); }
            catch (Exception ex)
            {
                Dialogs.Info(null, "백업 파일을 열지 못했습니다.\n" + ex.Message);
                return;
            }
            DialogResult r = MessageBox.Show(
                "백업 파일에 폴더 " + count + "개가 들어 있습니다.\n\n" +
                "예 : 지금 폴더 구성을 백업 내용으로 바꾸기\n" +
                "아니요 : 지금 폴더들은 두고 백업 폴더를 더하기\n" +
                "취소 : 그만두기\n\n" +
                "어느 쪽이든 지금 구성은 먼저 데이터 폴더의 Backups에 자동으로 저장됩니다.",
                Dialogs.AppTitle, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return;
            try
            {
                int n = Backup.Import(path, r == DialogResult.No);
                ReloadForms();
                Dialogs.Info(null, "폴더 " + n + "개를 " + (r == DialogResult.No ? "더했습니다." : "복원했습니다."));
            }
            catch (Exception ex)
            {
                Store.Log("복원 실패: " + ex);
                ReloadForms();
                Dialogs.Info(null, "복원하지 못했습니다.\n" + ex.Message + "\n\n복원 전 구성은 데이터 폴더의 Backups에 있습니다.");
            }
        }

        void ReloadForms()
        {
            foreach (FolderForm f in forms.ToArray())
            {
                f.ClosingByUser = true;
                try { f.Close(); f.Dispose(); } catch { }
            }
            forms.Clear();
            IconLoader.Clear();
            foreach (FolderData d in Store.Config.Folders.ToArray()) OpenForm(d);
        }

        void ShowHelp()
        {
            Dialogs.Info(null,
                "바탕화면 폴더 " + Version + "\n\n" +
                "• 바탕화면 아이콘을 폴더로 끌어다 놓으면 폴더에 들어갑니다.\n" +
                "• 폴더 안 아이콘을 더블클릭하면 실행됩니다.\n" +
                "• 테두리나 오른쪽 아래 모서리를 끌면 크기가 바뀝니다.\n" +
                "• 빈 곳이나 제목 줄을 끌면 폴더가 움직입니다.\n" +
                "• 접기(왼쪽 위 ⌄)를 누르면 갤럭시 폴더처럼 아이콘으로 접히고, 누르면 다시 펼쳐집니다.\n" +
                "• 제목을 더블클릭하면 폴더 이름을 바꿉니다.\n" +
                "• 아이콘을 다른 폴더로 끌면 옮겨지고, 바탕화면으로 끌면 꺼내집니다.\n" +
                "• 폴더나 아이콘을 오른쪽 클릭하면 색상·크기·정렬 등 메뉴가 나옵니다.\n" +
                "• 폴더 메뉴의 '마우스를 올리면 펼치기'를 켜면 올려 두기만 해도 열리고, 벗어나면 접힙니다.\n" +
                "• 아이콘 오른쪽 클릭 → '아이콘 바꾸기'로 원하는 그림을 쓸 수 있습니다.\n" +
                "• 정렬 → '자주 쓰는 순'은 실행 횟수대로 늘어놓습니다(자동 정렬도 가능).\n" +
                "• 환경설정 → '백업 파일로 내보내기/복원'으로 다른 PC에서 같은 구성을 씁니다.\n\n" +
                "단축키: Enter 실행 · F2 이름 바꾸기 · Del 삭제 · Esc 접기 · 화살표 선택\n" +
                "Ctrl+Alt+F 모든 폴더 앞으로\n\n" +
                "설정 저장 위치: " + Store.DataDir + "\n\n© 2026 jkwoo");
        }

        // ───────────── 전체 제어 ─────────────

        public void BringAllToFront()
        {
            if (allHidden) SetAllHidden(false);
            FolderForm last = null;
            foreach (FolderForm f in forms)
            {
                if (f.IsDisposed) continue;
                f.PopToFront();
                last = f;
            }
            if (last != null) { try { last.Activate(); } catch { } }
        }

        // 다른 곳에서 exe를 다시 실행했을 때
        public void PostBringToFront()
        {
            sync.Post(delegate
            {
                BringAllToFront();
                if (tray != null)
                    tray.ShowBalloonTip(3000, "바탕화면 폴더 " + Version, "이미 실행 중입니다. 폴더를 앞으로 가져왔습니다.", ToolTipIcon.Info);
            }, null);
        }

        void SetAllHidden(bool hide)
        {
            allHidden = hide;
            foreach (FolderForm f in forms)
            {
                if (f.IsDisposed) continue;
                if (hide) f.Hide(); else f.Show();
            }
        }

        void Watchdog()
        {
            if (allHidden) return;
            foreach (FolderData d in Store.Config.Folders.ToArray())
            {
                FolderForm f = FormFor(d);
                if (f == null || !f.IsHandleCreated)
                {
                    // 탐색기가 다시 시작되며 창이 사라진 경우 다시 만든다
                    if (f != null)
                    {
                        forms.Remove(f);
                        try { f.ClosingByUser = true; f.Dispose(); } catch { }
                    }
                    OpenForm(d);
                }
            }
        }

        public void OnExplorerRestarted()
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 1500;
            t.Tick += delegate { t.Stop(); t.Dispose(); Watchdog(); };
            t.Start();
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            sync.Post(delegate { foreach (FolderForm f in forms) if (!f.IsDisposed && f.IsHandleCreated) f.Reposition(); }, null);
        }

        void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            Store.SaveNow();
        }

        void Cleanup()
        {
            Store.SaveNow();
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            if (msg != null) { msg.Release(); msg = null; }
            if (fgHook != IntPtr.Zero) { try { Native.UnhookWinEvent(fgHook); } catch { } fgHook = IntPtr.Zero; }
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
        }

        public void ExitApp()
        {
            Store.SaveNow();
            if (watchdog != null) watchdog.Stop();
            foreach (FolderForm f in forms.ToArray())
            {
                f.ClosingByUser = true;
                try { f.Close(); } catch { }
            }
            Cleanup();
            ExitThread();
        }
    }

    // 숨은 창: 'TaskbarCreated'(탐색기 재시작) 알림과 전역 단축키를 받는다
    internal class MsgWindow : NativeWindow
    {
        readonly AppContext ctx;
        readonly int wmTaskbarCreated;
        public bool HotkeyOk;

        public MsgWindow(AppContext c)
        {
            ctx = c;
            wmTaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
            CreateParams cp = new CreateParams();
            cp.Caption = "DeskFolderMsg";
            CreateHandle(cp);
            try { HotkeyOk = Native.RegisterHotKey(Handle, 1, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, (int)Keys.F); }
            catch { HotkeyOk = false; }
        }

        public void Release()
        {
            try { if (HotkeyOk) Native.UnregisterHotKey(Handle, 1); } catch { }
            DestroyHandle();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == wmTaskbarCreated && wmTaskbarCreated != 0) ctx.OnExplorerRestarted();
            else if (m.Msg == Native.WM_HOTKEY) ctx.BringAllToFront();
            base.WndProc(ref m);
        }
    }
}
