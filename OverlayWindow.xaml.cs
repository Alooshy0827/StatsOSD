using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace StatsOSD
{
    public partial class OverlayWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const int HWND_TOPMOST = -1;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private DispatcherTimer _topmostTimer;

        private bool _passthrough = true;
        private int _corner = 1;   // 0左上 1右上 2左下 3右下
        private bool _positioning;

        private static readonly Dictionary<string, SolidColorBrush> ColorBrushes = new Dictionary<string, SolidColorBrush>();
        private static readonly SolidColorBrush BrHot = MakeBrush("#FFFF5B5B");
        private static readonly SolidColorBrush BrWarm = MakeBrush("#FFFFB04D");
        private static readonly SolidColorBrush BrCool = MakeBrush("#FFE8E8F0");
        private static readonly SolidColorBrush BrGray = MakeBrush("#FF9A9AA8");
        private static readonly SolidColorBrush BrUnit = MakeBrush("#FF78808F");
        private static readonly SolidColorBrush BrDrag = MakeBrush("#FF4DD2FF");

        // 厂商分组配色：Intel 蓝 / AMD 橙红 / NVIDIA 绿
        private static readonly SolidColorBrush BrIntel = MakeBrush("#FF0071C5");
        private static readonly SolidColorBrush BrAmd = MakeBrush("#FFE8452C");
        private static readonly SolidColorBrush BrNvidia = MakeBrush("#FF76B900");
        private static readonly SolidColorBrush BrGroupNeutral = MakeBrush("#FF3C4657");
        private static readonly SolidColorBrush BrModel = MakeBrush("#FFFFFFFF");   // 型号：白
        private static readonly SolidColorBrush BrGroupName = MakeBrush("#D9FFFFFF"); // 分组名（CPU/GPU/Mem）：浅灰

        /// <summary>文字描边：零偏移 + 小半径阴影 = 一圈均匀的深色描边（背景透明时保证可读性）</summary>
        private static readonly System.Windows.Media.Effects.DropShadowEffect OutlineEffect = CreateOutlineEffect();

        private static System.Windows.Media.Effects.DropShadowEffect CreateOutlineEffect()
        {
            var eff = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 1.5,      // 收紧：更硬的描边，而不是摊薄的柔光
                ShadowDepth = 0,
                Opacity = 1.0,         // 全不透明
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
            };
            eff.Freeze();
            return eff;
        }

        // 自由拖动位置（纯自由拖动，无任何额外对齐行为）
        private bool _freeMode;                 // 自由位置模式（不再自动贴角）
        private bool _dragMode;                 // 拖动模式（临时解除鼠标穿透）
        private bool _dragging;
        private Vector _dragOffset;             // 鼠标相对窗口左上角的设备像素
        private DispatcherTimer _dragTimeout;
        private int _dragTimeoutSeconds;

        /// <summary>拖动结束回调，参数为最终位置（DIP）</summary>
        public Action<double, double> DragFinished { get; set; }

        /// <summary>双击面板时的动作（由 App 注入）</summary>
        public Action DoubleClicked { get; set; }

        private string _cpuVendor = "";
        private string _gpuVendor = "";
        private string _cpuModel = "";
        private string _gpuModel = "";
        private string _memModel = "";
        private int _blockAlpha = 50;

        /// <summary>硬件型号（显示在色块内）</summary>
        public void SetModels(string cpu, string gpu, string mem = null)
        {
            cpu ??= "";
            gpu ??= "";
            mem ??= "";
            if (_cpuModel == cpu && _gpuModel == gpu && _memModel == mem) return;
            _cpuModel = cpu;
            _gpuModel = gpu;
            _memModel = mem;
            BuildContent();
        }

        private string ModelFor(string group)
        {
            if (group == "CPU") return _cpuModel;
            if (group == "GPU") return _gpuModel;
            if (group == "Mem") return _memModel;
            return "";
        }

        private OutlinedText MakeModelText(string model, double baseSize)
        {
            return new OutlinedText
            {
                Text = model,
                FontName = FontName,
                FontSize = baseSize * 0.70,     // 型号是这张卡的标题，略大于数值（0.68）
                FontWeight = DisplayTextWeight,
                TextBrush = BrModel,
                StrokeBrush = OutlineBrush,
                StrokeThickness = 1.6 * OutlineScale,
                HorizontalAlignment = HorizontalAlignment.Left
            };
        }

        /// <summary>详细布局显示的指标名：去掉分组前缀（分组已由色块表达）</summary>
        private static string DisplayName(MetricDef def)
        {
            string n = def.Name ?? "";
            string g = def.Group ?? "";
            if (g.Length > 0 && n.StartsWith(g + " ", StringComparison.Ordinal)) return n.Substring(g.Length + 1);
            if (n.StartsWith("内存 ", StringComparison.Ordinal)) return n.Substring(3);
            return n;
        }

        /// <summary>硬件厂商（用于分组配色）</summary>
        public void SetVendors(string cpu, string gpu)
        {
            cpu ??= "";
            gpu ??= "";
            if (_cpuVendor == cpu && _gpuVendor == gpu) return;
            _cpuVendor = cpu;
            _gpuVendor = gpu;
            RefreshGroupBackgrounds();
            StandardBackgroundChanged?.Invoke();
        }

        private Brush GroupColor(string group)
        {
            if (group == "CPU") return VendorBrush(_cpuVendor);
            if (group == "GPU") return VendorBrush(_gpuVendor);
            return BrGroupNeutral;
        }

        internal Brush GetGroupBackground(string group) => Tint(GroupColor(group), AlphaByte(_blockAlpha));
        internal Brush GetTaskbarGroupBackground(string group) => Tint(GroupColor(group), AlphaByte(TaskbarAppearance.BackgroundAlpha));
        private static byte AlphaByte(int percent) => (byte)(Math.Clamp(percent, 0, 100) * 255 / 100);

        private static Brush VendorBrush(string vendor)
        {
            if (vendor == "Intel") return BrIntel;
            if (vendor == "AMD") return BrAmd;
            if (vendor == "NVIDIA") return BrNvidia;
            return BrGroupNeutral;
        }

        private static readonly Dictionary<uint, SolidColorBrush> _tintCache = new Dictionary<uint, SolidColorBrush>();

        /// <summary>把颜色按指定 alpha 变淡（用于行底色）</summary>
        private static SolidColorBrush Tint(Brush baseBrush, byte alpha)
        {
            var scb = baseBrush as SolidColorBrush;
            Color c = scb != null ? scb.Color : Color.FromRgb(0x3C, 0x46, 0x57);
            uint key = ((uint)c.R << 24) | ((uint)c.G << 16) | ((uint)c.B << 8) | alpha;
            SolidColorBrush cached;
            if (_tintCache.TryGetValue(key, out cached)) return cached;
            var nb = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            nb.Freeze();
            _tintCache[key] = nb;
            return nb;
        }

        public bool IsDragMode { get { return _dragMode; } }

        public int CornerIndex
        {
            get { return _corner; }
            set { _corner = value; _freeMode = false; ApplyCorner(); }
        }

        public void SetPassthrough(bool on)
        {
            _passthrough = on;
            ApplyStyle();
        }

        /// <summary>强制顶层：每秒重新抢占一次 Z 序，防止被其他置顶窗口（游戏启动器、录屏工具等）压住</summary>
        public void SetForceTopmost(bool on)
        {
            if (on)
            {
                if (_topmostTimer == null)
                {
                    _topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    _topmostTimer.Tick += (s, e) => ReassertTopmost();
                }
                Topmost = true;
                _topmostTimer.Start();
                bool ok = ReassertTopmost();
                App.Log("force topmost ON (SetWindowPos ok=" + ok + ")");
            }
            else
            {
                if (_topmostTimer != null) _topmostTimer.Stop();
                App.Log("force topmost OFF");
            }
        }

        private bool ReassertTopmost()
        {
            IntPtr h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return false;
            return SetWindowPos(h, new IntPtr(HWND_TOPMOST), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        // ---------- 自由拖动位置 ----------

        /// <summary>进入/退出拖动模式（进入时临时解除鼠标穿透并高亮提示）</summary>
        public void SetDragMode(bool on)
        {
            if (on == _dragMode) return;
            _dragMode = on;
            ApplyStyle();

            if (on)
            {
                DragHint.Visibility = Visibility.Visible;
                Card.BorderBrush = BrDrag;
                Card.BorderThickness = new Thickness(1.4);
                Topmost = true;
                _dragTimeoutSeconds = 0;
                if (_dragTimeout == null)
                {
                    _dragTimeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    _dragTimeout.Tick += (s, e) =>
                    {
                        if (!_dragMode) { _dragTimeout.Stop(); return; }
                        if (_dragging) return;
                        _dragTimeoutSeconds++;
                        if (_dragTimeoutSeconds >= 20)
                        {
                            App.Log("drag mode auto-off (20s timeout)");
                            SetDragMode(false);
                        }
                    };
                }
                _dragTimeout.Start();
                App.Log("drag mode ON");
            }
            else
            {
                if (_dragging) { _dragging = false; ReleaseMouseCapture(); }
                DragHint.Visibility = Visibility.Collapsed;
                Card.BorderBrush = null;
                Card.BorderThickness = new Thickness(0);
                if (_dragTimeout != null) _dragTimeout.Stop();
                App.Log("drag mode OFF");
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            // 双击动作（鼠标穿透关闭时可用）
            if (e.ClickCount == 2 && DoubleClicked != null)
            {
                DoubleClicked();
                e.Handled = true;
                return;
            }

            if (!_dragMode) return;
            if (!GetWindowRect(new WindowInteropHelper(this).Handle, out var bounds) || !CaptureMouse()) return;
            _dragOffset = PointToScreen(e.GetPosition(this)) - new Point(bounds.Left, bounds.Top);
            _dragging = true;
            _dragTimeoutSeconds = 0;
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;

            // 混合 DPI 的屏幕之间也使用同一套 Win32 像素坐标。
            Point origin = PointToScreen(e.GetPosition(this)) - _dragOffset;
            SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero,
                (int)Math.Round(origin.X), (int)Math.Round(origin.Y), 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!_dragging) return;
            e.Handled = true;
            FinishDrag();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (_dragging) FinishDrag();
        }

        private void FinishDrag()
        {
            _dragging = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            _freeMode = true;
            App.Log("drag end -> " + Left.ToString("0") + "," + Top.ToString("0"));
            DragFinished?.Invoke(Left, Top);
            SetDragMode(false);                     // 松手即退出拖动模式，恢复穿透
        }

        /// <summary>应用保存的自由位置（带有效性检查：完全在屏幕外则回退到左上角）</summary>
        public void SetFreePosition(double x, double y)
        {
            _freeMode = true;
            Left = x;
            Top = y;
            EnsureFreePositionVisible();
            App.Log("free position applied: " + Left.ToString("0") + "," + Top.ToString("0"));
        }

        private void EnsureFreePositionVisible()
        {
            // WPF stores Left/Top in DIPs; compare the resulting HWND and monitor in screen pixels.
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (GetWindowRect(handle, out var bounds) && !WF.Screen.AllScreens.Any(screen =>
            {
                var visible = System.Drawing.Rectangle.Intersect(screen.Bounds,
                    System.Drawing.Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
                return visible.Width >= Math.Min(40, bounds.Right - bounds.Left)
                    && visible.Height >= Math.Min(20, bounds.Bottom - bounds.Top);
            }))
            {
                Rect wa = SystemParameters.WorkArea;
                App.Log("free position " + Left.ToString("0") + "," + Top.ToString("0") + " off-screen -> fallback to top-left");
                Left = wa.Left + 14;
                Top = wa.Top + 14;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeBounds { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr handle, out NativeBounds bounds);

        /// <summary>色块不透明度（0-100，由设置里的"透明度"控制；面板本身无底色）</summary>
        public void SetBackgroundAlpha(int percent)
        {
            int p = Math.Max(0, Math.Min(100, percent));
            if (p == _blockAlpha) return;
            _blockAlpha = p;
            RefreshGroupBackgrounds();
        }

        public OverlayWindow()
        {
            InitializeComponent();
            IsVisibleChanged += (s, e) => { if (IsVisible) PrepareDesktopContent(); };
            SizeChanged += (s, e) => { if (!_freeMode) ApplyCorner(); };
            LocationChanged += (s, e) => UpdateWidthLimit();
            DpiChanged += (s, e) => UpdateWidthLimit();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            UpdateWidthLimit();
            ApplyStyle();
        }

        private void UpdateWidthLimit()
        {
            var handle = new WindowInteropHelper(this).Handle;
            double workWidth = handle == IntPtr.Zero ? SystemParameters.WorkArea.Width
                : WF.Screen.FromHandle(handle).WorkingArea.Width / VisualTreeHelper.GetDpi(this).DpiScaleX;
            MaxWidth = Math.Max(MinWidth, workWidth - 28); // 两侧各留 14 DIP 贴角边距
        }

        private void ApplyStyle()
        {
            IntPtr h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            if (_passthrough && !_dragMode) ex |= WS_EX_TRANSPARENT;
            else ex &= ~WS_EX_TRANSPARENT;
            SetWindowLong(h, GWL_EXSTYLE, ex);
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            ApplyCorner();
        }

        public void ApplyCorner()
        {
            UpdateWidthLimit();
            if (_positioning || _dragging) return;
            _positioning = true;
            try
            {
                if (_freeMode)
                {
                    EnsureFreePositionVisible();
                    return;
                }
                double w = ActualWidth, h = ActualHeight;
                if (double.IsNaN(w) || w <= 0 || double.IsNaN(h) || h <= 0) return;
                Rect wa = SystemParameters.WorkArea;
                const double margin = 14;
                switch (_corner)
                {
                    case 0: Left = wa.Left + margin; Top = wa.Top + margin; break;
                    case 1: Left = wa.Right - w - margin; Top = wa.Top + margin; break;
                    case 2: Left = wa.Left + margin; Top = wa.Bottom - h - margin; break;
                    default: Left = wa.Right - w - margin; Top = wa.Bottom - h - margin; break;
                }
            }
            finally { _positioning = false; }
        }

        // ---------- 配置驱动的渲染（显示项 / 布局预设 / 全局字体） ----------

        internal sealed class Cell
        {
            public MetricDef Def;
            public OutlinedText Value;
        }

        private Settings _cfg;
        private static readonly PanelAppearance InitialAppearance = new() { TextOutline = false };
        private PanelAppearance DesktopAppearance => _cfg?.DesktopAppearance ?? InitialAppearance;
        internal PanelAppearance TaskbarAppearance => _cfg?.TaskbarAppearance ?? InitialAppearance;
        internal List<MetricDef> SelectedMetrics => Metrics.Resolve(_cfg?.Metrics);
        private bool _desktopContentRequested;
        private Sample _lastSample;
        private readonly List<Cell> _cells = new List<Cell>();

        private bool _standardLayout;
        internal event Action StandardContentChanged;
        internal event Action StandardBackgroundChanged;

        private readonly List<ColumnDefinition> _detailCols = new List<ColumnDefinition>();
        private readonly List<OutlinedText> _detailVals = new List<OutlinedText>();

        /// <summary>文字描边画笔（关闭时返回 null）——由 OutlinedText 用几何轮廓描线实现</summary>
        internal Brush OutlineBrush
        {
            get { return DesktopAppearance.TextOutline ? Brushes.Black : null; }
        }

        /// <summary>提示类文字（警告/拖动提示）仍用柔和阴影，避免与主数据抢眼</summary>
        private System.Windows.Media.Effects.Effect OutlineOrNull
        {
            get { return DesktopAppearance.TextOutline ? OutlineEffect : null; }
        }

        /// <summary>应用配置并重建面板内容</summary>
        public void ApplyConfig(Settings cfg)
        {
            _cfg = cfg;
            _blockAlpha = DesktopAppearance.BackgroundAlpha;
            BuildContent();
            StandardContentChanged?.Invoke();
        }

        private double Scale => DesktopAppearance.FontScale;
        private string FontName => DesktopAppearance.FontFamily;
        private double ValueFontSize => 19 * Scale * 0.68;
        private FontWeight DisplayTextWeight => DesktopAppearance.TextBold ? FontWeights.Bold : FontWeights.Normal;
        // 粗体的笔画已经更宽，收细外缘以保留数字和单位的字腔。
        private static double StrokeScale(PanelAppearance appearance) => appearance.FontScale * (appearance.TextBold ? 0.75 : 1.0);
        private double OutlineScale => StrokeScale(DesktopAppearance);

        private void StyleMetricText(OutlinedText text, bool label) => StyleMetricText(text, DesktopAppearance, label);
        internal void StyleTaskbarMetricText(OutlinedText text, bool label, Brush readingBrush = null) =>
            StyleMetricText(text, TaskbarAppearance, label, readingBrush);

        private static void StyleMetricText(OutlinedText text, PanelAppearance appearance, bool label, Brush readingBrush = null)
        {
            text.FontName = appearance.FontFamily;
            text.FontSize = (label ? 11.5 : 19 * 0.68) * appearance.FontScale;
            text.FontWeight = appearance.TextBold ? FontWeights.Bold : FontWeights.Normal;
            text.StrokeBrush = appearance.TextOutline ? Brushes.Black : null;
            text.StrokeThickness = 2 * StrokeScale(appearance);
            text.SmallScale = 0.78;
            text.TextBrush = label ? BrGroupName : (readingBrush ?? BrCool);
            text.SuffixBrush = BrUnit;
            text.InvalidateMeasure();
            text.InvalidateVisual();
        }

        // Taskbar-only mode uses the settings and colors without constructing desktop metric controls.
        internal void PrepareDesktopContent()
        {
            if (_desktopContentRequested) return;
            _desktopContentRequested = true;
            BuildContent();
        }

        private void BuildContent()
        {
            if (!_desktopContentRequested) return;
            Warn.FontWeight = DragHint.FontWeight = DisplayTextWeight;
            Warn.Effect = DragHint.Effect = OutlineOrNull;
            RowsPanel.Children.Clear();
            _cells.Clear();
            _detailCols.Clear();
            _detailVals.Clear();
            if (_cfg == null) return;

            RowsPanel.Orientation = _cfg.ArrangeGroupsHorizontally ? Orientation.Horizontal : Orientation.Vertical;
            List<MetricDef> metrics = SelectedMetrics;
            string preset = (_cfg.LayoutPreset ?? "standard").ToLowerInvariant();
            _standardLayout = preset != "mini" && preset != "detailed";
            double baseSize = 19 * Scale;

            if (preset == "mini") BuildMini(metrics);
            else if (preset == "detailed") BuildDetailed(metrics, baseSize);
            else BuildStandard(metrics, baseSize);
            Update(_lastSample);
        }

        private void RefreshGroupBackgrounds()
        {
            foreach (Border block in RowsPanel.Children)
                block.Background = GetGroupBackground((string)block.Tag);
        }

        private void AddGroup(Panel host, string group, UIElement content, Thickness padding)
        {
            host.Children.Add(new Border
            {
                Tag = group,
                Background = GetGroupBackground(group),
                VerticalAlignment = VerticalAlignment.Top,
                Padding = padding,
                // 换行以整组为单位；只有单组超过可用宽度时才缩小组内文字。
                Child = new Viewbox
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                    Child = content
                }
            });
        }

        /// <summary>按出现顺序把指标分组（同组共用一个行标签）</summary>
        private static List<List<MetricDef>> GroupByOrder(List<MetricDef> metrics)
        {
            var groups = new List<List<MetricDef>>();
            foreach (MetricDef d in metrics)
            {
                List<MetricDef> g = null;
                foreach (List<MetricDef> x in groups) { if (x[0].Group == d.Group) { g = x; break; } }
                if (g == null) { g = new List<MetricDef>(); groups.Add(g); }
                g.Add(d);
            }
            return groups;
        }

        /// <summary>文本宽度实测（列宽估算用）</summary>
        private double MeasureText(string text, double fontSize)
        {
            try
            {
                var tf = new Typeface(new FontFamily(FontName), FontStyles.Normal, DisplayTextWeight, FontStretches.Normal);
                var ft = new FormattedText(text ?? "", CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, tf, fontSize, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                return ft.Width;
            }
            catch { return fontSize * 3; }
        }

        /// <summary>最宽数值文本（含单位）的预估宽度</summary>
        private double ValueWidth(MetricDef def, double valueSize, double smallScale)
        {
            string sample = string.IsNullOrEmpty(def.WidthSample) ? "888" : def.WidthSample;
            double w = MeasureText(sample, valueSize);
            string suffix = DisplaySuffix(def);
            if (suffix.Length > 0) w += MeasureText(suffix, valueSize * smallScale);
            return w;
        }

        internal static string DisplaySuffix(MetricDef def)
        {
            string suffix = def.Suffix ?? "";
            return suffix.Length >= 2 && char.IsLetter(suffix[0]) ? " " + suffix : suffix;
        }

        /// <summary>标准布局按硬件分组，每张卡片显示标题和所选指标。</summary>
        private void BuildStandard(List<MetricDef> metrics, double baseSize)
        {
            List<List<MetricDef>> groups = GroupByOrder(metrics);
            double valueSize = ValueFontSize;

            foreach (List<MetricDef> group in groups)
            {
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                var content = new StackPanel();
                string title = ModelFor(group[0].Group);
                if (!string.IsNullOrEmpty(title))
                {
                    var heading = MakeModelText(title, baseSize);
                    heading.Margin = new Thickness(0, 0, 0, 2 * Scale);
                    content.Children.Add(heading);
                }
                content.Children.Add(row);

                bool first = true;
                for (int i = 0; i < group.Count; i++)
                {
                    MetricDef def = group[i];
                    var tb = new OutlinedText
                    {
                        Alignment = TextAlignment.Left,
                        Margin = new Thickness(first ? 0 : 6 * Scale, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    StyleMetricText(tb, label: false);
                    tb.Width = Math.Max(ValueWidth(def, valueSize, 0.78) + 3 * Scale, 22 * Scale);
                    _cells.Add(new Cell { Def = def, Value = tb });
                    row.Children.Add(tb);
                    first = false;
                }
                AddGroup(RowsPanel, group[0].Group, content, new Thickness(7 * Scale, 4 * Scale, 7 * Scale, 4 * Scale));
            }
        }

        /// <summary>迷你布局：每组只显示主指标。</summary>
        private void BuildMini(List<MetricDef> metrics)
        {
            foreach (List<MetricDef> group in GroupByOrder(metrics))
            {
                MetricDef def = null;
                foreach (MetricDef d in group) { if (d.Style == MetricStyle.Primary) { def = d; break; } }
                if (def == null) def = group[0];

                // 迷你布局不再显示分组名（色块本身即分组标识）
                var tb = new OutlinedText
                {
                    VerticalAlignment = VerticalAlignment.Center
                };
                StyleMetricText(tb, label: false);
                _cells.Add(new Cell { Def = def, Value = tb });
                AddGroup(RowsPanel, def.Group, tb, new Thickness(6 * Scale, 3 * Scale, 6 * Scale, 3 * Scale));
            }
        }

        /// <summary>详细布局名称列宽：按最长名称实测（上限 200*缩放）</summary>
        private double MeasureNameWidth(List<MetricDef> metrics)
        {
            double max = 60 * Scale;
            foreach (MetricDef def in metrics)
            {
                max = Math.Max(max, MeasureText(DisplayName(def), 11.5 * Scale));
            }
            double stroke = OutlineBrush != null ? 2 * OutlineScale : 0;
            return Math.Min(max + stroke + 12 * Scale, 200 * Scale);
        }

        /// <summary>详细布局：每个指标一行，左侧完整名称、右侧数值（名称列宽按最长名称自动计算）</summary>
        private void BuildDetailed(List<MetricDef> metrics, double baseSize)
        {
            double nameWidth = MeasureNameWidth(metrics);
            // 数值列用实测最坏宽度（星号列在 SizeToContent 下会塌成 0 宽，导致数值压到名称上）
            double detailedValueSize = ValueFontSize;
            double valWidth = 0;
            foreach (MetricDef d in metrics) valWidth = Math.Max(valWidth, ValueWidth(d, detailedValueSize, 0.78));
            valWidth = Math.Max(valWidth + 3 * Scale, 40 * Scale);
            // 按分组归并后渲染：同一硬件的型号行只出现一次（配置里的指标顺序可能是交叉的）
            foreach (List<MetricDef> group in GroupByOrder(metrics))
            {
                var content = new StackPanel();
                string model = ModelFor(group[0].Group);
                if (!string.IsNullOrEmpty(model))
                {
                    OutlinedText mt = MakeModelText(model, baseSize);
                    mt.Margin = new Thickness(6 * Scale, 2 * Scale, 6 * Scale, 2 * Scale);
                    content.Children.Add(mt);
                }

                foreach (MetricDef def in group)
                {
                    var grid = new Grid();
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(nameWidth) });
                    // 数值列宽 = 最坏数值宽度 + 右侧留白（留白必须计入列宽，否则内容会溢出被裁）
                    var valCol = new ColumnDefinition { Width = new GridLength(valWidth + 14 * Scale) };
                    grid.ColumnDefinitions.Add(valCol);
                    _detailCols.Add(valCol);

                    var nameRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6 * Scale, 2 * Scale, 0, 2 * Scale) };
                    var name = new OutlinedText
                    {
                        Text = DisplayName(def),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    StyleMetricText(name, label: true);
                    nameRow.Children.Add(name);
                    Grid.SetColumn(nameRow, 0);

                    var val = new OutlinedText
                    {
                        Alignment = TextAlignment.Left,
                        Width = valWidth,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 2 * Scale, 14 * Scale, 2 * Scale),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    StyleMetricText(val, label: false);
                    Grid.SetColumn(val, 1);
                    _detailVals.Add(val);

                    _cells.Add(new Cell { Def = def, Value = val });
                    grid.Children.Add(nameRow);
                    grid.Children.Add(val);
                    content.Children.Add(grid);
                }
                AddGroup(RowsPanel, group[0].Group, content, new Thickness(0));
            }
        }

        public void Update(Sample s)
        {
            _lastSample = s;
            if (!_desktopContentRequested) return;
            if (UpdateCells(_cells, s, _standardLayout) && _detailVals.Count > 0)
                ApplyDetailedWidths();

            // 提示
            if (!string.IsNullOrEmpty(s?.Warn))
            {
                Warn.Visibility = Visibility.Visible;
                Warn.Text = s.Warn;
            }
            else
            {
                Warn.Visibility = Visibility.Collapsed;
            }

        }

        internal bool UpdateCells(List<Cell> cells, Sample sample, bool fitIndividually)
        {
            bool changed = false;
            foreach (Cell cell in cells)
            {
                var metric = cell.Def;
                double? value = sample == null ? null : SafeGet(metric, sample);
                if (value.HasValue && !double.IsFinite(value.Value)) value = null;
                var text = cell.Value;
                string number = value.HasValue && metric.Text != null ? metric.Text(sample) : Metrics.Format(metric, value);
                string suffix = value.HasValue ? DisplaySuffix(metric) : "";
                text.TextBrush = ColorFor(metric, value);
                if (text.Text == number && text.Suffix == suffix) continue;
                text.Text = number;
                text.Suffix = suffix;
                if (fitIndividually) SetCellWidth(text, text.ContentWidth + 3 * Scale);
                changed = true;
            }
            return changed;
        }

        private void ApplyDetailedWidths()
        {
            double max = 0;
            foreach (OutlinedText t in _detailVals) max = Math.Max(max, t.ContentWidth);
            double want = max + 3 * Scale;
            foreach (OutlinedText t in _detailVals) SetCellWidth(t, want);
            foreach (ColumnDefinition cd in _detailCols)
            {
                double colWant = want + 14 * Scale;
                if (Math.Abs(cd.Width.Value - colWant) > 1) cd.Width = new GridLength(colWant);
            }
        }

        private void SetCellWidth(OutlinedText t, double want)
        {
            bool grow = want > t.Width + 0.5;
            bool shrink = want < t.Width - 2 * Scale;
            if (!grow && !shrink) return;
            t.Width = want;
        }

        private static double? SafeGet(MetricDef def, Sample s)
        {
            try { return def.Get(s); }
            catch { return null; }
        }

        /// <summary>着色：温度按阈值分级，其余用指标自带颜色</summary>
        internal static SolidColorBrush ColorFor(MetricDef def, double? v)
        {
            if (!v.HasValue) return BrGray;
            if (def.Kind == MetricKind.CpuTemp) return Severity(v, false);
            if (def.Kind == MetricKind.GpuTemp) return Severity(v, true);
            return MakeBrush(def.ColorHex);
        }

        /// <summary>把面板自身渲染成 PNG（排版自检用；叠加在中性底色上以便看清半透明效果）</summary>
        public void SaveSnapshot(string path)
        {
            PrepareDesktopContent();
            if (!IsVisible)
            {
                UpdateWidthLimit();
                Card.Measure(new Size(MaxWidth, double.PositiveInfinity));
                Card.Arrange(new Rect(0, 0, Math.Max(MinWidth, Card.DesiredSize.Width), Card.DesiredSize.Height));
            }
            else UpdateLayout();
            double w = Card.ActualWidth, h = Card.ActualHeight;
            if (double.IsNaN(w) || w <= 0 || double.IsNaN(h) || h <= 0) return;

            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x35, 0x38, 0x40)), null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(Card), null, new Rect(0, 0, w, h));
            }

            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = System.IO.File.Create(path))
            {
                encoder.Save(fs);
            }
        }

        /// <summary>温度着色：CPU 80-89 橙 / ≥90 红；GPU 75-82 橙 / ≥83 红</summary>
        private static SolidColorBrush Severity(double? t, bool isGpu)
        {
            if (!t.HasValue) return BrGray;
            double v = t.Value;
            if (isGpu)
            {
                if (v >= 83) return BrHot;
                if (v >= 75) return BrWarm;
            }
            else
            {
                if (v >= 90) return BrHot;
                if (v >= 80) return BrWarm;
            }
            return BrCool;
        }

        private static SolidColorBrush MakeBrush(string argb)
        {
            if (!ColorBrushes.TryGetValue(argb, out var brush))
            {
                brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(argb));
                brush.Freeze();
                ColorBrushes.Add(argb, brush);
            }
            return brush;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    }
}
