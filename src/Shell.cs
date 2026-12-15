using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace DeskFolder
{
    // 파일 다루기: 바로가기 넣기·꺼내기·실행·위치 열기
    internal static class Shell
    {
        // 문자 배열로 넘겨야 Windows .NET Framework에 있는 TrimEnd(char[])로 연결된다
        static readonly char[] PathSeps = new char[] { '\\', '/' };
        static readonly Dictionary<string, string> targetCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string DesktopDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); } }
        static string CommonDesktopDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory); } }

        static bool SameDir(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try { return string.Equals(Path.GetFullPath(a).TrimEnd(PathSeps), Path.GetFullPath(b).TrimEnd(PathSeps), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        public static bool IsOnDesktop(string path)
        {
            string dir = Path.GetDirectoryName(path);
            return SameDir(dir, DesktopDir) || SameDir(dir, CommonDesktopDir);
        }

        static bool IsInside(string path, string dir)
        {
            try
            {
                string d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return Path.GetFullPath(path).StartsWith(d, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static string SafeFileName(string name)
        {
            if (name == null) name = "";
            StringBuilder sb = new StringBuilder();
            char[] bad = Path.GetInvalidFileNameChars();
            const string winBad = "\\/:*?\"<>|";
            foreach (char c in name) sb.Append(Array.IndexOf(bad, c) >= 0 || winBad.IndexOf(c) >= 0 || c < 32 ? '_' : c);
            string s = sb.ToString().Trim().TrimEnd(new char[] { '.' });
            if (s.Length > 80) s = s.Substring(0, 80);
            return s.Length == 0 ? "바로가기" : s;
        }

        public static string UniquePath(string dir, string fileName)
        {
            string p = Path.Combine(dir, fileName);
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
            string stem = Path.GetFileNameWithoutExtension(fileName), ext = Path.GetExtension(fileName);
            for (int i = 2; i < 10000; i++)
            {
                p = Path.Combine(dir, stem + " (" + i + ")" + ext);
                if (!File.Exists(p) && !Directory.Exists(p)) return p;
            }
            return Path.Combine(dir, Guid.NewGuid().ToString("N") + ext);
        }

        static string CleanShortcutName(string n)
        {
            foreach (string suf in new string[] { " - 바로 가기", " - 바로가기", " - Shortcut", " - shortcut" })
                if (n.EndsWith(suf)) return n.Substring(0, n.Length - suf.Length);
            return n;
        }

        public static string DisplayName(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    string n = Path.GetFileName(path.TrimEnd(PathSeps));
                    return string.IsNullOrEmpty(n) ? path : n;
                }
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".exe")
                {
                    try
                    {
                        string desc = FileVersionInfo.GetVersionInfo(path).FileDescription;
                        if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 40) return desc.Trim();
                    }
                    catch { }
                    return Path.GetFileNameWithoutExtension(path);
                }
                if (ext == ".lnk" || ext == ".url" || ext == ".appref-ms" || ext == ".bat" || ext == ".cmd")
                    return CleanShortcutName(Path.GetFileNameWithoutExtension(path));
                return Path.GetFileName(path);
            }
            catch { return path; }
        }

        // 끌어 놓은 경로들을 폴더에 넣는다. 바탕화면의 .lnk/.url은 (설정에 따라) 보관함으로 옮겨 바탕화면을 정리한다.
        public static readonly List<string> CopiedOnly = new List<string>();

        public static int AddPaths(FolderData f, IList<string> paths, int insertAt, List<string> errors)
        {
            int added = 0;
            CopiedOnly.Clear();
            if (insertAt < 0 || insertAt > f.Items.Count) insertAt = f.Items.Count;
            foreach (string path in paths)
            {
                try
                {
                    ItemData it = MakeItem(path);
                    if (it == null) continue;
                    f.Items.Insert(insertAt++, it);
                    added++;
                }
                catch (Exception ex) { errors.Add("넣지 못한 항목 - " + Path.GetFileName(path) + ": " + ex.Message); }
            }
            return added;
        }

        static ItemData MakeItem(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            bool isFile = File.Exists(path), isDir = Directory.Exists(path);
            if (!isFile && !isDir) return null;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            ItemData it = new ItemData();
            it.Name = DisplayName(path);
            it.OriginalPath = path;
            if (isFile && (ext == ".lnk" || ext == ".url" || ext == ".appref-ms"))
            {
                string dest = UniquePath(Store.ShortcutDir, Path.GetFileName(path));
                bool moved = false;
                if (Store.Config.MoveShortcutsOnDrop && IsOnDesktop(path) && !IsInside(path, Store.ShortcutDir))
                {
                    try { File.Move(path, dest); moved = true; }
                    catch (Exception ex)
                    {
                        Store.Log("원본 이동 실패, 복사로 대체: " + path + " / " + ex.Message);
                        CopiedOnly.Add(it.Name);
                    }
                }
                if (!moved) File.Copy(path, dest);
                it.Path = dest;
                it.Owned = true;
            }
            else
            {
                it.Path = path;
                it.Owned = false;
            }
            return it;
        }

        public static ItemData AddUrl(FolderData f, string url, string title, int insertAt)
        {
            string name = title;
            if (string.IsNullOrWhiteSpace(name))
            {
                try { name = new Uri(url).Host; if (name.StartsWith("www.")) name = name.Substring(4); }
                catch { name = "웹사이트"; }
            }
            name = name.Trim();
            string file = UniquePath(Store.ShortcutDir, SafeFileName(name) + ".url");
            File.WriteAllText(file, "[InternetShortcut]\r\nURL=" + url + "\r\n", Encoding.Default);
            ItemData it = new ItemData();
            it.Name = name;
            it.Path = file;
            it.Owned = true;
            it.OriginalPath = url;
            if (insertAt < 0 || insertAt > f.Items.Count) insertAt = f.Items.Count;
            f.Items.Insert(insertAt, it);
            return it;
        }

        public static bool Exists(ItemData it)
        {
            return File.Exists(it.Path) || Directory.Exists(it.Path);
        }

        public static bool Launch(ItemData it, bool admin, IWin32Window owner)
        {
            if (!Exists(it))
            {
                MessageBox.Show(owner, "'" + it.Name + "' 파일을 찾을 수 없습니다.\n" + it.Path, "바탕화면 폴더", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            ProcessStartInfo psi = new ProcessStartInfo(it.Path);
            psi.UseShellExecute = true;
            if (!it.Owned && File.Exists(it.Path) && Path.GetExtension(it.Path).ToLowerInvariant() == ".exe")
                psi.WorkingDirectory = Path.GetDirectoryName(it.Path);
            if (admin) psi.Verb = "runas";
            try { Process.Start(psi); return true; }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223) // 1223 = 사용자가 UAC 창에서 취소
                    MessageBox.Show(owner, "실행하지 못했습니다.\n" + ex.Message, "바탕화면 폴더", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "실행하지 못했습니다.\n" + ex.Message, "바탕화면 폴더", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return false;
        }

        // 직접 고른 아이콘이 보관함(Icons)에 복사해 둔 그림이면 지운다
        public static void RemoveCustomIcon(ItemData it)
        {
            try
            {
                if (!string.IsNullOrEmpty(it.IconPath) && IsInside(it.IconPath, Store.IconDir) && File.Exists(it.IconPath))
                    File.Delete(it.IconPath);
            }
            catch { }
        }

        public static string IconFor(ItemData it)
        {
            if (!string.IsNullOrEmpty(it.IconPath) && (File.Exists(it.IconPath) || Directory.Exists(it.IconPath))) return it.IconPath;
            return it.Path;
        }

        // 같은 값이면 원래 순서를 지키는 정렬
        public static void StableSort(List<ItemData> list, Comparison<ItemData> cmp)
        {
            List<KeyValuePair<int, ItemData>> tmp = new List<KeyValuePair<int, ItemData>>();
            for (int i = 0; i < list.Count; i++) tmp.Add(new KeyValuePair<int, ItemData>(i, list[i]));
            tmp.Sort(delegate (KeyValuePair<int, ItemData> a, KeyValuePair<int, ItemData> b)
            {
                int c = cmp(a.Value, b.Value);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            list.Clear();
            foreach (KeyValuePair<int, ItemData> kv in tmp) list.Add(kv.Value);
        }

        public static void SortByUse(List<ItemData> list)
        {
            StableSort(list, delegate (ItemData a, ItemData b) { return b.LaunchCount.CompareTo(a.LaunchCount); });
        }

        // 바로가기(.lnk)가 가리키는 대상
        public static string ResolveTarget(ItemData it)
        {
            if (Path.GetExtension(it.Path).ToLowerInvariant() != ".lnk") return it.Owned ? it.OriginalPath : it.Path;
            string t;
            if (targetCache.TryGetValue(it.Path, out t)) return t;
            t = ResolveLnk(it.Path) ?? "";
            targetCache[it.Path] = t;
            return t;
        }

        static object WshShell()
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            return Activator.CreateInstance(t);
        }

        public static string ResolveLnk(string lnk)
        {
            object sh = null, sc = null;
            try
            {
                sh = WshShell();
                sc = sh.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                return sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string;
            }
            catch { return null; }
            finally
            {
                if (sc != null) Marshal.ReleaseComObject(sc);
                if (sh != null) Marshal.ReleaseComObject(sh);
            }
        }

        public static void CreateShortcut(string lnk, string target)
        {
            object sh = null, sc = null;
            try
            {
                sh = WshShell();
                sc = sh.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                sc.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
                if (File.Exists(target))
                    sc.GetType().InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
                sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            }
            finally
            {
                if (sc != null) Marshal.ReleaseComObject(sc);
                if (sh != null) Marshal.ReleaseComObject(sh);
            }
        }

        public static void OpenLocation(ItemData it, IWin32Window owner)
        {
            string target = it.Path;
            if (Path.GetExtension(it.Path).ToLowerInvariant() == ".lnk")
            {
                string t = ResolveTarget(it);
                if (!string.IsNullOrEmpty(t) && (File.Exists(t) || Directory.Exists(t))) target = t;
            }
            if (File.Exists(target) || Directory.Exists(target))
                Process.Start("explorer.exe", "/select,\"" + target + "\"");
            else
                MessageBox.Show(owner, "파일을 찾을 수 없습니다.\n" + target, "바탕화면 폴더", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // 바탕화면으로 꺼내기: 보관함 파일은 바탕화면으로 옮기고, 원본 경로 항목은 바탕화면에 바로가기를 만든다.
        public static string MoveOutToDesktop(ItemData it)
        {
            string desk = DesktopDir;
            if (it.Owned)
            {
                string ext = Path.GetExtension(it.Path);
                string dest = UniquePath(desk, SafeFileName(it.Name) + ext);
                File.Move(it.Path, dest);
                return dest;
            }
            else
            {
                string dest = UniquePath(desk, SafeFileName(it.Name) + ".lnk");
                CreateShortcut(dest, it.Path);
                return dest;
            }
        }

        public static void Recycle(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                // Microsoft.VisualBasic(윈도우 기본 포함)의 휴지통 보내기 기능을 불러 쓴다
                Assembly vb = Assembly.Load("Microsoft.VisualBasic, Version=10.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a");
                Type fs = vb.GetType("Microsoft.VisualBasic.FileIO.FileSystem");
                Type ui = vb.GetType("Microsoft.VisualBasic.FileIO.UIOption");
                Type rec = vb.GetType("Microsoft.VisualBasic.FileIO.RecycleOption");
                MethodInfo mi = fs.GetMethod("DeleteFile", new Type[] { typeof(string), ui, rec });
                mi.Invoke(null, new object[] { path, Enum.Parse(ui, "OnlyErrorDialogs"), Enum.Parse(rec, "SendToRecycleBin") });
            }
            catch (Exception ex)
            {
                Store.Log("휴지통 이동 실패: " + path + " / " + ex.Message);
                try { File.Delete(path); } catch { }
            }
        }
    }
}
