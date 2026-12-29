using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

namespace StatsOSD
{
    // Only the panel itself uses the OSD renderer. The settings window hosts the result
    // in a standard picture box. Both pixel buffers are reused until the preview resizes.
    internal sealed class PanelPreview : PictureBox
    {
        private readonly OverlayWindow _osd = new();
        private readonly C.Border _host = new();
        private readonly bool _taskbar;
        private CompactStrip _strip;
        private TaskbarTable _table;
        private RenderTargetBitmap _surface;
        private Bitmap _pixels;
        private bool _dirty;

        internal PanelPreview(bool taskbar)
        {
            _taskbar = taskbar;
            BackColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(234, 238, 244);
            SizeMode = PictureBoxSizeMode.CenterImage;
            AccessibleName = (taskbar ? "任务栏" : "悬浮窗") + "实时预览";
            _host.UseLayoutRounding = true;
            M.TextOptions.SetTextFormattingMode(_host, M.TextFormattingMode.Display);
            if (!taskbar)
            {
                var content = (W.UIElement)_osd.Content;
                _osd.Content = null;
                _host.Child = content;
            }
        }

        internal void SetDevices(SensorDevices devices)
        {
            _osd.SetVendors(devices?.CpuVendor, devices?.Gpu?.Vendor);
            _osd.SetModels(Sensors.ShortModel(devices?.CpuName, false),
                Sensors.ShortModel(devices?.Gpu?.Name, true), devices?.Memory);
            _strip?.RefreshBackgrounds(_osd.GetTaskbarGroupBackground);
        }

        internal void Configure(Settings settings)
        {
            _osd.ApplyConfig(settings);
            if (!_taskbar) _osd.PrepareDesktopContent();
            else if (settings.TaskbarDetailed)
            {
                if (_table == null)
                {
                    _strip = null;
                    var groups = new C.StackPanel { Orientation = C.Orientation.Horizontal };
                    _table = new TaskbarTable(_osd, groups);
                    _host.Child = groups;
                }
            }
            else
            {
                _table?.Dispose();
                _table = null;
                _strip ??= new CompactStrip();
                _strip.Configure(_osd);
                _strip.Width = _strip.CellWidth * 3 * settings.TaskbarAppearance.FontScale;
                _host.Child = _strip;
            }
        }

        internal void UpdateSample(Sample sample)
        {
            if (_strip != null) _strip.Update(sample);
            else if (_table != null) _table.Update(sample);
            else _osd.Update(sample);
            _dirty = true;
            Invalidate();
        }

        internal void SetOpacity(int percent)
        {
            if (_strip != null) _strip.RefreshBackgrounds(_osd.GetTaskbarGroupBackground);
            else if (_table != null) _table.RefreshBackgrounds();
            else _osd.SetBackgroundAlpha(percent);
            _dirty = true;
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            _dirty = true;
            // Set a native window region only when the preview area changes size.
            if (Width > 0 && Height > 0)
            {
                using var path = MonitorIcons.RoundedRect(ClientRectangle, LogicalToDeviceUnits(20));
                Region = new Region(path);
            }
            base.OnSizeChanged(e);
        }

        protected override void OnPaint(PaintEventArgs pe)
        {
            if (_dirty && _host.Child != null && Width > 0 && Height > 0) RenderPanel();
            base.OnPaint(pe);
        }

        private void RenderPanel()
        {
            _dirty = false;
            double density = DeviceDpi / 96.0;
            if (M.VisualTreeHelper.GetDpi(_host).DpiScaleX != density)
                M.VisualTreeHelper.SetRootDpi(_host, new W.DpiScale(density, density));
            _host.Measure(new W.Size(double.PositiveInfinity, double.PositiveInfinity));
            _host.Arrange(new W.Rect(_host.DesiredSize));
            _host.UpdateLayout();
            var size = _host.RenderSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            if (_taskbar && (_host.Clip is not M.RectangleGeometry previousClip || previousClip.Rect.Size != size))
            {
                // WPF commits UIElement.Clip during arrange. An off-screen root has no
                // presentation source to arrange it again before the first snapshot.
                _host.Clip = new M.RectangleGeometry(new W.Rect(size), 4, 4);
                _host.Arrange(new W.Rect(size));
                _host.UpdateLayout();
            }
            double scale = Math.Min(1.4 * density,
                Math.Min((Width - density * 24) / size.Width, (Height - density * 16) / size.Height));
            if (scale <= 0) return;
            int w = (int)Math.Ceiling(size.Width * scale), h = (int)Math.Ceiling(size.Height * scale);
            if (_surface?.PixelWidth != w || _surface.PixelHeight != h || Math.Abs(_surface.DpiX - 96 * scale) > 0.001)
            {
                _surface = new RenderTargetBitmap(w, h, scale * 96, scale * 96, M.PixelFormats.Pbgra32);
                var previous = _pixels;
                Image = _pixels = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                previous?.Dispose();
            }
            else _surface.Clear();
            _surface.Render(_host);
            var data = _pixels.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, _pixels.PixelFormat);
            try { _surface.CopyPixels(W.Int32Rect.Empty, data.Scan0, data.Stride * h, data.Stride); }
            finally { _pixels.UnlockBits(data); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                _table?.Dispose();
                _host.Child = null;
                _osd.Close();
                _pixels?.Dispose();
                _surface = null;
            }
            base.Dispose(disposing);
        }
    }
}
