using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace StatsOSD
{
    public partial class BgAlphaWindow : Window
    {
        private readonly Action<int> _liveApply;
        private readonly DispatcherTimer _saveTimer;
        private bool _initializing = true;

        public BgAlphaWindow(string target, int initialPercent, Action<int> liveApply, Action save)
        {
            InitializeComponent();
            Title = target + "背景不透明度";
            _liveApply = liveApply;

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveTimer.Tick += (s, e) =>
            {
                _saveTimer.Stop();
                save();
            };

            SyncValue(initialPercent);

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            Closed += (s, e) =>
            {
                if (!_saveTimer.IsEnabled) return;
                _saveTimer.Stop();
                save();
            };
        }

        internal void SyncValue(int percent)
        {
            if (!_initializing && (int)Math.Round(Slider.Value) == percent) return;
            _initializing = true;
            Slider.Value = percent;
            _initializing = false;
            UpdateText();
        }

        private void OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_initializing) return;
            UpdateText();
            int percent = (int)Math.Round(Slider.Value);
            if ((int)Math.Round(e.OldValue) == percent) return;
            _liveApply(percent);
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void UpdateText()
        {
            ValueText.Text = (int)Math.Round(Slider.Value) + "%";
        }
    }
}
