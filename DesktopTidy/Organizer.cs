using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DesktopTidy
{
    /// <summary>一条移动记录：从哪来、到哪去、属于哪个类别。</summary>
    internal sealed class MoveRecord
    {
        public string From { get; set; }
        public string To { get; set; }
        public string Category { get; set; }
    }

    /// <summary>一次整理的完整记录，用于显示汇总和撤销。</summary>
    internal sealed class RunLog
    {
        public string Root { get; set; }
        public DateTime Time { get; set; }
        public List<MoveRecord> Items { get; set; } = new List<MoveRecord>();
        public bool Undone { get; set; }
    }

    internal static class Organizer
    {
        public const string Fallback = "其他";

        private static readonly Dictionary<string, string> Map =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // 文档
            { "doc", "文档" }, { "docx", "文档" }, { "pdf", "文档" }, { "txt", "文档" },
            { "md", "文档" }, { "rtf", "文档" }, { "odt", "文档" }, { "wps", "文档" },
            { "xls", "文档" }, { "xlsx", "文档" }, { "csv", "文档" }, { "et", "文档" },
            { "ppt", "文档" }, { "pptx", "文档" }, { "dps", "文档" }, { "epub", "文档" },
            { "pages", "文档" }, { "numbers", "文档" }, { "key", "文档" },

            // 图片
            { "jpg", "图片" }, { "jpeg", "图片" }, { "png", "图片" }, { "gif", "图片" },
            { "bmp", "图片" }, { "webp", "图片" }, { "svg", "图片" }, { "ico", "图片" },
            { "tif", "图片" }, { "tiff", "图片" }, { "heic", "图片" }, { "avif", "图片" },

            // 视频
            { "mp4", "视频" }, { "mkv", "视频" }, { "avi", "视频" }, { "mov", "视频" },
            { "wmv", "视频" }, { "flv", "视频" }, { "webm", "视频" }, { "m4v", "视频" },
            { "mpg", "视频" }, { "mpeg", "视频" }, { "rmvb", "视频" },

            // 音频
            { "mp3", "音频" }, { "wav", "音频" }, { "flac", "音频" }, { "aac", "音频" },
            { "m4a", "音频" }, { "ogg", "音频" }, { "wma", "音频" }, { "aiff", "音频" },
            { "mid", "音频" }, { "opus", "音频" },

            // 压缩包
            { "zip", "压缩包" }, { "rar", "压缩包" }, { "7z", "压缩包" }, { "tar", "压缩包" },
            { "gz", "压缩包" }, { "bz2", "压缩包" }, { "xz", "压缩包" }, { "iso", "压缩包" },
            { "cab", "压缩包" }, { "zst", "压缩包" },

            // 安装包
            { "exe", "安装包" }, { "msi", "安装包" }, { "msix", "安装包" },
            { "appx", "安装包" }, { "msu", "安装包" },

            // 快捷方式
            { "lnk", "快捷方式" }, { "url", "快捷方式" },

            // 代码（.ts 归此处：桌面上的 TypeScript 比 MPEG-TS 视频常见得多）
            { "cs", "代码" }, { "js", "代码" }, { "ts", "代码" }, { "jsx", "代码" },
            { "tsx", "代码" }, { "html", "代码" }, { "htm", "代码" }, { "css", "代码" },
            { "scss", "代码" }, { "json", "代码" }, { "xml", "代码" }, { "yml", "代码" },
            { "yaml", "代码" }, { "py", "代码" }, { "java", "代码" }, { "c", "代码" },
            { "cpp", "代码" }, { "h", "代码" }, { "hpp", "代码" }, { "go", "代码" },
            { "rs", "代码" }, { "rb", "代码" }, { "php", "代码" }, { "sql", "代码" },
            { "sh", "代码" }, { "bat", "代码" }, { "ps1", "代码" }, { "vue", "代码" },

            // 字体
            { "ttf", "字体" }, { "otf", "字体" }, { "woff", "字体" },
            { "woff2", "字体" }, { "fon", "字体" },

            // 设计稿
            { "psd", "设计稿" }, { "ai", "设计稿" }, { "sketch", "设计稿" },
            { "fig", "设计稿" }, { "xd", "设计稿" }, { "afdesign", "设计稿" },
        };

        /// <summary>按扩展名判断类别。</summary>
        public static string CategoryOf(string path)
        {
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext) || ext.Length < 2)
            {
                return Fallback;
            }

            string key = ext.Substring(1);
            string category;
            return Map.TryGetValue(key, out category) ? category : Fallback;
        }

        /// <summary>把桌面上的文件按类型归入新建的文件夹。返回 null 表示没有可整理的文件。</summary>
        public static RunLog Organize(string desktop, bool preview, out List<string> skipped)
        {
            skipped = new List<string>();

            if (!Directory.Exists(desktop))
            {
                return null;
            }

            var files = new List<string>();
            foreach (string file in Directory.EnumerateFiles(desktop))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    FileAttributes attr = File.GetAttributes(file);
                    if ((attr & FileAttributes.Directory) != 0) continue;
                    if ((attr & FileAttributes.Hidden) != 0) continue;
                    if ((attr & FileAttributes.System) != 0) continue;
                }
                catch
                {
                    skipped.Add(name + "：无法读取文件属性");
                    continue;
                }

                files.Add(file);
            }

            if (files.Count == 0)
            {
                return null;
            }

            string root = BuildUniqueRoot(desktop);
            var log = new RunLog { Root = root, Time = DateTime.Now };

            foreach (string file in files)
            {
                string category = CategoryOf(file);
                string dir = Path.Combine(root, category);
                string dest = EnsureUnique(Path.Combine(dir, Path.GetFileName(file)));
                string name = Path.GetFileName(file);

                if (!preview)
                {
                    try
                    {
                        Directory.CreateDirectory(dir);
                        File.Move(file, dest);
                    }
                    catch (Exception ex)
                    {
                        skipped.Add(name + "：" + ex.Message);
                        continue;
                    }
                }

                log.Items.Add(new MoveRecord { From = file, To = dest, Category = category });
            }

            return log;
        }

        /// <summary>把上一次整理的文件全部搬回原位。返回未能还原的说明列表。</summary>
        public static List<string> Undo(RunLog log)
        {
            var problems = new List<string>();
            if (log == null || log.Items == null)
            {
                return problems;
            }

            // 倒序还原，重名冲突时行为更可预期
            for (int i = log.Items.Count - 1; i >= 0; i--)
            {
                MoveRecord item = log.Items[i];
                string name = Path.GetFileName(item.To);

                try
                {
                    if (!File.Exists(item.To))
                    {
                        problems.Add(name + "：已不在整理文件夹中");
                        continue;
                    }

                    if (File.Exists(item.From))
                    {
                        problems.Add(name + "：桌面已有同名文件");
                        continue;
                    }

                    string parent = Path.GetDirectoryName(item.From);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    File.Move(item.To, item.From);
                }
                catch (Exception ex)
                {
                    problems.Add(name + "：" + ex.Message);
                }
            }

            RemoveEmptyTree(log.Root);
            return problems;
        }

        /// <summary>删掉整理后留下的空文件夹（只删空目录，绝不递归删文件）。</summary>
        private static void RemoveEmptyTree(string root)
        {
            try
            {
                if (!Directory.Exists(root)) return;

                foreach (string sub in Directory.GetDirectories(root))
                {
                    if (Directory.GetFileSystemEntries(sub).Length == 0)
                    {
                        Directory.Delete(sub, false);
                    }
                }

                if (Directory.GetFileSystemEntries(root).Length == 0)
                {
                    Directory.Delete(root, false);
                }
            }
            catch
            {
                // 清理失败不影响还原结果
            }
        }

        private static string BuildUniqueRoot(string desktop)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string root = Path.Combine(desktop, "桌面整理_" + stamp);

            int n = 2;
            while (Directory.Exists(root) || File.Exists(root))
            {
                root = Path.Combine(desktop, "桌面整理_" + stamp + "_" + n);
                n++;
            }

            return root;
        }

        /// <summary>同名文件自动追加序号，绝不覆盖。</summary>
        private static string EnsureUnique(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return path;
            }

            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);

            int n = 2;
            while (true)
            {
                string candidate = Path.Combine(dir, name + " (" + n + ")" + ext);
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                {
                    return candidate;
                }
                n++;
            }
        }

        public static RunLog LoadLog(string logPath)
        {
            try
            {
                if (!File.Exists(logPath)) return null;
                string json = File.ReadAllText(logPath);
                return JsonSerializer.Deserialize<RunLog>(json);
            }
            catch
            {
                return null;
            }
        }

        public static void SaveLog(string logPath, RunLog log)
        {
            try
            {
                string dir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(log, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(logPath, json);
            }
            catch
            {
                // 日志写失败不影响整理本身
            }
        }

        /// <summary>按类别统计，返回「类别  数量」的文本行。</summary>
        public static List<string> SummaryLines(RunLog log)
        {
            var lines = new List<string>();
            if (log == null || log.Items.Count == 0) return lines;

            foreach (var group in log.Items.GroupBy(i => i.Category).OrderByDescending(g => g.Count()))
            {
                lines.Add(string.Format("{0}  ·  {1} 个", group.Key, group.Count()));
            }

            return lines;
        }
    }
}
