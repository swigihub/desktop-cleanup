using System;
using System.Runtime.InteropServices;

namespace CursorMove
{
    /// <summary>测试辅助：移动鼠标到指定屏幕像素坐标。dotnet run -- x y</summary>
    internal static class Program
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT p);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);

        private delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);

        private static void MakeDpiAware()
        {
            // -4 = PER_MONITOR_AWARE_V2，拿到的才是真实物理像素
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static void Key(byte vk, bool up)
        {
            keybd_event(vk, 0, up ? 0x0002u : 0u, IntPtr.Zero);
        }

        private static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--rect")
            {
                foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcesses())
                {
                    if (p.ProcessName.IndexOf("收纳", StringComparison.Ordinal) < 0) continue;

                    Console.WriteLine("pid=" + p.Id + " main=" + p.MainWindowHandle);

                    EnumWindows((hwnd, l) =>
                    {
                        uint pid;
                        GetWindowThreadProcessId(hwnd, out pid);
                        if (pid != (uint)p.Id) return true;

                        RECT r;
                        if (!IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out r)) return true;

                        Console.WriteLine("  hwnd=" + hwnd + " rect=" + r.Left + "," + r.Top + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top));
                        return true;
                    }, IntPtr.Zero);
                }
                return;
            }

            MakeDpiAware();

            if (args.Length == 1 && args[0] == "--tray")
            {
                var root = System.Windows.Automation.AutomationElement.RootElement;
                var tbCond = new System.Windows.Automation.PropertyCondition(
                    System.Windows.Automation.AutomationElement.ClassNameProperty, "Shell_TrayWnd");
                var tb = root.FindFirst(System.Windows.Automation.TreeScope.Children, tbCond);
                if (tb == null) { Console.WriteLine("taskbar not found"); return; }

                var icons = tb.FindAll(System.Windows.Automation.TreeScope.Descendants,
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.ClassNameProperty, "SystemTray.Icon"));

                Console.WriteLine("visible tray icons: " + icons.Count);
                foreach (System.Windows.Automation.AutomationElement el in icons)
                {
                    System.Windows.Rect r = el.Current.BoundingRectangle;
                    Console.WriteLine("  [" + el.Current.Name + "] " + r.X + "," + r.Y + " " + r.Width + "x" + r.Height);
                }

                var btns = tb.FindAll(System.Windows.Automation.TreeScope.Descendants,
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer"));
                Console.WriteLine("taskbar app buttons: " + btns.Count);
                foreach (System.Windows.Automation.AutomationElement el in btns)
                {
                    System.Windows.Rect r = el.Current.BoundingRectangle;
                    Console.WriteLine("  [" + el.Current.Name + "] " + r.X + "," + r.Y + " " + r.Width + "x" + r.Height);
                }
                return;
            }

            if (args.Length == 1 && args[0] == "--monitors")
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr d) =>
                {
                    Console.WriteLine("monitor=" + r.Left + "," + r.Top + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top));
                    return true;
                }, IntPtr.Zero);
                return;
            }

            if (args.Length == 1 && args[0] == "--toggle")
            {
                // 模拟 Ctrl+Alt+Space（保持 250ms，确保 80ms 轮询能抓到）
                Key(0x11, false); Key(0x12, false); Key(0x20, false);
                System.Threading.Thread.Sleep(260);
                Key(0x20, true); Key(0x12, true); Key(0x11, true);
                Console.WriteLine("hotkey sent");
                return;
            }

            if (args.Length < 2)
            {
                Console.WriteLine("usage: CursorMove x y | --rect | --toggle");
                return;
            }

            int x = int.Parse(args[0]);
            int y = int.Parse(args[1]);
            SetCursorPos(x, y);
            System.Threading.Thread.Sleep(120);

            POINT now;
            GetCursorPos(out now);
            Console.WriteLine("cursor=" + now.X + "," + now.Y);
        }
    }
}