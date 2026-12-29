using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace StatsOSD
{
    internal sealed partial class MonitorWindow
    {
        // Programmatic refreshes also raise the native selection events. Never feed
        // them back into settings, including while replacing a device list.
        private void SyncControls(Action update)
        {
            bool previous = _syncing;
            _syncing = true;
            try { update(); }
            finally { _syncing = previous; }
        }

        internal void SyncSettings()
        {
            var cfg = _app.Config;
            SyncControls(() =>
            {
                if (_page == CenterPage.Sampling)
                {
                    for (int i = 0; i < Intervals.Length; i++)
                        Intervals[i].Checked = Settings.SampleIntervals[i] == cfg.SampleIntervalMs;
                    var selected = _app.CurrentMetrics();
                    foreach (var check in SharedMetrics)
                    {
                        check.Checked = selected.Contains((string)check.Tag);
                        check.Enabled = !check.Checked || selected.Count > 1;
                    }
                    return;
                }
                var p = CurrentPanel;
                if (p == null) return;
                bool taskbar = _page == CenterPage.Taskbar;
                var style = taskbar ? cfg.TaskbarAppearance : cfg.DesktopAppearance;
                p.Toggle.Checked = taskbar ? cfg.ShowTaskbarReadings : cfg.ShowDesktopOverlay;
                if (taskbar)
                {
                    bool detailed = cfg.TaskbarDetailed;
                    p.Layouts[detailed ? 1 : 0].Checked = true;
                    p.OptionsTitle.Text = detailed ? "共用指标" : "简洁版指标";
                    p.Presets[0].Parent.Visible = !detailed;
                    p.Summary.Visible = p.EditMetrics.Visible = detailed;
                    for (int i = 0; i < p.Slots.Length; i++)
                    {
                        p.Slots[i].Visible = !detailed;
                        p.Slots[i].SelectedIndex = Metrics.All.IndexOf(Metrics.ById(cfg.CompactMetrics[i]));
                    }
                    for (int i = 0; i < p.Presets.Length; i++)
                        p.Presets[i].Checked = CompactPresets[i].Ids.SequenceEqual(cfg.CompactMetrics);
                    if (detailed)
                    {
                        p.Summary.Text = string.Join("    ", Metrics.Resolve(cfg.Metrics).GroupBy(m => m.Group)
                            .Select(group => (group.Key == "Mem" ? "内存" : group.Key) + "  " +
                                string.Join("、", group.Select(Metrics.IndicatorName))));
                    }
                    if ((p.Position.SelectedItem as Option)?.Id != cfg.TaskbarDisplay) RefreshDisplays();
                }
                else
                {
                    p.Layouts[Math.Max(0, Array.IndexOf(LayoutIds, cfg.LayoutPreset))].Checked = true;
                    p.Directions[cfg.ArrangeGroupsHorizontally ? 0 : 1].Checked = true;
                    p.PassThrough.Checked = cfg.ClickThrough;
                    p.Topmost.Checked = cfg.ForceTopmost;
                    p.Drag.Enabled = cfg.ShowDesktopOverlay;
                    bool free = cfg.PositionMode == "free";
                    if (free && p.Position.Items.Count == 4) p.Position.Items.Add("自由位置");
                    if (!free && p.Position.Items.Count == 5) p.Position.Items.RemoveAt(4);
                    p.Position.SelectedIndex = free ? 4 : cfg.Corner;
                }
                int index = Array.IndexOf(App.FontScales, style.FontScale);
                if (p.Size.Items.Count > App.FontScales.Length) p.Size.Items.RemoveAt(App.FontScales.Length);
                if (index < 0) index = p.Size.Items.Add($"{style.FontScale * 100:0.#}%");
                p.Size.SelectedIndex = index;
                p.Bold.Checked = style.TextBold;
                p.Stroke.Checked = style.TextOutline;
                p.Preview.Configure(cfg);
                p.Preview.UpdateSample(_app.CurrentReading);
                SyncOpacity();
            });
        }

        internal void SyncOpacity()
        {
            var p = CurrentPanel;
            if (p == null) return;
            var style = p == _taskbar ? _app.Config.TaskbarAppearance : _app.Config.DesktopAppearance;
            SyncControls(() => p.Alpha.Value = style.BackgroundAlpha);
            p.AlphaValue.Text = $"{style.BackgroundAlpha}%";
            p.Preview.SetOpacity(style.BackgroundAlpha);
        }

        private void SetOptions(ComboBox picker, List<Option> choices, string id)
        {
            SyncControls(() =>
            {
                picker.BeginUpdate();
                try
                {
                    picker.Items.Clear();
                    picker.Items.AddRange(choices.ToArray());
                    picker.SelectedIndex = choices.FindIndex(item => item.Id == id);
                }
                finally { picker.EndUpdate(); }
            });
        }

        internal void RefreshDisplays()
        {
            if (_taskbar == null || _page != CenterPage.Taskbar) return;
            string id = _app.Config.TaskbarDisplay;
            var choices = new List<Option> { new("", "跟随主显示器") };
            foreach (var display in TaskbarDisplays.List())
            {
                string suffix = display.IsPrimary ? "（主屏）" : display.HasTaskbar ? "" : "（未启用任务栏，暂用主屏）";
                choices.Add(new Option(display.Matches(id) ? id : display.Id, display.Label + suffix));
            }
            if (!choices.Any(c => c.Id == id)) choices.Add(new Option(id, "所选显示器已断开（暂用主屏）"));
            SetOptions(_taskbar.Position, choices, id);
        }

        private void RefreshGpuChoices()
        {
            var devices = _app.Devices;
            string id = _app.Config.GpuId;
            var choices = new List<Option> { new("", "自动选择") };
            if (devices != null)
            {
                for (int i = 0; i < devices.Gpus.Length; i++)
                {
                    var card = devices.Gpus[i];
                    string key = string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase) ? id : card.Id;
                    bool sameName = devices.Gpus.Any(other => other.Id != card.Id && other.Name == card.Name);
                    choices.Add(new Option(key, sameName ? $"{card.Name}  (GPU {i + 1})" : card.Name));
                }
            }
            bool missing = !choices.Any(choice => choice.Id == id);
            if (missing) choices.Add(new Option(id, "所选显卡未连接"));
            SetOptions(GpuPicker, choices, id);
            GpuStatus.Text = devices == null ? "正在检测显卡…" : _app.LastPresented == null ? "正在切换显卡…"
                : devices.Gpu == null ? "未检测到可用显卡"
                : (missing ? "暂用 " : "正在监控 ") + Sensors.ShortModel(devices.Gpu.Name, true);
            _tips.SetToolTip(GpuPicker, devices?.Gpu?.Name);
        }

        private void SavePending()
        {
            if (!_saveTimer.Enabled) return;
            _saveTimer.Stop();
            _app.Config.Save();
        }
    }
}
