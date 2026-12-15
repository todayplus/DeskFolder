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
                    // .NET의 Icon 클래스는 PNG로 저장된 프레임을 깨진 그림으로 읽으므로 직접 읽는다
                    Bitmap ib = LoadIcoFile(path, s);
                    if (ib == null) ib = LoadShell(path, s);
                    return ib;
                }
                byte[] data = System.IO.File.ReadAllBytes(path);
                using (System.IO.MemoryStream ms = new System.IO.MemoryStream(data))
                using (Image img = Image.FromStream(ms))
                    return Square(img, s);
            }
            catch { return null; }
        }

        // .ico 파일에서 알맞은 크기의 프레임 하나를 골라 그림으로 만든다
        public static Bitmap LoadIcoFile(string path, int size)
        {
            try
            {
                byte[] d = System.IO.File.ReadAllBytes(path);
                if (d.Length < 6 || BitConverter.ToUInt16(d, 0) != 0 || BitConverter.ToUInt16(d, 2) != 1) return null;
                int count = BitConverter.ToUInt16(d, 4);
                int best = -1, bestW = 0, bestBpp = 0;
                for (int i = 0; i < count; i++)
                {
                    int e = 6 + 16 * i;
                    if (e + 16 > d.Length) break;
                    int w = d[e] == 0 ? 256 : d[e];
                    int bpp = BitConverter.ToUInt16(d, e + 6);
                    int len = BitConverter.ToInt32(d, e + 8), off = BitConverter.ToInt32(d, e + 12);
                    if (off < 0 || len <= 0 || (long)off + len > d.Length) continue;
                    bool better;
                    if (best < 0) better = true;
                    else if ((w >= size) != (bestW >= size)) better = w >= size;  // 원하는 크기 이상을 우선
                    else if (w != bestW) better = w >= size ? w < bestW : w > bestW; // 그중 가장 가까운 크기
                    else better = bpp > bestBpp;                                      // 같은 크기면 색이 많은 쪽
                    if (better) { best = i; bestW = w; bestBpp = bpp; }
                }
                if (best < 0) return null;
                int be = 6 + 16 * best;
                int blen = BitConverter.ToInt32(d, be + 8), boff = BitConverter.ToInt32(d, be + 12);
                bool png = blen > 8 && d[boff] == 0x89 && d[boff + 1] == 0x50 && d[boff + 2] == 0x4E && d[boff + 3] == 0x47;
                if (png)
                {
                    using (System.IO.MemoryStream ms = new System.IO.MemoryStream(d, boff, blen))
                    using (Image img = Image.FromStream(ms))
                        return Square(img, size);
                }
                // 32비트 비트맵(DIB) 프레임은 직접 푼다(투명 마스크가 없는 파일도 있어서)
                Bitmap dib = Decode32BppDib(d, boff, blen);
                if (dib != null)
                {
                    using (dib) return Square(dib, size);
                }
                // 그 밖의 비트맵 프레임: 그 프레임 하나만 든 .ico를 만들어 Icon으로 읽는다
                byte[] one = new byte[22 + blen];
                one[2] = 1; one[4] = 1;
                Array.Copy(d, be, one, 6, 16);
                BitConverter.GetBytes(22).CopyTo(one, 6 + 12);
                Array.Copy(d, boff, one, 22, blen);
                using (System.IO.MemoryStream ms = new System.IO.MemoryStream(one))
                using (Icon ic = new Icon(ms))
                using (Bitmap bb = ic.ToBitmap())
                    return Square(bb, size);
            }
            catch { return null; }
        }

        static Bitmap Decode32BppDib(byte[] d, int off, int len)
        {
            if (len < 40) return null;
            int hdr = BitConverter.ToInt32(d, off);
            int w = BitConverter.ToInt32(d, off + 4);
            int h = BitConverter.ToInt32(d, off + 8) / 2; // 높이에는 색 부분과 마스크 부분이 함께 들어 있다
            int bpp = BitConverter.ToUInt16(d, off + 14);
            int compression = BitConverter.ToInt32(d, off + 16);
            if (hdr < 40 || bpp != 32 || (compression != 0 && compression != 3) || w <= 0 || h <= 0 || w > 1024 || h > 1024) return null;
            int pix = off + hdr, rowBytes = w * 4;
            if ((long)pix + (long)rowBytes * h > Math.Min(d.Length, (long)off + len)) return null;
            byte[] buf = new byte[rowBytes * h];
            bool anyAlpha = false;
            for (int y = 0; y < h; y++)
            {
                Array.Copy(d, pix + (h - 1 - y) * rowBytes, buf, y * rowBytes, rowBytes); // 아래에서 위로 저장된 줄을 뒤집는다
            }
            for (int i = 3; i < buf.Length; i += 4) if (buf[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha)
            {
                // 알파가 없는 옛 형식: 1비트 투명 마스크(있으면)로 투명도를 정한다
                int maskStride = ((w + 31) / 32) * 4;
                int mask = pix + rowBytes * h;
                bool hasMask = (long)mask + (long)maskStride * h <= Math.Min(d.Length, (long)off + len);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        bool transparent = hasMask && (d[mask + (h - 1 - y) * maskStride + x / 8] & (0x80 >> (x % 8))) != 0;
                        buf[y * rowBytes + x * 4 + 3] = transparent ? (byte)0 : (byte)255;
                    }
            }
            Bitmap bm = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            BitmapData bd = bm.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(buf, y * rowBytes, new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), rowBytes);
            }
            finally { bm.UnlockBits(bd); }
            return bm;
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

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, ref BITMAP bm);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, IntPtr bmi, uint usage);

        // 셸이 준 HBITMAP의 픽셀을 GetDIBits로 '위에서 아래 순서, 32비트'로 받아 온다.
        // (예전에는 GDI+ 비트맵 메모리를 한 번에 복사했는데, 줄이 아래→위로 저장된 경우 메모리 밖을 읽어 앱이 꺼지거나 아이콘이 깨졌다)
        static Bitmap FromHBitmap(IntPtr hbm)
        {
            BITMAP bm = new BITMAP();
            if (GetObject(hbm, Marshal.SizeOf(typeof(BITMAP)), ref bm) == 0) return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (w <= 0 || h <= 0 || w > 1024 || h > 1024) return null;
            byte[] buf = new byte[w * h * 4];
            IntPtr bmi = Marshal.AllocHGlobal(40 + 1024); // BITMAPINFOHEADER + 여유 공간
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            try
            {
                for (int i = 0; i < 40 + 1024; i += 4) Marshal.WriteInt32(bmi, i, 0);
                Marshal.WriteInt32(bmi, 0, 40);   // biSize
                Marshal.WriteInt32(bmi, 4, w);    // biWidth
                Marshal.WriteInt32(bmi, 8, -h);   // biHeight: 음수 = 위에서 아래 순서
                Marshal.WriteInt16(bmi, 12, 1);   // biPlanes
                Marshal.WriteInt16(bmi, 14, 32);  // biBitCount, biCompression = BI_RGB(0)
                if (GetDIBits(dc, hbm, 0, (uint)h, buf, bmi, 0) == 0) return null;
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, dc);
                Marshal.FreeHGlobal(bmi);
            }
            return BitmapFromBgra(buf, w, h, bm.bmBitsPixel >= 32);
        }

        // BGRA 바이트(위에서 아래, 줄마다 w*4바이트)를 투명도 있는 비트맵으로
        public static Bitmap BitmapFromBgra(byte[] buf, int w, int h, bool mayHaveAlpha)
        {
            bool hasAlpha = false, premult = true;
            if (mayHaveAlpha)
            {
                for (int i = 3; i < buf.Length; i += 4)
                {
                    byte a = buf[i];
                    if (a != 0) hasAlpha = true;
                    if (buf[i - 3] > a || buf[i - 2] > a || buf[i - 1] > a) premult = false;
                }
            }
            if (!hasAlpha)
            {
                for (int i = 3; i < buf.Length; i += 4) buf[i] = 255; // 알파가 없는 그림은 불투명
            }
            else if (premult)
            {
                for (int i = 3; i < buf.Length; i += 4)
                {
                    int a = buf[i];
                    if (a == 0 || a == 255) continue;
                    buf[i - 3] = (byte)Math.Min(255, buf[i - 3] * 255 / a);
                    buf[i - 2] = (byte)Math.Min(255, buf[i - 2] * 255 / a);
                    buf[i - 1] = (byte)Math.Min(255, buf[i - 1] * 255 / a);
                }
            }
            Bitmap res = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            BitmapData rd = res.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                // 줄마다 따로 복사(Stride가 음수여도 맞게 동작)
                for (int y = 0; y < h; y++)
                    Marshal.Copy(buf, y * w * 4, new IntPtr(rd.Scan0.ToInt64() + (long)y * rd.Stride), w * 4);
            }
            finally { res.UnlockBits(rd); }
            return res;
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
