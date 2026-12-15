using System;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Xml.Serialization;
using Microsoft.Win32;

namespace DeskFolder
{
    // 설정 저장: %APPDATA%\DeskFolder (실행 파일 옆에 portable.txt가 있으면 실행 파일 옆 DeskFolderData)
    internal static class Store
    {
        public static string DataDir, ShortcutDir, IconDir, BackupDir, ConfigPath;
        public static AppConfig Config;
        static Timer saveTimer;
        static readonly XmlSerializer ser = new XmlSerializer(typeof(AppConfig));
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "DeskFolder";

        public static void Init()
        {
            string exeDir = Path.GetDirectoryName(Application.ExecutablePath);
            if (File.Exists(Path.Combine(exeDir, "portable.txt")))
                DataDir = Path.Combine(exeDir, "DeskFolderData");
            else
                DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskFolder");
            ShortcutDir = Path.Combine(DataDir, "Shortcuts");
            IconDir = Path.Combine(DataDir, "Icons");
            BackupDir = Path.Combine(DataDir, "Backups");
            Directory.CreateDirectory(ShortcutDir);
            Directory.CreateDirectory(IconDir);
            ConfigPath = Path.Combine(DataDir, "config.xml");
            Load();
            saveTimer = new Timer();
            saveTimer.Interval = 600;
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveNow(); };
        }

        static void Load()
        {
            Config = null;
            foreach (string p in new string[] { ConfigPath, ConfigPath + ".bak" })
            {
                if (!File.Exists(p)) continue;
                try
                {
                    using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read))
                        Config = ReadConfig(fs);
                    if (Config != null) break;
                }
                catch (Exception ex)
                {
                    Log("설정 읽기 실패(" + p + "): " + ex.Message);
                    try { File.Copy(p, p + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); } catch { }
                }
            }
            if (Config == null) Config = new AppConfig();
            if (Config.Folders == null) Config.Folders = new System.Collections.Generic.List<FolderData>();
            foreach (FolderData f in Config.Folders)
                if (f.Items == null) f.Items = new System.Collections.Generic.List<ItemData>();
            FixPaths(Config);
        }

        public static AppConfig ReadConfig(Stream s)
        {
            return (AppConfig)ser.Deserialize(s);
        }

        // 사용자 이름이 다른 PC로 옮겼거나 portable 폴더를 옮긴 경우, 보관함 파일 경로를 지금 위치로 맞춘다
        public static void FixPaths(AppConfig cfg)
        {
            foreach (FolderData f in cfg.Folders)
            {
                if (f.Items == null) continue;
                foreach (ItemData it in f.Items)
                {
                    if (it.IconPath == null) it.IconPath = "";
                    try
                    {
                        if (it.Owned && !File.Exists(it.Path))
                        {
                            string c = Path.Combine(ShortcutDir, Path.GetFileName(it.Path));
                            if (File.Exists(c)) it.Path = c;
                        }
                        if (it.IconPath.Length > 0 && !File.Exists(it.IconPath))
                        {
                            string c = Path.Combine(IconDir, Path.GetFileName(it.IconPath));
                            if (File.Exists(c)) it.IconPath = c;
                        }
                    }
                    catch { }
                }
            }
        }

        public static void SaveSoon()
        {
            if (saveTimer == null) return;
            saveTimer.Stop();
            saveTimer.Start();
        }

        public static void SaveNow()
        {
            if (Config == null || ConfigPath == null) return;
            try
            {
                string tmp = ConfigPath + ".tmp";
                using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                using (StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)))
                    ser.Serialize(sw, Config);
                if (File.Exists(ConfigPath))
                {
                    File.Copy(ConfigPath, ConfigPath + ".bak", true);
                    File.Delete(ConfigPath);
                }
                File.Move(tmp, ConfigPath);
            }
            catch (Exception ex) { Log("설정 저장 실패: " + ex.Message); }
        }

        public static void Log(string msg)
        {
            try
            {
                if (DataDir == null) return;
                File.AppendAllText(Path.Combine(DataDir, "error.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        public static bool StartupEnabled
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                        return k != null && k.GetValue(RunName) != null;
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (value) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" /startup");
                        else k.DeleteValue(RunName, false);
                    }
                }
                catch (Exception ex) { MessageBox.Show("시작 프로그램 설정을 바꾸지 못했습니다.\n" + ex.Message, "바탕화면 폴더"); }
            }
        }
    }
}
