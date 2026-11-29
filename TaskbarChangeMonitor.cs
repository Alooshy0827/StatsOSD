using System;
using System.Threading;
using System.Windows.Automation;

namespace StatsOSD
{
    internal sealed class TaskbarChangeMonitor : IDisposable
    {
        internal const string PanelWindowName = "StatsOSD.TaskbarPanel";
        private readonly object _gate = new();
        private readonly Action _changed;
        private IntPtr _wantedHost;
        private Thread _worker;
        private volatile bool _watching;

        internal TaskbarChangeMonitor(Action changed) => _changed = changed;

        internal bool IsWatching => _watching;

        internal void Watch(IntPtr host)
        {
            lock (_gate)
            {
                if (host == _wantedHost) return;
                _wantedHost = host;
                _watching = false;
                if (_worker != null)
                {
                    Monitor.Pulse(_gate);
                }
                else if (host != IntPtr.Zero)
                {
                    // UI Automation requires subscription and removal on the same non-UI MTA thread.
                    _worker = new Thread(Run) { IsBackground = true, Name = "Taskbar layout events" };
                    _worker.SetApartmentState(ApartmentState.MTA);
                    _worker.Start();
                }
            }
        }

        private void Run()
        {
            while (true)
            {
                IntPtr host;
                lock (_gate)
                {
                    host = _wantedHost;
                    if (host == IntPtr.Zero)
                    {
                        _worker = null;
                        return;
                    }
                }
                AutomationElement root = null;
                bool hasStructure = false, hasBounds = false;
                // Layered WPF children can report position changes on each repaint. Ignore our panel
                // (including another instance) but keep buttons hosted outside the Explorer process.
                void OnChange(object sender)
                {
                    try
                    {
                        if (sender is AutomationElement element &&
                            (Equals(element.GetCachedPropertyValue(AutomationElement.ProcessIdProperty, true), Environment.ProcessId) ||
                             Equals(element.GetCachedPropertyValue(AutomationElement.NameProperty, true), PanelWindowName))) return;
                    }
                    catch (InvalidOperationException) { } // Some disappearing peers have no cache.
                    catch (ElementNotAvailableException) { }
                    _changed();
                }
                StructureChangedEventHandler structure = (sender, _) => OnChange(sender);
                AutomationPropertyChangedEventHandler bounds = (sender, _) => OnChange(sender);
                try
                {
                    root = AutomationElement.FromHandle(host);
                    var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
                    cache.Add(AutomationElement.ProcessIdProperty);
                    cache.Add(AutomationElement.NameProperty);
                    using (cache.Activate())
                    {
                        Automation.AddStructureChangedEventHandler(root, TreeScope.Subtree, structure);
                        hasStructure = true;
                        Automation.AddAutomationPropertyChangedEventHandler(root, TreeScope.Subtree, bounds,
                            AutomationElement.BoundingRectangleProperty, AutomationElement.IsOffscreenProperty);
                        hasBounds = true;
                    }
                    lock (_gate)
                    {
                        if (_wantedHost == host)
                        {
                            _changed(); // Include changes during initial subscription.
                            while (_wantedHost == host)
                            {
                                _watching = true;
                                Monitor.Wait(_gate);
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // Explorer can disappear between the HWND lookup and either subscription.
                }
                finally
                {
                    _watching = false;
                    if (hasBounds)
                        try { Automation.RemoveAutomationPropertyChangedEventHandler(root, bounds); } catch (Exception) { }
                    if (hasStructure)
                        try { Automation.RemoveStructureChangedEventHandler(root, structure); } catch (Exception) { }
                }
                lock (_gate)
                {
                    // Back off on registration failure only. A user can re-enable the same
                    // taskbar while the previous subscription is being removed.
                    if (!hasBounds && _wantedHost == host) Monitor.Wait(_gate, 5000);
                }
            }
        }

        public void Dispose() => Watch(IntPtr.Zero);
    }
}
