using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GlassFence
{
    internal sealed class Settings
    {
        public double Left { get; set; } = 120;
        public double Top { get; set; } = 160;
        public double Width { get; set; } = 520;
        public double Height { get; set; } = 320;
        public double Opacity { get; set; } = 0.85;
        public string Folder { get; set; } = "";

        // 手动校准的任务栏热区（-1 表示未校准）
        public int HotX { get; set; } = -1;
        public int HotY { get; set; } = -1;
        public int HotW { get; set; } = 48;
        public int HotH { get; set; } = 48;

        public bool HasManualHotZone { get { return HotX >= 0 && HotY >= 0; } }
    }

    internal sealed class MoveItem
    {
        public string From { get; set; }
        public string To { get; set; }
        public bool IsDir { get; set; }
    }

    internal sealed class OrganizeLog
    {
        public string Folder { get; set; }
        public DateTime Time { get; set; }
        public List<MoveItem> Items { get; set; } = new List<MoveItem>();
    }

    internal sealed class FenceItem
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public bool IsDir { get; set; }
    }

    internal static class FenceCore
    {
        public const string AppName = "桌面收纳";

        public static readonly string DataDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassFence");

        public static readonly string SettingsPath = Path.Combine(DataDir, "settings.json");
        public static readonly string LogPath = Path.Combine(DataDir, "last-organize.json");

        /// <summary>仅用于测试/沙盒：覆盖桌面路径。</summary>
        public static string DesktopOverride;

        public static string DesktopPath
        {
            get
            {
                return string.IsNullOrEmpty(DesktopOverride)
                    ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                    : DesktopOverride;
            }
        }

        /// <summary>仅用于测试/沙盒：覆盖公共桌面路径。</summary>
        public static string PublicDesktopOverride;

        /// <summary>公共桌面：软件安装时把快捷方式写在这里，用户桌面上看到的图标有一半来自它。</summary>
        public static string PublicDesktopPath
        {
            get
            {
                if (!string.IsNullOrEmpty(PublicDesktopOverride)) return PublicDesktopOverride;
                if (!string.IsNullOrEmpty(DesktopOverride)) return null;   // 沙盒模式下不碰真实公共桌面
                return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            }
        }

        public static string DefaultFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "桌面收纳"); }
        }

        public static Settings LoadSettings()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                if (File.Exists(SettingsPath))
                {
                    Settings s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath));
                    if (s != null)
                    {
                        if (string.IsNullOrEmpty(s.Folder)) s.Folder = DefaultFolder;
                        if (s.Width < 240) s.Width = 240;
                        if (s.Height < 160) s.Height = 160;
                        return s;
                    }
                }
            }
            catch
            {
                // 配置损坏就回默认
            }

            Settings fresh = new Settings { Folder = DefaultFolder };
            SaveSettings(fresh);
            return fresh;
        }

        public static void SaveSettings(Settings s)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                // 保存失败不影响使用
            }
        }

        public static void EnsureFolder(Settings s)
        {
            if (string.IsNullOrEmpty(s.Folder)) s.Folder = DefaultFolder;
            if (!Directory.Exists(s.Folder))
            {
                Directory.CreateDirectory(s.Folder);
            }
        }

        /// <summary>读取收纳文件夹内容（文件夹在前，再按名称排序）。</summary>
        public static List<FenceItem> ListItems(string folder)
        {
            var list = new List<FenceItem>();
            if (!Directory.Exists(folder)) return list;

            try
            {
                foreach (string dir in Directory.GetDirectories(folder))
                {
                    list.Add(new FenceItem { Path = dir, Name = Path.GetFileName(dir), IsDir = true });
                }

                foreach (string file in Directory.GetFiles(folder))
                {
                    string name = Path.GetFileName(file);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new FenceItem { Path = file, Name = name, IsDir = false });
                }
            }
            catch
            {
                // 读不到就返回已读到的部分
            }

            return list
                .OrderByDescending(i => i.IsDir)
                .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        /// <summary>把桌面所有顶层项目（文件、文件夹、快捷方式）移入收纳文件夹。</summary>
        public static OrganizeLog Organize(Settings s, out List<string> skipped)
        {
            skipped = new List<string>();
            EnsureFolder(s);

            var roots = new List<string>();

            string desktop = DesktopPath;
            if (Directory.Exists(desktop)) roots.Add(desktop);

            string publicDesktop = PublicDesktopPath;
            if (!string.IsNullOrEmpty(publicDesktop) && Directory.Exists(publicDesktop)) roots.Add(publicDesktop);

            if (roots.Count == 0) return null;

            var sources = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string root in roots)
            {
                foreach (string dir in Directory.GetDirectories(root))
                {
                    if (IsHiddenOrSystem(dir)) continue;
                    if (seen.Add(dir)) sources.Add(dir);
                }

                foreach (string file in Directory.GetFiles(root))
                {
                    string name = Path.GetFileName(file);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsHiddenOrSystem(file)) continue;
                    if (seen.Add(file)) sources.Add(file);
                }
            }

            if (sources.Count == 0) return null;

            var log = new OrganizeLog { Folder = s.Folder, Time = DateTime.Now };

            foreach (string src in sources)
            {
                string name = Path.GetFileName(src);
                bool isDir = Directory.Exists(src);
                string dest = Unique(Path.Combine(s.Folder, name), isDir);

                try
                {
                    if (isDir)
                    {
                        Directory.Move(src, dest);
                    }
                    else
                    {
                        File.Move(src, dest);
                    }
                }
                catch (Exception ex)
                {
                    skipped.Add(name + "：" + ex.Message);
                    continue;
                }

                log.Items.Add(new MoveItem { From = src, To = dest, IsDir = isDir });
            }

            SaveLog(log);
            return log;
        }

        public static OrganizeLog LoadLog()
        {
            try
            {
                if (!File.Exists(LogPath)) return null;
                return JsonSerializer.Deserialize<OrganizeLog>(File.ReadAllText(LogPath));
            }
            catch
            {
                return null;
            }
        }

        public static void SaveLog(OrganizeLog log)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(LogPath, JsonSerializer.Serialize(log, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                // 忽略
            }
        }

        /// <summary>把上次整理的项目还原回桌面，返回未能还原的说明。</summary>
        public static List<string> Undo(OrganizeLog log)
        {
            var problems = new List<string>();
            if (log == null) return problems;

            string desktop = DesktopPath;

            for (int i = log.Items.Count - 1; i >= 0; i--)
            {
                MoveItem item = log.Items[i];
                string name = Path.GetFileName(item.To);

                try
                {
                    bool exists = item.IsDir ? Directory.Exists(item.To) : File.Exists(item.To);
                    if (!exists)
                    {
                        problems.Add(name + "：已不在收纳框内");
                        continue;
                    }

                    // 回到它原来的目录（用户桌面 / 公共桌面各归各位），而不是一律丢回用户桌面
                    string originalDir = Path.GetDirectoryName(item.From);
                    if (string.IsNullOrEmpty(originalDir) || !Directory.Exists(originalDir))
                    {
                        originalDir = desktop;
                    }

                    string target = Path.Combine(originalDir, Path.GetFileName(item.From));
                    if (File.Exists(target) || Directory.Exists(target))
                    {
                        problems.Add(name + "：原位置已有同名项");
                        continue;
                    }

                    if (item.IsDir)
                    {
                        Directory.Move(item.To, target);
                    }
                    else
                    {
                        File.Move(item.To, target);
                    }
                }
                catch (Exception ex)
                {
                    problems.Add(name + "：" + ex.Message);
                }
            }

            try
            {
                File.Delete(LogPath);
            }
            catch
            {
                // 忽略
            }

            return problems;
        }

        /// <summary>把外部拖进来的项目搬进收纳文件夹，返回实际迁入的数量。</summary>
        public static int ImportInto(string folder, IEnumerable<string> paths)
        {
            int count = 0;
            EnsureDir(folder);

            foreach (string src in paths)
            {
                try
                {
                    bool isDir = Directory.Exists(src);
                    if (!isDir && !File.Exists(src)) continue;

                    // 已经在本文件夹里的不用动
                    string parent = isDir
                        ? Path.GetDirectoryName(src.TrimEnd(Path.DirectorySeparatorChar))
                        : Path.GetDirectoryName(src);
                    if (string.Equals(parent, folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string dest = Unique(Path.Combine(folder, Path.GetFileName(src)), isDir);
                    if (isDir)
                    {
                        Directory.Move(src, dest);
                    }
                    else
                    {
                        File.Move(src, dest);
                    }
                    count++;
                }
                catch
                {
                    // 单个失败不影响其它
                }
            }

            return count;
        }

        private static void EnsureDir(string folder)
        {
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }
        }

        private static bool IsHiddenOrSystem(string path)
        {
            try
            {
                FileAttributes attr = File.GetAttributes(path);
                return (attr & FileAttributes.Hidden) != 0 || (attr & FileAttributes.System) != 0;
            }
            catch
            {
                return true;
            }
        }

        private static string Unique(string path, bool isDir)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;

            string dir = Path.GetDirectoryName(path);
            string name = isDir ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
            string ext = isDir ? "" : Path.GetExtension(path);

            int n = 2;
            while (true)
            {
                string candidate = Path.Combine(dir, name + " (" + n + ")" + ext);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
                n++;
            }
        }
    }
}
