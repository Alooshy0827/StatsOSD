using System;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace StatsOSD
{
    public partial class App
    {
        private MonitorWindow _center;
        private bool _formsInterop;
        private DispatcherTimer _trayClickTimer;
        private Action _syncAppearanceMenus;

        internal Settings Config => _cfg;
        internal SampleHistory History => _history;
        internal SensorDevices Devices => _devices;
        internal Sample LastPresented => _lastPresented;
        internal Sample CurrentReading => _stallLogged ? null : _lastPresented;
        internal bool SamplingStalled => _stallLogged;

        private void BindTrayClicks()
        {
            // A double click must toggle the overlay without opening a window on the first click.
            _trayClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(WF.SystemInformation.DoubleClickTime) };
            _trayClickTimer.Tick += (_, _) =>
            {
                _trayClickTimer.Stop();
                OpenCenter();
            };
            _tray.MouseClick += (_, e) =>
            {
                _trayClickTimer.Stop();
                if (e.Button == WF.MouseButtons.Left) _trayClickTimer.Start();
            };
            _tray.MouseDoubleClick += (_, e) =>
            {
                _trayClickTimer.Stop();
                if (e.Button == WF.MouseButtons.Left) ToggleVisible();
            };
        }

        internal void OpenCenter(CenterPage page = CenterPage.Overview)
        {
            if (_stopping || _overlay == null) return;
            if (!_formsInterop)
            {
                System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
                _formsInterop = true;
            }
            if (_center == null || _center.IsDisposed)
            {
                _center = new MonitorWindow(this) { Icon = _tray.Icon };
                _center.FormClosed += (_, _) => _center = null;
            }
            _center.Navigate(page);
            _center.Show();
            if (_center.WindowState == WF.FormWindowState.Minimized) _center.WindowState = WF.FormWindowState.Normal;
            _center.Activate();
        }

        // Both the tray shortcuts and the center go through the same settings actions.
        private void SaveSettings()
        {
            _cfg.Save();
            _center?.SyncSettings();
        }

        internal void SetTaskbarVisible(bool visible)
        {
            _cfg.ShowTaskbarReadings = _miTaskbarVisible.Checked = visible;
            _taskbarReadings.SetEnabled(visible);
            SaveSettings();
        }

        internal void SetTaskbarDisplay(string id)
        {
            _cfg.TaskbarDisplay = id;
            _taskbarReadings.SetDisplay(id);
            SaveSettings();
        }

        internal void SetCompactMetrics(string[] ids)
        {
            _cfg.CompactMetrics = Metrics.ResolveCompact(ids);
            _taskbarReadings.ApplyAppearance(_overlay);
            SyncTaskbarLayoutChecks();
            SaveSettings();
        }

        internal void SetCompactSlot(int index, string id)
        {
            var ids = (string[])_cfg.CompactMetrics.Clone();
            int existing = Array.IndexOf(ids, id);
            if (existing == index) return;
            if (existing >= 0) ids[existing] = ids[index];
            ids[index] = id;
            SetCompactMetrics(ids);
        }

        internal void ApplyAppearance(PanelAppearance style)
        {
            if (style == _cfg.DesktopAppearance) _overlay.ApplyConfig(_cfg);
            else _taskbarReadings.ApplyAppearance(_overlay);
            _syncAppearanceMenus();
            SaveSettings();
        }

        // Sliders preview immediately and debounce the disk write in their own window.
        internal void ApplyOpacity(PanelAppearance style, int percent)
        {
            if (style.BackgroundAlpha == percent) return;
            style.BackgroundAlpha = percent;
            if (style == _cfg.DesktopAppearance) _overlay.SetBackgroundAlpha(percent);
            else _taskbarReadings.SetBackgrounds(_overlay.GetTaskbarGroupBackground);
            _syncAppearanceMenus();
            _center?.SyncOpacity();
        }

        internal void SetGpu(string id)
        {
            if (_cfg.GpuId == id) return;
            _cfg.GpuId = id;
            ResetSampling();
            SaveSettings();
        }

        internal void SetSampleInterval(int interval)
        {
            if (interval == _sampleInterval || Array.IndexOf(Settings.SampleIntervals, interval) < 0) return;
            _cfg.SampleIntervalMs = _sampleInterval = interval;
            _sampler?.Change(0, interval);
            SaveSettings();
        }
    }
}
