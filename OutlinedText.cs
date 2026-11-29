using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace StatsOSD
{
    /// <summary>
    /// 带真实描边的文字元素：用字体几何轮廓 + 画笔描线实现（不是模糊阴影），
    /// 因此描边是**实心、粗细可控**的，背景全透明时也能保持可读性。
    ///
    /// 支持 前缀（小字标签）+ 数值 + 后缀（小字单位）三段混排。
    /// </summary>
    public sealed class OutlinedText : FrameworkElement
    {
        private string _text = "";
        private string _suffix = "";
        private string _prefix = "";
        private Brush _textBrush = Brushes.White;
        private Brush _suffixBrush = Brushes.Gray;
        private TextAlignment _alignment = TextAlignment.Left;
        private Typeface _face;
        private string _family;
        private FontWeight _weight;
        private double _size, _unitScale, _dpi;
        private CultureInfo _culture;
        private FormattedText _mainRun, _prefixRun, _suffixRun;
        private Pen _pen, _smallPen;
        private RunOutline _prefixOutline, _suffixOutline;
        private string _numberTemplate, _suffixTemplate;
        private string _decimalSeparator;
        private double _reservedHeight, _reservedStroke;
        internal double ReservedNumberWidth { get; private set; }
        internal double ReservedSuffixWidth { get; private set; }

        public string Text
        {
            get { return _text; }
            set
            {
                if (_text == value) return;
                _text = value;
                _mainRun = null;
                if (_numberTemplate == null) InvalidateMeasure();
                InvalidateVisual();
            }
        }

        public string Suffix
        {
            get { return _suffix; }
            set
            {
                if (_suffix == value) return;
                _suffix = value;
                _suffixRun = null;
                _suffixOutline = null;
                if (_numberTemplate == null) InvalidateMeasure();
                InvalidateVisual();
            }
        }

        public string Prefix
        {
            get { return _prefix; }
            set
            {
                if (_prefix == value) return;
                _prefix = value;
                _prefixRun = null;
                _prefixOutline = null;
                _reservedHeight = 0;
                InvalidateMeasure();
                InvalidateVisual();
            }
        }

        public Brush TextBrush
        {
            get { return _textBrush; }
            set
            {
                var brush = value ?? Brushes.White;
                if (_textBrush == brush) return;
                _textBrush = brush;
                _mainRun?.SetForegroundBrush(brush);
                InvalidateVisual();
            }
        }

        public Brush SuffixBrush
        {
            get { return _suffixBrush; }
            set
            {
                var brush = value ?? Brushes.Gray;
                if (_suffixBrush == brush) return;
                _suffixBrush = brush;
                _prefixRun?.SetForegroundBrush(brush);
                _suffixRun?.SetForegroundBrush(brush);
                InvalidateVisual();
            }
        }

        public TextAlignment Alignment
        {
            get { return _alignment; }
            set { if (_alignment != value) { _alignment = value; InvalidateVisual(); } }
        }

        public string FontName { get; set; } = "Consolas";
        public double FontSize { get; set; } = 14;
        public FontWeight FontWeight { get; set; } = FontWeights.Normal;

        /// <summary>前缀/后缀相对主字号的缩放</summary>
        public double SmallScale { get; set; } = 0.6;

        /// <summary>描边颜色；null 或粗细 ≤0 时不描边</summary>
        public Brush StrokeBrush { get; set; }

        public double StrokeThickness { get; set; } = 2.2;

        // Taskbar readings reserve both runs even when a sample has no value or unit.
        internal void ReserveReadingSpace(string numberTemplate, string suffix)
        {
            if (_numberTemplate != numberTemplate || _suffixTemplate != suffix)
            {
                _numberTemplate = numberTemplate;
                _suffixTemplate = suffix;
                _reservedHeight = 0;
                // The intrinsic size must be free to respond to font and monitor DPI changes.
                ClearValue(WidthProperty);
                InvalidateMeasure();
                InvalidateVisual();
            }
            EnsureRuns();
        }

        private void EnsureRuns()
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var culture = CultureInfo.CurrentUICulture;
            if (_face == null || _family != FontName || _weight != FontWeight)
            {
                _family = FontName;
                _weight = FontWeight;
                _face = new Typeface(new FontFamily(_family), FontStyles.Normal, _weight, FontStretches.Normal);
                _mainRun = _prefixRun = _suffixRun = null;
                _reservedHeight = 0;
            }
            if (_size != FontSize || _unitScale != SmallScale || _dpi != dpi || _culture != culture)
            {
                _size = FontSize;
                _unitScale = SmallScale;
                _dpi = dpi;
                _culture = culture;
                _mainRun = _prefixRun = _suffixRun = null;
                _reservedHeight = 0;
            }
            _mainRun ??= FormatRun(string.IsNullOrEmpty(_text) ? "--" : _text, _size, TextBrush);
            if (!string.IsNullOrEmpty(_prefix)) _prefixRun ??= FormatRun(_prefix, _size * _unitScale, SuffixBrush);
            if (!string.IsNullOrEmpty(_suffix)) _suffixRun ??= FormatRun(_suffix, _size * _unitScale, SuffixBrush);
            if (_numberTemplate != null)
            {
                double stroke = StrokeBrush == null ? 0 : Math.Max(0, StrokeThickness);
                string separator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
                if (_reservedHeight == 0 || stroke != _reservedStroke || separator != _decimalSeparator)
                    MeasureReservation(stroke, separator);
            }
        }

        private FormattedText FormatRun(string value, double size, Brush brush) =>
            new FormattedText(value, _culture, FlowDirection.LeftToRight, _face, size, brush, _dpi);

        private void MeasureReservation(double stroke, string decimalSeparator)
        {
            double widestDigit = 0;
            for (char digit = '0'; digit <= '9'; digit++)
                widestDigit = Math.Max(widestDigit, FormatRun(digit.ToString(), _size, TextBrush).Width);

            double numberWidth = 0;
            foreach (char c in _numberTemplate)
            {
                if (c >= '0' && c <= '9') numberWidth += widestDigit;
                else numberWidth += FormatRun(c == '.' ? decimalSeparator : c.ToString(), _size, TextBrush).WidthIncludingTrailingWhitespace;
            }

            var missing = FormatRun("--", _size, TextBrush);
            var unit = string.IsNullOrEmpty(_suffixTemplate) ? null : FormatRun(_suffixTemplate, _size * _unitScale, SuffixBrush);
            ReservedNumberWidth = Math.Max(numberWidth, missing.Width);
            ReservedSuffixWidth = unit?.Width ?? 0;
            _reservedHeight = Math.Max(Math.Max(missing.Height, _prefixRun?.Height ?? 0),
                                       unit == null ? 0 : unit.Height + _size * 0.22);
            _reservedStroke = stroke;
            _decimalSeparator = decimalSeparator;
        }

        private double ReservedContentWidth => (_prefixRun?.WidthIncludingTrailingWhitespace ?? 0) + ReservedNumberWidth + ReservedSuffixWidth;

        internal double ContentWidth
        {
            get
            {
                EnsureRuns();
                return (_prefixRun?.WidthIncludingTrailingWhitespace ?? 0) + _mainRun.Width + (_suffixRun?.Width ?? 0);
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (_numberTemplate != null)
            {
                EnsureRuns();
                return new Size(ReservedContentWidth + _reservedStroke, _reservedHeight + _reservedStroke);
            }
            double w = ContentWidth;
            double h = Math.Max(_mainRun.Height, _prefixRun?.Height ?? 0);
            if (_suffixRun != null) h = Math.Max(h, _suffixRun.Height + FontSize * 0.22);
            double stroke = (StrokeBrush != null && StrokeThickness > 0) ? StrokeThickness : 0;
            return new Size(w + stroke, h + stroke);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double sw = (StrokeBrush != null && StrokeThickness > 0) ? StrokeThickness : 0;
            Pen pen = sw > 0 ? GetPen(ref _pen, sw) : null;
            if (pen == null)
            {
                _pen = _smallPen = null;
                _prefixOutline = _suffixOutline = null;
            }

            double total = ContentWidth;
            var prefixFt = _prefixRun;
            var mainFt = _mainRun;
            var suffixFt = _suffixRun;
            if (_numberTemplate != null) total = ReservedContentWidth;

            Pen smallPen = pen;
            if (pen != null && FontWeight == FontWeights.Bold && (prefixFt != null || suffixFt != null))
            {
                // Smaller bold units such as °C and % need a proportionally finer outline.
                smallPen = GetPen(ref _smallPen, sw * SmallScale);
            }

            double x0;
            switch (_alignment)
            {
                case TextAlignment.Right: x0 = ActualWidth - total - sw / 2; break;
                case TextAlignment.Center: x0 = (ActualWidth - total) / 2; break;
                default: x0 = sw / 2; break;
            }
            double y0 = sw / 2;

            double x = x0;
            if (prefixFt != null)
            {
                if (smallPen != null) _prefixOutline ??= new RunOutline();
                Draw(dc, prefixFt, x, y0 + mainFt.Baseline - prefixFt.Baseline,
                     SuffixBrush, smallPen, _prefixOutline);
                x += prefixFt.WidthIncludingTrailingWhitespace;
            }
            if (_numberTemplate != null)
            {
                // Keep the unit anchored; an unexpectedly long number compresses within its own slot.
                double scale = mainFt.Width > ReservedNumberWidth ? ReservedNumberWidth / mainFt.Width : 1;
                double numberX = x + ReservedNumberWidth - mainFt.Width * scale;
                if (scale < 1) dc.PushTransform(new ScaleTransform(scale, 1, numberX, 0));
                Draw(dc, mainFt, numberX, y0, TextBrush, pen);
                if (scale < 1) dc.Pop();
                x += ReservedNumberWidth;
            }
            else
            {
                Draw(dc, mainFt, x, y0, TextBrush, pen);
                x += mainFt.Width;
            }
            if (suffixFt != null)
            {
                if (smallPen != null) _suffixOutline ??= new RunOutline();
                Draw(dc, suffixFt, x, y0 + mainFt.Baseline - suffixFt.Baseline,
                     SuffixBrush, smallPen, _suffixOutline);
            }
        }

        private Pen GetPen(ref Pen pen, double thickness)
        {
            if (pen == null || pen.Brush != StrokeBrush || pen.Thickness != thickness)
            {
                pen = new Pen(StrokeBrush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                // A caller-owned mutable brush must remain editable; the pen observes its changes.
                if (StrokeBrush.IsFrozen) pen.Freeze();
            }
            return pen;
        }

        // Keep only the current shaped prefix or unit at its exact drawing origin.
        // EnsureRuns replaces the FormattedText when typography, culture or DPI changes.
        private sealed class RunOutline
        {
            private FormattedText _run;
            private Point _origin;
            private Geometry _geometry;

            public Geometry At(FormattedText run, Point origin)
            {
                if (_run != run || _origin != origin)
                {
                    _geometry = run.BuildGeometry(origin);
                    if (_geometry.CanFreeze) _geometry.Freeze();
                    _run = run;
                    _origin = origin;
                }
                return _geometry;
            }
        }

        private static void Draw(DrawingContext dc, FormattedText ft, double x, double y, Brush fill, Pen pen, RunOutline outline = null)
        {
            Geometry geo = null;
            if (pen != null)
            {
                var origin = new Point(x, y);
                try { geo = outline == null ? ft.BuildGeometry(origin) : outline.At(ft, origin); } catch { geo = null; }
            }

            if (geo == null)
            {
                dc.DrawText(ft, new Point(x, y));
                return;
            }

            // 先描边（画笔居中，外扩一半形成光晕），再填充字形 —— 这样字形不会被描边吃掉
            if (pen != null) dc.DrawGeometry(null, pen, geo);
            dc.DrawGeometry(fill, null, geo);
        }
    }
}
