using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace StatsOSD
{
    internal sealed partial class MonitorWindow
    {
        private static readonly (string Name, string[] Ids)[] CompactPresets =
        {
            ("日常", Metrics.DefaultCompact()),
            ("游戏", new[] { "cpu.temp", "gpu.load", "gpu.vram" }),
            ("负载", new[] { "cpu.load", "gpu.load", "mem.percent" })
        };
        private static readonly string[] LayoutIds = { "mini", "standard", "detailed" };
        private static readonly string[] Corners = { "左上角", "右上角", "左下角", "右下角" };
        private readonly Timer _saveTimer = new() { Interval = 400 };
        private PanelControls _desktop, _taskbar;
        internal PanelControls CurrentPanel => _page == CenterPage.Taskbar ? _taskbar : _page == CenterPage.Desktop ? _desktop : null;
        private Button _restore;
        private Label _intervalTitle, _gpuTitle, _sharedTitle, _sharedHint;
        private readonly Label[] _groupTitles = new Label[3];
        private Panel _samplingRule;
        internal ComboBox GpuPicker;
        internal Label GpuStatus;
        internal RadioButton[] Intervals;
        internal readonly List<CheckBox> SharedMetrics = new();

        internal sealed class PanelControls
        {
            internal PanelPreview Preview;
            internal Panel TopRule, BottomRule;
            internal Label LayoutTitle, PositionTitle, DirectionTitle, OptionsTitle, TextTitle, AlphaTitle, AlphaValue, Summary;
            internal RadioButton[] Layouts, Directions, Presets;
            internal ComboBox Position, Size;
            internal ComboBox[] Slots;
            internal CheckBox Toggle, PassThrough, Topmost, Bold, Stroke;
            internal Button EditMetrics, Drag;
            internal TrackBar Alpha;
        }

        private static string IntervalLabel(int ms) => $"{ms / 1000.0:0.#} 秒";
        private static Panel Rule(Control parent) => Add(parent, new Panel { BackColor = Edge });

        private CheckBox Check(Control parent, string text, Action<bool> action)
        {
            var check = Add(parent, new CheckBox { Text = text, FlatStyle = FlatStyle.System });
            check.Click += (_, _) => { if (!_syncing) action(check.Checked); };
            return check;
        }

        private RadioButton[] Choices(Control parent, string name, string[] captions, Action<int> select)
        {
            var group = Add(parent, new Panel { AccessibleName = name });
            return captions.Select((caption, i) =>
            {
                var radio = Add(group, new RadioButton { Text = caption, FlatStyle = FlatStyle.System });
                radio.CheckedChanged += (_, _) => { if (radio.Checked && !_syncing) select(i); };
                return radio;
            }).ToArray();
        }

        private void PlaceChoices(RadioButton[] choices, int x, int y, int w)
        {
            Place(choices[0].Parent, x, y, w, 30);
            for (int i = 0; i < choices.Length; i++)
                Place(choices[i], i * w / choices.Length, 0, w / choices.Length, 30);
        }

        private void BuildPanelPage(Panel parent, bool taskbar)
        {
            var p = new PanelControls();
            if (taskbar) _taskbar = p;
            else _desktop = p;
            var cfg = _app.Config;
            var style = taskbar ? cfg.TaskbarAppearance : cfg.DesktopAppearance;
            p.Toggle = Check(_body, taskbar ? "显示在任务栏" : "显示为悬浮窗", visible =>
            {
                if (taskbar) _app.SetTaskbarVisible(visible);
                else if (cfg.ShowDesktopOverlay != visible) _app.ToggleVisible();
            });
            p.Preview = Add(parent, new PanelPreview(taskbar));
            p.Preview.SetDevices(_app.Devices);
            p.LayoutTitle = Caption(parent, "布局", _emphasis);
            p.Layouts = Choices(parent, "布局", taskbar ? new[] { "简洁版", "详细版" } : new[] { "迷你", "标准", "详细" }, i =>
            {
                if (taskbar) _app.SetTaskbarLayout(i == 1);
                else _app.SetLayout(LayoutIds[i]);
            });
            p.PositionTitle = Caption(parent, taskbar ? "显示器" : "停靠位置");
            p.Position = Picker(parent, p.PositionTitle.Text);
            p.Position.SelectedIndexChanged += (_, _) =>
            {
                if (_syncing) return;
                if (taskbar && p.Position.SelectedItem is Option option) _app.SetTaskbarDisplay(option.Id);
                else if (!taskbar && p.Position.SelectedIndex is >= 0 and < 4) _app.SetCorner(p.Position.SelectedIndex);
            };
            p.TopRule = Rule(parent);
            p.EditMetrics = Push(parent, "编辑共用指标…", () => Navigate(CenterPage.Sampling));
            if (taskbar)
            {
                p.OptionsTitle = Caption(parent, "简洁版指标", _emphasis);
                p.Presets = Choices(parent, "简洁版预设", CompactPresets.Select(set => set.Name).ToArray(),
                    i => _app.SetCompactMetrics(CompactPresets[i].Ids));
                for (int i = 0; i < p.Presets.Length; i++)
                    _tips.SetToolTip(p.Presets[i], string.Join(" · ", CompactPresets[i].Ids.Select(id => Metrics.ShortName(Metrics.ById(id)))));
                p.Slots = Enumerable.Range(0, 3).Select(i =>
                {
                    var slot = Picker(parent, "第 " + (i + 1) + " 格");
                    foreach (var metric in Metrics.All) slot.Items.Add(new Option(metric.Id, $"{Metrics.ShortName(metric)}  ·  {metric.Suffix}"));
                    _tips.SetToolTip(slot, "选择已使用的指标时，两格互换位置。");
                    slot.SelectedIndexChanged += (_, _) =>
                    {
                        if (!_syncing && slot.SelectedItem is Option option) _app.SetCompactSlot(i, option.Id);
                    };
                    return slot;
                }).ToArray();
                p.Summary = Caption(parent, "", color: Muted);
            }
            else
            {
                p.Position.Items.AddRange(Corners);
                p.DirectionTitle = Caption(parent, "排列方向");
                p.Directions = Choices(parent, "排列方向", new[] { "横向", "竖向" }, i => _app.SetGroupDirection(i == 0));
                p.Drag = Push(parent, "拖动调整", _app.StartDragMode);
                _tips.SetToolTip(p.Drag, "开启悬浮窗后，拖动桌面上的面板，松开鼠标保存位置。");
                p.OptionsTitle = Caption(parent, "窗口行为", _emphasis);
                p.PassThrough = Check(parent, "鼠标穿透", _app.SetPassthrough);
                p.Topmost = Check(parent, "强制置顶", _app.SetForceTopmost);
            }
            p.BottomRule = Rule(parent);
            p.TextTitle = Caption(parent, "文字样式", _emphasis);
            p.Size = Picker(parent, "字体大小");
            foreach (var scale in App.FontScales) p.Size.Items.Add($"{scale * 100:0}%");
            p.Size.SelectedIndexChanged += (_, _) =>
            {
                if (_syncing || p.Size.SelectedIndex < 0 || p.Size.SelectedIndex >= App.FontScales.Length) return;
                style.FontScale = App.FontScales[p.Size.SelectedIndex];
                _app.ApplyAppearance(style);
            };
            p.Bold = Check(parent, "粗体文本", value => { style.TextBold = value; _app.ApplyAppearance(style); });
            p.Stroke = Check(parent, "字体描边", value => { style.TextOutline = value; _app.ApplyAppearance(style); });
            p.AlphaTitle = Caption(parent, "背景不透明度");
            p.AlphaValue = Caption(parent, "", align: ContentAlignment.MiddleRight);
            p.Alpha = Add(parent, new TrackBar
            {
                AccessibleName = "背景不透明度", Minimum = 0, Maximum = 100, LargeChange = 10,
                TickStyle = TickStyle.None, AutoSize = false, BackColor = SystemColors.Window
            });
            p.Alpha.ValueChanged += (_, _) =>
            {
                if (_syncing) return;
                _app.ApplyOpacity(style, p.Alpha.Value);
                _saveTimer.Stop();
                _saveTimer.Start();
            };
        }

        private void BuildSampling(Panel parent)
        {
            _restore = Push(_body, "恢复默认指标", _app.ResetSharedMetrics);
            _intervalTitle = Caption(parent, "采样间隔", _emphasis);
            Intervals = Choices(parent, "采样间隔", Settings.SampleIntervals.Select(IntervalLabel).ToArray(),
                index => _app.SetSampleInterval(Settings.SampleIntervals[index]));
            _gpuTitle = Caption(parent, "监控显卡", _emphasis);
            GpuPicker = Picker(parent, "监控显卡");
            GpuPicker.SelectedIndexChanged += (_, _) =>
            {
                if (_syncing || GpuPicker.SelectedItem is not Option option || option.Id == _app.Config.GpuId) return;
                GpuStatus.Text = "正在切换显卡…";
                _app.SetGpu(option.Id);
            };
            GpuStatus = Caption(parent, "", color: Muted);
            _samplingRule = Rule(parent);
            _sharedTitle = Caption(parent, "共用指标", _emphasis);
            _sharedHint = Caption(parent, "用于悬浮窗和任务栏详细版，至少保留一项。", color: Muted);
            for (int i = 0; i < GroupNames.Length; i++)
            {
                _groupTitles[i] = Caption(parent, i == 2 ? "内存" : GroupNames[i], _emphasis, Accent(i));
                foreach (var metric in Metrics.All.Where(m => m.Group == GroupNames[i]))
                {
                    var check = Check(parent, metric.Id == "mem.used" ? "已用 / 总量" : Metrics.IndicatorName(metric),
                        enabled => _app.SetMetric(metric.Id, enabled));
                    check.Tag = metric.Id;
                    check.AccessibleName = metric.Name;
                    SharedMetrics.Add(check);
                }
            }
        }

        private void LayoutSettings(int headerRight, int w, int h)
        {
            if (_page == CenterPage.Sampling)
            {
                Place(_restore, headerRight - 122, 22, 122, 32);
                Place(_intervalTitle, 0, 4, 109, 30);
                PlaceChoices(Intervals, 114, 4, Math.Min(440, w - 114));
                Place(_gpuTitle, 0, 49, 109, 28);
                Place(GpuPicker, 114, 50, w - 114, 28);
                Place(GpuStatus, 114, 79, w - 114, 23);
                Place(_samplingRule, 0, 116, w, 1);
                Place(_sharedTitle, 0, 129, w, 25);
                Place(_sharedHint, 0, 154, w, 24);
                int step = Math.Clamp((h - 219) / 7, 25, 35);
                for (int group = 0; group < GroupNames.Length; group++)
                {
                    int left = group * w / 3;
                    Place(_groupTitles[group], left, 188, w / 3, 25);
                    int y = 216;
                    foreach (var check in SharedMetrics)
                    {
                        if (Metrics.ById((string)check.Tag).Group != GroupNames[group]) continue;
                        Place(check, left, y, w / 3, step);
                        y += step;
                    }
                }
                return;
            }
            var p = CurrentPanel;
            Place(p.Toggle, headerRight - 117, 22, 117, 32);
            int previewHeight = Math.Clamp(h - 338, 60, 152);
            Place(p.Preview, 0, 0, w, previewHeight);
            int first = previewHeight + 12;
            Place(p.LayoutTitle, 0, first, 108, 30);
            PlaceChoices(p.Layouts, 114, first, Math.Min(w - 251, 320));
            if (_page == CenterPage.Taskbar)
            {
                Place(p.PositionTitle, 0, first + 44, 108, 26);
                Place(p.Position, 114, first + 44, w - 114, 28);
                Place(p.TopRule, 0, first + 87, w, 1);
                Place(p.OptionsTitle, 0, first + 101, 110, 30);
                PlaceChoices(p.Presets, 114, first + 101, Math.Min(330, w - 114));
                int slotWidth = (w - 24) / 3;
                for (int i = 0; i < 3; i++) Place(p.Slots[i], i * (slotWidth + 12), first + 144, slotWidth, 28);
                Place(p.EditMetrics, w - 137, first + 101, 137, 30);
                Place(p.Summary, 0, first + 140, w, 48);
            }
            else
            {
                Place(p.EditMetrics, w - 132, first, 132, 30);
                Place(p.DirectionTitle, 0, first + 41, 108, 30);
                PlaceChoices(p.Directions, 114, first + 41, Math.Min(212, w - 251));
                Place(p.PositionTitle, 0, first + 85, 108, 26);
                Place(p.Position, 114, first + 85, w - 258, 28);
                Place(p.Drag, w - 132, first + 82, 132, 30);
                Place(p.TopRule, 0, first + 127, w, 1);
                Place(p.OptionsTitle, 0, first + 144, 108, 30);
                Place(p.PassThrough, 114, first + 144, 122, 30);
                Place(p.Topmost, 254, first + 144, 120, 30);
            }
            Place(p.BottomRule, 0, first + 196, w, 1);
            Place(p.TextTitle, 0, first + 216, 108, 28);
            Place(p.Size, 114, first + 217, 112, 28);
            Place(p.Bold, 254, first + 215, 112, 30);
            Place(p.Stroke, 378, first + 215, 112, 30);
            Place(p.AlphaTitle, 0, first + 267, 110, 30);
            Place(p.Alpha, 110, first + 268, w - 170, 30);
            Place(p.AlphaValue, w - 57, first + 267, 57, 30);
        }
    }
}
