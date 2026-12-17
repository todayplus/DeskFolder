using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace DeskFolder
{
    // 바탕화면에 떠 있는 폴더 하나(펼친 상태 = 앱 격자, 접힌 상태 = 갤럭시식 폴더 아이콘)
    internal class FolderForm : Form
    {
        public const string InternalFormat = "DeskFolder.Item";
        public readonly FolderData Data;
        readonly AppContext ctx;
        readonly float S;
        readonly ViewState vs = new ViewState();
        FolderLayout lay;

        enum Mode { None, Move, Resize, ItemPress, TilePress, ButtonPress }
        Mode mode = Mode.None;
        Point pressScreen;
        Rectangle pressBounds;
        int resizeEdges;
        int pressItem = -1;
        HeaderButton pressButton = HeaderButton.None;
        bool expandedByDrag;
        public bool ClosingByUser;
        int suppressAutoCollapse;
        DateTime lastLaunch = DateTime.MinValue;
        DateTime expandedAt = DateTime.MinValue;
        int lastLaunchIndex = -1;

        readonly ToolTip tip = new ToolTip();
        readonly Timer tipTimer = new Timer();
        readonly Timer fadeTimer = new Timer();
        readonly Timer hoverTimer = new Timer();   // 마우스를 올려 두면 펼치기
        readonly Timer leaveTimer = new Timer();   // 마우스가 벗어나면 다시 접기
        bool expandedByHover;
        bool hoverArmed = true;   // 마우스가 한 번 벗어난 뒤에야 다시 '올려 펼치기'가 동작
        int outsideTicks;
        int tipFor = -1;
        int fadeAlpha = 255;
        Bitmap frame;
        bool ulwLogged;

        public FolderForm(AppContext ctx, FolderData data)
        {
            this.ctx = ctx;
            this.Data = data;
            this.S = ctx.Scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AllowDrop = true;
            Text = data.Name;
            TopMost = data.TopMost;
            Bounds = TargetBounds();
            tip.ShowAlways = true; // 폴더 창이 비활성이어도 툴팁 표시
            tipTimer.Interval = 650;
            tipTimer.Tick += delegate { tipTimer.Stop(); ShowTip(); };
            fadeTimer.Interval = 15;
            fadeTimer.Tick += FadeTick;
            hoverTimer.Interval = 400;
            hoverTimer.Tick += delegate { hoverTimer.Stop(); HoverOpen(); };
            leaveTimer.Interval = 250;
            leaveTimer.Tick += delegate { LeaveCheck(); };
            if (Data.AutoSortByUse) Shell.SortByUse(Data.Items);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Render(); }
            catch (Exception ex) { Store.Log("첫 화면 그리기 실패(" + Data.Name + "): " + ex); }
            if (Data.HoverExpand && !Data.Collapsed) StartLeaveWatch();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Alt+F4로 닫으려 하면 닫지 않고 접기만 한다
            if (!ClosingByUser && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                SetCollapsed(true, false);
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tipTimer.Dispose();
                fadeTimer.Dispose();
                hoverTimer.Dispose();
                leaveTimer.Dispose();
                tip.Dispose();
                if (frame != null) { frame.Dispose(); frame = null; }
            }
            base.Dispose(disposing);
        }

        // ───────────── 바탕화면 붙이기 / 위치 ─────────────

        const uint LayerFlags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;

        // 바탕화면이 앞에 나오면(Win+D, 바탕화면 클릭) 잠시 맨 위에 두어 보이게 하고,
        // 다른 프로그램을 쓰기 시작하면 그 창 뒤로 내린다.
        public void SetDesktopLayer(bool desktopShown, IntPtr fg)
        {
            if (!IsHandleCreated || IsDisposed || !Visible || !Data.AttachToDesktop || Data.TopMost) return;
            if (desktopShown)
            {
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, LayerFlags);
            }
            else
            {
                Native.SetWindowPos(Handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0, LayerFlags);
                if (fg != IntPtr.Zero && !Native.IsTopmost(fg)) Native.SetWindowPos(Handle, fg, 0, 0, 0, 0, LayerFlags);
            }
        }

        void DropDesktopLayer()
        {
            if (IsHandleCreated && !Data.TopMost) Native.SetWindowPos(Handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0, LayerFlags);
        }

        Size ExpandedSize()
        {
            Size min = FolderLayout.MinSize(Data, S);
            return new Size(Math.Max(min.Width, Data.Width), Math.Max(min.Height, Data.Height));
        }

        public Rectangle TargetBounds()
        {
            Size sz = Data.Collapsed ? FolderLayout.CollapsedSize(Data, S) : ExpandedSize();
            return ClampToScreen(new Rectangle(new Point(Data.X, Data.Y), sz));
        }

        static Rectangle ClampToScreen(Rectangle r)
        {
            Rectangle wa = Screen.FromPoint(new Point(r.X + 20, r.Y + 20)).WorkingArea;
            int w = Math.Min(r.Width, wa.Width), h = Math.Min(r.Height, wa.Height);
            int x = r.X, y = r.Y;
            if (x + w > wa.Right) x = wa.Right - w;
            if (y + h > wa.Bottom) y = wa.Bottom - h;
            if (x < wa.Left) x = wa.Left;
            if (y < wa.Top) y = wa.Top;
            return new Rectangle(x, y, w, h);
        }

        public void Reposition()
        {
            RenderAt(TargetBounds());
        }

        // ───────────── 그리기 ─────────────

        Bitmap GetIcon(ItemData it)
        {
            return IconLoader.Get(Shell.IconFor(it), FolderLayout.IconPxFor(Data, S));
        }

        public void Render()
        {
            if (!IsHandleCreated || IsDisposed) return;
            RenderAt(Bounds);
        }

        void RenderAt(Rectangle b)
        {
            if (!IsHandleCreated || IsDisposed) return;
            Bitmap bmp;
            if (Data.Collapsed)
            {
                bmp = Painter.PaintCollapsed(Data, S, vs, GetIcon);
            }
            else
            {
                lay = FolderLayout.Expanded(Data, b.Width, b.Height, S);
                if (vs.ScrollY > lay.MaxScroll) vs.ScrollY = lay.MaxScroll;
                if (vs.ScrollY < 0) vs.ScrollY = 0;
                bmp = Painter.PaintExpanded(Data, lay, vs, GetIcon);
            }
            if (frame != null) frame.Dispose();
            frame = bmp;
            if (!Native.SetBitmap(Handle, frame, b.Location, (byte)fadeAlpha) && !ulwLogged)
            {
                ulwLogged = true;
                Store.Log("UpdateLayeredWindow 실패: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            }
            UpdateBounds(); // UpdateLayeredWindow가 바꾼 실제 위치·크기를 WinForms에 반영
        }

        void FadeTick(object sender, EventArgs e)
        {
            fadeAlpha = Math.Min(255, fadeAlpha + 45);
            if (frame != null && IsHandleCreated) Native.SetBitmap(Handle, frame, Location, (byte)fadeAlpha);
            if (fadeAlpha >= 255) fadeTimer.Stop();
        }

        public void SetCollapsed(bool c, bool fade)
        {
            if (Data.Collapsed == c) return;
            Data.Collapsed = c;
            vs.Hover = -1; vs.HoverButton = HeaderButton.None; vs.TileHover = false; vs.Selected = -1;
            vs.DropActive = false; vs.DropInsert = -1;
            HideTip();
            hoverTimer.Stop();
            leaveTimer.Stop();
            expandedByHover = false;
            if (Data.AutoSortByUse) Shell.SortByUse(Data.Items);
            if (!c) expandedAt = DateTime.Now;
            if (!c && fade) { fadeAlpha = 70; fadeTimer.Start(); }
            else { fadeTimer.Stop(); fadeAlpha = 255; }
            RenderAt(TargetBounds());
            Cursor = Cursors.Default;
            if (!c && Data.HoverExpand) StartLeaveWatch(); // 클릭·끌어 놓기로 펼쳐도 마우스가 벗어나면 접는다
            Store.SaveSoon();
        }

        // '마우스를 올리면 펼치기'가 켜져 있으면, 펼쳐진 폴더에서 마우스가 벗어날 때 접는다
        void StartLeaveWatch()
        {
            expandedByHover = true;
            outsideTicks = 0;
            leaveTimer.Start();
        }

        public void ItemsChanged()
        {
            vs.Hover = -1;
            if (vs.Selected >= Data.Items.Count) vs.Selected = -1;
            Render();
            Store.SaveSoon();
        }

        public void PopToFront()
        {
            if (!Visible) Show();
            if (!Data.TopMost) { TopMost = true; TopMost = false; }
        }

        // ───────────── 툴팁 ─────────────

        void ScheduleTip(int idx)
        {
            if (idx == tipFor) return;
            HideTip();
            tipFor = idx;
            if (idx != -1) tipTimer.Start();
        }

        void HideTip()
        {
            tipTimer.Stop();
            tipFor = -1;
            try { tip.Hide(this); } catch { }
        }

        void ShowTip()
        {
            if (!IsHandleCreated || mode != Mode.None) return;
            string text = null;
            if (tipFor == -2)
                text = Data.Name + "\n앱 " + Data.Items.Count + "개 · " + (Data.HoverExpand ? "마우스를 올리면" : "클릭하면") + " 펼쳐집니다";
            else if (tipFor >= 0 && tipFor < Data.Items.Count)
            {
                ItemData it = Data.Items[tipFor];
                string target = Shell.ResolveTarget(it);
                text = it.Name + (string.IsNullOrEmpty(target) ? "" : "\n" + target);
                if (it.LaunchCount > 0) text += "\n실행 " + it.LaunchCount + "회";
                if (!Shell.Exists(it)) text += "\n(파일을 찾을 수 없음)";
            }
            if (text == null) return;
            Point p = PointToClient(Cursor.Position);
            tip.Show(text, this, p.X + (int)(14 * S), p.Y + (int)(22 * S), 5000);
        }

        // ───────────── 마우스 ─────────────

        bool JustExpanded { get { return (DateTime.Now - expandedAt).TotalMilliseconds < SystemInformation.DoubleClickTime + 100; } }

        int Threshold { get { return Math.Max(SystemInformation.DragSize.Width, (int)(5 * S)); } }

        static int Dist(Point a, Point b) { return Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)); }

        int EdgeAt(Point p)
        {
            if (Data.Collapsed || Data.Locked) return 0;
            int e = (int)Math.Round(7 * S), ed = 0;
            if (p.X < e) ed |= 1;
            if (p.Y < e) ed |= 2;
            if (p.X >= Width - e) ed |= 4;
            if (p.Y >= Height - e) ed |= 8;
            if (lay != null && lay.Grip.Contains(p)) ed = 4 | 8;
            return ed;
        }

        static Cursor CursorFor(int ed)
        {
            switch (ed)
            {
                case 1: case 4: return Cursors.SizeWE;
                case 2: case 8: return Cursors.SizeNS;
                case 3: case 12: return Cursors.SizeNWSE;
                case 6: case 9: return Cursors.SizeNESW;
                default: return Cursors.Default;
            }
        }

        HeaderButton ButtonAt(Point p)
        {
            if (Data.Collapsed || lay == null) return HeaderButton.None;
            if (lay.BtnCollapse.Contains(p)) return HeaderButton.Collapse;
            if (lay.BtnAdd.Contains(p)) return HeaderButton.Add;
            if (lay.BtnMenu.Contains(p)) return HeaderButton.Menu;
            if (lay.TitleRect.Contains(p)) return HeaderButton.Title;
            return HeaderButton.None;
        }

        void UpdateHover(Point p)
        {
            if (Data.Collapsed)
            {
                bool h = ClientRectangle.Contains(p);
                if (h != vs.TileHover) { vs.TileHover = h; Render(); }
                if (h && Data.HoverExpand && hoverArmed && mode == Mode.None) { if (!hoverTimer.Enabled) hoverTimer.Start(); }
                else hoverTimer.Stop();
                ScheduleTip(h && !Data.HoverExpand ? -2 : -1);
                Cursor = Cursors.Default;
                return;
            }
            if (lay == null) return;
            int ed = EdgeAt(p);
            Cursor = CursorFor(ed);
            HeaderButton hb = ed == 0 ? ButtonAt(p) : HeaderButton.None;
            int hi = (ed == 0 && hb == HeaderButton.None) ? lay.HitItem(p, vs.ScrollY) : -1;
            ScheduleTip(hi);
            if (hb != vs.HoverButton || hi != vs.Hover)
            {
                vs.HoverButton = hb;
                vs.Hover = hi;
                Render();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point scr = Cursor.Position;
            if (mode != Mode.None && Control.MouseButtons == MouseButtons.None)
            {
                // 단추를 뗀 신호를 놓친 경우(대화상자가 끼어드는 등): 눌린 상태를 풀어야 올려 펼치기 등이 다시 동작한다
                if (mode == Mode.Move || mode == Mode.Resize) Store.SaveSoon();
                mode = Mode.None;
                Capture = false;
            }
            switch (mode)
            {
                case Mode.Move: DoMove(scr); return;
                case Mode.Resize: DoResize(scr); return;
                case Mode.ItemPress:
                    if (Dist(scr, pressScreen) > Threshold)
                    {
                        int idx = pressItem;
                        mode = Mode.None;
                        Capture = false;
                        StartItemDrag(idx);
                    }
                    return;
                case Mode.TilePress:
                    if (Dist(scr, pressScreen) > Threshold * 2 && !Data.Locked)
                    {
                        mode = Mode.Move;
                        HideTip();
                    }
                    return;
                case Mode.ButtonPress:
                    return;
            }
            UpdateHover(e.Location);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverTimer.Stop();
            hoverArmed = true;
            if (mode != Mode.None) return;
            HideTip();
            if (vs.Hover != -1 || vs.HoverButton != HeaderButton.None || vs.TileHover)
            {
                vs.Hover = -1; vs.HoverButton = HeaderButton.None; vs.TileHover = false;
                Render();
            }
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            HideTip();
            hoverTimer.Stop();
            if (e.Button != MouseButtons.Left) return;
            if (!Data.Collapsed && JustExpanded) return; // 폴더를 더블클릭해 펼친 경우 두 번째 클릭은 무시
            pressScreen = Cursor.Position;
            pressBounds = Bounds;
            if (Data.Collapsed)
            {
                mode = Mode.TilePress;
                Capture = true;
                return;
            }
            if (lay == null) return;
            int ed = EdgeAt(e.Location);
            if (ed != 0)
            {
                mode = Mode.Resize;
                resizeEdges = ed;
                Capture = true;
                return;
            }
            HeaderButton hb = ButtonAt(e.Location);
            if (hb == HeaderButton.Collapse || hb == HeaderButton.Add || hb == HeaderButton.Menu)
            {
                mode = Mode.ButtonPress;
                pressButton = hb;
                return;
            }
            int idx = lay.HitItem(e.Location, vs.ScrollY);
            if (idx >= 0)
            {
                vs.Selected = idx;
                mode = Mode.ItemPress;
                pressItem = idx;
                Capture = true;
                Render();
                return;
            }
            if (vs.Selected != -1) { vs.Selected = -1; Render(); }
            if (!Data.Locked)
            {
                mode = Mode.Move;
                Capture = true;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Mode m = mode;
            mode = Mode.None;
            Capture = false;
            if (e.Button == MouseButtons.Right)
            {
                if (m == Mode.None) ShowContextMenu(e.Location);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            switch (m)
            {
                case Mode.Move:
                    Store.SaveSoon();
                    break;
                case Mode.Resize:
                    FinishResize();
                    break;
                case Mode.TilePress:
                    if (Dist(Cursor.Position, pressScreen) <= Threshold * 2)
                    {
                        SetCollapsed(false, true);
                        Activate();
                    }
                    break;
                case Mode.ButtonPress:
                    if (ButtonAt(e.Location) == pressButton) OnHeaderButton(pressButton);
                    break;
                case Mode.ItemPress:
                    if (Store.Config.SingleClickLaunch) LaunchAt(pressItem, false);
                    break;
            }
            UpdateHover(e.Location);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || Data.Collapsed || lay == null || JustExpanded) return;
            if (ButtonAt(e.Location) == HeaderButton.Title) { RenameFolder(); return; }
            int idx = lay.HitItem(e.Location, vs.ScrollY);
            if (idx >= 0 && !Store.Config.SingleClickLaunch) LaunchAt(idx, false);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Data.Collapsed || lay == null || lay.MaxScroll == 0) return;
            int notches = Math.Max(1, Math.Abs(e.Delta) / 120);
            int ny = vs.ScrollY - Math.Sign(e.Delta) * notches * Math.Max(20, lay.CellH / 2);
            ny = Math.Max(0, Math.Min(lay.MaxScroll, ny));
            if (ny != vs.ScrollY)
            {
                vs.ScrollY = ny;
                vs.Hover = lay.HitItem(PointToClient(Cursor.Position), vs.ScrollY);
                HideTip();
                Render();
            }
        }

        void DoMove(Point scr)
        {
            Point np = new Point(pressBounds.X + scr.X - pressScreen.X, pressBounds.Y + scr.Y - pressScreen.Y);
            Rectangle wa = Screen.FromPoint(scr).WorkingArea;
            int d = (int)(12 * S);
            if (Math.Abs(np.X - wa.Left) < d) np.X = wa.Left;
            if (Math.Abs(np.X + Width - wa.Right) < d) np.X = wa.Right - Width;
            if (Math.Abs(np.Y - wa.Top) < d) np.Y = wa.Top;
            if (Math.Abs(np.Y + Height - wa.Bottom) < d) np.Y = wa.Bottom - Height;
            Location = np;
            Data.X = np.X;
            Data.Y = np.Y;
        }

        void DoResize(Point scr)
        {
            int dx = scr.X - pressScreen.X, dy = scr.Y - pressScreen.Y;
            Rectangle r = pressBounds;
            Size min = FolderLayout.MinSize(Data, S);
            int left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;
            if ((resizeEdges & 1) != 0) left = Math.Min(r.Left + dx, right - min.Width);
            if ((resizeEdges & 4) != 0) right = Math.Max(r.Right + dx, left + min.Width);
            if ((resizeEdges & 2) != 0) top = Math.Min(r.Top + dy, bottom - min.Height);
            if ((resizeEdges & 8) != 0) bottom = Math.Max(r.Bottom + dy, top + min.Height);
            RenderAt(Rectangle.FromLTRB(left, top, right, bottom));
        }

        // 크기 조절을 끝내면 아이콘 칸에 딱 맞게 맞춘다
        void FinishResize()
        {
            Rectangle b = Bounds;
            FolderLayout L = FolderLayout.Expanded(Data, b.Width, b.Height, S);
            int cols = Math.Max(1, (int)Math.Round((b.Width - 2.0 * L.Pad) / L.CellW));
            int rows = Math.Max(1, (int)Math.Round((b.Height - L.Header - L.Pad) / (double)L.CellH));
            Size sz = FolderLayout.SizeFor(Data, cols, rows, S);
            Size min = FolderLayout.MinSize(Data, S);
            sz = new Size(Math.Max(min.Width, sz.Width), Math.Max(min.Height, sz.Height));
            int x = (resizeEdges & 1) != 0 ? b.Right - sz.Width : b.X;
            int y = (resizeEdges & 2) != 0 ? b.Bottom - sz.Height : b.Y;
            Data.Width = sz.Width; Data.Height = sz.Height;
            Data.X = x; Data.Y = y;
            RenderAt(new Rectangle(x, y, sz.Width, sz.Height));
            Store.SaveSoon();
        }

        // ───────────── 키보드 ─────────────

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (Data.Collapsed)
            {
                if (keyData == Keys.Enter || keyData == Keys.Space) { SetCollapsed(false, true); return true; }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            int n = Data.Items.Count;
            int cols = lay != null ? lay.Cols : 1;
            switch (keyData)
            {
                case Keys.Escape: SetCollapsed(true, false); return true;
                case Keys.Enter: if (vs.Selected >= 0) LaunchAt(vs.Selected, false); return true;
                case Keys.Control | Keys.Shift | Keys.Enter: if (vs.Selected >= 0) LaunchAt(vs.Selected, true); return true;
                case Keys.F2:
                    if (vs.Selected >= 0 && vs.Selected < n) RenameItem(Data.Items[vs.Selected]); else RenameFolder();
                    return true;
                case Keys.Delete: if (vs.Selected >= 0 && vs.Selected < n) DeleteItem(Data.Items[vs.Selected]); return true;
                case Keys.Left: MoveSel(-1); return true;
                case Keys.Right: MoveSel(1); return true;
                case Keys.Up: MoveSel(-cols); return true;
                case Keys.Down: MoveSel(cols); return true;
                case Keys.Home: MoveSelTo(0); return true;
                case Keys.End: MoveSelTo(n - 1); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void MoveSel(int d)
        {
            if (Data.Items.Count == 0) return;
            MoveSelTo(vs.Selected < 0 ? 0 : vs.Selected + d);
        }

        void MoveSelTo(int i)
        {
            int n = Data.Items.Count;
            if (n == 0 || lay == null) return;
            i = Math.Max(0, Math.Min(n - 1, i));
            vs.Selected = i;
            Rectangle c = lay.Cell(i, 0);
            int top = c.Y - lay.Grid.Y, bottom = c.Bottom - lay.Grid.Y;
            if (top < vs.ScrollY) vs.ScrollY = top;
            if (bottom > vs.ScrollY + lay.Grid.Height) vs.ScrollY = bottom - lay.Grid.Height;
            Render();
        }

        // ───────────── 실행 ─────────────

        void LaunchAt(int idx, bool admin)
        {
            if (idx < 0 || idx >= Data.Items.Count) return;
            if (!admin && idx == lastLaunchIndex && (DateTime.Now - lastLaunch).TotalMilliseconds < SystemInformation.DoubleClickTime + 200)
                return; // 같은 아이콘이 겹쳐서 두 번 실행되는 것 방지
            lastLaunch = DateTime.Now;
            lastLaunchIndex = idx;
            ItemData it = Data.Items[idx];
            bool ok;
            suppressAutoCollapse++;
            try { ok = Shell.Launch(it, admin, this); }
            finally { suppressAutoCollapse--; }
            if (ok)
            {
                it.LaunchCount++;
                it.LastLaunch = DateTime.Now;
                Store.SaveSoon();
            }
            if (Data.CollapseAfterLaunch) SetCollapsed(true, false);
        }

        // ───────────── 마우스 올려 펼치기 ─────────────

        void HoverOpen()
        {
            if (!Data.Collapsed || !Data.HoverExpand || mode != Mode.None || IsDisposed) return;
            if (!Bounds.Contains(Cursor.Position)) return;
            SetCollapsed(false, true);           // 펼치면서 '벗어나면 접기' 감시도 시작된다
            expandedAt = DateTime.MinValue;      // 클릭으로 연 것이 아니므로 첫 클릭을 막지 않음
        }

        void LeaveCheck()
        {
            if (!expandedByHover || Data.Collapsed || IsDisposed) { leaveTimer.Stop(); expandedByHover = false; return; }
            // 끌기·메뉴·대화상자 중이거나 마우스가 안에 있으면 그대로 둔다
            if (mode != Mode.None || suppressAutoCollapse > 0 || vs.DropActive || Bounds.Contains(Cursor.Position))
            {
                outsideTicks = 0;
                return;
            }
            if (++outsideTicks >= 2)
            {
                SetCollapsed(true, false);
                // 접힌 아이콘이 마우스 바로 밑이면, 마우스가 한 번 벗어날 때까지 다시 열지 않는다(열고 닫기 반복 방지)
                hoverArmed = !Bounds.Contains(Cursor.Position);
            }
        }

        void LaunchItem(ItemData it, bool admin)
        {
            LaunchAt(Data.Items.IndexOf(it), admin);
        }

        // ───────────── 끌어서 옮기기·꺼내기 ─────────────

        void StartItemDrag(int idx)
        {
            if (idx < 0 || idx >= Data.Items.Count) return;
            ItemData it = Data.Items[idx];
            HideTip();
            DataObject d = new DataObject();
            d.SetData(InternalFormat, Data.Id + "|" + it.Id);
            if (Shell.Exists(it))
            {
                StringCollection sc = new StringCollection();
                sc.Add(it.Path);
                d.SetFileDropList(sc);
            }
            // 보관함 바로가기는 '이동'(바탕화면으로 꺼내기), 원본 경로 항목은 '바로가기 만들기'만 허용(원본 파일 보호)
            DragDropEffects allowed = it.Owned ? (DragDropEffects.Move | DragDropEffects.Copy) : DragDropEffects.Link;
            vs.Dragging = idx;
            Render();
            ctx.InternalDrop = false;
            DragDropEffects res = DragDropEffects.None;
            suppressAutoCollapse++;
            try { res = DoDragDrop(d, allowed); }
            catch (Exception ex) { Store.Log("끌기 오류: " + ex.Message); }
            finally { suppressAutoCollapse--; }
            vs.Dragging = -1;
            if (!ctx.InternalDrop && Data.Items.Contains(it))
            {
                bool gone = it.Owned ? !File.Exists(it.Path) : res == DragDropEffects.Link;
                if (gone) Data.Items.Remove(it);
            }
            ctx.InternalDrop = false;
            if (!IsDisposed) ItemsChanged();
        }

        DragDropEffects DropEffectFor(DragEventArgs e)
        {
            if (e.Data.GetDataPresent(InternalFormat))
            {
                if ((e.AllowedEffect & DragDropEffects.Move) != 0) return DragDropEffects.Move;
                if ((e.AllowedEffect & DragDropEffects.Link) != 0) return DragDropEffects.Link;
                return DragDropEffects.None;
            }
            // 우리가 직접 옮기므로 탐색기에는 '복사'로 알려 원본을 지우지 않게 한다
            if (e.Data.GetDataPresent(DataFormats.FileDrop) || GetUrl(e.Data) != null)
            {
                if ((e.AllowedEffect & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
                if ((e.AllowedEffect & DragDropEffects.Link) != 0) return DragDropEffects.Link;
            }
            return DragDropEffects.None;
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            if (Data.Collapsed && DropEffectFor(e) != DragDropEffects.None)
            {
                expandedByDrag = true;
                SetCollapsed(false, false);
            }
            UpdateDrag(e);
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            UpdateDrag(e);
        }

        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            vs.DropActive = false;
            vs.DropInsert = -1;
            if (expandedByDrag)
            {
                expandedByDrag = false;
                SetCollapsed(true, false);
            }
            else Render();
        }

        void UpdateDrag(DragEventArgs e)
        {
            DragDropEffects eff = DropEffectFor(e);
            e.Effect = eff;
            bool active = eff != DragDropEffects.None;
            int ins = -1;
            int oldScroll = vs.ScrollY;
            if (active && !Data.Collapsed && lay != null)
            {
                Point p = PointToClient(new Point(e.X, e.Y));
                // 위아래 가장자리에 가져가면 스크롤
                int edge = (int)(24 * S);
                if (lay.MaxScroll > 0)
                {
                    if (p.Y < lay.Grid.Y + edge && vs.ScrollY > 0) vs.ScrollY = Math.Max(0, vs.ScrollY - (int)(10 * S));
                    else if (p.Y > lay.Grid.Bottom - edge && vs.ScrollY < lay.MaxScroll) vs.ScrollY = Math.Min(lay.MaxScroll, vs.ScrollY + (int)(10 * S));
                }
                ins = lay.InsertIndex(p, vs.ScrollY);
            }
            if (active != vs.DropActive || ins != vs.DropInsert || oldScroll != vs.ScrollY)
            {
                vs.DropActive = active;
                vs.DropInsert = ins;
                Render();
            }
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            expandedByDrag = false;
            int ins = vs.DropInsert;
            vs.DropActive = false;
            vs.DropInsert = -1;
            if (ins < 0) ins = Data.Items.Count;
            List<string> errors = new List<string>();
            try
            {
                if (e.Data.GetDataPresent(InternalFormat))
                {
                    string key = e.Data.GetData(InternalFormat) as string;
                    ctx.InternalDrop = true;
                    ctx.MoveItem(key, this, ins);
                }
                else if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (paths != null) Shell.AddPaths(Data, paths, ins, errors);
                    if (Shell.CopiedOnly.Count > 0) errors.Add(CopiedNote());
                }
                else
                {
                    string url = GetUrl(e.Data);
                    if (url != null) Shell.AddUrl(Data, url, GetUrlTitle(e.Data), ins);
                }
            }
            catch (Exception ex) { errors.Add(ex.Message); }
            ItemsChanged();
            if (errors.Count > 0)
            {
                ctx.Defer(delegate
                {
                    if (IsDisposed) return;
                    Guarded(delegate { Dialogs.Info(this, string.Join("\n\n", errors.ToArray())); });
                });
            }
        }

        static string CopiedNote()
        {
            return "아래 바로가기는 '모든 사용자' 바탕화면에 있어서 폴더에 복사만 했습니다.\n" +
                   "바탕화면에 남은 원본은 직접 지워 주세요(관리자 확인 창이 뜰 수 있습니다).\n\n• " +
                   string.Join("\n• ", Shell.CopiedOnly.ToArray());
        }

        static string ReadStreamText(object o, Encoding enc)
        {
            MemoryStream ms = o as MemoryStream;
            if (ms == null) return null;
            string s = enc.GetString(ms.ToArray());
            int z = s.IndexOf('\0');
            if (z >= 0) s = s.Substring(0, z);
            return s.Trim();
        }

        static bool LooksLikeUrl(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOfAny(new char[] { ' ', '\n', '\r', '\t' }) >= 0) return false;
            return s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        static string GetUrl(IDataObject d)
        {
            try
            {
                string s = null;
                if (d.GetDataPresent("UniformResourceLocatorW")) s = ReadStreamText(d.GetData("UniformResourceLocatorW"), Encoding.Unicode);
                else if (d.GetDataPresent("UniformResourceLocator")) s = ReadStreamText(d.GetData("UniformResourceLocator"), Encoding.Default);
                else if (d.GetDataPresent(DataFormats.UnicodeText)) s = (d.GetData(DataFormats.UnicodeText) as string ?? "").Trim();
                return LooksLikeUrl(s) ? s : null;
            }
            catch { return null; }
        }

        static string GetUrlTitle(IDataObject d)
        {
            try
            {
                if (!d.GetDataPresent("FileGroupDescriptorW")) return null;
                MemoryStream ms = d.GetData("FileGroupDescriptorW") as MemoryStream;
                if (ms == null) return null;
                byte[] b = ms.ToArray();
                if (b.Length < 4 + 592) return null;
                string name = Encoding.Unicode.GetString(b, 4 + 72, 520);
                int z = name.IndexOf('\0');
                if (z >= 0) name = name.Substring(0, z);
                if (name.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                return name.Trim().Length == 0 ? null : name.Trim();
            }
            catch { return null; }
        }

        // ───────────── 자동 접기 ─────────────

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            HideTip();
            if (Data.AutoCollapse && !Data.Collapsed && suppressAutoCollapse == 0 && mode == Mode.None)
                SetCollapsed(true, false);
        }

        T Guarded<T>(Func<T> f)
        {
            suppressAutoCollapse++;
            try { return f(); }
            finally { suppressAutoCollapse--; }
        }

        void Guarded(Action a)
        {
            suppressAutoCollapse++;
            try { a(); }
            finally { suppressAutoCollapse--; }
        }

        // ───────────── 머리글 단추 · 메뉴 ─────────────

        void OnHeaderButton(HeaderButton b)
        {
            if (lay == null) return;
            if (b == HeaderButton.Collapse) SetCollapsed(true, false);
            else if (b == HeaderButton.Add) ShowAddMenu(PointToScreen(new Point(lay.BtnAdd.Left, lay.BtnAdd.Bottom)));
            else if (b == HeaderButton.Menu) ShowFolderMenu(PointToScreen(new Point(lay.BtnMenu.Left, lay.BtnMenu.Bottom)));
        }

        void ShowContextMenu(Point client)
        {
            Point scr = PointToScreen(client);
            if (!Data.Collapsed && lay != null)
            {
                int idx = lay.HitItem(client, vs.ScrollY);
                if (idx >= 0)
                {
                    vs.Selected = idx;
                    Render();
                    ShowItemMenu(Data.Items[idx], scr);
                    return;
                }
            }
            ShowFolderMenu(scr);
        }

        ContextMenuStrip NewMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Font = new Font(Painter.FontName, 9.5f);
            m.ShowImageMargin = false;
            m.ShowCheckMargin = true;
            suppressAutoCollapse++;
            m.Closed += delegate
            {
                ctx.Defer(delegate { suppressAutoCollapse--; });
                // 닫힌 직후에도 윈도우가 하위 메뉴(색상·정렬 등)를 잠깐 더 다루므로, 몇 초 뒤에 정리한다
                ctx.DisposeMenuLater(m);
            };
            return m;
        }

        // 메뉴 동작은 메뉴가 완전히 닫힌 뒤 실행한다(메뉴 처리 중 창이 사라져도 안전하도록)
        ToolStripMenuItem MI(string text, Action onClick)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            if (onClick != null) mi.Click += delegate { ctx.Defer(onClick); };
            return mi;
        }

        ToolStripMenuItem CI(string text, bool on, Action onClick)
        {
            ToolStripMenuItem mi = MI(text, onClick);
            mi.Checked = on;
            return mi;
        }

        void ShowAddMenu(Point scr)
        {
            ContextMenuStrip m = NewMenu();
            m.ShowCheckMargin = false;
            m.Items.Add(MI("프로그램·파일 추가...", delegate { AddFiles(); }));
            m.Items.Add(MI("폴더 추가...", delegate { AddFolderPath(); }));
            m.Items.Add(MI("웹사이트 바로가기 추가...", delegate { AddWebsite(); }));
            m.Show(scr);
        }

        void ShowItemMenu(ItemData it, Point scr)
        {
            ContextMenuStrip m = NewMenu();
            m.ShowCheckMargin = false;
            ToolStripMenuItem run = MI("실행", delegate { LaunchItem(it, false); });
            run.Font = new Font(m.Font, FontStyle.Bold);
            m.Items.Add(run);
            m.Items.Add(MI("관리자 권한으로 실행", delegate { LaunchItem(it, true); }));
            m.Items.Add(MI("파일 위치 열기", delegate { Guarded(delegate { Shell.OpenLocation(it, this); }); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(MI("이름 바꾸기 (F2)", delegate { RenameItem(it); }));
            ToolStripMenuItem move = new ToolStripMenuItem("다른 폴더로 옮기기");
            foreach (FolderData f in Store.Config.Folders)
            {
                if (f == Data) continue;
                FolderData target = f;
                move.DropDownItems.Add(MI(f.Name, delegate { ctx.MoveItemTo(it, Data, target); }));
            }
            if (move.DropDownItems.Count > 0) move.DropDownItems.Add(new ToolStripSeparator());
            move.DropDownItems.Add(MI("새 폴더 만들어 옮기기...", delegate
            {
                FolderData nf = ctx.CreateFolder(Bounds, true);
                if (nf != null) ctx.MoveItemTo(it, Data, nf);
            }));
            m.Items.Add(move);
            m.Items.Add(MI("아이콘 바꾸기...", delegate { ChangeIcon(it); }));
            if (!string.IsNullOrEmpty(it.IconPath))
                m.Items.Add(MI("원래 아이콘으로 되돌리기", delegate { ResetIcon(it); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(MI("바탕화면으로 꺼내기", delegate { TakeOut(it); }));
            m.Items.Add(MI("폴더에서 삭제 (Del)", delegate { DeleteItem(it); }));
            m.Show(scr);
        }

        static readonly int[] PresetColors = new int[] {
            unchecked((int)0xFF26282E), unchecked((int)0xFFF4F5F7), unchecked((int)0xFF2F6FDE), unchecked((int)0xFF2E9E6A),
            unchecked((int)0xFF7A4FD6), unchecked((int)0xFFE0559A), unchecked((int)0xFFEF8B2C), unchecked((int)0xFFE9C23A),
            unchecked((int)0xFF4A5568) };
        static readonly string[] PresetNames = new string[] { "다크 (기본)", "화이트", "블루", "그린", "퍼플", "핑크", "오렌지", "옐로", "그레이" };

        public void ShowFolderMenu(Point scr)
        {
            ContextMenuStrip m = NewMenu();
            if (Data.Collapsed)
                m.Items.Add(MI("펼치기", delegate { SetCollapsed(false, true); Activate(); }));
            else
                m.Items.Add(MI("접기 (Esc)", delegate { SetCollapsed(true, false); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(MI("프로그램·파일 추가...", delegate { AddFiles(); }));
            m.Items.Add(MI("폴더 추가...", delegate { AddFolderPath(); }));
            m.Items.Add(MI("웹사이트 바로가기 추가...", delegate { AddWebsite(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(MI("폴더 이름 바꾸기", delegate { RenameFolder(); }));

            ToolStripMenuItem color = new ToolStripMenuItem("색상");
            for (int i = 0; i < PresetColors.Length; i++)
            {
                int c = PresetColors[i];
                ToolStripMenuItem ci = CI(PresetNames[i], (Data.ColorArgb | unchecked((int)0xFF000000)) == c, delegate { Data.ColorArgb = c; Render(); Store.SaveSoon(); });
                ci.Image = Swatch(c);
                color.DropDownItems.Add(ci);
            }
            color.DropDownItems.Add(new ToolStripSeparator());
            color.DropDownItems.Add(MI("직접 고르기...", delegate { PickColor(); }));
            m.Items.Add(color);

            ToolStripMenuItem op = new ToolStripMenuItem("배경 불투명도");
            foreach (int v in new int[] { 100, 90, 85, 75, 60, 45, 30 })
            {
                int val = v;
                op.DropDownItems.Add(CI(v + "%" + (v == 85 ? " (기본)" : ""), Data.Opacity == v, delegate { Data.Opacity = val; Render(); Store.SaveSoon(); }));
            }
            m.Items.Add(op);

            ToolStripMenuItem size = new ToolStripMenuItem("아이콘 크기");
            int[] sizes = new int[] { 32, 40, 48, 64, 80 };
            string[] sizeNames = new string[] { "아주 작게", "작게", "보통 (기본)", "크게", "아주 크게" };
            for (int i = 0; i < sizes.Length; i++)
            {
                int val = sizes[i];
                size.DropDownItems.Add(CI(sizeNames[i], Data.IconSize == val, delegate { SetIconSize(val); }));
            }
            m.Items.Add(size);
            ToolStripMenuItem sort = new ToolStripMenuItem("정렬");
            sort.DropDownItems.Add(MI("이름순", delegate { SortItems(0); }));
            sort.DropDownItems.Add(MI("자주 쓰는 순", delegate { SortItems(1); }));
            sort.DropDownItems.Add(MI("최근 실행한 순", delegate { SortItems(2); }));
            sort.DropDownItems.Add(new ToolStripSeparator());
            sort.DropDownItems.Add(CI("자주 쓰는 순으로 자동 정렬", Data.AutoSortByUse, delegate
            {
                Data.AutoSortByUse = !Data.AutoSortByUse;
                if (Data.AutoSortByUse) Shell.SortByUse(Data.Items);
                ItemsChanged();
            }));
            sort.DropDownItems.Add(MI("실행 횟수 초기화", delegate { ResetCounts(); }));
            m.Items.Add(sort);
            m.Items.Add(MI("크기를 앱 개수에 맞추기", delegate { FitToContent(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(CI("마우스를 올리면 펼치기 (벗어나면 접기)", Data.HoverExpand, delegate
            {
                Data.HoverExpand = !Data.HoverExpand;
                if (Data.HoverExpand) { hoverArmed = true; if (!Data.Collapsed) StartLeaveWatch(); }
                else { leaveTimer.Stop(); hoverTimer.Stop(); expandedByHover = false; }
                Store.SaveSoon();
            }));
            m.Items.Add(CI("다른 곳을 클릭하면 자동으로 접기", Data.AutoCollapse, delegate { Data.AutoCollapse = !Data.AutoCollapse; Store.SaveSoon(); }));
            m.Items.Add(CI("앱 실행 후 자동으로 접기", Data.CollapseAfterLaunch, delegate { Data.CollapseAfterLaunch = !Data.CollapseAfterLaunch; Store.SaveSoon(); }));
            m.Items.Add(CI("항상 위에 표시", Data.TopMost, delegate { SetTopMost(!Data.TopMost); }));
            m.Items.Add(CI("바탕화면에 붙이기 (Win+D에도 보이기)", Data.AttachToDesktop, delegate { Data.AttachToDesktop = !Data.AttachToDesktop; if (!Data.AttachToDesktop) DropDesktopLayer(); Store.SaveSoon(); }));
            m.Items.Add(CI("위치·크기 잠금", Data.Locked, delegate { Data.Locked = !Data.Locked; Render(); Store.SaveSoon(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(MI("새 폴더 만들기", delegate { ctx.CreateFolder(Bounds, true); }));
            m.Items.Add(MI("이 폴더 삭제...", delegate { DeleteFolder(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(ctx.BuildSettingsMenu());
            m.Items.Add(MI("끝내기", delegate { ctx.ExitApp(); }));
            m.Show(scr);
        }

        static Bitmap Swatch(int argb)
        {
            Bitmap b = new Bitmap(14, 14);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (SolidBrush br = new SolidBrush(Color.FromArgb(argb)))
                    g.FillEllipse(br, 1, 1, 12, 12);
                using (Pen p = new Pen(Color.FromArgb(80, 0, 0, 0)))
                    g.DrawEllipse(p, 1, 1, 12, 12);
            }
            return b;
        }

        // ───────────── 폴더 동작 ─────────────

        void AddFiles()
        {
            Guarded(delegate
            {
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "폴더에 넣을 프로그램·파일 선택";
                    dlg.Multiselect = true;
                    dlg.DereferenceLinks = false;
                    dlg.Filter = "프로그램·바로가기 (*.exe;*.lnk;*.url;*.bat;*.cmd)|*.exe;*.lnk;*.url;*.bat;*.cmd|모든 파일 (*.*)|*.*";
                    dlg.InitialDirectory = Shell.DesktopDir;
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    List<string> errors = new List<string>();
                    Shell.AddPaths(Data, dlg.FileNames, Data.Items.Count, errors);
                    if (Shell.CopiedOnly.Count > 0) errors.Add(CopiedNote());
                    ItemsChanged();
                    if (errors.Count > 0) Dialogs.Info(this, string.Join("\n\n", errors.ToArray()));
                }
            });
        }

        void AddFolderPath()
        {
            Guarded(delegate
            {
                using (FolderBrowserDialog dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "폴더에 넣을 폴더를 고르세요";
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    List<string> errors = new List<string>();
                    Shell.AddPaths(Data, new string[] { dlg.SelectedPath }, Data.Items.Count, errors);
                    ItemsChanged();
                }
            });
        }

        void AddWebsite()
        {
            Guarded(delegate
            {
                string[] r = Dialogs.Prompt(this, "웹사이트 바로가기 추가", new string[] { "주소 (URL)", "이름 (비워 두면 주소로 정함)" }, new string[] { "https://", "" }, S);
                if (r == null) return;
                string url = r[0].Trim();
                if (url.Length == 0 || url == "https://") return;
                if (!url.Contains("://")) url = "https://" + url;
                try
                {
                    Shell.AddUrl(Data, url, r[1], Data.Items.Count);
                    ItemsChanged();
                }
                catch (Exception ex) { Dialogs.Info(this, "추가하지 못했습니다.\n" + ex.Message); }
            });
        }

        public void RenameFolder()
        {
            string n = Guarded(() => Dialogs.PromptOne(this, "폴더 이름 바꾸기", "폴더 이름", Data.Name, S));
            if (n == null) return;
            Data.Name = n;
            Text = n;
            Render();
            Store.SaveSoon();
        }

        void RenameItem(ItemData it)
        {
            string n = Guarded(() => Dialogs.PromptOne(this, "이름 바꾸기", "앱 이름 (폴더 안에서만 바뀝니다)", it.Name, S));
            if (n == null) return;
            it.Name = n;
            ItemsChanged();
        }

        void TakeOut(ItemData it)
        {
            try
            {
                Shell.MoveOutToDesktop(it);
                Data.Items.Remove(it);
                Shell.RemoveCustomIcon(it);
                ItemsChanged();
            }
            catch (Exception ex)
            {
                Guarded(delegate { Dialogs.Info(this, "바탕화면으로 꺼내지 못했습니다.\n" + ex.Message); });
            }
        }

        void DeleteItem(ItemData it)
        {
            string msg = it.Owned
                ? "'" + it.Name + "'을(를) 폴더에서 삭제할까요?\n\n바로가기 파일은 휴지통으로 이동합니다.\n원래 프로그램은 지워지지 않습니다."
                : "'" + it.Name + "'을(를) 폴더에서 뺄까요?\n\n원본 파일은 그대로 둡니다.";
            bool ok = Guarded(() => Dialogs.Confirm(this, msg));
            if (!ok) return;
            Data.Items.Remove(it);
            if (it.Owned) Shell.Recycle(it.Path);
            Shell.RemoveCustomIcon(it);
            ItemsChanged();
        }

        void PickColor()
        {
            Guarded(delegate
            {
                using (ColorDialog dlg = new ColorDialog())
                {
                    dlg.FullOpen = true;
                    dlg.Color = Color.FromArgb(Data.ColorArgb);
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    Data.ColorArgb = Color.FromArgb(255, dlg.Color).ToArgb();
                    Render();
                    Store.SaveSoon();
                }
            });
        }

        void SetIconSize(int px)
        {
            int cols = lay != null ? lay.Cols : 4;
            int rows = 2;
            if (lay != null) rows = Math.Max(1, (int)Math.Round(lay.Grid.Height / (double)lay.CellH));
            Data.IconSize = px;
            Size sz = FolderLayout.SizeFor(Data, cols, rows, S);
            Data.Width = sz.Width; Data.Height = sz.Height;
            vs.ScrollY = 0;
            RenderAt(TargetBounds());
            Store.SaveSoon();
        }

        // 0 = 이름순, 1 = 자주 쓰는 순, 2 = 최근 실행한 순
        void SortItems(int how)
        {
            if (how == 0)
                Shell.StableSort(Data.Items, delegate (ItemData a, ItemData b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
            else if (how == 1)
                Shell.SortByUse(Data.Items);
            else
                Shell.StableSort(Data.Items, delegate (ItemData a, ItemData b) { return b.LastLaunch.CompareTo(a.LastLaunch); });
            if (how != 1 && Data.AutoSortByUse) Data.AutoSortByUse = false; // 직접 고른 정렬을 유지
            ItemsChanged();
        }

        void ResetCounts()
        {
            bool ok = Guarded(() => Dialogs.Confirm(this, "'" + Data.Name + "' 폴더 앱들의 실행 횟수를 0으로 되돌릴까요?"));
            if (!ok) return;
            foreach (ItemData it in Data.Items) { it.LaunchCount = 0; it.LastLaunch = DateTime.MinValue; }
            Store.SaveSoon();
        }

        void ChangeIcon(ItemData it)
        {
            Guarded(delegate
            {
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "'" + it.Name + "'에 쓸 아이콘 고르기";
                    dlg.Filter = "그림·아이콘 파일 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico" +
                                 "|다른 프로그램의 아이콘 (*.exe;*.lnk)|*.exe;*.lnk|모든 파일 (*.*)|*.*";
                    dlg.DereferenceLinks = false;
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    string src = dlg.FileName;
                    string newPath = src;
                    if (IconLoader.IsImageFile(src))
                    {
                        if (IconLoader.LoadImageFile(src, 48) == null)
                        {
                            Dialogs.Info(this, "이 파일은 그림으로 열 수 없습니다.\n" + src);
                            return;
                        }
                        // 원본을 옮기거나 지워도 유지되도록 보관함(Icons)에 복사해 둔다
                        Directory.CreateDirectory(Store.IconDir);
                        newPath = Path.Combine(Store.IconDir, it.Id + "_" + DateTime.Now.ToString("yyyyMMddHHmmss") + Path.GetExtension(src).ToLowerInvariant());
                        File.Copy(src, newPath, true);
                    }
                    Shell.RemoveCustomIcon(it);
                    it.IconPath = newPath;
                    ItemsChanged();
                }
            });
        }

        void ResetIcon(ItemData it)
        {
            Shell.RemoveCustomIcon(it);
            it.IconPath = "";
            ItemsChanged();
        }

        void FitToContent()
        {
            if (Data.Collapsed) SetCollapsed(false, false);
            int cols = lay != null ? lay.Cols : 4;
            int n = Math.Max(1, Data.Items.Count);
            if (n < cols) cols = Math.Max(2, n);
            int rows = Math.Max(1, Math.Min(6, (n + cols - 1) / cols));
            Size sz = FolderLayout.SizeFor(Data, cols, rows, S);
            Data.Width = sz.Width; Data.Height = sz.Height;
            RenderAt(TargetBounds());
            Store.SaveSoon();
        }

        void SetTopMost(bool on)
        {
            Data.TopMost = on;
            TopMost = on;
            Store.SaveSoon();
        }

        void DeleteFolder()
        {
            DialogResult r;
            if (Data.Items.Count == 0)
            {
                r = Guarded(() => Dialogs.Confirm(this, "'" + Data.Name + "' 폴더를 삭제할까요?") ? DialogResult.No : DialogResult.Cancel);
            }
            else
            {
                r = Guarded(() =>
                {
                    return MessageBox.Show(this,
                        "'" + Data.Name + "' 폴더를 삭제합니다. 안에 든 앱 " + Data.Items.Count + "개는 어떻게 할까요?\n\n" +
                        "예 : 바탕화면으로 꺼낸 뒤 폴더 삭제\n" +
                        "아니요 : 바로가기 파일은 휴지통으로 보내고 폴더 삭제\n          (원래 프로그램·파일은 지워지지 않습니다)\n" +
                        "취소 : 삭제하지 않음",
                        Dialogs.AppTitle, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                });
            }
            if (r == DialogResult.Cancel) return;
            ctx.DeleteFolder(this, r == DialogResult.Yes);
        }
    }
}
