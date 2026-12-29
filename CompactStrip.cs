using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace StatsOSD
{
    // The live taskbar and the settings preview share the same controls and width reservations.
    internal sealed class CompactStrip : UniformGrid
    {
        private readonly OutlinedText[] _labels = new OutlinedText[3];
        private readonly OutlinedText[] _values = new OutlinedText[3];
        private readonly MetricDef[] _metrics = new MetricDef[3];
        internal double CellWidth { get; private set; } = 45;

        internal CompactStrip()
        {
            SetVertical(false);
            Grid.SetIsSharedSizeScope(this, true);
            for (int i = 0; i < _metrics.Length; i++)
            {
                var cell = new Grid();
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "ReadingWidth" });
                cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = "LabelHeight" });
                cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = "ValueHeight" });
                _labels[i] = new OutlinedText { Alignment = TextAlignment.Center };
                _values[i] = new OutlinedText { Text = "--", Alignment = TextAlignment.Center };
                Grid.SetRow(_values[i], 1);
                cell.Children.Add(_labels[i]);
                cell.Children.Add(_values[i]);
                Children.Add(new Border
                {
                    Padding = new Thickness(1, 0, 1, 0),
                    Child = new Viewbox { Child = cell, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly }
                });
            }
        }

        internal void SetVertical(bool vertical)
        {
            Columns = vertical ? 1 : 3;
            Rows = vertical ? 3 : 1;
        }

        internal void Configure(OverlayWindow osd)
        {
            var ids = osd.CompactMetricIds;
            CellWidth = 45;
            for (int i = 0; i < _metrics.Length; i++)
            {
                var metric = _metrics[i] = Metrics.ById(ids[i]);
                _labels[i].Text = Metrics.CompactLabel(metric);
                osd.StyleTaskbarMetricText(_labels[i], label: true);
                var value = _values[i];
                osd.StyleTaskbarMetricText(value, label: false, readingBrush: value.TextBrush);
                value.Tag = metric.Id;
                // Only used memory is shown here. The detailed layout also includes total capacity.
                value.ReserveReadingSpace(metric.Id == "mem.used" ? "888.8" : metric.WidthSample, metric.Suffix);
                double width = value.ReservedNumberWidth + value.ReservedSuffixWidth + value.StrokeThickness;
                CellWidth = Math.Max(CellWidth, Math.Ceiling(width / osd.TaskbarAppearance.FontScale) + 3);
            }
            // Balance the leading space reserved for a third digit. No value-dependent
            // margins: both the unit and the column boundaries stay fixed as readings change.
            for (int i = 0; i < _metrics.Length; i++)
            {
                var value = _values[i];
                double spare = CellWidth * osd.TaskbarAppearance.FontScale - 3
                    - value.ReservedNumberWidth - value.ReservedSuffixWidth - value.StrokeThickness;
                double pad = _metrics[i].WidthSample.Length == 3 ? Math.Clamp(spare, 0, value.ReservedNumberWidth / 3) : 0;
                value.Margin = new Thickness(0, 0, pad, 0);
            }
            RefreshBackgrounds(osd.GetTaskbarGroupBackground);
        }

        internal void RefreshBackgrounds(Func<string, Brush> background)
        {
            for (int i = 0; i < _metrics.Length; i++)
                ((Border)Children[i]).Background = background(_metrics[i].Group);
        }

        internal void Update(Sample sample)
        {
            for (int i = 0; i < _metrics.Length; i++)
            {
                var metric = _metrics[i];
                double? value = sample == null ? null : metric.Get(sample);
                if (value.HasValue && !double.IsFinite(value.Value)) value = null;
                _values[i].Text = Metrics.Format(metric, value);
                _values[i].Suffix = value.HasValue ? metric.Suffix : "";
                _values[i].TextBrush = OverlayWindow.ColorFor(metric, value);
            }
        }
    }
}
