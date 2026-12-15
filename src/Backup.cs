using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DeskFolder
{
    // 폴더 구성 백업·복원: config.xml + Shortcuts + Icons 를 zip 하나로
    internal static class Backup
    {
        public static void Export(string zipPath)
        {
            Store.SaveNow();
            string tmp = zipPath + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            using (FileStream fs = new FileStream(tmp, FileMode.CreateNew))
            using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                AddFile(z, Store.ConfigPath, "config.xml");
                foreach (string f in Directory.GetFiles(Store.ShortcutDir)) AddFile(z, f, "Shortcuts/" + Path.GetFileName(f));
                if (Directory.Exists(Store.IconDir))
                    foreach (string f in Directory.GetFiles(Store.IconDir)) AddFile(z, f, "Icons/" + Path.GetFileName(f));
                ZipArchiveEntry m = z.CreateEntry("manifest.txt");
                using (StreamWriter w = new StreamWriter(m.Open(), new UTF8Encoding(false)))
                    w.Write("DeskFolder backup\r\nversion=" + AppContext.Version + "\r\ncreated=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n");
            }
            if (File.Exists(zipPath)) File.Delete(zipPath);
            File.Move(tmp, zipPath);
        }

        static void AddFile(ZipArchive z, string src, string name)
        {
            if (!File.Exists(src)) return;
            ZipArchiveEntry e = z.CreateEntry(name, CompressionLevel.Optimal);
            using (Stream o = e.Open())
            using (FileStream i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                i.CopyTo(o);
        }

        // 백업 파일 안의 폴더 개수(복원 전 확인용). 백업 파일이 아니면 예외.
        public static int Peek(string zipPath)
        {
            using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read))
            using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Read))
                return ReadConfig(z).Folders.Count;
        }

        static AppConfig ReadConfig(ZipArchive z)
        {
            ZipArchiveEntry e = z.GetEntry("config.xml");
            if (e == null) throw new InvalidDataException("바탕화면 폴더 백업 파일이 아닙니다.");
            AppConfig c;
            using (Stream s = e.Open()) c = Store.ReadConfig(s);
            if (c == null || c.Folders == null) throw new InvalidDataException("백업 파일의 설정을 읽지 못했습니다.");
            return c;
        }

        // merge=false: 지금 구성을 백업 내용으로 바꾸기 / merge=true: 지금 구성에 더하기
        // 바꾸기 전에 지금 구성을 Backups 폴더에 자동으로 저장해 둔다. 반환값: 가져온 폴더 수
        public static int Import(string zipPath, bool merge)
        {
            using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read))
            using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                AppConfig incoming = ReadConfig(z);

                Directory.CreateDirectory(Store.BackupDir);
                Export(Path.Combine(Store.BackupDir, "복원전_자동백업_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip"));

                if (!merge)
                {
                    foreach (string f in Directory.GetFiles(Store.ShortcutDir)) File.Delete(f);
                    foreach (string f in Directory.GetFiles(Store.IconDir)) File.Delete(f);
                }

                // 압축 안의 파일 이름만 쓰고 경로는 버린다(엉뚱한 위치에 풀리지 않도록)
                Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    string dir, key;
                    if (name.StartsWith("Shortcuts/", StringComparison.OrdinalIgnoreCase)) { dir = Store.ShortcutDir; key = "S|"; }
                    else if (name.StartsWith("Icons/", StringComparison.OrdinalIgnoreCase)) { dir = Store.IconDir; key = "I|"; }
                    else continue;
                    string file = Path.GetFileName(name);
                    if (string.IsNullOrEmpty(file)) continue;
                    Directory.CreateDirectory(dir);
                    string dest = merge ? Shell.UniquePath(dir, file) : Path.Combine(dir, file);
                    using (Stream i = e.Open())
                    using (FileStream o = new FileStream(dest, FileMode.Create))
                        i.CopyTo(o);
                    map[key + file] = dest;
                }

                foreach (FolderData f in incoming.Folders)
                {
                    if (f.Items == null) f.Items = new List<ItemData>();
                    foreach (ItemData it in f.Items)
                    {
                        if (it.IconPath == null) it.IconPath = "";
                        string nd;
                        if (it.Owned && map.TryGetValue("S|" + Path.GetFileName(it.Path), out nd)) it.Path = nd;
                        if (it.IconPath.Length > 0 && map.TryGetValue("I|" + Path.GetFileName(it.IconPath), out nd)) it.IconPath = nd;
                        if (merge) it.Id = Guid.NewGuid().ToString("N");
                    }
                    if (merge)
                    {
                        f.Id = Guid.NewGuid().ToString("N");
                        f.X += 40; f.Y += 40;
                    }
                }

                if (merge) Store.Config.Folders.AddRange(incoming.Folders);
                else
                {
                    incoming.FirstRunDone = true;
                    Store.Config = incoming;
                }
                Store.FixPaths(Store.Config);
                Store.SaveNow();
                return incoming.Folders.Count;
            }
        }
    }
}
