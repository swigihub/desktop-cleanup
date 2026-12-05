using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace GlassFence
{
    internal static class Program
    {
        private const string MutexName = "GlassFence.SingleInstance.v2";
        private const string SignalName = "GlassFence.Organize.v2";

        private const int VK_SPACE = 0x20;
        private const string TaskbarButtonClass = "Taskbar.TaskListButtonAutomationPeer";

        private static FenceWindow _fence;
        private static Settings _settings;
        private static TrayIcon _tray;

        private static RECT _uiaRect;
        private static bool _uiaReady;

        private static RECT _trayRect;
        private static bool _trayReady;

        // Shell 直接推送的托盘悬停状态（比 UIA 矩形探测可靠）
        private static volatile bool _trayHover;
        private static int _trayHoverX, _trayHoverY;

        private static bool _prevMouseDown;
        private static bool _prevToggleKey;
        private static bool _prevCalibKey;
        private static DateTime _leftAt = DateTime.MinValue;
        private static int _ticks;

        /// <summary>轮询心跳，供自检确认全屏场景下计时器仍在跑。</summary>
        public static long TickCount;

        /// <summary>前台是否有全屏应用（游戏/全屏视频/放映）。</summary>
        public static volatile bool FullscreenActive;
        public static volatile string FullscreenClass = "";

        private static string _folderOverride;

        /// <summary>无界面模式：只跑一次收纳或撤销，把结果写进报告文件。</summary>
        private static void RunHeadless(bool organize, string reportPath)
        {
            var sb = new System.Text.StringBuilder();
            Settings s = FenceCore.LoadSettings();

            if (!string.IsNullOrEmpty(_folderOverride))
            {
                s.Folder = _folderOverride;
                FenceCore.SaveSettings(s);
            }

            if (organize)
            {
                List<string> skipped;
                OrganizeLog log = FenceCore.Organize(s, out skipped);

                if (log == null || log.Items.Count == 0)
                {
                    sb.AppendLine("没有需要收纳的项目。");
                }
                else
                {
                    sb.AppendLine(string.Format("收纳 {0} 项 → {1}", log.Items.Count, log.Folder));
                    foreach (MoveItem it in log.Items)
                    {
                        sb.AppendLine(string.Format("  {0} {1}", it.IsDir ? "[目录]" : "[文件]", System.IO.Path.GetFileName(it.From)));
                    }
                }

                if (skipped.Count > 0)
                {
                    sb.AppendLine(string.Format("跳过 {0} 项：", skipped.Count));
                    foreach (string x in skipped) sb.AppendLine("  " + x);
                }
            }
            else
            {
                OrganizeLog log = FenceCore.LoadLog();
                if (log == null)
                {
                    sb.AppendLine("没有可撤销的记录。");
                }
                else
                {
                    List<string> problems = FenceCore.Undo(log);
                    sb.AppendLine(string.Format("还原 {0} 项 → 各自原位置", log.Items.Count - problems.Count));
                    foreach (string p in problems) sb.AppendLine("  失败：" + p);
                }
            }

            if (!string.IsNullOrEmpty(reportPath))
            {
                try
                {
                    System.IO.File.WriteAllText(reportPath, sb.ToString(), new System.Text.UTF8Encoding(false));
                }
                catch
                {
                    // 报告写不出来就算了
                }
            }
        }

        /// <summary>未处理异常落盘，避免"图标突然没了、也不知道为什么"。</summary>
        private static void LogCrash(Exception ex)
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassFence");
                System.IO.Directory.CreateDirectory(dir);

                string path = System.IO.Path.Combine(dir, "crash.log");
                string text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine +
                              ex + Environment.NewLine + new string('-', 60) + Environment.NewLine;

                System.IO.File.AppendAllText(path, text, new System.Text.UTF8Encoding(false));
            }
            catch
            {
                // 记录失败也不影响
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => LogCrash(e.ExceptionObject as Exception);
            System.Windows.Forms.Application.ThreadException += (s, e) => LogCrash(e.Exception);

            string reportPath = null;
            bool headlessOrganize = false;
            bool headlessUndo = false;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--dir":
                        if (i + 1 < args.Length) FenceCore.DesktopOverride = args[++i];
                        break;
                    case "--folder":
                        if (i + 1 < args.Length) _folderOverride = args[++i];
                        break;
                    case "--pubdir":
                        if (i + 1 < args.Length) FenceCore.PublicDesktopOverride = args[++i];
                        break;
                    case "--report":
                        if (i + 1 < args.Length) reportPath = args[++i];
                        break;
                    case "--diag":
                        if (i + 1 < args.Length) FenceWindow.DiagPath = args[++i];
                        break;
                    case "--organize":
                        headlessOrganize = true;
                        break;
                    case "--undo":
                        headlessUndo = true;
                        break;
                }
            }

            if (headlessOrganize || headlessUndo)
            {
                RunHeadless(headlessOrganize, reportPath);
                return;
            }

            bool isFirst;
            using (var mutex = new Mutex(true, MutexName, out isFirst))
            {
                if (!isFirst)
                {
                    // 第二次启动：只负责通知已运行的实例"整理一次"
                    try
                    {
                        EventWaitHandle ev;
                        if (EventWaitHandle.TryOpenExisting(SignalName, out ev))
                        {
                            ev.Set();
                            ev.Dispose();
                        }
                    }
                    catch
                    {
                        // 通知失败就算了
                    }
                    return;
                }

                _settings = FenceCore.LoadSettings();
                FenceCore.EnsureFolder(_settings);

                var app = new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown
                };

                _fence = new FenceWindow(_settings);

                // 托盘图标：住在任务栏最右侧的通知区域（红圈那一带）。
                // 主按钮区的固定图标可以继续保留，两个热区都能唤出面板。
                _tray = new TrayIcon(
                    () => { try { app.Dispatcher.BeginInvoke(new Action(() => _fence.RequestOrganize())); } catch { } },
                    () => { try { app.Dispatcher.BeginInvoke(new Action(() => _fence.BeginHotzoneCalibrationPublic())); } catch { } },
                    () => { try { app.Dispatcher.BeginInvoke(new Action(() => { _tray.Dispose(); app.Shutdown(); })); } catch { } },
                    on =>
                    {
                        _trayHover = on;
                        if (on)
                        {
                            POINT hp;
                            Native.GetCursorPos(out hp);
                            _trayHoverX = hp.X;
                            _trayHoverY = hp.Y;
                        }
                    });

                // 被第二次启动唤醒 → 执行整理
                var signal = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName);
                var listener = new Thread(() =>
                {
                    while (true)
                    {
                        signal.WaitOne();
                        try
                        {
                            app.Dispatcher.BeginInvoke(new Action(() => _fence.RequestOrganize()));
                        }
                        catch
                        {
                            // 应用正在退出
                        }
                    }
                })
                {
                    IsBackground = true,
                    Name = "organize-signal"
                };
                listener.Start();

                // 任务栏按钮矩形：后台线程解析，避免卡 UI
                var scanner = new Thread(ScanTaskbarLoop) { IsBackground = true, Name = "uia-scan" };
                scanner.Start();

                app.Startup += (s, e) => StartWatcher();
                app.DispatcherUnhandledException += (s, e) => { LogCrash(e.Exception); e.Handled = true; };

                app.Run(_fence);
            }
        }

        // ---------------------------------------------------------------- 任务栏定位

        private static void ScanTaskbarLoop()
        {
            while (true)
            {
                RECT found = FindTaskbarButtonRect();
                if (found.Width > 0 && found.Height > 0)
                {
                    _uiaRect = found;
                    _uiaReady = true;
                }

                RECT tray = FindTrayIconRect();
                if (tray.Width > 0 && tray.Height > 0)
                {
                    _trayRect = tray;
                    _trayReady = true;
                }

                Thread.Sleep(2500);
            }
        }

        /// <summary>
        /// 在通知区域（托盘）里找本程序的图标。
        /// Win11 托盘按钮的 UIA 类名是 SystemTray.Icon，Name 即 NotifyIcon.Text；
        /// 老系统类名不同，所以再兜底按名字匹配（排除主按钮区那类）。
        /// </summary>
        private static RECT FindTrayIconRect()
        {
            var empty = new RECT();

            try
            {
                AutomationElement taskbar = AutomationElement.RootElement.FindFirst(
                    TreeScope.Children,
                    new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));

                if (taskbar == null) return empty;

                // 可见托盘按钮的类名是 SystemTray.Icon（Name = NotifyIcon.Text）
                AutomationElementCollection all = taskbar.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.Icon"));

                foreach (AutomationElement el in all)
                {
                    string name = el.Current.Name ?? "";
                    if (name.IndexOf(FenceCore.AppName, StringComparison.OrdinalIgnoreCase) < 0) continue;

                    System.Windows.Rect r = el.Current.BoundingRectangle;
                    if (r.Width < 2 || r.Height < 2) continue;

                    return new RECT
                    {
                        Left = (int)r.X,
                        Top = (int)r.Y,
                        Right = (int)(r.X + r.Width),
                        Bottom = (int)(r.Y + r.Height)
                    };
                }

                // 被收进「^」折叠区的托盘按钮类名不同（TopLevelWindowForOverflow / 按钮无固定类名），
                // 兜底：全量遍历名字含 AppName 的元素。
                AutomationElementCollection named = taskbar.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, FenceCore.AppName, PropertyConditionFlags.IgnoreCase));

                foreach (AutomationElement el in named)
                {
                    System.Windows.Rect r = el.Current.BoundingRectangle;
                    if (r.Width < 2 || r.Height < 2 || r.Width > 80) continue;

                    return new RECT
                    {
                        Left = (int)r.X,
                        Top = (int)r.Y,
                        Right = (int)(r.X + r.Width),
                        Bottom = (int)(r.Y + r.Height)
                    };
                }
            }
            catch
            {
                // UIA 不可用时静默失败，走手动校准
            }

            return empty;
        }

        private static RECT FindTaskbarButtonRect()
        {
            var empty = new RECT();

            try
            {
                AutomationElement taskbar = AutomationElement.RootElement.FindFirst(
                    TreeScope.Children,
                    new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));

                if (taskbar == null) return empty;

                AutomationElementCollection buttons = taskbar.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ClassNameProperty, TaskbarButtonClass));

                foreach (AutomationElement button in buttons)
                {
                    string name = button.Current.Name ?? "";
                    if (name.IndexOf(FenceCore.AppName, StringComparison.OrdinalIgnoreCase) < 0 &&
                        name.IndexOf("GlassFence", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    System.Windows.Rect r = button.Current.BoundingRectangle;
                    if (r.Width < 2 || r.Height < 2) continue;

                    return new RECT
                    {
                        Left = (int)r.X,
                        Top = (int)r.Y,
                        Right = (int)(r.X + r.Width),
                        Bottom = (int)(r.Y + r.Height)
                    };
                }
            }
            catch
            {
                // UIA 不可用时静默失败，走手动校准
            }

            return empty;
        }

        private static RECT ManualRect()
        {
            return new RECT
            {
                Left = _settings.HotX,
                Top = _settings.HotY,
                Right = _settings.HotX + _settings.HotW,
                Bottom = _settings.HotY + _settings.HotH
            };
        }

        /// <summary>所有能唤出面板的热区：托盘图标、主按钮区固定图标、手动校准区。</summary>
        private static bool InAnyHotZone(int x, int y)
        {
            if (_trayReady && _trayRect.Contains(x, y)) return true;
            if (_uiaReady && _uiaRect.Contains(x, y)) return true;
            if (_settings.HasManualHotZone && ManualRect().Contains(x, y)) return true;
            return false;
        }

        // ---------------------------------------------------------------- 轮询

        private static void StartWatcher()
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(80)
            };
            timer.Tick += (s, e) => Tick();
            timer.Start();
        }

        private static void Tick()
        {
            try
            {
                bool ctrl = Down(0x11);
                bool shift = Down(0x10);
                bool alt = Down(0x12);

                // Ctrl+Alt+Space：不依赖任务栏也能开关面板
                bool toggleKey = ctrl && alt && Down(VK_SPACE);
                if (toggleKey && !_prevToggleKey)
                {
                    if (_fence.IsFenceVisible) _fence.HideFence();
                    else _fence.ShowFence();
                }
                _prevToggleKey = toggleKey;

                // Ctrl+Shift+F12：把当前鼠标位置记成唤出热区
                bool calibKey = ctrl && shift && Down(0x7B);
                if (calibKey && !_prevCalibKey)
                {
                    POINT cp;
                    Native.GetCursorPos(out cp);
                    _settings.HotX = cp.X - 22;
                    _settings.HotY = cp.Y - 22;
                    _settings.HotW = 44;
                    _settings.HotH = 44;
                    FenceCore.SaveSettings(_settings);
                    _fence.SetStatus("已记住当前位置为唤出热区", 3000);
                }
                _prevCalibKey = calibKey;

                POINT p;
                Native.GetCursorPos(out p);

                // 全屏应用检测：游戏/全屏视频盖住整块屏幕时，不自动弹面板，
                // 已经弹出的立刻收起（面板在桌面最底层，本来也被盖住了，收起来更干净）。
                TickCount++;
                string fsClass;
                FullscreenActive = Native.IsForegroundFullscreen(out fsClass);
                if (FullscreenActive) FullscreenClass = fsClass;

                bool inHot = InAnyHotZone(p.X, p.Y);

                // 托盘悬停：Shell 的 MouseMove 事件直推，不依赖 UIA 矩形。
                bool trayHover = _trayHover &&
                    Math.Abs(p.X - _trayHoverX) <= 26 && Math.Abs(p.Y - _trayHoverY) <= 26;
                if (trayHover) inHot = true;

                if (!_fence.IsFenceVisible)
                {
                    if (inHot && !FullscreenActive)
                    {
                        _fence.ShowFence();
                    }
                }
                else if (FullscreenActive)
                {
                    _fence.HideFence();
                    _leftAt = DateTime.MinValue;
                }
                else if (_fence.IsMenuOpen)
                {
                    // 右键菜单开着，鼠标必然在面板外，不能收
                    _leftAt = DateTime.MinValue;
                }
                else if (_fence.ContainsScreenPoint(p.X, p.Y, 8))
                {
                    // 鼠标在文件框范围内：永不隐藏，直到滑出范围
                    _fence.CancelGrace();
                    _leftAt = DateTime.MinValue;
                }
                else if (inHot)
                {
                    // 鼠标还停在图标热区上：保持显示，并续上宽限期
                    _fence.SetGrace(1200);
                    _leftAt = DateTime.MinValue;
                }
                else if (!_fence.InGrace)
                {
                    // 连续离开超过 260ms 再隐藏，避免边缘抖动
                    if (_leftAt == DateTime.MinValue) _leftAt = DateTime.Now;
                    if ((DateTime.Now - _leftAt).TotalMilliseconds > 260)
                    {
                        _fence.HideFence();
                        _leftAt = DateTime.MinValue;
                    }
                }

                // 热区左键按下 → 一键收纳
                bool mouseDown = Down(Native.VK_LBUTTON);
                if (mouseDown && !_prevMouseDown && inHot && !FullscreenActive)
                {
                    _fence.RequestOrganize();
                }
                _prevMouseDown = mouseDown;

                // 每秒把面板压回桌面层，防止被其它窗口顶上去后残留
                _ticks++;
                if (_ticks >= 12)
                {
                    _ticks = 0;
                    if (_fence.IsFenceVisible) _fence.SendToBottomLayer();
                }
            }
            catch
            {
                // 轮询里任何异常都不能让程序崩
            }
        }

        private static bool Down(int vk)
        {
            return (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        }
    }
}
