using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GlassFence
{
    internal sealed class FenceWindow : Window
    {
        private const double Radius = 18;

        private readonly Settings _settings;
        private readonly Dictionary<string, ImageSource> _iconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        private Grid _glass;
        private Image _backdrop;
        private Border _baseLayer;
        private TextBlock _status;
        private WrapPanel _items;
        private ScrollViewer _scroll;
        private Thumb _grip;

        private bool _visible;
        private int _openMenus;
        private int _lastDistinctIcons;
        private DateTime _graceUntil = DateTime.MinValue;
        private DateTime _lastOrganize = DateTime.MinValue;
        private DispatcherTimer _statusTimer;

        /// <summary>自检输出路径（调试用）。</summary>
        public static string DiagPath;

        public FenceWindow(Settings settings)
        {
            _settings = settings;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;

            // 关键：不做置顶，只贴着桌面层
            Topmost = false;

            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            Title = FenceCore.AppName;
            WindowStartupLocation = WindowStartupLocation.Manual;

            Left = settings.Left;
            Top = settings.Top;
            Width = settings.Width;
            Height = settings.Height;
            Opacity = 0;

            BuildVisualTree();

            Loaded += OnLoaded;
            SizeChanged += (s, e) => UpdateClip();
            Deactivated += (s, e) => DropToBottom();
            Closing += (s, e) => Persist();
        }

        // ------------------------------------------------------------------ 视觉

        private void BuildVisualTree()
        {
            var root = new Grid { Background = Brushes.Transparent };

            _glass = new Grid();

            // 模糊底图（打开面板前抓屏，隐藏时释放）
            _backdrop = new Image
            {
                Stretch = Stretch.Fill,
                SnapsToDevicePixels = true,
                Effect = new BlurEffect { Radius = 26, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance }
            };
            RenderOptions.SetBitmapScalingMode(_backdrop, BitmapScalingMode.LowQuality);
            _glass.Children.Add(_backdrop);

            // 半透明染色（压在模糊之上，保留玻璃的明暗层次）
            _baseLayer = new Border
            {
                CornerRadius = new CornerRadius(Radius),
                Background = new SolidColorBrush(Color.FromArgb(0x5C, 0x14, 0x18, 0x20))
            };
            _glass.Children.Add(_baseLayer);

            // 顶部微微提亮，模拟玻璃受光
            _glass.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(Radius),
                Background = new LinearGradientBrush(
                    Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF),
                    Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
                    new Point(0.5, 0), new Point(0.5, 1))
            });

            // 轻微暗角
            _glass.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(Radius),
                Background = BuildVignette()
            });

            // 内描边
            _glass.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(Radius),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF))
            });

            root.Children.Add(_glass);

            // ---------- 内容（无标题文字） ----------
            var content = new Grid { Margin = new Thickness(14, 16, 14, 10) };
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _items = new WrapPanel { Orientation = Orientation.Horizontal };

            _scroll = new ScrollViewer
            {
                Content = _items,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Focusable = false
            };
            Grid.SetRow(_scroll, 0);
            content.Children.Add(_scroll);

            _status = new TextBlock
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xB4, 0x9F, 0xE4, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 4, 2, 0),
                Visibility = Visibility.Collapsed
            };
            Grid.SetRow(_status, 1);
            content.Children.Add(_status);

            root.Children.Add(content);

            // 顶部 12px 隐形拖动条：面板塞满时也能移动
            var dragStrip = new Border
            {
                Height = 12,
                VerticalAlignment = VerticalAlignment.Top,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeAll
            };
            dragStrip.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed) DragMove();
            };
            root.Children.Add(dragStrip);

            // ---------- 缩放握把（无可见图形） ----------
            _grip = new Thumb
            {
                Width = 15,
                Height = 15,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 2, 2),
                Cursor = Cursors.SizeNWSE,
                Background = Brushes.Transparent,
                Template = BuildInvisibleGripTemplate()
            };
            _grip.DragDelta += OnGripDrag;
            root.Children.Add(_grip);

            Content = root;

            // 空白处也能拖（项目自己会拦截事件）
            root.MouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource is FrameworkElement fe && fe.Tag is FenceItem) return;
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch { }
                }
            };

            MouseRightButtonUp += OnRightClick;
            PreviewMouseWheel += OnWheel;
            AllowDrop = true;
            DragOver += OnDragOver;
            Drop += OnDrop;
        }

        private static Brush BuildVignette()
        {
            var brush = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.42),
                Center = new Point(0.5, 0.42),
                RadiusX = 0.78,
                RadiusY = 0.95
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 0.52));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x5A, 0x00, 0x00, 0x00), 1.0));
            return brush;
        }

        private static ControlTemplate BuildInvisibleGripTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            return new ControlTemplate(typeof(Thumb)) { VisualTree = border };
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            UpdateClip();
            Refresh();
            DropToBottom();

            // 首次运行：把面板亮出来（给足时间看一眼），并提示怎么绑定任务栏
            if (_settings.HotX < 0)
            {
                ShowFence(true, 6000);
                SetStatus("悬停托盘图标唤出 · 右键可校准热区", 6000);
            }

            if (!string.IsNullOrEmpty(DiagPath))
            {
                // 持续刷新：用来观察后台轮询在全屏应用压着时是否还在跑
                var diag = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                diag.Tick += (s2, e2) => WriteDiag();
                diag.Start();
            }
        }

        private void WriteDiag()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("visible=" + _visible);
                sb.AppendLine("opacity=" + Opacity.ToString("0.00"));
                sb.AppendLine("size=" + ActualWidth.ToString("0") + "x" + ActualHeight.ToString("0"));
                sb.AppendLine("pos=" + Left.ToString("0") + "," + Top.ToString("0"));
                sb.AppendLine("items=" + _items.Children.Count);
                sb.AppendLine("distinctIcons=" + _lastDistinctIcons);
                sb.AppendLine("iconCacheEntries=" + _iconCache.Count);
                sb.AppendLine("glass=capture-blur");
                sb.AppendLine("blurRadius=26");
                sb.AppendLine("tint=" + (_settings.Opacity * 100).ToString("0") + "%");
                sb.AppendLine("backdrop=" + (_backdrop.Source != null));
                sb.AppendLine("topmost=" + Topmost);
                sb.AppendLine("folder=" + _settings.Folder);
                POINT cp;
                Native.GetCursorPos(out cp);
                sb.AppendLine("cursor=" + cp.X + "," + cp.Y);
                sb.AppendLine("inside=" + ContainsScreenPoint(cp.X, cp.Y, 8));

                IntPtr h = new WindowInteropHelper(this).Handle;
                RECT wr;
                if (h != IntPtr.Zero && Native.GetWindowRect(h, out wr))
                {
                    sb.AppendLine("hwndRect=" + wr.Left + "," + wr.Top + " " + wr.Width + "x" + wr.Height);
                }

                sb.AppendLine("ticks=" + Program.TickCount);
                sb.AppendLine("fullscreen=" + (Program.FullscreenActive ? "1" : "0"));
                sb.AppendLine("fullscreenClass=" + Program.FullscreenClass);

                IntPtr fg = Native.GetForegroundWindow();
                RECT fr;
                if (fg != IntPtr.Zero && Native.GetWindowRect(fg, out fr))
                {
                    sb.AppendLine("fgRect=" + fr.Left + "," + fr.Top + " " + fr.Width + "x" + fr.Height);
                }

                RECT r = ScreenRect();
                sb.AppendLine("screen=" + r.Left + "," + r.Top + " " + r.Width + "x" + r.Height);

                System.IO.File.WriteAllText(DiagPath, sb.ToString(), new System.Text.UTF8Encoding(false));
            }
            catch
            {
                // 自检失败不影响主流程
            }
        }

        private void UpdateClip()
        {
            if (_glass == null) return;
            _glass.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, ActualWidth), Math.Max(0, ActualHeight)), Radius, Radius);
        }

        /// <summary>把面板压回桌面层（位于所有应用窗口之下）。</summary>
        public void SendToBottomLayer()
        {
            try
            {
                if (IsActive) return;
                Native.SendToBottom(new WindowInteropHelper(this).Handle);
            }
            catch
            {
                // 拿不到句柄就算了
            }
        }

        /// <summary>
        /// 抓取面板背后的画面并模糊——效果等同任务栏的模糊。
        /// 注意：系统 Acrylic（SetWindowCompositionAttribute）与分层窗口（AllowsTransparency）互斥，
        /// 启用后会让整个窗口变成不透明方块、圆角和内容一起丢失，所以只能用抓屏方式。
        /// </summary>
        private void CaptureBackdrop()
        {
            try
            {
                RECT r = ScreenRect();
                if (r.Width <= 0 || r.Height <= 0) return;

                IntPtr hBmp = Native.CaptureRegion(r.Left, r.Top, r.Width, r.Height);
                if (hBmp == IntPtr.Zero) return;

                BitmapSource shot = Imaging.CreateBitmapSourceFromHBitmap(
                    hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                Native.DeleteObject(hBmp);

                // 缩小再放大：模糊更均匀，内存和 GPU 开销都低得多
                double scale = 0.28;
                var small = new TransformedBitmap(shot, new ScaleTransform(scale, scale));
                small.Freeze();

                _backdrop.Source = small;

                // WPF 的 BlurEffect 半径是按元素最终渲染尺寸（DIP）算的，
                // 不是按缩放前的小图算——所以这里直接给屏幕像素量级的值。
                var blur = _backdrop.Effect as BlurEffect;
                if (blur != null) blur.Radius = 26;
            }
            catch
            {
                // 抓不到就只留染色层，不影响使用
            }
        }

        /// <summary>隐藏时释放位图，避免长期占用内存。</summary>
        private void FreeBackdrop()
        {
            try
            {
                _backdrop.Source = null;
            }
            catch
            {
                // 忽略
            }
        }

        private void DropToBottom()
        {
            try
            {
                Native.SendToBottom(new WindowInteropHelper(this).Handle);
            }
            catch
            {
                // 拿不到句柄就算了
            }
        }

        // ------------------------------------------------------------------ 显示/隐藏

        public bool IsFenceVisible { get { return _visible; } }

        /// <summary>宽限期内不做「鼠标离开即隐藏」判定，留出从任务栏移过来的时间。</summary>
        public bool InGrace { get { return DateTime.Now < _graceUntil; } }

        /// <summary>菜单弹出时鼠标一定在面板外，此时不能自动隐藏。</summary>
        public bool IsMenuOpen { get { return _openMenus > 0; } }

        private void TrackMenu(ContextMenu menu)
        {
            menu.Opened += (s, e) => _openMenus++;
            menu.Closed += (s, e) => _openMenus = Math.Max(0, _openMenus - 1);
        }

        public void CancelGrace()
        {
            _graceUntil = DateTime.MinValue;
        }

        /// <summary>重设宽限期（悬停图标期间持续续期，离开后留出走到面板的时间）。</summary>
        public void SetGrace(int ms)
        {
            _graceUntil = DateTime.Now.AddMilliseconds(Math.Max(0, ms));
        }

        /// <summary>
        /// 屏幕坐标是否落在面板范围内（pad 为容差像素）。
        /// 用真实窗口矩形判断，比 Left/Top+ActualWidth 更可靠（多屏/缩放都不怕）。
        /// </summary>
        public bool ContainsScreenPoint(int x, int y, int pad)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                RECT r;
                if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out r)) return false;

                return x >= r.Left - pad && x < r.Right + pad &&
                       y >= r.Top - pad && y < r.Bottom + pad;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 染色层浓度由 settings.Opacity 控制；
        /// 窗口自身始终保持 100% 不透明，模糊才不会跟着一起变淡。
        /// </summary>
        private void UpdateTint()
        {
            if (_baseLayer == null) return;

            double d = Math.Min(1.0, Math.Max(0.10, _settings.Opacity));
            byte alpha = (byte)Math.Round(20 + d * 215);

            _baseLayer.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x14, 0x18, 0x20));
        }

        // 淡入 220ms（EaseOut：出现得快、收尾柔和）；
        // 淡出 500ms（EaseInOut：起步和收尾都慢，中间匀速过渡，观感更平滑）。
        private const int FadeInMs = 220;
        private const int FadeOutMs = 500;

        /// <summary>
        /// 面板完全落在屏幕外时（换显示器、改分辨率、缩放比例变化后常见）挪回主屏中央，
        /// 否则会"看不见面板、但程序还在跑"。
        /// </summary>
        public void EnsureOnScreen()
        {
            try
            {
                IntPtr h = new WindowInteropHelper(this).Handle;
                RECT r;
                if (h == IntPtr.Zero || !Native.GetWindowRect(h, out r)) return;
                if (r.Width <= 0 || r.Height <= 0) return;

                IntPtr mon = Native.MonitorFromWindow(h, Native.MONITOR_DEFAULTTONEAREST);
                if (mon == IntPtr.Zero) return;

                var mi = new MONITORINFO();
                mi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO));
                if (!Native.GetMonitorInfo(mon, ref mi)) return;

                RECT wa = mi.rcWork;
                bool intersects = r.Right > wa.Left && r.Left < wa.Right &&
                                  r.Bottom > wa.Top && r.Top < wa.Bottom;
                if (intersects) return;

                // 用「物理宽 / DIP宽」反推当前缩放，不依赖 DPI 设置
                double sx = r.Width / Math.Max(1.0, ActualWidth);
                double sy = r.Height / Math.Max(1.0, ActualHeight);

                double targetLeft = (wa.Left + wa.Right) / 2.0 / sx - Width / 2;
                double targetTop = (wa.Top + wa.Bottom) / 2.0 / sy - Height / 2;

                Left = targetLeft;
                Top = targetTop;
                Persist();
            }
            catch
            {
                // 挪不动就保持原样
            }
        }

        public void ShowFence(bool instant = false, int graceMs = 1800)
        {
            bool wasHidden = !_visible;

            EnsureOnScreen();
            Refresh();
            UpdateTint();

            // 必须在窗口完全透明时抓屏，否则会把面板自己也抓进模糊图里。
            // 淡出到一半又被唤出时沿用旧底图（此时它还没被释放），避免抓进自己的残影。
            if (wasHidden && Opacity < 0.02) CaptureBackdrop();

            _visible = true;
            _graceUntil = DateTime.Now.AddMilliseconds(Math.Max(0, graceMs));
            Native.SetClickThrough(new WindowInteropHelper(this).Handle, false);

            // 窗口恒定到 1.0：视野里"浓淡"只由染色层决定。
            // 不设 From：若正在淡出中途被唤出，会从当前透明度平滑反向，不会跳变。
            AnimateOpacity(1.0, instant ? 0 : FadeInMs, null, easeOut: true);
            DropToBottom();
        }

        public void HideFence()
        {
            if (!_visible) return;

            _visible = false;
            Persist();

            AnimateOpacity(0, FadeOutMs, () =>
            {
                if (!_visible)
                {
                    Native.SetClickThrough(new WindowInteropHelper(this).Handle, true);
                    FreeBackdrop();
                }
            }, easeOut: false);
        }

        private void AnimateOpacity(double to, int ms, Action done = null, bool easeOut = true)
        {
            var anim = new DoubleAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(ms),
                EasingFunction = easeOut
                    ? (IEasingFunction)new CubicEase { EasingMode = EasingMode.EaseOut }
                    : new CubicEase { EasingMode = EasingMode.EaseInOut }
            };
            anim.Completed += (s, e) => { if (done != null) done(); };
            BeginAnimation(OpacityProperty, anim);
        }

        public RECT ScreenRect()
        {
            var result = new RECT();
            PresentationSource source = PresentationSource.FromVisual(this);
            double sx = 1, sy = 1;
            if (source != null && source.CompositionTarget != null)
            {
                Matrix m = source.CompositionTarget.TransformToDevice;
                sx = m.M11;
                sy = m.M22;
            }

            result.Left = (int)Math.Round(Left * sx);
            result.Top = (int)Math.Round(Top * sy);
            result.Right = (int)Math.Round((Left + ActualWidth) * sx);
            result.Bottom = (int)Math.Round((Top + ActualHeight) * sy);
            return result;
        }

        // ------------------------------------------------------------------ 内容

        public void Refresh()
        {
            _items.Children.Clear();

            List<FenceItem> list = FenceCore.ListItems(_settings.Folder);

            foreach (FenceItem item in list)
            {
                _items.Children.Add(BuildItem(item));
            }

            if (list.Count == 0)
            {
                var empty = new TextBlock
                {
                    Text = "空的。点击任务栏上的「桌面收纳」图标即可一键收纳。",
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 12, 2, 0),
                    Width = Math.Max(120, ActualWidth - 40)
                };
                _items.Children.Add(empty);
            }

            _lastDistinctIcons = CountDistinctIcons();
        }

        /// <summary>统计界面上实际出现的不同图标对象数量，用于验证图标缓存没有串。</summary>
        private int CountDistinctIcons()
        {
            var set = new HashSet<ImageSource>();

            foreach (object child in _items.Children)
            {
                var border = child as Border;
                if (border == null) continue;

                var stack = border.Child as StackPanel;
                if (stack == null || stack.Children.Count == 0) continue;

                var image = stack.Children[0] as Image;
                if (image != null && image.Source != null) set.Add(image.Source);
            }

            return set.Count;
        }

        private FrameworkElement BuildItem(FenceItem item)
        {
            var panel = new StackPanel { Width = 78, Margin = new Thickness(0, 2, 0, 2) };

            var img = new Image
            {
                Source = GetIcon(item),
                Width = 32,
                Height = 32,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var label = new TextBlock
            {
                Text = item.Name,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 4, 0, 0),
                MaxWidth = 74,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            panel.Children.Add(img);
            panel.Children.Add(label);

            var holder = new Border
            {
                Child = panel,
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                Padding = new Thickness(2, 5, 2, 5),
                Margin = new Thickness(1),
                Tag = item
            };

            holder.MouseEnter += (s, e) => holder.Background = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            holder.MouseLeave += (s, e) => holder.Background = Brushes.Transparent;
            holder.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if (e.ClickCount == 2)
                {
                    OpenItem(item);
                }
            };
            holder.MouseLeftButtonUp += (s, e) => { e.Handled = true; };
            holder.MouseMove += OnItemMouseMove;
            holder.MouseRightButtonUp += (s, e) =>
            {
                ShowItemMenu(item, holder);
                e.Handled = true;
            };

            return holder;
        }

        private ImageSource GetIcon(FenceItem item)
        {
            // 关键：按「文件全路径」缓存。按扩展名缓存会把一个 .lnk 的图标套给所有 .lnk。
            ImageSource cached;
            if (_iconCache.TryGetValue(item.Path, out cached)) return cached;

            ImageSource result = null;

            try
            {
                var info = new SHFILEINFO();

                // 不加 SHGFI_USEFILEATTRIBUTES：必须让 Shell 真正解析文件，
                // 这样 .lnk 才会取到它指向的程序图标，而不是通用空白图标。
                uint flags = Native.SHGFI_ICON | Native.SHGFI_LARGEICON;
                IntPtr ok = Native.SHGetFileInfo(item.Path, 0, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(SHFILEINFO)), flags);

                if (ok != IntPtr.Zero && info.hIcon != IntPtr.Zero)
                {
                    result = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    result.Freeze();
                    Native.DestroyIcon(info.hIcon);
                }
            }
            catch
            {
                // 取不到图标就不显示
            }

            _iconCache[item.Path] = result;
            return result;
        }

        private void OpenItem(FenceItem item)
        {
            try
            {
                Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
            }
            catch
            {
                SetStatus("打不开这个项目", 2500);
            }
        }

        // ------------------------------------------------------------------ 交互

        private void OnGripDrag(object sender, DragDeltaEventArgs e)
        {
            Width = Math.Max(280, ActualWidth + e.HorizontalChange);
            Height = Math.Max(180, ActualHeight + e.VerticalChange);
            UpdateClip();
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;

            double target = _settings.Opacity + (e.Delta > 0 ? 0.05 : -0.05);
            _settings.Opacity = Math.Min(1.0, Math.Max(0.10, target));
            UpdateTint();

            SetStatus(string.Format("背景浓度 {0:0}%", _settings.Opacity * 100), 1200);
            FenceCore.SaveSettings(_settings);
            e.Handled = true;
        }

        private Point _dragStart;
        private void OnItemMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;

            Point now = e.GetPosition(this);
            if (Math.Abs(now.X - _dragStart.X) < 6 && Math.Abs(now.Y - _dragStart.Y) < 6 && _dragStart != default(Point)) return;

            var holder = sender as FrameworkElement;
            var item = holder != null ? holder.Tag as FenceItem : null;
            if (item == null) return;

            _dragStart = now;
            try
            {
                var data = new DataObject(DataFormats.FileDrop, new[] { item.Path });
                DragDrop.DoDragDrop(holder, data, DragDropEffects.Move | DragDropEffects.Copy);
            }
            catch
            {
                // 拖拽被取消
            }
            Refresh();
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? (Keyboard.Modifiers == ModifierKeys.Control ? DragDropEffects.Copy : DragDropEffects.Move)
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            try
            {
                string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null || paths.Length == 0) return;

                int n = FenceCore.ImportInto(_settings.Folder, paths);
                Refresh();
                SetStatus(string.Format("收进 {0} 项", n), 2000);
            }
            catch
            {
                SetStatus("拖入失败", 2500);
            }
        }

        // ------------------------------------------------------------------ 菜单

        private static Style MenuStyle()
        {
            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            root.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0xF7, 0x16, 0x1A, 0x22)));
            root.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)));
            root.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            root.SetValue(Border.PaddingProperty, new Thickness(5));

            root.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));

            var style = new Style(typeof(ContextMenu));
            style.Setters.Add(new Setter(ContextMenu.TemplateProperty,
                new ControlTemplate(typeof(ContextMenu)) { VisualTree = root }));
            return style;
        }

        private static Style MenuItemStyle()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "ItemRoot";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            border.SetValue(Border.PaddingProperty, new Thickness(10, 6, 18, 6));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            cp.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);

            var template = new ControlTemplate(typeof(MenuItem)) { VisualTree = border };

            var hover = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
            var hoverBg = new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)));
            hoverBg.TargetName = "ItemRoot";
            hover.Setters.Add(hoverBg);
            template.Triggers.Add(hover);

            var style = new Style(typeof(MenuItem));
            style.Setters.Add(new Setter(MenuItem.TemplateProperty, template));
            style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF))));
            return style;
        }

        private static Style SeparatorStyle()
        {
            var line = new FrameworkElementFactory(typeof(Border));
            line.SetValue(Border.HeightProperty, 1.0);
            line.SetValue(Border.MarginProperty, new Thickness(8, 5, 8, 5));
            line.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)));

            var style = new Style(typeof(Separator));
            style.Setters.Add(new Setter(Separator.TemplateProperty,
                new ControlTemplate(typeof(Separator)) { VisualTree = line }));
            return style;
        }

        private static ContextMenu CreateMenu()
        {
            return new ContextMenu
            {
                Style = MenuStyle(),
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
                HasDropShadow = true
            };
        }

        private static MenuItem MakeItem(string text, Action action)
        {
            var mi = new MenuItem
            {
                Header = text,
                Style = MenuItemStyle(),
                Padding = new Thickness(0)
            };
            mi.Click += (s, e) => action();
            return mi;
        }

        private static Separator MenuSeparator()
        {
            return new Separator { Style = SeparatorStyle() };
        }

        private void ShowItemMenu(FenceItem item, FrameworkElement target)
        {
            ContextMenu menu = CreateMenu();

            menu.Items.Add(MakeItem("打开", () => OpenItem(item)));
            menu.Items.Add(MakeItem("在资源管理器中显示", () => RevealInExplorer(item.Path)));
            menu.Items.Add(MenuSeparator());
            menu.Items.Add(MakeItem("删除到回收站", () =>
            {
                if (Native.MoveToRecycleBin(item.Path))
                {
                    Refresh();
                    SetStatus("已移入回收站", 2000);
                }
                else
                {
                    SetStatus("删除失败", 2500);
                }
            }));

            menu.PlacementTarget = target;
            menu.Placement = PlacementMode.MousePoint;
            TrackMenu(menu);
            menu.IsOpen = true;
        }

        private void OnRightClick(object sender, MouseButtonEventArgs e)
        {
            ContextMenu menu = CreateMenu();

            menu.Items.Add(MakeItem("一键收纳桌面", () => RequestOrganize()));
            menu.Items.Add(MakeItem("撤销上次收纳", () => UndoOrganize()));
            menu.Items.Add(MenuSeparator());
            menu.Items.Add(MakeItem("打开收纳文件夹", () => RevealInExplorer(_settings.Folder)));
            menu.Items.Add(MakeItem(string.Format("背景浓度 {0:0}%（Ctrl+滚轮调节）", _settings.Opacity * 100), () => { }));
            menu.Items.Add(MenuSeparator());
            menu.Items.Add(MakeItem("校准任务栏热区（鼠标移到图标上再点此项）", () => BeginHotzoneCalibration()));
            menu.Items.Add(MakeItem(IsAutoStart() ? "✓ 开机自动启动" : "开机自动启动", () =>
            {
                SetAutoStart(!IsAutoStart());
                SetStatus(IsAutoStart() ? "已设为开机启动" : "已取消开机启动", 2200);
            }));
            menu.Items.Add(MakeItem("退出", () => Application.Current.Shutdown()));

            menu.PlacementTarget = this;
            menu.Placement = PlacementMode.MousePoint;
            TrackMenu(menu);
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void RevealInExplorer(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
                }
                else if (File.Exists(path))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
                }
            }
            catch
            {
                // 忽略
            }
        }

        // ------------------------------------------------------------------ 收纳

        public void RequestOrganize()
        {
            if ((DateTime.Now - _lastOrganize).TotalMilliseconds < 700) return;
            _lastOrganize = DateTime.Now;

            List<string> skipped;
            OrganizeLog log = FenceCore.Organize(_settings, out skipped);

            Refresh();

            if (log == null || log.Items.Count == 0)
            {
                ShowFence();
                SetStatus("桌面已经很干净了", 2600);
                return;
            }

            ShowFence();
            string msg = string.Format("收纳 {0} 项", log.Items.Count);
            if (skipped.Count > 0) msg += string.Format("，跳过 {0}", skipped.Count);
            SetStatus(msg, 3200);
        }

        public void UndoOrganize()
        {
            OrganizeLog log = FenceCore.LoadLog();
            if (log == null)
            {
                SetStatus("没有可撤销的记录", 2200);
                return;
            }

            List<string> problems = FenceCore.Undo(log);
            Refresh();
            SetStatus(problems.Count == 0
                ? string.Format("已还原 {0} 项", log.Items.Count)
                : string.Format("还原完成，{0} 项失败", problems.Count), 3200);
        }

        // ------------------------------------------------------------------ 开机自启

        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "GlassFenceAutostart";

        private static bool IsAutoStart()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath))
                {
                    return key != null && key.GetValue(RunValueName) != null;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void SetAutoStart(bool on)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;

                    if (on)
                    {
                        string exe = Process.GetCurrentProcess().MainModule.FileName;
                        key.SetValue(RunValueName, "\"" + exe + "\"");
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch
            {
                // 注册表写不进去就作罢
            }
        }

        /// <summary>供托盘右键菜单调用的校准入口。</summary>
        public void BeginHotzoneCalibrationPublic()
        {
            BeginHotzoneCalibration();
        }

        private void BeginHotzoneCalibration()
        {
            POINT p;
            Native.GetCursorPos(out p);
            _settings.HotX = p.X - 22;
            _settings.HotY = p.Y - 22;
            _settings.HotW = 44;
            _settings.HotH = 44;
            FenceCore.SaveSettings(_settings);
            SetStatus("已记住当前位置为唤出热区", 3000);
        }

        // ------------------------------------------------------------------ 状态条

        public void SetStatus(string text, int ms)
        {
            _status.Text = text;
            _status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

            if (_statusTimer != null) _statusTimer.Stop();
            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(600, ms)) };
            _statusTimer.Tick += (s, e) =>
            {
                _statusTimer.Stop();
                _status.Text = "";
                _status.Visibility = Visibility.Collapsed;
            };
            _statusTimer.Start();
        }

        public void Persist()
        {
            _settings.Left = Left;
            _settings.Top = Top;
            _settings.Width = Width;
            _settings.Height = Height;
            FenceCore.SaveSettings(_settings);
        }
    }
}
