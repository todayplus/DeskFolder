using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace DeskFolder
{
    internal enum HeaderButton { None = 0, Collapse = 1, Add = 2, Menu = 3, Title = 4 }

    internal class ViewState
    {
        public int Hover = -1;
        public int Selected = -1;
        public int ScrollY = 0;
        public HeaderButton HoverButton = HeaderButton.None;
        public bool DropActive = false;
        public int DropInsert = -1;
        public int Dragging = -1;
        public bool TileHover = false;
    }

    // 펼친 폴더의 배치 계산(그리기와 마우스 판정이 같은 값을 쓴다)
    internal class FolderLayout
    {
        public float S;
        public int W, H, Pad, Header, IconPx, CellW, CellH, LabelH, Cols, OffsetX, Count;
        public Rectangle Grid, BtnCollapse, BtnAdd, BtnMenu, TitleRect, Grip;

        public static int Px(float v, float s) { return (int)Math.Round(v * s); }
        public static int IconPxFor(FolderData f, float s) { return Px(f.IconSize, s); }

        public static FolderLayout Expanded(FolderData f, int w, int h, float s)
        {
            FolderLayout L = new FolderLayout();
            L.S = s; L.W = w; L.H = h; L.Count = f.Items.Count;
            L.Pad = Px(12, s);
            L.Header = Px(48, s);
            L.IconPx = IconPxFor(f, s);
            L.LabelH = Px(34, s);
            L.CellW = L.IconPx + Px(34, s);
            L.CellH = L.IconPx + Px(54, s);
            L.Grid = new Rectangle(L.Pad, L.Header, Math.Max(1, w - 2 * L.Pad), Math.Max(1, h - L.Header - L.Pad));
            L.Cols = Math.Max(1, L.Grid.Width / L.CellW);
            L.OffsetX = L.Grid.X + (L.Grid.Width - L.Cols * L.CellW) / 2;
            int b = Px(30, s);
            int by = (L.Header - b) / 2 + Px(1, s);
            L.BtnCollapse = new Rectangle(Px(9, s), by, b, b);
            L.BtnMenu = new Rectangle(w - Px(9, s) - b, by, b, b);
            L.BtnAdd = new Rectangle(L.BtnMenu.X - b - Px(1, s), by, b, b);
            int tl = L.BtnCollapse.Right + Px(4, s);
            int tr = L.BtnAdd.X - Px(4, s);
            int side = Math.Max(tl, w - tr);   // 제목이 가운데 오도록 좌우 여백을 맞춤
            L.TitleRect = new Rectangle(side, Px(4, s), Math.Max(10, w - 2 * side), L.Header - Px(6, s));
            int g = Px(18, s);
            L.Grip = new Rectangle(w - g, h - g, g, g);
            return L;
        }

        public int Rows { get { return Count == 0 ? 0 : (Count + Cols - 1) / Cols; } }
        public int ContentHeight { get { return Rows * CellH; } }
        public int MaxScroll { get { return Math.Max(0, ContentHeight - Grid.Height); } }

        public Rectangle Cell(int i, int scrollY)
        {
            int c = i % Cols, r = i / Cols;
            return new Rectangle(OffsetX + c * CellW, Grid.Y + r * CellH - scrollY, CellW, CellH);
        }
        public Rectangle IconRect(Rectangle cell)
        {
            return new Rectangle(cell.X + (cell.Width - IconPx) / 2, cell.Y + Px(8, S), IconPx, IconPx);
        }
        public Rectangle LabelRect(Rectangle cell)
        {
            return new Rectangle(cell.X + Px(3, S), cell.Y + Px(14, S) + IconPx, cell.Width - Px(6, S), LabelH);
        }
        public int HitItem(Point p, int scrollY)
        {
            if (!Grid.Contains(p)) return -1;
            int x = p.X - OffsetX, y = p.Y - Grid.Y + scrollY;
            if (x < 0 || y < 0) return -1;
            int c = x / CellW, r = y / CellH;
            if (c >= Cols) return -1;
            int i = r * Cols + c;
            return i < Count ? i : -1;
        }
        // 끌어 놓을 때 들어갈 위치(칸 사이)
        public int InsertIndex(Point p, int scrollY)
        {
            if (Count == 0) return 0;
            int x = p.X - OffsetX, y = p.Y - Grid.Y + scrollY;
            int r = y < 0 ? 0 : y / CellH;
            int c = (int)Math.Round((double)x / CellW);
            if (c < 0) c = 0;
            if (c > Cols) c = Cols;
            int i = r * Cols + c;
            if (i > Count) i = Count;
            if (i < 0) i = 0;
            return i;
        }

        public static Size SizeFor(FolderData f, int cols, int rows, float s)
        {
            FolderLayout L = Expanded(f, 1000, 1000, s);
            return new Size(2 * L.Pad + cols * L.CellW, L.Header + rows * L.CellH + L.Pad);
        }
        public static Size MinSize(FolderData f, float s)
        {
            FolderLayout L = Expanded(f, 1000, 1000, s);
            return new Size(Math.Max(2 * L.Pad + L.CellW, Px(180, s)), L.Header + L.CellH + L.Pad);
        }

        // 접힌 상태(폴더 아이콘)
        public static int TileSize(FolderData f, float s) { return Px(f.IconSize + 18, s); }
        public static Size CollapsedSize(FolderData f, float s)
        {
            int t = TileSize(f, s);
            return new Size(t + Px(40, s), Px(6, s) + t + Px(6, s) + Px(36, s));
        }
        public static Rectangle TileRect(FolderData f, float s)
        {
            int t = TileSize(f, s);
            Size cs = CollapsedSize(f, s);
            return new Rectangle((cs.Width - t) / 2, Px(6, s), t, t);
        }
    }

    internal static class Painter
    {
        public static string FontName = "Malgun Gothic";
        public static readonly Color Accent = Color.FromArgb(255, 64, 140, 255);

        // ───── 이름 줄바꿈: 단어(띄어쓰기) 단위로 나누고, 넘치면 … 로 줄임 ─────
        static readonly StringFormat measureFmt = (StringFormat)StringFormat.GenericTypographic.Clone();
        static readonly Dictionary<string, string[]> wrapCache = new Dictionary<string, string[]>();

        static float TextW(Graphics g, string s, Font f)
        {
            return g.MeasureString(s, f, PointF.Empty, measureFmt).Width;
        }

        public static string[] WrapLabel(Graphics g, string text, Font f, float maxW, int maxLines)
        {
            string key = text + "\u0001" + f.Name + "|" + f.Size + "|" + (int)maxW + "|" + maxLines;
            string[] cached;
            if (wrapCache.TryGetValue(key, out cached)) return cached;
            List<string> lines = new List<string>();
            List<string> words = new List<string>(text.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            string cur = "";
            int i = 0;
            while (i < words.Count && lines.Count < maxLines)
            {
                string trial = cur.Length == 0 ? words[i] : cur + " " + words[i];
                if (TextW(g, trial, f) <= maxW) { cur = trial; i++; continue; }
                if (cur.Length > 0) { lines.Add(cur); cur = ""; continue; }
                // 한 단어가 한 줄보다 길면 글자 단위로 나눈다
                string w = words[i];
                int n = 1;
                while (n < w.Length && TextW(g, w.Substring(0, n + 1), f) <= maxW) n++;
                lines.Add(w.Substring(0, n));
                if (n >= w.Length) i++; else words[i] = w.Substring(n);
            }
            bool overflow = i < words.Count;
            if (cur.Length > 0) lines.Add(cur);
            if (overflow && lines.Count > 0)
            {
                string last = lines[lines.Count - 1];
                while (last.Length > 0 && TextW(g, last + "…", f) > maxW) last = last.Substring(0, last.Length - 1);
                lines[lines.Count - 1] = last.TrimEnd(new char[] { ' ' }) + "…";
            }
            string[] res = lines.ToArray();
            if (wrapCache.Count > 2000) wrapCache.Clear();
            wrapCache[key] = res;
            return res;
        }

        public static void DrawLabel(Graphics g, string text, Font f, Brush b, RectangleF r, int maxLines)
        {
            string[] lines = WrapLabel(g, text ?? "", f, r.Width - 2, maxLines);
            float lh = f.GetHeight(g);
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Near;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.None;
                for (int i = 0; i < lines.Length; i++)
                    g.DrawString(lines[i], f, b, new RectangleF(r.X - 6, r.Y + i * lh, r.Width + 12, lh + 2), sf);
            }
        }

        public static Color BaseColor(FolderData f) { return Color.FromArgb(255, Color.FromArgb(f.ColorArgb)); }
        public static bool IsLight(Color c) { return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 165; }
        public static int BgAlpha(FolderData f)
        {
            int o = Math.Max(15, Math.Min(100, f.Opacity));
            return (int)Math.Round(255 * o / 100.0);
        }

        public static GraphicsPath RoundRect(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static void Setup(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        }

        static Color Lighten(Color c, double t)
        {
            return Color.FromArgb(c.A, (int)(c.R + (255 - c.R) * t), (int)(c.G + (255 - c.G) * t), (int)(c.B + (255 - c.B) * t));
        }

        public static void DrawIcon(Graphics g, Bitmap bmp, RectangleF r, float alpha)
        {
            if (bmp == null) return;
            using (ImageAttributes ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                if (alpha < 0.999f)
                {
                    ColorMatrix cm = new ColorMatrix();
                    cm.Matrix33 = alpha;
                    ia.SetColorMatrix(cm);
                }
                Rectangle dest = Rectangle.Round(r);
                g.DrawImage(bmp, dest, 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
            }
        }

        static void DrawGlyph(Graphics g, Rectangle r, HeaderButton kind, bool hover, Color fg, float s)
        {
            if (hover)
            {
                using (SolidBrush hb = new SolidBrush(Color.FromArgb(38, fg.R, fg.G, fg.B)))
                    g.FillEllipse(hb, r);
            }
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            float u = 6.5f * s;
            using (Pen p = new Pen(Color.FromArgb(225, fg.R, fg.G, fg.B), 1.8f * s))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(225, fg.R, fg.G, fg.B)))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                if (kind == HeaderButton.Collapse)
                {
                    // 접기: 아래로 꺾인 화살표(ㅅ 뒤집힌 모양)
                    g.DrawLine(p, cx - u, cy - u * 0.35f, cx, cy + u * 0.45f);
                    g.DrawLine(p, cx, cy + u * 0.45f, cx + u, cy - u * 0.35f);
                }
                else if (kind == HeaderButton.Add)
                {
                    g.DrawLine(p, cx - u, cy, cx + u, cy);
                    g.DrawLine(p, cx, cy - u, cx, cy + u);
                }
                else if (kind == HeaderButton.Menu)
                {
                    float d = 3.2f * s;
                    for (int i = -1; i <= 1; i++)
                        g.FillEllipse(b, cx - d / 2, cy + i * 5.5f * s - d / 2, d, d);
                }
            }
        }

        public static Bitmap PaintExpanded(FolderData f, FolderLayout L, ViewState vs, Func<ItemData, Bitmap> icon)
        {
            Bitmap bmp = new Bitmap(Math.Max(1, L.W), Math.Max(1, L.H), PixelFormat.Format32bppArgb);
            float s = L.S;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Setup(g);
                Color baseC = BaseColor(f);
                bool light = IsLight(baseC);
                int a = BgAlpha(f);
                Color fg = light ? Color.FromArgb(255, 30, 30, 34) : Color.FromArgb(255, 255, 255, 255);
                float rad = 22 * s;

                RectangleF outer = new RectangleF(0.5f, 0.5f, L.W - 1f, L.H - 1f);
                using (GraphicsPath path = RoundRect(outer, rad))
                {
                    Color top = Color.FromArgb(a, Lighten(baseC, light ? 0.25 : 0.07));
                    Color bottom = Color.FromArgb(a, baseC);
                    using (LinearGradientBrush br = new LinearGradientBrush(new RectangleF(0, 0, L.W, L.H + 1), top, bottom, 90f))
                        g.FillPath(br, path);
                    using (Pen pen = new Pen(light ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(52, 255, 255, 255), Math.Max(1f, s)))
                        g.DrawPath(pen, path);
                }
                if (vs.DropActive)
                {
                    float i = 1.6f * s;
                    using (GraphicsPath p2 = RoundRect(new RectangleF(i, i, L.W - 2 * i, L.H - 2 * i), rad - i))
                    using (Pen pen = new Pen(Accent, 2.6f * s))
                        g.DrawPath(pen, p2);
                }

                // 머리글: 접기 / 제목 / 추가 / 메뉴
                DrawGlyph(g, L.BtnCollapse, HeaderButton.Collapse, vs.HoverButton == HeaderButton.Collapse, fg, s);
                DrawGlyph(g, L.BtnAdd, HeaderButton.Add, vs.HoverButton == HeaderButton.Add, fg, s);
                DrawGlyph(g, L.BtnMenu, HeaderButton.Menu, vs.HoverButton == HeaderButton.Menu, fg, s);
                if (vs.HoverButton == HeaderButton.Title)
                {
                    using (GraphicsPath tp = RoundRect(L.TitleRect, 10 * s))
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(22, fg.R, fg.G, fg.B)))
                        g.FillPath(hb, tp);
                }
                using (Font tf = new Font(FontName, 16f * s, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                using (SolidBrush tb = new SolidBrush(fg))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    sf.FormatFlags = StringFormatFlags.NoWrap;
                    g.DrawString(f.Name, tf, tb, L.TitleRect, sf);
                }

                // 앱 아이콘 격자
                Region oldClip = g.Clip;
                g.SetClip(new Rectangle(1, L.Grid.Y, L.W - 2, L.Grid.Height));
                using (Font lf = new Font(FontName, 12.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                using (SolidBrush lb = new SolidBrush(Color.FromArgb(240, fg.R, fg.G, fg.B)))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Near;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    sf.FormatFlags = StringFormatFlags.LineLimit;
                    for (int i = 0; i < f.Items.Count; i++)
                    {
                        Rectangle cell = L.Cell(i, vs.ScrollY);
                        if (cell.Bottom < L.Grid.Y || cell.Y > L.Grid.Bottom) continue;
                        if (i == vs.Selected || i == vs.Hover)
                        {
                            int al = i == vs.Selected ? 48 : 26;
                            float ins = 3 * s;
                            using (GraphicsPath hp = RoundRect(new RectangleF(cell.X + ins, cell.Y + ins, cell.Width - 2 * ins, cell.Height - 2 * ins), 14 * s))
                            using (SolidBrush hb = new SolidBrush(Color.FromArgb(al, fg.R, fg.G, fg.B)))
                                g.FillPath(hb, hp);
                        }
                        ItemData it = f.Items[i];
                        DrawIcon(g, icon(it), L.IconRect(cell), i == vs.Dragging ? 0.3f : 1f);
                        DrawLabel(g, it.Name, lf, lb, L.LabelRect(cell), 2);
                    }
                }
                g.Clip = oldClip;

                // 끌어 놓을 위치 표시
                if (vs.DropActive && vs.DropInsert >= 0 && f.Items.Count > 0)
                {
                    Rectangle c;
                    float x;
                    if (vs.DropInsert < f.Items.Count) { c = L.Cell(vs.DropInsert, vs.ScrollY); x = c.X; }
                    else { c = L.Cell(f.Items.Count - 1, vs.ScrollY); x = c.Right; }
                    float bw = 3.5f * s;
                    RectangleF bar = new RectangleF(x - bw / 2, c.Y + 8 * s, bw, L.IconPx + 4 * s);
                    if (bar.Bottom > L.Grid.Y && bar.Y < L.Grid.Bottom)
                    {
                        using (GraphicsPath bp = RoundRect(bar, bw / 2))
                        using (SolidBrush ab = new SolidBrush(Accent))
                            g.FillPath(ab, bp);
                    }
                }

                // 빈 폴더 안내
                if (f.Items.Count == 0)
                {
                    Rectangle gr = L.Grid;
                    float ins = 4 * s;
                    RectangleF box = new RectangleF(gr.X + ins, gr.Y + ins, gr.Width - 2 * ins, gr.Height - 2 * ins);
                    using (GraphicsPath bp = RoundRect(box, 14 * s))
                    using (Pen dp = new Pen(Color.FromArgb(90, fg.R, fg.G, fg.B), 1.4f * s))
                    {
                        dp.DashStyle = DashStyle.Dash;
                        g.DrawPath(dp, bp);
                    }
                    using (Font hf = new Font(FontName, 13f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (StringFormat sf = new StringFormat())
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(170, fg.R, fg.G, fg.B)))
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString("바로가기 아이콘을\n여기로 끌어다 놓으세요", hf, hb, box, sf);
                    }
                }

                // 스크롤 표시
                if (L.MaxScroll > 0)
                {
                    float trackH = L.Grid.Height - 8 * s;
                    float thumbH = Math.Max(24 * s, trackH * L.Grid.Height / (float)L.ContentHeight);
                    float ty = L.Grid.Y + 4 * s + (trackH - thumbH) * vs.ScrollY / (float)L.MaxScroll;
                    RectangleF th = new RectangleF(L.W - 7 * s, ty, 3.5f * s, thumbH);
                    using (GraphicsPath tp = RoundRect(th, 1.75f * s))
                    using (SolidBrush tb = new SolidBrush(Color.FromArgb(110, fg.R, fg.G, fg.B)))
                        g.FillPath(tb, tp);
                }

                // 크기 조절 손잡이
                if (!f.Locked)
                {
                    using (SolidBrush gb = new SolidBrush(Color.FromArgb(120, fg.R, fg.G, fg.B)))
                    {
                        float d = 2.6f * s, step = 4.2f * s;
                        float bx = L.W - 7 * s, by = L.H - 7 * s;
                        for (int row = 0; row < 3; row++)
                            for (int col = 0; col <= row; col++)
                                g.FillEllipse(gb, bx - col * step - d / 2, by - (row - col) * step - d / 2, d, d);
                    }
                }
            }
            return bmp;
        }

        public static Bitmap PaintCollapsed(FolderData f, float s, ViewState vs, Func<ItemData, Bitmap> icon)
        {
            Size cs = FolderLayout.CollapsedSize(f, s);
            Bitmap bmp = new Bitmap(cs.Width, cs.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Setup(g);
                g.Clear(Color.FromArgb(1, 0, 0, 0)); // 투명해 보이지만 클릭은 받도록
                if (vs.TileHover || vs.DropActive)
                {
                    using (GraphicsPath hp = RoundRect(new RectangleF(1, 1, cs.Width - 2, cs.Height - 2), 12 * s))
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(vs.DropActive ? 60 : 34, 255, 255, 255)))
                        g.FillPath(hb, hp);
                }
                Rectangle t = FolderLayout.TileRect(f, s);
                Color baseC = BaseColor(f);
                bool light = IsLight(baseC);
                int a = Math.Max(BgAlpha(f), 150);
                using (GraphicsPath tp = RoundRect(new RectangleF(t.X + 0.5f, t.Y + 0.5f, t.Width - 1, t.Height - 1), t.Width * 0.3f))
                {
                    Color top = Color.FromArgb(a, Lighten(baseC, light ? 0.25 : 0.1));
                    using (LinearGradientBrush br = new LinearGradientBrush(new RectangleF(t.X, t.Y, t.Width, t.Height + 1), top, Color.FromArgb(a, baseC), 90f))
                        g.FillPath(br, tp);
                    using (Pen pen = new Pen(vs.DropActive ? Accent : (light ? Color.FromArgb(50, 0, 0, 0) : Color.FromArgb(60, 255, 255, 255)), vs.DropActive ? 2.4f * s : Math.Max(1f, s)))
                        g.DrawPath(pen, tp);
                }

                int count = f.Items.Count;
                int n = Math.Min(count, count > 4 ? 9 : 4);
                int gc = n > 4 ? 3 : 2;
                float pad = t.Width * (gc == 2 ? 0.15f : 0.12f);
                float gap = t.Width * (gc == 2 ? 0.07f : 0.05f);
                float m = (t.Width - 2 * pad - (gc - 1) * gap) / gc;
                for (int k = 0; k < n; k++)
                {
                    int r = k / gc, c = k % gc;
                    RectangleF ir = new RectangleF(t.X + pad + c * (m + gap), t.Y + pad + r * (m + gap), m, m);
                    DrawIcon(g, icon(f.Items[k]), ir, 1f);
                }
                if (n == 0)
                {
                    Color fg = light ? Color.FromArgb(120, 0, 0, 0) : Color.FromArgb(150, 255, 255, 255);
                    using (Pen p = new Pen(fg, 2f * s))
                    {
                        p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                        float cx = t.X + t.Width / 2f, cy = t.Y + t.Height / 2f, u = t.Width * 0.14f;
                        g.DrawLine(p, cx - u, cy, cx + u, cy);
                        g.DrawLine(p, cx, cy - u, cx, cy + u);
                    }
                }

                // 폴더 이름(바탕화면 위에서도 읽히도록 그림자)
                RectangleF lr = new RectangleF(2 * s, t.Bottom + 5 * s, cs.Width - 4 * s, 36 * s);
                using (Font lf = new Font(FontName, 12.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                using (SolidBrush sh = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
                using (SolidBrush wb = new SolidBrush(Color.White))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    sf.FormatFlags = StringFormatFlags.LineLimit;
                    RectangleF lr2 = lr; lr2.Offset(1f * s, 1f * s);
                    DrawLabel(g, f.Name, lf, sh, lr2, 2);
                    RectangleF lr3 = lr; lr3.Offset(0, 1f * s);
                    DrawLabel(g, f.Name, lf, sh, lr3, 2);
                    DrawLabel(g, f.Name, lf, wb, lr, 2);
                }
            }
            return bmp;
        }
    }
}
