using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace StatsOSD
{
    // A GDI+ plot inside a native window. No animation timer or off-screen render loop.
    internal sealed class TrendChart : Control
    {
        private Sample[] _samples = Array.Empty<Sample>();
        private long _now;
        private MetricDef _metric;
        private Color _color;
        private double _low, _high;
        private int _pointer = -1, _index = -1;
        internal double? Minimum { get; private set; }
        internal double? Average { get; private set; }
        internal double? Maximum { get; private set; }

        internal TrendChart()
        {
            DoubleBuffered = ResizeRedraw = true;
            Cursor = Cursors.Cross;
            AccessibleRole = AccessibleRole.Graphic;
            TabStop = true;
        }

        internal void Present(Sample[] samples, long now, MetricDef metric, Color color)
        {
            if (metric != _metric) _index = -1;
            _samples = samples;
            _now = now;
            _metric = metric;
            _color = color;
            Minimum = Maximum = Average = null;
            double sum = 0;
            int count = 0;
            foreach (var sample in samples)
            {
                if (Value(sample) is not double value) continue;
                Minimum = Math.Min(Minimum ?? value, value);
                Maximum = Math.Max(Maximum ?? value, value);
                sum += value;
                count++;
            }
            if (count != 0)
            {
                Average = sum / count;
                SetRange(Minimum.Value, Maximum.Value);
            }
            AccessibleName = $"{Metrics.ShortName(metric)}最近 60 秒";
            AccessibleDescription = $"最低 {Minimum:0.#}，平均 {Average:0.#}，峰值 {Maximum:0.#} {metric.Suffix}";
            Invalidate();
        }

        private double? Value(Sample sample)
        {
            var value = _metric.Get(sample);
            return value.HasValue && double.IsFinite(value.Value) ? value : null;
        }

        private void SetRange(double min, double max)
        {
            if (_metric.Suffix == "%" && min >= 0 && max <= 100)
            {
                _low = 0;
                _high = 100;
                return;
            }
            double minimumSpan = _metric.Suffix switch { "°C" => 20, "MHz" => 400, "MB" => 256, "GB" => 2, _ => 10 };
            double span = Math.Max(max - min, minimumSpan);
            double step = Math.Pow(10, Math.Floor(Math.Log10(span / 4)));
            double ratio = span / (4 * step);
            step *= ratio <= 1 ? 1 : ratio <= 2 ? 2 : ratio <= 5 ? 5 : 10;
            double middle = (min + max) / 2;
            _low = Math.Floor((middle - span * 0.6) / step) * step;
            if (min >= 0) _low = Math.Max(0, _low);
            _high = Math.Ceiling((middle + span * 0.6) / step) * step;
        }

        private int Px(int value) => LogicalToDeviceUnits(value);
        private Rectangle Chart => Rectangle.FromLTRB(Px(52), Px(13), Width - Px(8), Height - Px(28));
        private float X(Rectangle area, Sample sample) => area.Right - area.Width *
            (float)Math.Clamp((_now - sample.CollectedAt) / (double)SampleHistory.DurationMs, 0, 1);
        private float Y(Rectangle area, double value) => area.Bottom - area.Height * (float)((value - _low) / (_high - _low));

        protected override void OnPaint(PaintEventArgs e)
        {
            var graphics = e.Graphics;
            var area = Chart;
            if (area.Width <= 0 || area.Height <= 0) return;
            var muted = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(100, 108, 120);
            if (Minimum == null)
            {
                TextRenderer.DrawText(graphics, _samples.Length == 0 ? "等待采样" : "暂无读数", Font, ClientRectangle,
                    muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            using var grid = new Pen(SystemInformation.HighContrast ? SystemColors.GrayText : Color.FromArgb(229, 232, 237));
            int divisions = area.Height >= Px(140) ? 4 : 2;
            for (int i = 0; i <= divisions; i++)
            {
                int y = area.Bottom - i * area.Height / divisions;
                graphics.DrawLine(grid, area.Left, y, area.Right, y);
                double level = _low + (_high - _low) * i / divisions;
                TextRenderer.DrawText(graphics, level.ToString("0.##"), Font, new Rectangle(0, y - Px(11), area.Left - Px(6), Px(22)),
                    muted, TextFormatFlags.NoPadding | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
            for (int i = 0; i <= 4; i++)
            {
                int x = area.Left + i * area.Width / 4;
                string tick = i == 4 ? "现在" : $"{60 - i * 15} 秒前";
                int start = i == 0 ? x : x - Px(i == 4 ? 70 : 35);
                var align = i == 0 ? TextFormatFlags.Left : i == 4 ? TextFormatFlags.Right : TextFormatFlags.HorizontalCenter;
                TextRenderer.DrawText(graphics, tick, Font, new Rectangle(start, area.Bottom + Px(5), Px(70), Px(22)),
                    muted, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | align);
            }
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var line = new Pen(_color, 2f * DeviceDpi / 96) { LineJoin = LineJoin.Round };
            using var fill = new LinearGradientBrush(area, Color.FromArgb(63, _color), Color.FromArgb(4, _color), 90f);
            using var dot = new SolidBrush(_color);
            using var path = new GraphicsPath();
            int previous = -1;
            PointF first = default, last = default;
            void EndSegment()
            {
                if (previous < 0) return;
                if (path.PointCount > 0)
                {
                    graphics.DrawPath(line, path);
                    path.AddLine(last.X, last.Y, last.X, area.Bottom);
                    path.AddLine(last.X, area.Bottom, first.X, area.Bottom);
                    path.CloseFigure();
                    graphics.FillPath(fill, path);
                    path.Reset();
                }
                int r = Px(3);
                graphics.FillEllipse(dot, last.X - r, last.Y - r, 2 * r, 2 * r);
                previous = -1;
            }
            for (int i = 0; i < _samples.Length; i++)
            {
                var sample = _samples[i];
                if (Value(sample) is not double value) { EndSegment(); continue; }
                if (previous >= 0 && sample.CollectedAt - _samples[previous].CollectedAt >
                    2 * Math.Max(sample.IntervalMs, _samples[previous].IntervalMs) + 250) EndSegment();
                var point = new PointF(X(area, sample), Y(area, value));
                if (previous < 0) first = point;
                else path.AddLine(last, point);
                previous = i;
                last = point;
            }
            EndSegment();
            if (_pointer >= 0) _index = Nearest(area, _pointer);
            if (_index >= 0 && _index < _samples.Length && Value(_samples[_index]) is double selected)
                DrawCursor(graphics, area, _samples[_index], selected, dot);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(graphics, ClientRectangle);
        }

        private int Nearest(Rectangle area, int pointer)
        {
            int index = -1;
            float closest = float.MaxValue;
            for (int i = 0; i < _samples.Length; i++)
            {
                if (!Value(_samples[i]).HasValue) continue;
                float distance = Math.Abs(X(area, _samples[i]) - pointer);
                if (distance >= closest) continue;
                index = i;
                closest = distance;
            }
            if (index < 0 || closest > Math.Max(Px(12), area.Width * _samples[index].IntervalMs / SampleHistory.DurationMs)) return -1;
            return index;
        }

        private void DrawCursor(Graphics g, Rectangle area, Sample sample, double value, Brush dot)
        {
            int x = (int)X(area, sample), y = (int)Y(area, value);
            using var pen = new Pen(_color, Px(1)) { DashStyle = DashStyle.Dash };
            g.DrawLine(pen, x, area.Top, x, area.Bottom);
            int r = Px(4);
            g.FillEllipse(dot, x - r, y - r, r * 2, r * 2);
            double seconds = Math.Max(0, (_now - sample.CollectedAt) / 1000.0);
            string hint = $"{seconds:0.#} 秒前   {Metrics.Format(_metric, value)} {_metric.Suffix}";
            var size = TextRenderer.MeasureText(hint, Font);
            size.Width += Px(14);
            size.Height += Px(8);
            int left = Math.Clamp(x - size.Width / 2, 0, Math.Max(0, Width - size.Width - 1));
            int top = y - size.Height - Px(10);
            if (top < 0) top = y + Px(10);
            var bounds = new Rectangle(new Point(left, top), size);
            g.FillRectangle(SystemBrushes.Window, bounds);
            g.DrawRectangle(SystemPens.ControlDark, bounds);
            TextRenderer.DrawText(g, hint, Font, bounds, SystemColors.WindowText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _pointer = e.X;
            if (Nearest(Chart, _pointer) != _index) Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) => ClearCursor();
        protected override void OnLostFocus(EventArgs e) { ClearCursor(); base.OnLostFocus(e); }
        protected override bool IsInputKey(Keys key) => key == Keys.Left || key == Keys.Right || base.IsInputKey(key);
        private void ClearCursor()
        {
            _pointer = _index = -1;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Left && e.KeyCode != Keys.Right) { base.OnKeyDown(e); return; }
            int step = e.KeyCode == Keys.Left ? -1 : 1;
            int i = _index;
            if (i < 0 || i >= _samples.Length) i = step < 0 ? _samples.Length : -1;
            for (i += step; i >= 0 && i < _samples.Length; i += step)
            {
                if (!Value(_samples[i]).HasValue) continue;
                _pointer = -1;
                _index = i;
                Invalidate();
                break;
            }
            e.Handled = true;
        }
    }
}
