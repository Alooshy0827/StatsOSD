using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace StatsOSD
{
    internal sealed class TaskbarReadings : IDisposable
    {
        private const double PanelCornerRadius = 4; // Windows 11 control radius in DIPs
        private const int PositionRecheckMs = 15000, PositionRetryMs = 3000;
        private CompactStrip _grid;
        private readonly Border _panel;
        private readonly Decorator _measureHost = new Decorator();
        private readonly StackPanel _detailGroups = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly Viewbox _detailView;
        private readonly TaskbarChangeMonitor _changes;
        private readonly TaskbarDisplays _displays = new();
        private string _displayId = "";
        private OverlayWindow _source;
        private bool _detailed;
        private TaskbarTable _cards;
        private TaskbarLayout.CardSizes? _cardSizes;
        private DpiScale _measuredDpi;
        private Sample _latest;
        private HwndSource _window;
        private IntPtr _host;
        private TaskbarLayout.ShellBounds? _shell;
        private TaskbarLayout.CardSizes? _positionSizes;
        private TaskbarLayout _cachedSlot;
        private long _nextPositionCheck;
        private volatile bool _positionDirty = true;
        private bool _enabled, _locating;
        private int _generation;
        private string _lastError;
        private double _fontScale = 1;

        public TaskbarReadings()
        {
            _changes = new TaskbarChangeMonitor(InvalidatePosition);
            _detailView = new Viewbox { Child = _detailGroups, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            _panel = new Border
            {
                Background = Brushes.Transparent,
                UseLayoutRounding = true, SnapsToDevicePixels = true
            };
            // Clip the whole strip so adjoining hardware groups share a straight edge.
            _panel.SizeChanged += (_, e) => _panel.Clip = new RectangleGeometry(
                new Rect(e.NewSize), PanelCornerRadius, PanelCornerRadius);
            TextOptions.SetTextFormattingMode(_panel, TextFormattingMode.Display);
            _measureHost.Child = _panel;
        }

        public void ApplyAppearance(OverlayWindow osd)
        {
            _source = osd;
            double? previousWidth = _grid?.CellWidth;
            _grid?.Configure(osd);
            _grid?.Update(_latest);
            _cards?.ApplySettings();
            if (_fontScale == osd.TaskbarAppearance.FontScale && previousWidth == _grid?.CellWidth) return;
            _fontScale = osd.TaskbarAppearance.FontScale;
            InvalidateCardSizes();
            if (_enabled && !_locating) RefreshPosition();
        }

        public void SetBackgrounds(Func<string, Brush> backgroundForGroup)
        {
            _grid?.RefreshBackgrounds(backgroundForGroup);
            _cards?.RefreshBackgrounds();
        }

        public void SetDisplay(string id)
        {
            id ??= "";
            if (string.Equals(_displayId, id, StringComparison.OrdinalIgnoreCase)) return;
            _displayId = id;
            RefreshDisplays();
        }

        public void RefreshDisplays()
        {
            _displays.Invalidate();
            _generation++;
            InvalidatePosition();
            if (_enabled && !_locating) RefreshPosition();
        }

        public void SetEnabled(bool enabled)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;
            _generation++;
            ApplyLayout();
            if (enabled) Update(_latest);
            else
            {
                _changes.Dispose();
                _shell = null;
            }
        }

        public void SetDetailed(bool detailed, OverlayWindow osd)
        {
            if (_detailed == detailed && _source == osd) return;
            _source = osd;
            _detailed = detailed;
            _generation++;
            if (!_enabled) return;
            ApplyLayout();
            Update(_latest);
        }

        private void ApplyLayout()
        {
            InvalidatePosition();
            _cachedSlot = null;
            ClosePanel();
            _cardSizes = null;
            if (_cards != null)
            {
                _cards.LayoutChanged -= InvalidateCardSizes;
                _cards.Dispose();
                _cards = null;
            }
            // A hidden panel owns no reading controls, font measurements or cached paths.
            _panel.Child = null;
            _grid = null;
            if (!_enabled) return;
            if (_detailed)
            {
                _cards = new TaskbarTable(_source, _detailGroups);
                _cards.LayoutChanged += InvalidateCardSizes;
                _panel.Child = _detailView;
            }
            else
            {
                _grid = new CompactStrip();
                _grid.Configure(_source);
                _panel.Child = _grid;
            }
        }

        private void InvalidateCardSizes()
        {
            _cardSizes = null;
            _generation++;
            InvalidatePosition();
        }

        // Coalesce Explorer's bursts of move/show/reorder events into the next sample tick.
        private void InvalidatePosition() => _positionDirty = true;

        public void Update(Sample sample)
        {
            _latest = sample;
            if (!_enabled) return;
            if (_cards != null) _cards.Update(sample);
            else _grid.Update(sample);
            if (!_locating) RefreshPosition();
        }

        internal void CheckPosition()
        {
            if (_enabled && !_locating) RefreshPosition();
        }

        // UI elements stay on the dispatcher. Only their DIP dimensions cross into the Explorer query.
        private TaskbarLayout.CardSizes MeasureCards()
        {
            var dpi = VisualTreeHelper.GetDpi(_detailGroups);
            if (_cardSizes.HasValue && _measuredDpi.DpiScaleX == dpi.DpiScaleX &&
                _measuredDpi.DpiScaleY == dpi.DpiScaleY) return _cardSizes.Value;
            var unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
            if (_measureHost.Child != null) _measureHost.Measure(unconstrained);
            // A changed reservation can still be queued for layout when the next sample arrives.
            _detailGroups.UpdateLayout();
            _detailGroups.Measure(unconstrained);
            var size = _detailGroups.DesiredSize;
            var sizes = new TaskbarLayout.CardSizes(size, size, _cards.ReadingFontSize);
            if (size.Width > 0 && size.Height > 0)
            {
                _measuredDpi = dpi;
                _cardSizes = sizes;
            }
            return sizes;
        }

        private async void RefreshPosition()
        {
            int generation = _generation;
            _locating = true;
            try
            {
                var shell = TaskbarLayout.ReadShellBounds(_displays.Resolve(_displayId));
                if (_shell != shell)
                {
                    if (_host != IntPtr.Zero && _host != shell?.Host) ClosePanel();
                    _shell = shell;
                    _changes.Watch(shell?.Host ?? IntPtr.Zero);
                    InvalidatePosition();
                }
                if (!shell.HasValue)
                {
                    _cachedSlot = null;
                    ClosePanel();
                    return;
                }
                bool vertical = shell.Value.Vertical;
                if (_cards != null)
                {
                    if (_measureHost.Child != null)
                    {
                        // Before attaching the new HWND, measure text at the destination monitor's DPI.
                        double scale = shell.Value.Dpi / 96.0;
                        VisualTreeHelper.SetRootDpi(_measureHost, new DpiScale(scale, scale));
                    }
                    _detailGroups.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
                    _cards.SetVertical(vertical);
                    generation = _generation;
                }
                // UI Automation may call back into WPF. Keep the UI thread available while querying Explorer.
                double fontScale = _fontScale;
                double cellWidth = _grid?.CellWidth ?? 0;
                TaskbarLayout.CardSizes? sizes = _cards == null ? null : MeasureCards();
                long now = Environment.TickCount64;
                if (!_positionDirty && sizes == _positionSizes && now < _nextPositionCheck)
                {
                    if (_cachedSlot == null) return;
                    if (_window != null && !_window.IsDisposed)
                    {
                        _cachedSlot.ShowAt(_window.Handle);
                        return;
                    }
                }

                _positionSizes = sizes;
                TaskbarLayout slot;
                int attempts = 0;
                do
                {
                    _positionDirty = false;
                    slot = await Task.Run(() => TaskbarLayout.LocateOn(shell.Value, fontScale, sizes, cellWidth));
                    if (!_enabled || generation != _generation) return;
                    attempts++;
                } while (_positionDirty && attempts < 2);
                // Don't commit a stale rectangle when buttons or the shell moved during the query.
                if (_positionDirty || shell != TaskbarLayout.ReadShellBounds(_displays.Resolve(_displayId)) ||
                    (slot != null && (slot.Host != shell.Value.Host || slot.Vertical != vertical)))
                {
                    InvalidatePosition();
                    _cachedSlot = null;
                    ClosePanel();
                    return;
                }
                // Recover even from providers that occasionally miss accessibility notifications.
                _cachedSlot = slot;
                _nextPositionCheck = now + (slot != null && _changes.IsWatching ? PositionRecheckMs : PositionRetryMs);
                if (slot == null)
                {
                    ClosePanel();
                    return;
                }
                if (_window == null || _window.IsDisposed || _host != slot.Host)
                {
                    ClosePanel();
                    var parameters = new HwndSourceParameters(TaskbarChangeMonitor.PanelWindowName)
                    {
                        ParentWindow = slot.Host, WindowStyle = 0x40000000, // WS_CHILD
                        // The layered panel is display-only. Let Explorer receive clicks over every pixel.
                        ExtendedWindowStyle = 0x08000000 | 0x00000020, // WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
                        PositionX = slot.Area.X, PositionY = slot.Area.Y,
                        Width = slot.Area.Width, Height = slot.Area.Height,
                        TreatAsInputRoot = false,
                        // A layered child also paints above the Windows 11 taskbar's composition surface.
                        UsesPerPixelTransparency = true
                    };
                    _window = new HwndSource(parameters);
                    _window.CompositionTarget.BackgroundColor = Colors.Transparent;
                    _host = slot.Host;
                    _measureHost.Child = null;
                    _window.RootVisual = _panel;
                }
                if (_cards == null) _grid.SetVertical(slot.Vertical);
                slot.ShowAt(_window.Handle);
                _lastError = null;
            }
            catch (Exception ex)
            {
                if (generation != _generation) return;
                _cachedSlot = null;
                _nextPositionCheck = Environment.TickCount64 + 1000;
                ClosePanel();
                if (_lastError != ex.Message) App.Log("taskbar panel: " + ex.Message);
                _lastError = ex.Message;
            }
            finally
            {
                _locating = false;
                // A re-enable or size change during the query needs a fresh slot, even without a new sample.
                if (_enabled && generation != _generation) RefreshPosition();
            }
        }

        private void ClosePanel()
        {
            if (_window != null && !_window.IsDisposed) _window.Dispose();
            _window = null;
            _host = IntPtr.Zero;
            // Reparent the detached WPF subtree to resume layout before measuring for the next HWND.
            _measureHost.Child = _panel;
        }

        public void Dispose() => SetEnabled(false);
    }
}
