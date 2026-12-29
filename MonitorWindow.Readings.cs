using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace StatsOSD
{
    internal sealed partial class MonitorWindow
    {
        private sealed class DeviceTable : ListView
        {
            internal DeviceTable()
            {
                DoubleBuffered = true;
                View = View.Details;
                HeaderStyle = ColumnHeaderStyle.Nonclickable;
                HideSelection = MultiSelect = LabelWrap = false;
                FullRowSelect = true;
                BorderStyle = BorderStyle.None;
                Scrollable = false;
                AccessibleName = "硬件概览";
                HandleCreated += ApplyExplorerTheme;
            }
        }

        internal Button PauseButton;
        internal ComboBox MetricPicker;
        internal ListView DeviceList;
        internal TrendChart Plot;
        internal Label Reading;
        private Label _period, _overviewNote, _hardware;
        private readonly Label[] _stats = new Label[3], _names = new Label[3];
        private ImageList _rowImages;
        private static readonly string[] GroupNames = { "CPU", "GPU", "Mem" };
        private readonly MetricDef[] _metrics =
        {
            Metrics.ById("cpu.temp"), Metrics.ById("gpu.temp"), Metrics.ById("mem.percent")
        };
        private readonly bool[] _chosen = new bool[3];
        private bool _gpuChoiceManual;
        private int _active;
        private bool _paused;
        private Sample[] _samples = Array.Empty<Sample>();
        private Sample _reading;
        private long _now;
        private SensorDevices _models;

        private void BuildOverview(Panel parent)
        {
            PauseButton = Push(_body, "暂停图表", TogglePause);
            _tips.SetToolTip(PauseButton, "冻结当前图表。任务栏和悬浮窗继续更新。");
            MetricPicker = Picker(parent, "趋势指标");
            foreach (var metric in Metrics.All) MetricPicker.Items.Add(new Option(metric.Id, Metrics.ShortName(metric)));
            MetricPicker.SelectedIndexChanged += (_, _) =>
            {
                if (_syncing || MetricPicker.SelectedItem is not Option option) return;
                var metric = Metrics.ById(option.Id);
                int group = Array.IndexOf(GroupNames, metric.Group);
                _metrics[group] = metric;
                _chosen[group] = true;
                if (group == 1) _gpuChoiceManual = true;
                SelectDevice(group);
            };
            _period = Caption(parent, "最近 60 秒", color: Muted);
            Reading = Caption(parent, "--", _bigNumber);
            string[] headers = { "最低", "平均", "峰值" };
            for (int i = 0; i < headers.Length; i++)
            {
                _names[i] = Caption(parent, headers[i], color: Muted, align: ContentAlignment.MiddleRight);
                _stats[i] = Caption(parent, "--", _statFont, align: ContentAlignment.MiddleRight);
            }
            Plot = Add(parent, new TrendChart());
            _hardware = Caption(parent, "硬件概览", _emphasis);
            _overviewNote = Caption(parent, "", color: Muted, align: ContentAlignment.MiddleRight);
            DeviceList = Add(parent, new DeviceTable());
            foreach (string title in new[] { "设备", "型号 / 规格", "占用率", "温度", "功耗" })
                DeviceList.Columns.Add(title, 90, DeviceList.Columns.Count < 2 ? HorizontalAlignment.Left : HorizontalAlignment.Right);
            foreach (string name in new[] { "CPU", "GPU", "内存" })
                DeviceList.Items.Add(new ListViewItem(new[] { name, "正在检测…", "--", "--", "--" }, DeviceList.Items.Count));
            DeviceList.SelectedIndexChanged += (_, _) =>
            {
                if (!_syncing && DeviceList.SelectedIndices.Count != 0) SelectDevice(DeviceList.SelectedIndices[0]);
            };
            UpdateListDpi();
            SelectDevice(_active);
        }

        private void UpdateListDpi()
        {
            if (DeviceList == null) return;
            var old = _rowImages;
            _rowImages = MonitorIcons.Devices(Px(20), Px(32));
            DeviceList.SmallImageList = _rowImages;
            old?.Dispose();
        }

        private void LayoutOverview(int headerRight, int w, int h)
        {
            Place(PauseButton, headerRight - 100, 22, 100, 32);
            Place(MetricPicker, 0, 0, 153, 28);
            Place(_period, 167, 0, 145, 24);
            Place(Reading, -3, 29, w - 278, 57);
            for (int i = 0; i < 3; i++)
            {
                int left = w - (3 - i) * 91;
                Place(_names[i], left, 30, 90, 21);
                Place(_stats[i], left, 50, 90, 30);
            }
            int bottom = h - 139;
            Place(Plot, 0, 89, w, bottom - 133);
            Place(_hardware, 0, bottom - 36, 106, 28);
            Place(_overviewNote, 106, bottom - 36, w - 107, 28);
            Place(DeviceList, 0, bottom, w, h - bottom);
            int number = w < 570 ? 72 : 84;
            int[] widths = { 94, w - 94 - number * 3 - 2, number, number, number };
            for (int i = 0; i < widths.Length; i++)
                if (DeviceList.Columns[i].Width != Px(widths[i])) DeviceList.Columns[i].Width = Px(widths[i]);
        }

        private void SelectDevice(int index)
        {
            _active = index;
            bool wasSyncing = _syncing;
            _syncing = true;
            try
            {
                MetricPicker.SelectedIndex = Metrics.All.IndexOf(_metrics[index]);
                DeviceList.Items[index].Selected = true;
                DeviceList.Items[index].Focused = true;
            }
            finally { _syncing = wasSyncing; }
            DrawOverview();
        }

        internal static MetricDef AvailableMetric(MetricDef preferred, Sample sample)
        {
            bool Available(MetricDef metric) => metric?.Get(sample) is double value && double.IsFinite(value);
            if (sample == null || Available(preferred)) return preferred;
            var load = Metrics.ById(preferred.Group.ToLowerInvariant() + ".load");
            if (Available(load)) return load;
            return Metrics.All.FirstOrDefault(m => m.Group == preferred.Group && Available(m)) ?? preferred;
        }

        private void TogglePause()
        {
            _paused = !_paused;
            PauseButton.Text = _paused ? "继续图表" : "暂停图表";
            _tips.SetToolTip(PauseButton, _paused ? "回到最近 60 秒" : "冻结当前图表。任务栏和悬浮窗继续更新。");
            if (_paused) DrawOverview();
            UpdateReadings();
        }

        internal void ResetHistory()
        {
            _paused = false;
            if (PauseButton != null)
            {
                PauseButton.Text = "暂停图表";
                _tips.SetToolTip(PauseButton, "冻结当前图表。任务栏和悬浮窗继续更新。");
            }
            _samples = Array.Empty<Sample>();
            _reading = null;
        }

        internal void RefreshDevices()
        {
            if (_models?.Gpu != _app.Devices?.Gpu)
            {
                ResetHistory();
                if (!_gpuChoiceManual)
                {
                    _metrics[1] = Metrics.ById("gpu.temp");
                    _chosen[1] = false;
                }
            }
            RefreshModels();
            if (_page == CenterPage.Sampling) RefreshGpuChoices();
            _desktop?.Preview.SetDevices(_app.Devices);
            _taskbar?.Preview.SetDevices(_app.Devices);
        }

        private void RefreshModels()
        {
            _models = _app.Devices;
            if (DeviceList == null) return;
            string cpu = Sensors.ShortModel(_models?.CpuName, false), gpu = Sensors.ShortModel(_models?.Gpu?.Name, true);
            string memory = _models?.Memory;
            if (_app.LastPresented?.MemTotalGb is double capacity)
                memory = (string.IsNullOrEmpty(memory) ? "" : memory + " · ") + $"{capacity:0.#} GB";
            string fallback = _models == null ? "正在检测…" : "未检测到设备";
            Cell(0, 1, string.IsNullOrEmpty(cpu) ? fallback : cpu);
            Cell(1, 1, string.IsNullOrEmpty(gpu) ? fallback : gpu);
            Cell(2, 1, string.IsNullOrEmpty(memory) ? fallback : memory);
        }

        internal void UpdateReadings()
        {
            if (!_ready || WindowState == FormWindowState.Minimized || _pages[(int)_page] == null) return;
            Sample current = _app.CurrentReading;
            bool frozen = _paused && _page == CenterPage.Overview;
            _statusDot.ForeColor = _app.SamplingStalled ? Color.DarkOrange : frozen || current == null ? Muted : Accent(2);
            Status.Text = _app.SamplingStalled ? "采样超时" : frozen ? "图表已暂停" : current == null ? "正在检测…"
                : $"采样中 · {IntervalLabel(_app.Config.SampleIntervalMs)}";
            if (_page == CenterPage.Overview && !_paused)
            {
                _now = Environment.TickCount64;
                _samples = _app.History.Snapshot(_now, _app.LastPresented);
                _reading = current;
                if (current != null)
                {
                    for (int i = 0; i < _metrics.Length; i++)
                    {
                        if (_chosen[i]) continue;
                        var metric = AvailableMetric(_metrics[i], current);
                        if (metric.Get(current) is not double value || !double.IsFinite(value)) continue;
                        _metrics[i] = metric;
                        _chosen[i] = true;
                    }
                }
                if (MetricPicker.SelectedIndex != Metrics.All.IndexOf(_metrics[_active])) SelectDevice(_active);
                else DrawOverview();
            }
            else CurrentPanel?.Preview.UpdateSample(current);
        }

        private void Cell(int row, int column, string text)
        {
            var cell = DeviceList.Items[row].SubItems[column];
            if (cell.Text != text) cell.Text = text;
        }

        private static string WithUnit(double? number, string unit) =>
            number.HasValue && double.IsFinite(number.Value) ? $"{number:0}{unit}" : "--";

        private void DrawOverview()
        {
            var metric = _metrics[_active];
            var color = Accent(_active);
            Plot.Present(_samples, _now, metric, color);
            double? value = _reading == null ? null : metric.Get(_reading);
            Reading.ForeColor = color;
            Reading.Text = Metrics.Format(metric, value) + " " + metric.Suffix;
            _stats[0].Text = Metrics.Format(metric, Plot.Minimum);
            _stats[1].Text = Plot.Average?.ToString("0.#") ?? "--";
            _stats[2].Text = Metrics.Format(metric, Plot.Maximum);
            _period.Text = _paused ? "已暂停" : "最近 60 秒";
            _overviewNote.Text = !_paused && _app.SamplingStalled ? "正在等待传感器响应"
                : _reading?.Warn ?? (_reading != null && !value.HasValue ? "当前设备未提供这项读数" : "选择设备查看趋势");
            Cell(0, 2, WithUnit(_reading?.CpuLoad, "%"));
            Cell(0, 3, WithUnit(_reading?.CpuTemp, " °C"));
            Cell(0, 4, WithUnit(_reading?.CpuPower, " W"));
            Cell(1, 2, WithUnit(_reading?.GpuLoad, "%"));
            Cell(1, 3, WithUnit(_reading?.GpuTemp, " °C"));
            Cell(1, 4, WithUnit(_reading?.GpuPower, " W"));
            Cell(2, 2, WithUnit(_reading?.MemPercent, "%"));
            Cell(2, 3, "—");
            Cell(2, 4, "—");
        }
    }
}
