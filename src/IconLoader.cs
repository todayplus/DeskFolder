using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DeskFolder
{
    // 바로가기·프로그램·폴더의 큰 아이콘을 윈도우 셸에서 가져온다(실패하면 작은 아이콘으로 대체).
    internal static class IconLoader
    {
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage([In, MarshalAs(UnmanagedType.Struct)] Native.SIZE size, [In] int flags, [Out] out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        const int SIIGBF_BIGGERSIZEOK = 0x1;
        const int SIIGBF_ICONONLY = 0x4;
        static readonly Guid IID_Factory = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");

        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>();

        public static Bitmap Get(string path, int size)
        {
            if (string.IsNullOrEmpty(path)) return Fallback(size);
            string key = path.ToLowerInvariant() + "|" + size;
            Bitmap b;
            if (cache.TryGetValue(key, out b)) return b;
            b = IsImageFile(path) ? LoadImageFile(path, size) : null;
            if (b == null) b = LoadShell(path, size);
            if (b == null) b = LoadAssociated(path);
            if (b == null) b = Fallback(size);
            cache[key] = b;
            return b;
        }

        static readonly string[] ImageExts = new string[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico" };

        public static bool IsImageFile(string path)
        {
            try { return Array.IndexOf(ImageExts, System.IO.Path.GetExtension(path).ToLowerInvariant()) >= 0; }
            catch { return false; }
        }

        // 그림 파일을 정사각형 아이콘으로(비율 유지, 가운데 정렬). 파일을 잠그지 않도록 메모리로 읽는다.
        public static Bitmap LoadImageFile(string path, int size)
        {
            int s = Math.Max(32, size);
            try
            {
                if (System.IO.Path.GetExtension(path).ToLowerInvariant() == ".ico")
                {
                    using (Icon ic = new Icon(path, s, s))
                    using (Bitmap bb = ic.ToBitmap())
                        return Square(bb, s);
                }
                byte[] data = System.IO.File.ReadAllBytes(path);
                using (System.IO.MemoryStream ms = new System.IO.MemoryStream(data))
                using (Image img = Image.FromStream(ms))
                    return Square(img, s);
            }
            catch { return null; }
        }

        static Bitmap Square(Image img, int s)
        {
            Bitmap b = new Bitmap(s, s, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float k = Math.Min(s / (float)img.Width, s / (float)img.Height);
                float w = img.Width * k, h = img.Height * k;
                g.DrawImage(img, (s - w) / 2f, (s - h) / 2f, w, h);
            }
            return b;
        }

        public static void Clear()
        {
            foreach (Bitmap b in cache.Values) { try { b.Dispose(); } catch { } }
            cache.Clear();
        }

        static Bitmap LoadShell(string path, int size)
        {
            IShellItemImageFactory f = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                SHCreateItemFromParsingName(path, IntPtr.Zero, IID_Factory, out f);
                int px = Math.Max(16, size);
                // 셸 아이콘은 16/32/48/256 단계라 조금 크게 받아서 줄이면 선명하다
                int req = px <= 48 ? 48 : (px <= 96 ? 96 : 256);
                int hr = f.GetImage(new Native.SIZE(req, req), SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                return FromHBitmap(hbm);
            }
            catch { return null; }
            finally
            {
                if (hbm != IntPtr.Zero) Native.DeleteObject(hbm);
                if (f != null) Marshal.ReleaseComObject(f);
            }
        }

        static Bitmap FromHBitmap(IntPtr hbm)
        {
            Bitmap src = Image.FromHbitmap(hbm);
            try
            {
                if (Image.GetPixelFormatSize(src.PixelFormat) < 32) return new Bitmap(src);
                int w = src.Width, h = src.Height;
                Rectangle r = new Rectangle(0, 0, w, h);
                BitmapData d = src.LockBits(r, ImageLockMode.ReadOnly, src.PixelFormat);
                byte[] buf;
                int stride;
                try
                {
                    stride = d.Stride;
                    buf = new byte[Math.Abs(stride) * h];
                    Marshal.Copy(d.Scan0, buf, 0, buf.Length);
                }
                finally { src.UnlockBits(d); }

                bool hasAlpha = false, premult = true;
                for (int i = 0; i + 3 < buf.Length; i += 4)
                {
                    byte a = buf[i + 3];
                    if (a != 0) hasAlpha = true;
                    if (buf[i] > a || buf[i + 1] > a || buf[i + 2] > a) premult = false;
                }
                if (!hasAlpha) return new Bitmap(src);
                if (premult)
                {
                    for (int i = 0; i + 3 < buf.Length; i += 4)
                    {
                        int a = buf[i + 3];
                        if (a == 0 || a == 255) continue;
                        buf[i] = (byte)Math.Min(255, buf[i] * 255 / a);
                        buf[i + 1] = (byte)Math.Min(255, buf[i + 1] * 255 / a);
                        buf[i + 2] = (byte)Math.Min(255, buf[i + 2] * 255 / a);
                    }
                }
                Bitmap res = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                BitmapData rd = res.LockBits(r, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(buf, y * Math.Abs(stride), new IntPtr(rd.Scan0.ToInt64() + (long)y * rd.Stride), w * 4);
                }
                finally { res.UnlockBits(rd); }
                return res;
            }
            finally { src.Dispose(); }
        }

        static Bitmap LoadAssociated(string path)
        {
            try
            {
                if (!System.IO.File.Exists(path)) return null;
                using (Icon ic = Icon.ExtractAssociatedIcon(path))
                {
                    if (ic == null) return null;
                    return ic.ToBitmap();
                }
            }
            catch { return null; }
        }

        static Bitmap Fallback(int size)
        {
            int s = Math.Max(16, size);
            Bitmap b = new Bitmap(s, s, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float m = s * 0.1f;
                using (GraphicsPath p = Painter.RoundRect(new RectangleF(m, m, s - 2 * m, s - 2 * m), s * 0.2f))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(255, 150, 156, 168)))
                    g.FillPath(br, p);
                using (Font f = new Font(Painter.FontName, s * 0.42f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("?", f, Brushes.White, new RectangleF(0, 0, s, s), sf);
                }
            }
            return b;
        }
    }
}
