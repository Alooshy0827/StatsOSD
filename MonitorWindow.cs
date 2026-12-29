using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StatsOSD
{
    internal enum CenterPage { Overview, Taskbar, Desktop, Sampling }

    // The center is a modeless WinForms window. The existing WPF dispatcher also
    // pumps its keyboard messages, so no second UI thread or sampling loop is needed.
    internal sealed partial class MonitorWindow : Form
    {
        private readonly App _app;
        private readonly Panel _sidebar = new(), _body = new(), _pageHost = new();
        private readonly PictureBox _logo = new();
        internal readonly TreeView Navigation = new();
        private readonly Label _title, _brand, _statusDot, _version;
        internal readonly Label Status;
        private readonly Font _heading, _brandFont, _emphasis, _bigNumber, _statFont;
        private readonly ToolTip _tips = new() { ShowAlways = true };
        private readonly Panel[] _pages = new Panel[4];
        private ImageList _icons;
        private CenterPage _page;
        private bool _syncing, _ready, _layingOut, _minimized;
        private static readonly string[] Titles = { "实时监控", "任务栏", "悬浮窗", "采样与指标" };
        private static Color Muted => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(99, 105, 116);
        private static Color Edge => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(224, 226, 231);
        private static Color Side => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(242, 244, 247);
        internal static Color Accent(int device) => SystemInformation.HighContrast ? SystemColors.HotTrack : device switch
        {
            0 => Color.FromArgb(0, 112, 228),
            1 => Color.FromArgb(128, 76, 198),
            _ => Color.FromArgb(12, 137, 93)
        };

        internal MonitorWindow(App app)
        {
            _app = app;
            SuspendLayout();
            Text = "StatsOSD  ·  监控中心";
            BackColor = SystemColors.Window;
            ForeColor = SystemColors.WindowText;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            _heading = new Font(Font.FontFamily, 17, FontStyle.Bold);
            _brandFont = new Font(Font.FontFamily, 12, FontStyle.Bold);
            _emphasis = new Font(Font, FontStyle.Bold);
            _bigNumber = new Font(Font.FontFamily, 26, FontStyle.Bold);
            _statFont = new Font(Font.FontFamily, 13, FontStyle.Bold);
            _sidebar.BackColor = Side;
            Controls.AddRange(new Control[] { _sidebar, _body });
            _body.Controls.Add(_pageHost);
            _title = Caption(_body, "", _heading);
            _brand = Caption(_sidebar, "StatsOSD", _brandFont);
            _version = Caption(_sidebar, "v" + typeof(App).Assembly.GetName().Version.ToString(3), color: Muted);
            _statusDot = Caption(_sidebar, "●");
            Status = Caption(_sidebar, "", color: Muted);
            _sidebar.Controls.Add(_logo);
            _logo.SizeMode = PictureBoxSizeMode.Zoom;
            _sidebar.Controls.Add(Navigation);
            Navigation.BackColor = Side;
            Navigation.ForeColor = ForeColor;
            Navigation.AccessibleName = "监控中心导航";
            Navigation.BorderStyle = BorderStyle.None;
            Navigation.ShowRootLines = Navigation.ShowLines = Navigation.ShowPlusMinus = Navigation.HideSelection = false;
            Navigation.FullRowSelect = true;
            Navigation.Scrollable = false;
            Navigation.DrawMode = TreeViewDrawMode.OwnerDrawAll;
            Navigation.DrawNode += DrawNavigation;
            for (int i = 0; i < Titles.Length; i++)
                Navigation.Nodes.Add(new TreeNode(Titles[i], i, i));
            Navigation.AfterSelect += (_, e) => { if (!_syncing) Navigate((CenterPage)e.Node.Index); };
            Navigation.HandleCreated += ApplyExplorerTheme;
            _saveTimer.Tick += (_, _) => SavePending();
            UpdateDpiAssets();
            ClientSize = new Size(Px(872), Px(584));
            FitToWorkArea(Screen.FromPoint(Cursor.Position).WorkingArea);
            _ready = true;
            ResumeLayout();
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        private static void ApplyExplorerTheme(object sender, EventArgs e)
        {
            if (SystemInformation.HighContrast) return;
            int result = SetWindowTheme(((Control)sender).Handle, "Explorer", null);
            if (result < 0) App.Log($"using default control theme (0x{result:X8})");
        }

        // Keep selection, accessibility and keyboard navigation in the system tree.
        // Only the four static sidebar rows need custom paint.
        private void DrawNavigation(object sender, DrawTreeNodeEventArgs e)
        {
            if (SystemInformation.HighContrast || !_ready || e.Node == null || e.Bounds.Height <= Px(6))
            {
                e.DrawDefault = true;
                return;
            }
            var row = new Rectangle(0, e.Bounds.Top, Navigation.ClientSize.Width, e.Bounds.Height);
            if (row.Width <= Px(6)) return;
            var g = e.Graphics;
            bool selected = e.Node == Navigation.SelectedNode;
            using var bg = new SolidBrush(Side);
            g.FillRectangle(bg, row);
            if (selected)
            {
                var previous = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var selection = MonitorIcons.RoundedRect(Rectangle.Inflate(row, -Px(1), -Px(2)), Px(15));
                using var highlight = new SolidBrush(Accent(0));
                g.FillPath(highlight, selection);
                if (Navigation.Focused && ShowFocusCues)
                {
                    using var focus = new Pen(SystemColors.WindowText, Px(1));
                    g.DrawPath(focus, selection);
                }
                g.SmoothingMode = previous;
            }
            _icons.Draw(g, Px(9), row.Top + (row.Height - _icons.ImageSize.Height) / 2, e.Node.ImageIndex);
            var label = new Rectangle(Px(40), row.Top, row.Width - Px(44), row.Height);
            TextRenderer.DrawText(g, e.Node.Text, Navigation.Font, label, selected ? Color.White : ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        private void UpdateDpiAssets()
        {
            // Keep the sidebar and page actions visible when the work area is
            // smaller than the normal layout, e.g. a laptop with high scaling.
            _pageHost.AutoScrollMinSize = new Size(Px(504), Px(400));
            var previous = _icons;
            _icons = MonitorIcons.Navigation(Px(24));
            Navigation.ImageList = _icons;
            Navigation.ItemHeight = Px(39);
            previous?.Dispose();
            var oldLogo = _logo.Image;
            using var stream = System.Windows.Application.GetResourceStream(new Uri("assets/StatsOSD.ico", UriKind.Relative))?.Stream;
            if (stream != null)
            {
                using var icon = new Icon(stream, Px(36), Px(36));
                _logo.Image = icon.ToBitmap();
            }
            oldLogo?.Dispose();
            UpdateListDpi();
        }

        internal void FitToWorkArea(Rectangle workArea)
        {
            var limit = new Size(Math.Max(1, workArea.Width - Px(12)), Math.Max(1, workArea.Height - Px(12)));
            Size Fit(Size size) => new(Math.Min(size.Width, limit.Width), Math.Min(size.Height, limit.Height));
            MinimumSize = Fit(SizeFromClientSize(new Size(Px(742), Px(492))));
            if (WindowState == FormWindowState.Normal) Size = Fit(Size);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (!_ready) return;
            UpdateDpiAssets();
            FitToWorkArea(Screen.FromRectangle(e.SuggestedRectangle).WorkingArea);
            PerformLayout();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            bool minimized = WindowState == FormWindowState.Minimized;
            if (_ready && _minimized && !minimized) UpdateReadings();
            _minimized = minimized;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (ActiveControl is ComboBox { DroppedDown: true }) return base.ProcessCmdKey(ref msg, keyData);
                Close();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
            {
                int delta = (keyData & Keys.Shift) != 0 ? 3 : 1;
                Navigate((CenterPage)(((int)_page + delta) % Titles.Length));
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // All positions are in 96-DPI logical units. Scale boundaries instead of widths
        // so shared edges remain aligned at fractional monitor scale factors.
        private int Px(int value) => (int)Math.Round(value * DeviceDpi / 96.0);
        private int Dip(int value) => (int)Math.Round(value * 96.0 / DeviceDpi);
        private void Place(Control control, int x, int y, int width, int height)
        {
            control.SetBounds(Px(x), Px(y), Math.Max(1, Px(x + width) - Px(x)), Math.Max(1, Px(y + height) - Px(y)));
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            if (!_ready || _layingOut || WindowState == FormWindowState.Minimized) return;
            _layingOut = true;
            try
            {
                int width = Dip(ClientSize.Width), height = Dip(ClientSize.Height);
                int sidebar = width < 800 ? 158 : 184;
                Place(_sidebar, 0, 0, sidebar, height);
                Place(_body, sidebar, 0, width - sidebar, height);
                Place(_logo, 18, 22, 36, 36);
                Place(_brand, 62, 21, sidebar - 64, 36);
                Place(Navigation, 12, 81, sidebar - 24, 175);
                Place(_statusDot, 21, height - 68, 18, 25);
                Place(Status, 38, height - 68, sidebar - 40, 25);
                Place(_version, 21, height - 44, sidebar - 32, 23);
                int viewport = Math.Min(920, width - sidebar - 56);
                int x = (width - sidebar - viewport) / 2;
                Place(_title, x, 18, viewport - 136, 40);
                Place(_pageHost, x, 72, viewport, height - 92);
                if (_pages[(int)_page] == null) return;
                int w = Dip(_pageHost.DisplayRectangle.Width), h = Dip(_pageHost.DisplayRectangle.Height);
                if (_page == CenterPage.Overview) LayoutOverview(x + viewport, w, h);
                else LayoutSettings(x + viewport, w, h);
            }
            finally { _layingOut = false; }
        }

        internal void Navigate(CenterPage page)
        {
            bool wasSyncing = _syncing;
            _syncing = true;
            try
            {
                if (_page != page) _pageHost.AutoScrollPosition = Point.Empty;
                _page = page;
                _title.Text = Titles[(int)page];
                Navigation.SelectedNode = Navigation.Nodes[(int)page];
                var panel = _pages[(int)page];
                if (panel == null)
                {
                    panel = new Panel { Dock = DockStyle.Fill, Visible = false, AccessibleName = _title.Text };
                    _pages[(int)page] = panel;
                    _pageHost.Controls.Add(panel);
                    if (page == CenterPage.Overview) BuildOverview(panel);
                    else if (page == CenterPage.Sampling) BuildSampling(panel);
                    else BuildPanelPage(panel, page == CenterPage.Taskbar);
                }
                foreach (var other in _pages) if (other != null) other.Visible = other == panel;
                if (PauseButton != null) PauseButton.Visible = page == CenterPage.Overview;
                if (_taskbar != null) _taskbar.Toggle.Visible = page == CenterPage.Taskbar;
                if (_desktop != null) _desktop.Toggle.Visible = page == CenterPage.Desktop;
                if (_restore != null) _restore.Visible = page == CenterPage.Sampling;
                if (page == CenterPage.Taskbar) RefreshDisplays();
                if (page == CenterPage.Sampling) RefreshGpuChoices();
                RefreshModels();
                SyncSettings();
                PerformLayout();
            }
            finally { _syncing = wasSyncing; }
            UpdateReadings();
        }

        private static T Add<T>(Control parent, T control) where T : Control
        {
            parent.Controls.Add(control);
            return control;
        }

        private Label Caption(Control parent, string text, Font font = null, Color? color = null,
                              ContentAlignment align = ContentAlignment.MiddleLeft) => Add(parent, new Label
        {
            Text = text, AutoEllipsis = true, Font = font ?? Font, ForeColor = color ?? SystemColors.WindowText,
            TextAlign = align, UseMnemonic = false, UseCompatibleTextRendering = false
        });

        private static Button Push(Control parent, string text, Action action)
        {
            var button = Add(parent, new Button { Text = text, FlatStyle = FlatStyle.System });
            button.Click += (_, _) => action();
            return button;
        }

        private static ComboBox Picker(Control parent, string label) => Add(parent, new ComboBox
        {
            AccessibleName = label, DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.System, IntegralHeight = true, MaxDropDownItems = 14
        });

        private sealed record Option(string Id, string Label)
        {
            public override string ToString() => Label;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _ready)
            {
                _ready = false;
                _syncing = true;
                SavePending();
                _saveTimer.Dispose();
                _tips.Dispose();
                _logo.Image?.Dispose();
                _icons.Dispose();
                _rowImages?.Dispose();
                _heading.Dispose();
                _brandFont.Dispose();
                _emphasis.Dispose();
                _bigNumber.Dispose();
                _statFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
