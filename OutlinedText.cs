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
        private RunOutline _mainOutline, _prefixOutline, _suffixOutline;
        private RunOutline[] _recentNumbers;
        private int _nextNumber;
        private DigitCache _digits;
        private double _digitWidth, _digitBaseline;
        private bool _drawDigits;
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
                // Temperatures and loads often alternate between a handful of readings.
                // Keep a small per-control cache, allocated only for changing outlined text.
                if (_mainOutline?.Run != null && _text?.Length <= 16)
                {
                    _recentNumbers ??= new RunOutline[12];
                    _mainOutline.Foreground = _textBrush;
                    _recentNumbers[_nextNumber] = _mainOutline;
                    _nextNumber = (_nextNumber + 1) % _recentNumbers.Length;
                }
                _text = value;
                _mainRun = null;
                _mainOutline = null;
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
            bool fontChanged = _face == null || _family != FontName || _weight != FontWeight;
            if (fontChanged)
            {
                _family = FontName;
                _weight = FontWeight;
                _face = new Typeface(new FontFamily(_family), FontStyles.Normal, _weight, FontStretches.Normal);
            }
            if (fontChanged || _size != FontSize || _unitScale != SmallScale || _dpi != dpi || _culture != culture)
            {
                _size = FontSize;
                _unitScale = SmallScale;
                _dpi = dpi;
                _culture = culture;
                _mainRun = _prefixRun = _suffixRun = null;
                _mainOutline = _prefixOutline = _suffixOutline = null;
                _recentNumbers = null;
                _digits = null;
                _reservedHeight = 0;
            }
            if (!string.IsNullOrEmpty(_prefix)) _prefixRun ??= FormatRun(_prefix, _size * _unitScale, SuffixBrush);
            if (!string.IsNullOrEmpty(_suffix)) _suffixRun ??= FormatRun(_suffix, _size * _unitScale, SuffixBrush);
            if (_numberTemplate != null)
            {
                double stroke = StrokeBrush == null ? 0 : Math.Max(0, StrokeThickness);
                string separator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
                if (_reservedHeight == 0 || stroke != _reservedStroke || separator != _decimalSeparator)
                    MeasureReservation(stroke, separator);
            }
            _drawDigits = _digitWidth > 0 && StrokeBrush != null && StrokeThickness > 0 &&
                          DigitCache.Supports(_text, _numberTemplate);
            if (_mainRun == null && !_drawDigits)
            {
                string value = string.IsNullOrEmpty(_text) ? "--" : _text;
                if (_recentNumbers != null && StrokeBrush != null)
                {
                    for (int i = 0; i < _recentNumbers.Length; i++)
                    {
                        var cached = _recentNumbers[i];
                        if (cached?.Run.Text != value) continue;
                        _mainRun = cached.Run;
                        if (cached.Foreground != TextBrush) _mainRun.SetForegroundBrush(TextBrush);
                        _mainOutline = cached;
                        _recentNumbers[i] = null;
                        break;
                    }
                }
                _mainRun ??= FormatRun(value, _size, TextBrush);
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
            // The built-in monospaced font permits reusing a glyph in a fixed column.
            // Other fonts and nonstandard separators use the full text formatter.
            _digitWidth = string.Equals(_family, "Consolas", StringComparison.OrdinalIgnoreCase) && decimalSeparator == "."
                ? widestDigit : 0;
            _digitBaseline = missing.Baseline;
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
                return (_prefixRun?.WidthIncludingTrailingWhitespace ?? 0) +
                       (_drawDigits ? _text.Length * _digitWidth : _mainRun.Width) + (_suffixRun?.Width ?? 0);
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
                _mainOutline = _prefixOutline = _suffixOutline = null;
                _recentNumbers = null;
                _digits = null;
            }

            double total = ContentWidth;
            if (pen != null && !_drawDigits) _mainOutline ??= new RunOutline();
            var prefixFt = _prefixRun;
            var mainFt = _mainRun;
            double baseline = _drawDigits ? _digitBaseline : mainFt.Baseline;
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
                Draw(dc, prefixFt, x, y0 + baseline - prefixFt.Baseline,
                     SuffixBrush, smallPen, _prefixOutline);
                x += prefixFt.WidthIncludingTrailingWhitespace;
            }
            if (_drawDigits)
            {
                x += ReservedNumberWidth;
                var anchor = new Point(x, y0);
                if (_digits == null || _digits.Anchor != anchor) _digits = new DigitCache(anchor);
                var geometry = _digits.Get(this);
                if (geometry == null)
                {
                    var run = FormatRun(_text, _size, TextBrush);
                    Draw(dc, run, x - run.Width, y0, TextBrush, pen);
                }
                else
                {
                    dc.DrawGeometry(null, pen, geometry);
                    dc.DrawGeometry(TextBrush, null, geometry);
                }
            }
            else if (_numberTemplate != null)
            {
                // Keep the unit anchored; an unexpectedly long number compresses within its own slot.
                double scale = mainFt.Width > ReservedNumberWidth ? ReservedNumberWidth / mainFt.Width : 1;
                double numberX = x + ReservedNumberWidth - mainFt.Width * scale;
                if (scale < 1) dc.PushTransform(new ScaleTransform(scale, 1, numberX, 0));
                Draw(dc, mainFt, numberX, y0, TextBrush, pen, _mainOutline);
                if (scale < 1) dc.Pop();
                x += ReservedNumberWidth;
            }
            else
            {
                Draw(dc, mainFt, x, y0, TextBrush, pen, _mainOutline);
                x += mainFt.Width;
            }
            if (suffixFt != null)
            {
                if (smallPen != null) _suffixOutline ??= new RunOutline();
                Draw(dc, suffixFt, x, y0 + baseline - suffixFt.Baseline,
                     SuffixBrush, smallPen, _suffixOutline);
            }
        }

        // For the built-in monospace face each character at a given length and column
        // has a fixed outline. Keep the cache per control, bounded even for a fast clock.
        private sealed class DigitCache
        {
            private const int MaxLength = 10;
            private const int AlphabetSize = 12; // '.' '/' '0' ... '9' are consecutive in ASCII.
            private readonly PathGeometry[][] _columns = new PathGeometry[MaxLength][];
            private readonly (string Text, Geometry Shape)[] _recent = new (string, Geometry)[12];
            private int _next;
            internal Point Anchor { get; }

            internal DigitCache(Point anchor) => Anchor = anchor;

            internal static bool Supports(string text, string template) =>
                text is { Length: > 0 and <= MaxLength } && text.Length <= template.Length &&
                !text.AsSpan().ContainsAnyExceptInRange('.', '9');

            private static int Slot(string text, int position) => position * AlphabetSize + text[position] - '.';

            internal Geometry Get(OutlinedText owner)
            {
                string text = owner._text;
                foreach (var entry in _recent)
                    if (entry.Text == text) return entry.Shape;

                var set = _columns[text.Length - 1] ??= new PathGeometry[text.Length * AlphabetSize];
                var shape = new StreamGeometry();
                using (var context = shape.Open())
                {
                    for (int i = 0; i < text.Length; i++)
                    {
                        int slot = Slot(text, i);
                        if (set[slot] == null && !Capture(owner, set)) return null;
                        AppendPath(context, set[slot]);
                    }
                }
                shape.Freeze();
                _recent[_next] = (text, shape);
                _next = (_next + 1) % _recent.Length;
                return shape;
            }

            // WPF rounds glyph advances separately from the width of the entire run.
            // Capture its original positions for each length so the outline stays exact.
            private bool Capture(OutlinedText owner, PathGeometry[] set)
            {
                string text = owner._text;
                var run = owner.FormatRun(text, owner._size, owner.TextBrush);
                var origin = new Point(Anchor.X - run.Width, Anchor.Y);
                Geometry source;
                try { source = run.BuildGeometry(origin); }
                catch { return false; }
                if (source is not GeometryGroup { Children.Count: 1 } root ||
                    root.Children[0] is not GeometryGroup glyphs || glyphs.Children.Count != text.Length ||
                    root.Transform is { Value.IsIdentity: false } || glyphs.Transform is { Value.IsIdentity: false }) return false;
                for (int i = 0; i < text.Length; i++)
                {
                    if (glyphs.Children[i] is not PathGeometry glyph || glyph.Transform is { Value.IsIdentity: false }) return false;
                    int slot = Slot(text, i);
                    if (set[slot] != null) continue;
                    glyph.Freeze();
                    set[slot] = glyph;
                }
                return true;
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

        // Drawing origins include the stroke inset and reserved number width.
        private sealed class RunOutline
        {
            public FormattedText Run { get; private set; }
            public Brush Foreground { get; set; }
            private Point _origin;
            private Geometry _geometry;

            public Geometry At(FormattedText run, Point origin)
            {
                if (Run != run || _origin != origin)
                {
                    _geometry = CompactOutline(run.BuildGeometry(origin));
                    if (_geometry.CanFreeze) _geometry.Freeze();
                    Run = run;
                    _origin = origin;
                }
                return _geometry;
            }
        }

        // FormattedText builds a tree of managed figures for each glyph. Retain only the
        // drawing commands so WPF can send a single immutable path to the compositor.
        private static Geometry CompactOutline(Geometry source)
        {
            var path = source as PathGeometry ?? PathGeometry.CreateFromGeometry(source);
            var result = new StreamGeometry { FillRule = path.FillRule, Transform = path.Transform };
            using (var context = result.Open()) AppendPath(context, path);
            return result;
        }

        private static void AppendPath(StreamGeometryContext context, PathGeometry path)
        {
            foreach (var figure in path.Figures)
            {
                context.BeginFigure(figure.StartPoint, figure.IsFilled, figure.IsClosed);
                foreach (var segment in figure.Segments)
                {
                    bool stroke = segment.IsStroked, smooth = segment.IsSmoothJoin;
                    switch (segment)
                    {
                        case PolyBezierSegment s: context.PolyBezierTo(s.Points, stroke, smooth); break;
                        case PolyLineSegment s: context.PolyLineTo(s.Points, stroke, smooth); break;
                        case LineSegment s: context.LineTo(s.Point, stroke, smooth); break;
                        case BezierSegment s: context.BezierTo(s.Point1, s.Point2, s.Point3, stroke, smooth); break;
                        case PolyQuadraticBezierSegment s: context.PolyQuadraticBezierTo(s.Points, stroke, smooth); break;
                        case QuadraticBezierSegment s: context.QuadraticBezierTo(s.Point1, s.Point2, stroke, smooth); break;
                        case ArcSegment s: context.ArcTo(s.Point, s.Size, s.RotationAngle, s.IsLargeArc, s.SweepDirection, stroke, smooth); break;
                    }
                }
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
