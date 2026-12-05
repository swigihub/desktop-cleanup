using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DesktopTidy
{
    internal static class Program
    {
        internal static readonly string DataDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopTidy");

        internal static readonly string LogPath = Path.Combine(DataDir, "last-run.json");

        [STAThread]
        private static void Main(string[] args)
        {
            bool preview = false;
            bool headless = false;
            bool undo = false;
            string desktopOverride = null;
            string reportPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--dir":
                        if (i + 1 < args.Length) desktopOverride = args[++i];
                        break;
                    case "--report":
                        if (i + 1 < args.Length) reportPath = args[++i];
                        break;
                    case "--preview":
                        preview = true;
                        break;
                    case "--headless":
                        headless = true;
                        break;
                    case "--undo":
                        undo = true;
                        break;
                }
            }

            try
            {
                Directory.CreateDirectory(DataDir);
            }
            catch
            {
                // 数据目录建不出来也继续，只是没有撤销能力
            }

            // ---------- 撤销 ----------
            if (undo)
            {
                RunLog previous = Organizer.LoadLog(LogPath);
                if (previous == null || previous.Items == null || previous.Items.Count == 0)
                {
                    string none = "没有可撤销的整理记录。";
                    if (headless) { WriteReport(reportPath, none); return; }
                    ShowInfo(none);
                    return;
                }

                List<string> problems = Organizer.Undo(previous);
                previous.Undone = true;
                Organizer.SaveLog(LogPath, previous);

                int restored = previous.Items.Count - problems.Count;
                var sb = new StringBuilder();
                sb.AppendLine(string.Format("已把 {0} 个文件还原到桌面。", restored));
                if (problems.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine(string.Format("以下 {0} 个没能还原：", problems.Count));
                    foreach (string p in problems.Take(12))
                    {
                        sb.AppendLine("· " + p);
                    }
                    if (problems.Count > 12)
                    {
                        sb.AppendLine("· 其余略");
                    }
                }

                if (headless) { WriteReport(reportPath, sb.ToString()); return; }
                ShowInfo(sb.ToString());
                return;
            }

            // ---------- 整理 ----------
            using (var mutex = new Mutex(true, "DesktopTidy.SingleInstance", out bool isNew))
            {
                if (!isNew)
                {
                    return;
                }

                string desktop = desktopOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

                List<string> skipped;
                RunLog log = Organizer.Organize(desktop, preview, out skipped);

                if (log == null || log.Items.Count == 0)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("桌面上没有需要整理的文件。");
                    if (skipped.Count > 0)
                    {
                        sb.AppendLine();
                        sb.AppendLine(string.Format("有 {0} 个文件被占用或无法读取，已跳过。", skipped.Count));
                    }

                    if (headless) { WriteReport(reportPath, sb.ToString()); return; }
                    ShowInfo(sb.ToString());
                    return;
                }

                if (!preview)
                {
                    Organizer.SaveLog(LogPath, log);
                }

                if (headless)
                {
                    WriteReport(reportPath, BuildSummary(log, skipped, preview));
                    return;
                }

                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new ResultForm(log, skipped, preview));
            }
        }

        internal static string BuildSummary(RunLog log, List<string> skipped, bool preview)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Format("共 {0} 个文件，分为 {1} 类。", log.Items.Count,
                log.Items.Select(i => i.Category).Distinct().Count()));
            sb.AppendLine("目标文件夹：" + log.Root);
            sb.AppendLine();
            foreach (string line in Organizer.SummaryLines(log))
            {
                sb.AppendLine("  " + line);
            }

            if (skipped.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(string.Format("跳过 {0} 个：", skipped.Count));
                foreach (string s in skipped.Take(12))
                {
                    sb.AppendLine("  · " + s);
                }
            }

            if (preview)
            {
                sb.AppendLine();
                sb.AppendLine("（预览模式，未移动任何文件）");
            }

            return sb.ToString();
        }

        private static void WriteReport(string path, string content)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                File.WriteAllText(path, content, new UTF8Encoding(false));
            }
            catch
            {
                // 报告写不出来不影响主流程
            }
        }

        internal static void ShowInfo(string text)
        {
            MessageBox.Show(text, "一键整理桌面", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    /// <summary>整理结果窗口：显示分类汇总，可打开目标文件夹或一键撤销。</summary>
    internal sealed class ResultForm : Form
    {
        private readonly RunLog _log;

        public ResultForm(RunLog log, List<string> skipped, bool preview)
        {
            _log = log;

            Text = "一键整理桌面";
            ClientSize = new Size(478, 336);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.White;
            KeyPreview = true;

            var lblTitle = new Label
            {
                Text = preview ? "预览结果（未移动任何文件）" : "整理完成",
                Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold),
                ForeColor = Color.FromArgb(17, 24, 39),
                Location = new Point(22, 18),
                AutoSize = true
            };

            var lblSub = new Label
            {
                Text = string.Format("{0} 个文件  →  {1}", log.Items.Count, Path.GetFileName(log.Root)),
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = Color.FromArgb(107, 114, 128),
                Location = new Point(24, 54),
                Size = new Size(430, 20)
            };

            var lblDetail = new Label
            {
                Location = new Point(24, 84),
                Size = new Size(430, 150),
                Font = new Font("Microsoft YaHei UI", 9.5F),
                ForeColor = Color.FromArgb(55, 65, 81),
                Text = BuildDetail(log, skipped)
            };

            var btnOpen = new Button
            {
                Text = "打开文件夹",
                Location = new Point(22, 282),
                Size = new Size(112, 34),
                FlatStyle = FlatStyle.System
            };
            btnOpen.Click += (s, e) => OpenFolder(log.Root);

            var btnUndo = new Button
            {
                Text = "撤销这次整理",
                Location = new Point(142, 282),
                Size = new Size(122, 34),
                FlatStyle = FlatStyle.System,
                Enabled = !preview
            };
            btnUndo.Click += OnUndo;

            var btnClose = new Button
            {
                Text = "关闭",
                Location = new Point(356, 282),
                Size = new Size(100, 34),
                FlatStyle = FlatStyle.System
            };
            btnClose.Click += (s, e) => Close();

            Controls.Add(lblTitle);
            Controls.Add(lblSub);
            Controls.Add(lblDetail);
            Controls.Add(btnOpen);
            Controls.Add(btnUndo);
            Controls.Add(btnClose);

            if (preview)
            {
                btnUndo.Visible = false;
            }

            AcceptButton = btnClose;
            CancelButton = btnClose;

            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) Close();
            };
        }

        private static string BuildDetail(RunLog log, List<string> skipped)
        {
            var sb = new StringBuilder();
            foreach (string line in Organizer.SummaryLines(log))
            {
                sb.AppendLine(line);
            }

            if (skipped.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(string.Format("跳过 {0} 个（被占用或无法读取）", skipped.Count));
            }

            return sb.ToString().TrimEnd();
        }

        private void OnUndo(object sender, EventArgs e)
        {
            List<string> problems = Organizer.Undo(_log);
            _log.Undone = true;
            Organizer.SaveLog(Program.LogPath, _log);

            var sb = new StringBuilder();
            sb.AppendLine(string.Format("已把 {0} 个文件还原到桌面。", _log.Items.Count - problems.Count));
            if (problems.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(string.Format("以下 {0} 个没能还原：", problems.Count));
                foreach (string p in problems.Take(12))
                {
                    sb.AppendLine("· " + p);
                }
            }

            MessageBox.Show(sb.ToString(), "一键整理桌面", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }

        private static void OpenFolder(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
                }
            }
            catch
            {
                // 打不开就算了
            }
        }
    }
}
