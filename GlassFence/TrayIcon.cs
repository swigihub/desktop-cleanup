using System;
using System.Drawing;
using System.Windows.Forms;

namespace GlassFence
{
    /// <summary>
    /// 系统托盘（通知区域）图标——位置在任务栏最右侧、隐藏图标箭头旁边。
    /// Windows 不允许把应用固定到主按钮区以外的位置，但 NotifyIcon 天生住在托盘里。
    /// 悬停唤出面板由 Program 的光标轮询负责（UIA 按名字找到本图标的矩形当热区），
    /// 这里只处理左键点击（一键收纳）和右键菜单。
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private readonly NotifyIcon _notify;

        public TrayIcon(Action organize, Action calibrate, Action exit, Action<bool> hover)
        {
            var menu = new ContextMenuStrip
            {
                Font = new Font("Microsoft YaHei UI", 9.5f),
                ShowImageMargin = false
            };
            menu.Items.Add("一键收纳桌面", null, (s, e) => organize());
            menu.Items.Add("校准唤出热区（鼠标移到本图标上再点此项）", null, (s, e) => calibrate());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => exit());

            _notify = new NotifyIcon
            {
                Icon = LoadIcon(),
                // 这段文字就是 UIA 里托盘按钮的 Name，Program 靠它定位热区，别删掉 AppName。
                Text = FenceCore.AppName + "：悬停显示收纳框，单击一键收纳",
                Visible = true,
                ContextMenuStrip = menu
            };

            _notify.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) organize();
            };

            // 悬停唤出：Shell 直接把鼠标移动通知到图标本身，不依赖 UIA 找矩形。
            // NotifyIcon 没有 MouseLeave 事件——「离开」由 Program 轮询光标
            // 是否还在图标附近（±26px）来判定。
            _notify.MouseMove += (s, e) => hover(true);
        }

        private static Icon LoadIcon()
        {
            try
            {
                string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                Icon ico = Icon.ExtractAssociatedIcon(exe);
                if (ico != null) return ico;
            }
            catch
            {
                // 忽略
            }
            return SystemIcons.Application;
        }

        public void Dispose()
        {
            try
            {
                _notify.Visible = false;
                _notify.Dispose();
            }
            catch
            {
                // 忽略
            }
        }
    }
}