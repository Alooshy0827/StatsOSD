using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace StatsOSD
{
    internal sealed class TaskbarTable : IDisposable
    {
        private readonly OverlayWindow _osd;
        private readonly Panel _host;
        private readonly List<OverlayWindow.Cell> _cells = new();
        private readonly List<Border> _backgrounds = new();
        private List<MetricDef> _metrics;
        private (string Font, double Scale, bool Bold, bool Outline) _appearance;
        private bool _vertical;
        private Sample _sample;
        private OverlayWindow.Cell _memoryCell;
        private OutlinedText _memoryTotal;
        private double? _memoryCapacity;
        private int _memoryDigits = 2;

        internal event Action LayoutChanged;
        // The concept uses a 12 DIP reading and an 11 DIP heading at the default 120% setting.
        private double Scale => _osd.TaskbarAppearance.FontScale / 1.2;
        internal double ReadingFontSize => 12 * Scale;

        internal TaskbarTable(OverlayWindow osd, Panel host)
        {
            _osd = osd;
            _host = host;
            ApplySettings();
            osd.StandardContentChanged += ApplySettings;
            osd.StandardBackgroundChanged += RefreshBackgrounds;
        }

        internal void SetVertical(bool vertical)
        {
            if (_vertical == vertical) return;
            _vertical = vertical;
            Rebuild();
        }

        internal void ApplySettings()
        {
            var metrics = _osd.SelectedMetrics;
            var style = _osd.TaskbarAppearance;
            var appearance = (style.FontFamily, style.FontScale, style.TextBold, style.TextOutline);
            if (_metrics != null && _metrics.SequenceEqual(metrics) && _appearance == appearance) return;
            _metrics = metrics;
            _appearance = appearance;
            Rebuild();
        }

        private void Rebuild()
        {
            _host.Children.Clear();
            _backgrounds.Clear();
            _cells.Clear();
            _memoryCell = null;
            _memoryTotal = null;

            var processors = _metrics.Where(metric => metric.Group != "Mem").ToList();
            if (processors.Count > 0) _host.Children.Add(BuildProcessors(processors));
            var memory = _metrics.Where(metric => metric.Group == "Mem").ToList();
            if (memory.Count > 0) _host.Children.Add(BuildMemory(memory));

            UpdateValues();
            LayoutChanged?.Invoke();
        }

        // Transpose the same grid for a vertical taskbar. An unselected metric leaves
        // its intersection empty; a selected metric without a sample still has a cell.
        private Grid BuildProcessors(List<MetricDef> metrics)
        {
            var groups = metrics.Select(metric => metric.Group).Distinct()
                                .OrderBy(group => group == "CPU" ? 0 : 1).ToList();
            var kinds = metrics.Select(MetricKey).Distinct().ToList();
            var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            int rows = _vertical ? kinds.Count + 1 : groups.Count;
            int columns = _vertical ? groups.Count : kinds.Count + 1;
            for (int i = 0; i < rows; i++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < columns; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            for (int groupIndex = 0; groupIndex < groups.Count; groupIndex++)
            {
                string group = groups[groupIndex];
                var background = BackgroundFor(group);
                if (_vertical) Grid.SetRowSpan(background, rows);
                else Grid.SetColumnSpan(background, columns);
                Place(background, groupIndex, 0);
                Place(Heading(group), groupIndex, 0);
            }
            foreach (var metric in metrics)
                Place(Reading(metric), groups.IndexOf(metric.Group), 1 + kinds.IndexOf(MetricKey(metric)));
            return grid;

            void Place(FrameworkElement element, int group, int field)
            {
                Grid.SetRow(element, _vertical ? field : group);
                Grid.SetColumn(element, _vertical ? group : field);
                if (element is OutlinedText)
                {
                    double left = _vertical ? 1 : field == 0 ? 5 : 3;
                    double right = _vertical ? 1 : field == kinds.Count ? 5 : 0;
                    element.Margin = new Thickness(left * Scale, 0, right * Scale, 0);
                }
                grid.Children.Add(element);
            }
        }

        private static string MetricKey(MetricDef metric) => metric.Id.Substring(metric.Id.IndexOf('.') + 1);

        private Border BuildMemory(List<MetricDef> metrics)
        {
            var card = BackgroundFor("Mem");
            double padding = (_vertical ? 2 : 5) * Scale;
            card.Padding = new Thickness(padding, 0, padding, 0);
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(Heading("Mem"));
            var values = new StackPanel
            {
                Orientation = _vertical ? Orientation.Vertical : Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            foreach (var metric in metrics)
            {
                var reading = Reading(metric);
                if (!_vertical && values.Children.Count > 0) reading.Margin = new Thickness(3 * Scale, 0, 0, 0);
                values.Children.Add(reading);
                if (metric.Id == "mem.used" && _memoryTotal != null) values.Children.Add(_memoryTotal);
            }
            stack.Children.Add(values);
            card.Child = stack;
            return card;
        }

        private Border BackgroundFor(string group)
        {
            var border = new Border { Tag = group, Background = _osd.GetTaskbarGroupBackground(group) };
            _backgrounds.Add(border);
            return border;
        }

        internal void RefreshBackgrounds()
        {
            foreach (var border in _backgrounds)
                border.Background = _osd.GetTaskbarGroupBackground((string)border.Tag);
        }

        private OutlinedText Heading(string group)
        {
            var text = StyledText(label: true);
            text.Text = Metrics.TaskbarLabel(group);
            text.Alignment = TextAlignment.Center;
            return text;
        }

        private OutlinedText StyledText(bool label)
        {
            var text = new OutlinedText { VerticalAlignment = VerticalAlignment.Center };
            _osd.StyleTaskbarMetricText(text, label);
            text.FontSize = label ? 11 * Scale : ReadingFontSize;
            text.StrokeThickness *= (label ? 1.35 : 1.45) / 2.4;
            text.SmallScale = 0.8;
            return text;
        }

        private OutlinedText Reading(MetricDef metric)
        {
            var text = ReadingText(metric.Id);
            var cell = new OverlayWindow.Cell { Def = metric, Value = text };
            if (metric.Id == "mem.used")
            {
                _memoryCell = cell;
                if (_vertical) _memoryTotal = ReadingText("mem.total");
                ReserveMemory();
                // The two vertical lines are formatted together so a lone used value still gets its unit.
                if (_vertical) return text;
            }
            else
            {
                text.ReserveReadingSpace(metric.WidthSample, OverlayWindow.DisplaySuffix(metric));
            }
            _cells.Add(cell);
            return text;
        }

        private OutlinedText ReadingText(string id)
        {
            var text = StyledText(label: false);
            text.Tag = id;
            text.Alignment = TextAlignment.Right;
            return text;
        }

        private void ReserveMemory()
        {
            string part = new string('8', _memoryDigits) + ".8";
            string unit = OverlayWindow.DisplaySuffix(_memoryCell.Def);
            _memoryCell.Value.ReserveReadingSpace(_vertical ? part : part + "/" + part, unit);
            _memoryTotal?.ReserveReadingSpace(part, unit);
        }

        private void UpdateValues()
        {
            OverlayWindow.UpdateCells(_cells, _sample);
            if (_memoryTotal == null) return;

            var metric = _memoryCell.Def;
            var used = _sample?.MemUsedGb;
            var total = _sample?.MemTotalGb;
            bool hasUsed = used.HasValue && double.IsFinite(used.Value);
            bool hasPair = hasUsed && total is > 0 && double.IsFinite(total.Value);
            string unit = OverlayWindow.DisplaySuffix(metric);
            var usedText = _memoryCell.Value;
            usedText.Text = Metrics.Format(metric, used);
            usedText.Suffix = hasPair ? " /" : hasUsed ? unit : "";
            // Empty OutlinedText renders "--". Hide the line without collapsing its
            // reserved height until the total becomes available again.
            _memoryTotal.Visibility = hasPair ? Visibility.Visible : Visibility.Hidden;
            _memoryTotal.Text = hasPair ? Metrics.Format(metric, total) : "";
            _memoryTotal.Suffix = hasPair ? unit : "";
            usedText.TextBrush = _memoryTotal.TextBrush = OverlayWindow.ColorFor(metric, hasUsed ? used : null);
        }

        internal void Update(Sample sample)
        {
            _sample = sample;
            if (sample?.MemTotalGb is double capacity && double.IsFinite(capacity) && capacity > 0 && capacity != _memoryCapacity)
            {
                _memoryCapacity = capacity;
                int digits = Math.Floor(Math.Round(capacity, 1)).ToString("0", CultureInfo.InvariantCulture).Length;
                if (digits != _memoryDigits)
                {
                    _memoryDigits = digits;
                    if (_memoryCell != null)
                    {
                        ReserveMemory();
                        LayoutChanged?.Invoke();
                    }
                }
            }
            UpdateValues();
        }

        public void Dispose()
        {
            _osd.StandardContentChanged -= ApplySettings;
            _osd.StandardBackgroundChanged -= RefreshBackgrounds;
            _host.Children.Clear();
            _backgrounds.Clear();
            _cells.Clear();
            _memoryCell = null;
            _memoryTotal = null;
        }
    }
}
